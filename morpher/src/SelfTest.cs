using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Morpher
{
    // Morpher.exe --selftest <workFolder> <resultFile>
    // Makes small sample files with the engine itself, then runs REAL conversions to every target of the table and
    // reads each result back. A format is only "supported" because a line here proves it.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed, skipped;
        static string W;            // the work folder (wiped at the start and at the end)

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (!string.IsNullOrEmpty(detail) ? "   [" + detail + "]" : ""));
        }

        static void Skip(string name, string why) { skipped++; lines.Add("SKIP  " + name + "   [" + why + "]"); }

        static string P(string name) { return Path.Combine(W, name); }

        static string Hash(string file)
        {
            using (var s = File.OpenRead(file)) return Convert.ToHexString(SHA256.HashData(s));
        }

        // raw ffmpeg, to make the samples
        static bool Make(params string[] args)
        {
            var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            full.AddRange(args);
            Ffmpeg.Result r = Ffmpeg.Capture(full, 120000);
            if (r.ExitCode != 0) lines.Add("      sample failed: " + string.Join(" ", args) + " -> " + r.Errors.Trim());
            return r.ExitCode == 0;
        }

        static List<Job> RunAll(IEnumerable<Job> jobs, Options o = null, int lanes = 0, Action<Converter> during = null)
        {
            var c = new Converter(jobs, o ?? new Options(), lanes);
            using (var done = new ManualResetEventSlim(false))
            {
                c.Finished += () => done.Set();
                c.Start();
                during?.Invoke(c);
                if (!done.Wait(300000)) { c.Cancel(); done.Wait(20000); }
            }
            lastEstimate = c.Snapshot();
            return c.Jobs;
        }

        static Estimate lastEstimate;

        static Job To(string src, string target, Options o = null, string outDir = null)
        {
            var j = new Job { Src = Prober.Read(src), Target = Formats.Find(target), OutDir = outDir ?? P("out") };
            return RunAll(new[] { j }, o)[0];
        }

        static string Why(Job j) { return j.State + (j.Error.Length > 0 ? ": " + j.Error : "") + (j.Note.Length > 0 ? " (" + j.Note + ")" : ""); }

        static bool Near(double a, double b, double tol) { return Math.Abs(a - b) <= tol; }

        static byte[] Pixel(string picture, int x, int y)
        {
            using (var fs = File.OpenRead(picture))
            {
                BitmapSource f = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var c = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
                byte[] px = new byte[4];
                c.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
                return px;       // b g r a
            }
        }

        static void SavePicture(BitmapSource bmp, BitmapEncoder enc, string file, BitmapMetadata meta = null)
        {
            enc.Frames.Add(BitmapFrame.Create(bmp, null, meta, null));
            using (var o = File.Create(file)) enc.Save(o);
        }

        static BitmapSource Stripes(int w, int h)
        {
            byte[] px = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    px[i] = (byte)(x * 255 / w); px[i + 1] = (byte)(y * 255 / h); px[i + 2] = (byte)((x / 10 % 2) * 200);
                }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, px, w * 3);
        }

        public const string TestMark = ".underscore-test";

        // A test wipes its work folder, so it may only wipe one IT made: a folder that does not exist yet (it is made
        // here and marked at once), or one holding the mark a test wrote. Anything else is refused, untouched.
        internal static void FreshTestFolder(string dir)
        {
            if (File.Exists(dir)) throw new Exception("REFUSED: the test folder " + dir + " is a file");
            if (Directory.Exists(dir))
            {
                if (!File.Exists(Path.Combine(dir, TestMark)))
                    throw new Exception("REFUSED: " + dir + " already exists and was not made by a test (it has no " + TestMark + " file): it is not wiped. Give a new folder.");
                Directory.Delete(dir, true);
            }
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, TestMark), "made by a Morpher / Squeezer test: this folder may be wiped by the next test");
        }

        public static int Run(string work, string outFile)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                W = Path.GetFullPath(work);
                if (!W.Contains("morpher", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'morpher' in its path (it gets wiped)");
                FreshTestFolder(W);
                Directory.CreateDirectory(P("out"));

                // the guard itself: a folder that was not made by a test is never wiped
                Directory.CreateDirectory(P(@"guard\precious"));
                File.WriteAllText(P(@"guard\precious\keep.txt"), "not the test's");
                bool refused = false;
                try { FreshTestFolder(P(@"guard\precious")); } catch (Exception ex) { refused = ex.Message.StartsWith("REFUSED"); }
                FreshTestFolder(P(@"guard\fresh"));
                File.WriteAllText(P(@"guard\fresh\old.txt"), "from an earlier test");
                FreshTestFolder(P(@"guard\fresh"));
                Check("test folder guard: an unmarked folder is refused and kept; a marked one is wiped and marked again", refused && File.Exists(P(@"guard\precious\keep.txt"))
                    && !File.Exists(P(@"guard\fresh\old.txt")) && File.Exists(Path.Combine(P(@"guard\fresh"), TestMark)));

                // the words of every language: places, brackets, capitals, no clash between the tables (docs\FRENCH.md)
                List<string> tables = Lang.Check();
                Check("the language tables are clean (Lang.Check)", tables.Count == 0, string.Join(" | ", tables.Take(8)));

                // ---------------------------------------------------------------- the engine itself
                string ff = Ffmpeg.Find();
                Check("engine: ffmpeg is unpacked and is the checked build", File.Exists(ff) && new FileInfo(ff).Length == FfmpegPack.Pack.Size, ff);
                Ffmpeg.UnpackTo(P("unpack"));
                Check("engine: unpacking writes the exact file that was verified (hash)", File.Exists(P(@"unpack\ffmpeg.exe")) && Hash(P(@"unpack\ffmpeg.exe")) == FfmpegPack.Pack.Sha256
                    && File.Exists(P(@"unpack\ffmpeg-LICENSE.txt")) && Directory.GetFiles(P("unpack")).Length == 2);
                Check("engine: it answers", Ffmpeg.Capture(new[] { "-hide_banner", "-version" }).Errors.Length >= 0 && Ffmpeg.Capture(new[] { "-hide_banner", "-version" }).ExitCode == 0);

                // ---------------------------------------------------------------- samples
                bool ok = Make("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=2", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                               "-c:a", "aac", "-ac", "2", "-shortest", P("clip.mp4"));
                File.WriteAllText(P("words.srt"), "1\n00:00:00,000 --> 00:00:01,000\nhello there\n\n2\n00:00:01,000 --> 00:00:02,000\nsecond line\n");
                ok &= Make("-i", P("clip.mp4"), "-i", P("words.srt"), "-map", "0", "-map", "1", "-c", "copy", "-c:s", "srt", P("film.mkv"));
                ok &= Make("-f", "lavfi", "-i", "testsrc2=size=360x640:rate=30:duration=1", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("tall.mp4"));
                ok &= Make("-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-ac", "2", P("tone.wav"));
                ok &= Make("-f", "lavfi", "-i", "color=c=red@0.5:size=300x201,format=rgba", "-frames:v", "1", P("glass.png"));
                ok &= Make("-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", "-q:v", "3", P("photo.jpg"));
                ok &= Make("-i", P("tone.wav"), "-i", P("glass.png"), "-map", "0:a", "-map", "1:v", "-c:a", "libmp3lame", "-c:v", "png", "-disposition:v", "attached_pic", "-id3v2_version", "3", P("album.mp3"));
                ok &= Make("-f", "lavfi", "-i", "testsrc=size=160x120:rate=10:duration=1", P("loop.gif"));
                ok &= Make("-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=20", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", P("long.mp4"));
                File.Copy(P("tone.wav"), P("été 夏 (test).wav"));
                File.WriteAllText(P("fake.mp4"), "this is not a video");
                Check("samples made with the engine", ok);
                string clipHash = Hash(P("clip.mp4"));

                // ---------------------------------------------------------------- reading files
                MediaInfo clip = Prober.Read(P("clip.mp4")), film = Prober.Read(P("film.mkv")), glass = Prober.Read(P("glass.png")), album = Prober.Read(P("album.mp3")),
                          loop = Prober.Read(P("loop.gif")), words = Prober.Read(P("words.srt")), fake = Prober.Read(P("fake.mp4")), tone = Prober.Read(P("tone.wav"));
                Check("read: a video", clip.Kind == Kind.Video && clip.VideoCodec == "h264" && clip.AudioCodec == "aac" && clip.Width == 640 && clip.Height == 360 && Near(clip.Duration, 2, 0.2)
                    && Near(clip.Fps, 25, 0.1) && clip.AudioChannels == 2, clip.Describe());
                Check("read: a video with a subtitle", film.Kind == Kind.Video && film.SubCodecs.Count == 1 && film.SubCodecs[0] == "subrip", film.Describe());
                Check("read: a picture with transparency", glass.Kind == Kind.Picture && glass.HasAlpha && glass.Width == 300 && glass.Height == 201 && glass.Duration == 0, glass.Describe());
                Check("read: a song with a cover is sound, not video", album.Kind == Kind.Audio && album.HasCover && album.AudioCodec == "mp3", album.Describe());
                Check("read: a gif is a moving picture", loop.Kind == Kind.Animation && loop.Width == 160, loop.Describe());
                Check("read: subtitles, sound", words.Kind == Kind.Subtitle && tone.Kind == Kind.Audio && tone.AudioCodec == "pcm_s16le", words.Describe() + " | " + tone.Describe());
                Check("read: a file that lies about what it is", fake.Kind == Kind.Unknown && fake.Error.Length > 0, fake.Error);
                Check("read: the name alone gives a first guess", Formats.GuessKind("a.MKV") == Kind.Video && Formats.GuessKind("a.flac") == Kind.Audio && Formats.GuessKind("a.HEIC") == Kind.Picture
                    && Formats.GuessKind("a.gif") == Kind.Animation && Formats.GuessKind("a.srt") == Kind.Subtitle && Formats.GuessKind("a.docx") == Kind.Unknown);
                Check("table: every target is offered for some kind of file, ids are unique", Formats.All.Select(t => t.Id).Distinct().Count() == Formats.All.Length
                    && Formats.All.All(t => new[] { Kind.Video, Kind.Audio, Kind.Picture, Kind.Animation, Kind.Subtitle }.Any(k => Formats.For(k).Contains(t))));

                // ---------------------------------------------------------------- video -> every video format (full conversion)
                var full = new Options { Copy = false, Quality = 0 };
                var expect = new Dictionary<string, string[]>
                {
                    { "mp4", new[] { "h264", "aac" } }, { "mp4-h265", new[] { "hevc", "aac" } }, { "mkv", new[] { "h264", "aac" } }, { "webm", new[] { "vp9", "opus" } },
                    { "mov", new[] { "h264", "aac" } }, { "avi", new[] { "mpeg4", "mp3" } }, { "wmv", new[] { "wmv2", "wmav2" } }, { "mpg", new[] { "mpeg2video", "mp2" } },
                    { "ts", new[] { "h264", "aac" } }, { "flv", new[] { "h264", "aac" } }, { "3gp", new[] { "h264", "aac" } }, { "ogv", new[] { "theora", "vorbis" } }
                };
                foreach (var kv in expect)
                {
                    Job j = To(P("clip.mp4"), kv.Key, full, P("video-" + kv.Key));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    Check("video -> " + kv.Key, j.State == JobState.Done && r.Kind == Kind.Video && r.VideoCodec == kv.Value[0] && r.AudioCodec == kv.Value[1] && Near(r.Duration, 2, 0.6)
                        && r.Width == 640 && r.Height == 360 && Path.GetExtension(j.OutPath) == "." + Formats.Find(kv.Key).Ext, Why(j) + " -> " + r.Describe());
                }
                foreach (string id in new[] { "gif", "webp-anim" })
                {
                    Job j = To(P("clip.mp4"), id, new Options(), P("moving"));
                    byte[] head = j.State == JobState.Done ? File.ReadAllBytes(j.OutPath).Take(64).ToArray() : new byte[0];
                    string sig = Encoding.Latin1.GetString(head);
                    Check("video -> " + id, j.State == JobState.Done && (id == "gif" ? sig.StartsWith("GIF8") && Prober.Read(j.OutPath).Width == 480 : sig.StartsWith("RIFF") && sig.Contains("WEBP")),
                        Why(j));
                }
                var soundCodec = new Dictionary<string, string> { { "mp3", "mp3" }, { "m4a", "aac" }, { "wav", "pcm_s16le" }, { "flac", "flac" }, { "ogg", "vorbis" }, { "opus", "opus" },
                                                                  { "wma", "wmav2" }, { "aiff", "pcm_s16be" }, { "ac3", "ac3" }, { "alac", "alac" } };
                foreach (string id in new[] { "mp3", "m4a", "wav", "flac", "ogg", "opus" })
                {
                    Job j = To(P("clip.mp4"), id, full, P("from-video"));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    Check("video -> " + id + " (the sound only)", j.State == JobState.Done && r.Kind == Kind.Audio && r.AudioCodec == soundCodec[id] && Near(r.Duration, 2, 0.4), Why(j) + " -> " + r.Describe());
                }

                // ---------------------------------------------------------------- no re-encode when it fits
                Job c1 = To(P("film.mkv"), "mp4", new Options(), P("copy"));
                MediaInfo c1r = c1.State == JobState.Done ? Prober.Read(c1.OutPath) : new MediaInfo();
                Check("mkv -> mp4 without re-encoding, subtitle rewritten for mp4", c1.State == JobState.Done && c1.Class == "copy" && c1.Note.Contains("copied as it is") && c1r.VideoCodec == "h264"
                    && c1r.SubCodecs.Count == 1 && c1r.SubCodecs[0] == "mov_text" && Near(c1r.Duration, 2, 0.3), Why(c1) + " -> " + c1r.Describe() + " subs:" + string.Join(",", c1r.SubCodecs));
                Job c2 = To(P("clip.mp4"), "mkv", new Options(), P("copy"));
                Check("mp4 -> mkv without re-encoding", c2.State == JobState.Done && c2.Class == "copy" && Prober.Read(c2.OutPath).VideoCodec == "h264", Why(c2));
                Job c3 = To(P("clip.mp4"), "m4a", new Options(), P("copy"));
                Check("mp4 -> m4a: the sound is taken out as it is", c3.State == JobState.Done && c3.Class == "copy" && Prober.Read(c3.OutPath).AudioCodec == "aac", Why(c3));
                Job c4 = To(P("clip.mp4"), "mp4", new Options(), P("copy"));
                Check("mp4 -> mp4 is a real conversion (same format again = make it smaller), under a new name", c4.State == JobState.Done && c4.Class == "video"
                    && Path.GetFileName(c4.OutPath) == "clip.mp4" && c4.OutPath != P("clip.mp4"), Why(c4) + " " + c4.OutPath);
                Job c5 = To(P("film.mkv"), "webm", new Options { Quality = 0 }, P("copy"));
                MediaInfo c5r = c5.State == JobState.Done ? Prober.Read(c5.OutPath) : new MediaInfo();
                Check("mkv -> webm: must re-encode, subtitle becomes webvtt", c5.State == JobState.Done && c5.Class == "video" && c5r.VideoCodec == "vp9" && c5r.SubCodecs.Count == 1,
                    Why(c5) + " subs:" + string.Join(",", c5r.SubCodecs));

                // ---------------------------------------------------------------- size
                Job z1 = To(P("clip.mp4"), "mp4", new Options { MaxSide = 180, Quality = 0 }, P("size"));
                MediaInfo z1r = z1.State == JobState.Done ? Prober.Read(z1.OutPath) : new MediaInfo();
                Check("size: 640x360 brought down to 180 -> 320x180", z1.State == JobState.Done && z1r.Width == 320 && z1r.Height == 180, Why(z1) + " " + z1r.Width + "x" + z1r.Height);
                Job z2 = To(P("tall.mp4"), "mkv", new Options { MaxSide = 180, Quality = 0 }, P("size"));
                MediaInfo z2r = z2.State == JobState.Done ? Prober.Read(z2.OutPath) : new MediaInfo();
                Check("size: an upright 360x640 video -> 180x320 (the short side counts)", z2.State == JobState.Done && z2r.Width == 180 && z2r.Height == 320, Why(z2) + " " + z2r.Width + "x" + z2r.Height);
                Job z3 = To(P("clip.mp4"), "mkv", new Options { MaxSide = 720 }, P("size"));
                Check("size: never enlarges (a 360 video with 720 asked is left alone and copied)", z3.State == JobState.Done && z3.Class == "copy" && Prober.Read(z3.OutPath).Height == 360, Why(z3));
                Job z4 = To(P("photo.jpg"), "png", new Options { MaxSide = 240 }, P("size"));
                MediaInfo z4r = z4.State == JobState.Done ? Prober.Read(z4.OutPath) : new MediaInfo();
                Check("size: a 640x480 picture brought down to 240 -> 320x240", z4.State == JobState.Done && z4r.Width == 320 && z4r.Height == 240, Why(z4) + " " + z4r.Width + "x" + z4r.Height);

                // ---------------------------------------------------------------- sound -> every sound format
                foreach (var kv in soundCodec)
                {
                    Job j = To(P("tone.wav"), kv.Key, new Options { Copy = false }, P("sound"));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    Check("sound -> " + kv.Key, j.State == JobState.Done && r.Kind == Kind.Audio && r.AudioCodec == kv.Value && Near(r.Duration, 2, 0.4), Why(j) + " -> " + r.Describe());
                }
                foreach (string id in new[] { "flac", "m4a", "mp3" })
                {
                    Job j = To(P("album.mp3"), id, new Options(), P("cover"));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    Check("song with a cover -> " + id + ": the cover comes along", j.State == JobState.Done && r.Kind == Kind.Audio && r.HasCover, Why(j) + " -> " + r.Describe());
                }
                Job og = To(P("album.mp3"), "ogg", new Options(), P("cover"));
                Check("song with a cover -> ogg: converts (ogg holds no cover)", og.State == JobState.Done && Prober.Read(og.OutPath).AudioCodec == "vorbis", Why(og));
                Job un = To(P("été 夏 (test).wav"), "mp3", new Options(), P("names"));
                Check("names with accents, other alphabets, spaces and brackets", un.State == JobState.Done && Path.GetFileName(un.OutPath) == "été 夏 (test).mp3" && Prober.Read(un.OutPath).AudioCodec == "mp3", Why(un));

                // ---------------------------------------------------------------- pictures -> every picture format
                var picCodec = new Dictionary<string, string> { { "jpg", "mjpeg" }, { "png", "png" }, { "webp", "webp" }, { "bmp", "bmp" }, { "tiff", "tiff" }, { "tga", "targa" }, { "avif", "av1" }, { "gif", "gif" } };
                foreach (var kv in picCodec)
                {
                    Job j = To(P("glass.png"), kv.Key, new Options(), P("pictures"));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    bool kindOk = kv.Key == "gif" ? r.Kind == Kind.Animation : r.Kind == Kind.Picture;
                    Check("picture -> " + kv.Key + " (300x201, odd height, transparent)", j.State == JobState.Done && kindOk && r.VideoCodec == kv.Value && r.Width == 300 && r.Height == 201, Why(j) + " -> " + r.Describe());
                }
                string flat = Path.Combine(P("pictures"), "glass.jpg"), kept = Path.Combine(P("pictures"), "glass.png");
                if (File.Exists(flat) && File.Exists(kept))
                {
                    byte[] a = Pixel(flat, 10, 10), b = Pixel(kept, 10, 10);
                    Check("transparency: on white in a jpg (not black), kept in a png", a[1] > 90 && a[2] > 200 && b[3] > 100 && b[3] < 160, "jpg bgr " + a[0] + "," + a[1] + "," + a[2] + " png alpha " + b[3]);
                }
                else Check("transparency: on white in a jpg (not black), kept in a png", false, "files missing");

                Job ic = To(P("photo.jpg"), "ico", new Options(), P("pictures"));
                byte[] ico = ic.State == JobState.Done ? File.ReadAllBytes(ic.OutPath) : new byte[8];
                Check("picture -> ico with 7 sizes inside (16 to 256)", ic.State == JobState.Done && ico[0] == 0 && ico[2] == 1 && ico[4] == 7 && ico.Length > 2000, Why(ic));
                Job pd = To(P("photo.jpg"), "pdf", new Options(), P("pictures"));
                string pdf = pd.State == JobState.Done ? Encoding.Latin1.GetString(File.ReadAllBytes(pd.OutPath)) : "";
                Check("picture -> pdf (one page, the picture inside as a jpeg)", pd.State == JobState.Done && pdf.StartsWith("%PDF-1.4") && pdf.Contains("/DCTDecode") && pdf.Contains("/Count 1")
                    && pdf.Contains("/Width 640 /Height 480") && pdf.TrimEnd().EndsWith("%%EOF"), Why(pd));
                // the cross-reference table of the pdf really points at its objects
                bool xrefOk = false;
                if (pdf.Length > 0)
                {
                    int sx = pdf.LastIndexOf("startxref", StringComparison.Ordinal);
                    int at = int.Parse(pdf.Substring(sx + 9).Trim().Split('\n')[0]);
                    string[] rows = pdf.Substring(at).Split('\n');
                    xrefOk = rows[0] == "xref" && pdf.Substring(int.Parse(rows[3].Substring(0, 10))).StartsWith("1 0 obj") && pdf.Substring(int.Parse(rows[7].Substring(0, 10))).StartsWith("5 0 obj");
                }
                Check("pdf: its table of contents points at the right places", xrefOk);

                var book = new[] { "photo.jpg", "glass.png", "photo.jpg" }.Select(n => new Job { Src = Prober.Read(P(n)), Target = Formats.Find("pdf-all"), OutDir = P("book") }).ToList();
                RunAll(book);
                string bookText = book[0].State == JobState.Done ? Encoding.Latin1.GetString(File.ReadAllBytes(book[0].OutPath)) : "";
                Check("3 pictures -> ONE pdf with 3 pages, in the order of the list", book.All(j => j.State == JobState.Done) && book.Select(j => j.OutPath).Distinct().Count() == 1
                    && Directory.GetFiles(P("book")).Length == 1 && bookText.Contains("/Count 3") && bookText.Split(new[] { "/Subtype /Image" }, StringSplitOptions.None).Length == 4
                    && bookText.IndexOf("/Width 640", StringComparison.Ordinal) < bookText.IndexOf("/Width 300", StringComparison.Ordinal) && Path.GetFileName(book[0].OutPath) == "photo.pdf",
                    string.Join(" | ", book.Select(Why)));

                // a photo taken with the camera turned (the file says "show me rotated")
                var meta = new BitmapMetadata("jpg");
                bool turnedMade = true;
                try { meta.SetQuery("/app1/ifd/{ushort=274}", (ushort)6); SavePicture(Stripes(200, 100), new JpegBitmapEncoder { QualityLevel = 90 }, P("turned.jpg"), meta); }
                catch { turnedMade = false; }
                if (turnedMade)
                {
                    Job tj = To(P("turned.jpg"), "png", new Options(), P("pictures"));
                    MediaInfo tr = tj.State == JobState.Done ? Prober.Read(tj.OutPath) : new MediaInfo();
                    Check("a photo taken sideways comes out upright (200x100 marked 'turn me' -> 100x200)", tj.State == JobState.Done && tr.Width == 100 && tr.Height == 200, Why(tj) + " " + tr.Width + "x" + tr.Height);
                }
                else Skip("a photo taken sideways comes out upright", "could not write the test photo");
                if (turnedMade)
                {
                    Job tj = To(P("turned.jpg"), "jpg", new Options(), P("turned"));
                    int w = 0, h = 0;
                    object mark = null;
                    if (tj.State == JobState.Done)
                        using (var fs = File.OpenRead(tj.OutPath))
                        {
                            BitmapFrame f = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                            w = f.PixelWidth; h = f.PixelHeight;
                            try { mark = (f.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}"); } catch { }
                        }
                    Check("a sideways photo -> jpg: upright, and no longer marked 'turn me' (a viewer would turn it twice)", tj.State == JobState.Done && w == 100 && h == 200
                        && (mark == null || Convert.ToInt32(mark) == 1), Why(tj) + " " + w + "x" + h + " mark " + (mark ?? "none"));
                    Job tp = To(P("turned.jpg"), "pdf", new Options(), P("turned"));
                    string tpdf = tp.State == JobState.Done ? Encoding.Latin1.GetString(File.ReadAllBytes(tp.OutPath)) : "";
                    Check("a sideways photo -> pdf: the page is upright", tp.State == JobState.Done && tpdf.Contains("/Width 100 /Height 200"), Why(tp));
                }

                // an iPhone photo (heic): written and read with Windows' own codec
                bool heicMade = true;
                try { SavePicture(Stripes(320, 240), BitmapEncoder.Create(new Guid("e1e62521-6787-405b-a339-500715b5763f")), P("phone.heic")); }
                catch { heicMade = false; }
                if (heicMade && new FileInfo(P("phone.heic")).Length > 0)
                {
                    MediaInfo h = Prober.Read(P("phone.heic"));
                    Job hj = To(P("phone.heic"), "jpg", new Options(), P("pictures"));
                    MediaInfo hr = hj.State == JobState.Done ? Prober.Read(hj.OutPath) : new MediaInfo();
                    Check("iPhone photo (heic) -> jpg", h.Kind == Kind.Picture && hj.State == JobState.Done && hr.Width == 320 && hr.Height == 240 && hr.VideoCodec == "mjpeg",
                        h.Describe() + " | " + Why(hj) + " -> " + hr.Describe());
                }
                else Skip("iPhone photo (heic) -> jpg", "this PC cannot write a heic test file");

                // ---------------------------------------------------------------- moving pictures
                foreach (var kv in new Dictionary<string, string> { { "mp4", "h264" }, { "webm", "vp9" }, { "mkv", "h264" }, { "mov", "h264" } })
                {
                    Job j = To(P("loop.gif"), kv.Key, new Options { Quality = 0 }, P("gif"));
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    Check("gif -> " + kv.Key, j.State == JobState.Done && r.Kind == Kind.Video && r.VideoCodec == kv.Value && r.Width == 160 && r.Height == 120 && r.AudioStreams == 0, Why(j) + " -> " + r.Describe());
                }
                Job g1 = To(P("loop.gif"), "apng", new Options(), P("gif"));
                Check("gif -> apng", g1.State == JobState.Done && Prober.Read(g1.OutPath).Format == "apng", Why(g1) + " " + (g1.State == JobState.Done ? Prober.Read(g1.OutPath).Format : ""));
                Job g2 = To(P("loop.gif"), "webp-anim", new Options(), P("gif"));
                Check("gif -> moving webp", g2.State == JobState.Done && Encoding.Latin1.GetString(File.ReadAllBytes(g2.OutPath).Take(64).ToArray()).Contains("WEBP"), Why(g2));
                Job g3 = To(P("loop.gif"), "gif", new Options { MaxSide = 60 }, P("gif"));
                MediaInfo g3r = g3.State == JobState.Done ? Prober.Read(g3.OutPath) : new MediaInfo();
                Check("gif -> smaller gif", g3.State == JobState.Done && g3r.Kind == Kind.Animation && g3r.Height == 60, Why(g3) + " " + g3r.Width + "x" + g3r.Height);
                Job g4 = To(P("loop.gif"), "png", new Options(), P("gif-still"));
                MediaInfo g4r = g4.State == JobState.Done ? Prober.Read(g4.OutPath) : new MediaInfo();
                Check("gif -> png (its first picture)", g4.State == JobState.Done && g4r.Kind == Kind.Picture && g4r.Width == 160, Why(g4) + " " + g4r.Format);

                // ---------------------------------------------------------------- subtitles
                Job s1 = To(P("words.srt"), "vtt", new Options(), P("subs"));
                Check("srt -> vtt", s1.State == JobState.Done && File.ReadAllText(s1.OutPath).StartsWith("WEBVTT") && File.ReadAllText(s1.OutPath).Contains("second line"), Why(s1));
                Job s2 = To(P("words.srt"), "ass", new Options(), P("subs"));
                Check("srt -> ass", s2.State == JobState.Done && File.ReadAllText(s2.OutPath).Contains("[Script Info]") && File.ReadAllText(s2.OutPath).Contains("hello there"), Why(s2));
                Job s3 = s1.State == JobState.Done ? To(s1.OutPath, "srt", new Options(), P("subs")) : s1;
                Check("vtt -> srt", s3.State == JobState.Done && File.ReadAllText(s3.OutPath).Contains("00:00:01,000 --> 00:00:02,000"), Why(s3));

                // ---------------------------------------------------------------- under a size limit (every result is measured)
                Func<string, string, long, string, string, Job> fit = (src, id, max, way, card) =>
                    To(P(src), id, new Options { MaxBytes = max, Way = way, Hw = card ?? "" }, P("fit-" + id + "-" + way + (card ?? "") + "-" + max));
                int autoWidth = 0;
                foreach (string id in new[] { "mp4", "mp4-h265", "webm", "avi" })
                {
                    Job j = fit("long.mp4", id, 1500000, "auto", null);
                    MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : new MediaInfo();
                    if (id == "mp4") autoWidth = r.Width;
                    Check("max size: a 20 s video -> " + id + " under 1.5 MB, and not far under", j.State == JobState.Done && j.OutBytes <= 1500000 && j.OutBytes > 600000 && Near(r.Duration, 20, 0.7)
                        && j.Note.Contains("made to fit"), Why(j) + " -> " + j.OutBytes + " bytes, " + r.Width + "x" + r.Height);
                }
                Job fq = fit("long.mp4", "mp4", 1500000, "quality", null);
                MediaInfo fqr = fq.State == JobState.Done ? Prober.Read(fq.OutPath) : new MediaInfo();
                Check("max size, 'same picture size': fits, and the picture is still 1280x720", fq.State == JobState.Done && fq.OutBytes <= 1500000 && fqr.Width == 1280 && fqr.Height == 720, Why(fq) + " " + fq.OutBytes);
                Job fp = fit("long.mp4", "mp4", 1500000, "picture", null);
                MediaInfo fpr = fp.State == JobState.Done ? Prober.Read(fp.OutPath) : new MediaInfo();
                Check("max size, 'smaller picture': fits, with a smaller picture than 'auto' picks", fp.State == JobState.Done && fp.OutBytes <= 1500000 && fpr.Width > 0 && fpr.Width < autoWidth && autoWidth < 1280,
                    Why(fp) + " " + fpr.Width + " vs auto " + autoWidth);
                Job fg = fit("long.mp4", "gif", 2000000, "auto", null);
                Check("max size: a 20 s video -> gif under 2 MB", fg.State == JobState.Done && fg.OutBytes <= 2000000 && Prober.Read(fg.OutPath).Kind == Kind.Animation && fg.Note.Contains("made to fit"), Why(fg) + " " + fg.OutBytes);
                Job fg2 = fit("loop.gif", "gif", 60000, "auto", null);
                Check("max size: a gif -> the same gif, smaller (under 60 KB)", fg2.State == JobState.Done && fg2.OutBytes <= 60000 && Prober.Read(fg2.OutPath).Kind == Kind.Animation, Why(fg2) + " " + fg2.OutBytes + " from " + new FileInfo(P("loop.gif")).Length);
                Job fj = fit("photo.jpg", "jpg", 12000, "auto", null);
                Check("max size: a picture -> jpg under 12 KB", fj.State == JobState.Done && fj.OutBytes <= 12000 && Prober.Read(fj.OutPath).Kind == Kind.Picture, Why(fj) + " " + fj.OutBytes);
                Job fjq = fit("photo.jpg", "jpg", 12000, "quality", null);
                MediaInfo fjqr = fjq.State == JobState.Done ? Prober.Read(fjq.OutPath) : new MediaInfo();
                Check("max size, 'same picture size': the jpg keeps 640x480, or it says it cannot without a smaller picture", fjq.State == JobState.Done ? fjq.OutBytes <= 12000 && fjqr.Width == 640
                    : fjq.Error.Contains("without making the picture smaller") && !Directory.Exists(P("fit-jpg-quality-12000")) || Directory.GetFiles(P("fit-jpg-quality-12000")).Length == 0, Why(fjq) + " " + fjq.OutBytes);
                Job fpn = fit("photo.jpg", "png", 30000, "auto", null);
                Check("max size: a picture -> png under 30 KB (fewer colours first, then smaller)", fpn.State == JobState.Done && fpn.OutBytes <= 30000 && Prober.Read(fpn.OutPath).VideoCodec == "png", Why(fpn) + " " + fpn.OutBytes);
                Job fw = fit("photo.jpg", "webp", 6000, "auto", null);
                Check("max size: a picture -> webp under 6 KB", fw.State == JobState.Done && fw.OutBytes <= 6000, Why(fw) + " " + fw.OutBytes);
                Job fsnd = fit("tone.wav", "mp3", 12000, "auto", null);
                Check("max size: sound -> mp3 under 12 KB", fsnd.State == JobState.Done && fsnd.OutBytes <= 12000 && Prober.Read(fsnd.OutPath).AudioCodec == "mp3" && fsnd.Note.Contains("kb/s"), Why(fsnd) + " " + fsnd.OutBytes);
                Job fl = fit("tone.wav", "flac", 3000, "auto", null);
                Check("max size: flac cannot be made smaller: says so, and what would work, leaves nothing", fl.State == JobState.Failed && fl.Error.Contains("keeps every bit") && fl.Error.Contains("mp3")
                    && !Directory.Exists(P("fit-flac-auto-3000")), Why(fl));
                Job fk = fit("film.mkv", "mp4", 50000000, "auto", null);
                Check("max size: a file that already fits is not touched more than usual (still no re-encode)", fk.State == JobState.Done && fk.Note.Contains("copied as it is") && fk.Class == "copy", Why(fk));
                Job fi = fit("long.mp4", "mp4", 30000, "auto", null);
                Check("max size: an impossible wish (20 s in 30 KB) is refused with the reason, nothing left (not even the folder it made)", fi.State == JobState.Failed && fi.Error.Contains("too long")
                    && fi.Note == "" && !Directory.Exists(P("fit-mp4-auto-30000")), Why(fi));

                // ---------------------------------------------------------------- the rules that never bend
                Directory.CreateDirectory(P("rules"));
                File.WriteAllText(Path.Combine(P("rules"), "photo.png"), "someone else's file");
                Job r1 = To(P("photo.jpg"), "png", new Options(), P("rules")), r2 = To(P("photo.jpg"), "png", new Options(), P("rules"));
                Check("never overwrites: a taken name becomes (2), then (3)", r1.State == JobState.Done && r2.State == JobState.Done && Path.GetFileName(r1.OutPath) == "photo (2).png"
                    && Path.GetFileName(r2.OutPath) == "photo (3).png" && File.ReadAllText(Path.Combine(P("rules"), "photo.png")) == "someone else's file", r1.OutPath + " | " + r2.OutPath);
                var same = Enumerable.Range(0, 3).Select(i => new Job { Src = Prober.Read(P("photo.jpg")), Target = Formats.Find("webp"), OutDir = P("rules") }).ToList();
                RunAll(same);
                Check("never overwrites: the same file three times in one run gives three results", same.All(j => j.State == JobState.Done) && same.Select(j => j.OutPath).Distinct().Count() == 3,
                    string.Join(" | ", same.Select(j => Path.GetFileName(j.OutPath))));
                Job nx = To(P("photo.jpg"), "bmp", new Options(), null);
                nx = RunAll(new[] { new Job { Src = Prober.Read(P("photo.jpg")), Target = Formats.Find("tga"), OutDir = "" } })[0];
                Check("no folder chosen: the result lands next to the original", nx.State == JobState.Done && Path.GetDirectoryName(nx.OutPath) == W, nx.OutPath);

                Job bad = To(P("fake.mp4"), "mp3", new Options(), P("bad"));
                Check("a file that cannot be read: says why, leaves nothing behind", bad.State == JobState.Failed && bad.Error.Length > 0 && (!Directory.Exists(P("bad")) || Directory.GetFiles(P("bad")).Length == 0), Why(bad));
                Job silent = To(P("tall.mp4"), "mp3", new Options(), P("bad"));
                Check("a video without sound -> mp3: says there is no sound", silent.State == JobState.Failed && silent.Error.Contains("no sound") && (!Directory.Exists(P("bad")) || Directory.GetFiles(P("bad")).Length == 0), Why(silent));
                Check("a picture cannot become an mp3: refused with a reason", Recipe.Build(glass, Formats.Find("mp3"), new Options()).Error.Length > 0);

                // pause really pauses, stop really stops and leaves nothing
                var slow = new Job { Src = Prober.Read(P("long.mp4")), Target = Formats.Find("webm"), OutDir = P("stop") };
                bool froze = false, moved = false, partSeen = false;
                RunAll(new[] { slow }, new Options { Quality = 2, Copy = false }, 0, c =>
                {
                    var t = Stopwatch.StartNew();
                    while (slow.Progress <= 0 && t.Elapsed.TotalSeconds < 60) Thread.Sleep(50);
                    partSeen = Directory.Exists(P("stop")) && Directory.GetFiles(P("stop")).Any(f => f.Contains(Converter.PartMark));
                    c.Pause();
                    Thread.Sleep(700);                    // lines already on their way arrive
                    float a = slow.Progress;
                    Thread.Sleep(1500);
                    froze = slow.Progress == a && c.Paused;
                    c.Resume();
                    t.Restart();
                    while (slow.Progress <= a && t.Elapsed.TotalSeconds < 30) Thread.Sleep(50);
                    moved = slow.Progress > a;
                    c.Cancel();
                });
                Check("pause freezes the work, resume carries on", froze && moved, "froze " + froze + ", moved on " + moved);
                Check("stop: the job is stopped, the unfinished file is gone (and the folder it made), the original untouched", slow.State == JobState.Stopped && partSeen
                    && (!Directory.Exists(P("stop")) || Directory.GetFiles(P("stop")).Length == 0) && File.Exists(P("long.mp4")),
                    slow.State + ", files left: " + (Directory.Exists(P("stop")) ? Directory.GetFiles(P("stop")).Length : -1) + ", part seen " + partSeen);
                Check("no engine left running after a stop", Process.GetProcessesByName("ffmpeg").All(p => { try { return !string.Equals(p.MainModule.FileName, ff, StringComparison.OrdinalIgnoreCase); } catch { return true; } }));

                // many at once, and the estimate
                var many = Enumerable.Range(0, 24).Select(i => new Job { Src = Prober.Read(P(i % 2 == 0 ? "photo.jpg" : "glass.png")), Target = Formats.Find(i % 3 == 0 ? "webp" : "jpg"), OutDir = P("many") }).ToList();
                many.Add(new Job { Src = Prober.Read(P("clip.mp4")), Target = Formats.Find("mp4"), OutDir = P("many") });
                many.Add(new Job { Src = Prober.Read(P("tone.wav")), Target = Formats.Find("flac"), OutDir = P("many") });
                var mt = Stopwatch.StartNew();
                RunAll(many);
                Check("26 files in one run, several at a time: all done", many.All(j => j.State == JobState.Done) && Directory.GetFiles(P("many")).Length == 26
                    && Directory.GetFiles(P("many")).All(f => !f.Contains(Converter.PartMark)), many.Count(j => j.State == JobState.Done) + " done in " + Fmt.Time(mt.Elapsed.TotalSeconds));
                Check("estimate: ends at 100 %, nothing left, every kind of work has its row", lastEstimate.Percent == 100 && lastEstimate.SecondsLeft == 0 && lastEstimate.Left == 0 && lastEstimate.Done == 26
                    && lastEstimate.Rows.Count == 3 && lastEstimate.BytesOut > 0, lastEstimate.Percent + " % / rows " + string.Join(",", lastEstimate.Rows.Select(r => r.Name + ":" + r.LeftText + ":" + r.Pace)));
                var fresh = new Converter(new[] { new Job { Src = clip, Target = Formats.Find("mp4-h265"), OutDir = P("x") }, new Job { Src = glass, Target = Formats.Find("jpg"), OutDir = P("x") } }, new Options());
                Estimate before = fresh.Snapshot();
                Check("estimate: before the start it already says something, from the size of the work", before.Percent == 0 && before.SecondsLeft > 0 && before.Left == 2 && before.Rows.Count == 2, before.SecondsLeft.ToString("0.00"));

                // the graphics card, when there is one that can
                string hw = Converter.DetectHw();
                if (hw.Length > 0)
                {
                    Job hj = To(P("clip.mp4"), "mp4", new Options { Hw = hw, Copy = false }, P("hw"));
                    Check("graphics card (" + hw + ") makes the H.264", hj.State == JobState.Done && Prober.Read(hj.OutPath).VideoCodec == "h264" && hj.Note.Contains("graphics card"), Why(hj));
                    Job hj2 = To(P("clip.mp4"), "mp4-h265", new Options { Hw = hw, Copy = false }, P("hw"));
                    Check("graphics card (" + hw + ") makes the H.265", hj2.State == JobState.Done && Prober.Read(hj2.OutPath).VideoCodec == "hevc", Why(hj2));
                    Job hj3 = fit("long.mp4", "mp4", 1500000, "auto", hw);
                    Check("graphics card (" + hw + ") under a size limit: 20 s under 1.5 MB", hj3.State == JobState.Done && hj3.OutBytes <= 1500000 && hj3.OutBytes > 500000, Why(hj3) + " " + hj3.OutBytes);
                }
                else Skip("graphics card encoding", "no usable graphics card encoder on this PC");

                AfterReview(ff);
                RealUse(hw);

                Check("the originals were only ever read", Hash(P("clip.mp4")) == clipHash && File.ReadAllText(P("fake.mp4")) == "this is not a video" && File.Exists(P("glass.png")));
                Check("no unfinished file anywhere", Directory.GetFiles(W, "*", SearchOption.AllDirectories).All(f => !f.Contains(Converter.PartMark)));
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { Check("self-test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add((failed == 0 ? "SELFTEST PASS (" + passed + " checks" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed") + (skipped > 0 ? ", " + skipped + " skipped" : "")
                + ") in " + Fmt.Time(clock.Elapsed.TotalSeconds));
            try { File.WriteAllLines(outFile, lines); } catch { }
            return failed == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- the fixes after the review (2026-12-11)
        static void AfterReview(string ff)
        {
            // reading: canned "ffmpeg -i" texts
            var na = new MediaInfo();
            Prober.Parse("Input #0, matroska,webm, from 'x.mkv':\n  Duration: N/A, start: 0.000000, bitrate: N/A\n"
                       + "  Stream #0:0: Video: h264 (High), yuv420p(progressive), 1920x1080, 25 fps, 25 tbr, 1k tbn\n", na);
            var two = new MediaInfo();
            Prober.Parse("Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'a.mp4':\n  Duration: 00:00:10.00, start: 0.000000, bitrate: 1000 kb/s\n"
                       + "  Stream #0:0[0x1](und): Video: h264 (High) (avc1 / 0x31637661), yuv420p(tv, bt709, progressive), 1280x720, 900 kb/s, 30 fps, 30 tbr, 15360 tbn (default)\n"
                       + "  Stream #0:1[0x2](und): Video: hevc (Main) (hvc1 / 0x31637668), yuv420p(tv), 640x360, 100 kb/s, 25 fps, 25 tbr, 12800 tbn\n"
                       + "      Side data:\n        displaymatrix: rotation of -90.00 degrees\n"
                       + "  Stream #0:2[0x3](und): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, 5.1.2, fltp, 128 kb/s\n", two);
            var cover = new MediaInfo();
            Prober.Parse("Input #0, matroska,webm, from 'c.mkv':\n  Duration: 00:01:00.00, start: 0.000000, bitrate: 2000 kb/s\n"
                       + "  Stream #0:0: Video: mjpeg (Baseline), yuvj420p(pc, bt470bg/unknown/unknown), 600x600, 90k tbr, 90k tbn (attached pic)\n"
                       + "  Stream #0:1: Video: h264 (High), yuv420p(progressive), 1920x1080, 24 fps, 24 tbr, 1k tbn\n"
                       + "  Stream #0:2: Audio: opus, 48000 Hz, stereo, fltp\n", cover);
            var upright = new MediaInfo();
            Prober.Parse("Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'p.mp4':\n  Duration: 00:00:05.00, start: 0.000000, bitrate: 9000 kb/s\n"
                       + "  Stream #0:0[0x1](und): Video: h264 (High), yuv420p(tv, bt709), 1920x1080, 30 fps, 30 tbr, 90k tbn (default)\n"
                       + "      Side data:\n        displaymatrix: rotation of -90.00 degrees\n"
                       + "  Stream #0:1[0x2](und): Audio: aac (LC), 44100 Hz, 7.1, fltp, 128 kb/s (default)\n", upright);
            Check("read (canned): Duration N/A is a video of unknown length", na.Kind == Kind.Video && na.Duration == 0 && na.Width == 1920 && na.Fps == 25, na.Describe());
            Check("read (canned): two picture tracks: the first counts; a turn below the SECOND is not applied to the first; 5.1.2 sound = 8 channels",
                two.VideoCodec == "h264" && two.Width == 1280 && two.Height == 720 && two.Rotation == 0 && two.Fps == 30 && two.AudioChannels == 8,
                two.VideoCodec + " " + two.Width + "x" + two.Height + " turn " + two.Rotation + " ch " + two.AudioChannels);
            Check("read (canned): cover art before the video: the video counts, the cover is noted", cover.Kind == Kind.Video && cover.VideoCodec == "h264" && cover.Width == 1920 && cover.HasCover && cover.Fps == 24,
                cover.VideoCodec + " " + cover.Width);
            Check("read (canned): a turn below the first picture track is applied (1920x1080 turned = 1080x1920); 7.1 = 8 channels",
                upright.Rotation == -90 && upright.Width == 1080 && upright.Height == 1920 && upright.AudioChannels == 8, upright.Width + "x" + upright.Height + " " + upright.AudioChannels);

            // a typed number
            double n1 = 0, n2 = 0, n3 = 0, n4 = 0, n5 = 0, n6;
            Check("a typed size: '1,000' is a thousand, '1,5' and '1,25' are decimals, '1.5' too, '1,000,000' a million",
                Fmt.ReadNumber("1,000", out n1) && n1 == 1000 && Fmt.ReadNumber("1,5", out n2) && n2 == 1.5 && Fmt.ReadNumber("1,25", out n3) && n3 == 1.25
                && Fmt.ReadNumber(" 1.5 ", out n4) && n4 == 1.5 && Fmt.ReadNumber("1,000,000", out n5) && n5 == 1000000 && !Fmt.ReadNumber("abc", out n6), n1 + " " + n2 + " " + n3 + " " + n4 + " " + n5);

            // bit-rate maths with absurd numbers does not overflow
            MediaInfo clip = Prober.Read(P("clip.mp4"));
            Plan huge = null;
            try { huge = Recipe.Build(clip, Formats.Find("mp4"), new Options(), new Fit { VideoKbps = 1e13, AudioKbps = 320 }); } catch { }
            Check("a huge bit rate (very short file, big limit) is clamped, not overflowed", huge != null && huge.Error.Length == 0 && huge.Mid.Contains("1000000k") && !huge.Mid.Any(a => a.StartsWith("-")  && a.EndsWith("k") && a.Length > 2 && char.IsDigit(a[1])),
                huge == null ? "threw" : string.Join(" ", huge.Mid));

            // a pdf under a size limit: the pdf itself is under it, not only its page
            Job pf = To(P("photo.jpg"), "pdf", new Options { MaxBytes = 12000 }, P("fit-pdf"));
            string pfText = pf.State == JobState.Done ? Encoding.Latin1.GetString(File.ReadAllBytes(pf.OutPath)) : "";
            Check("max size: picture -> pdf under 12 KB: the whole pdf is under it", pf.State == JobState.Done && new FileInfo(pf.OutPath).Length <= 12000 && pfText.StartsWith("%PDF") && pfText.TrimEnd().EndsWith("%%EOF")
                && pf.Note.Contains("made to fit under 12 KB"), Why(pf) + " " + (pf.State == JobState.Done ? new FileInfo(pf.OutPath).Length : 0));

            // a gif of a long video under a limit: the first try stops at the limit, and the progress never goes back
            var gifJob = new Job { Src = Prober.Read(P("long.mp4")), Target = Formats.Find("gif"), OutDir = P("fit-gif-stop") };
            long biggest = 0;
            float lowest = 0;
            bool back = false;
            RunAll(new[] { gifJob }, new Options { MaxBytes = 600000 }, 0, c =>
            {
                float last = 0;
                while (c.Running || gifJob.State == JobState.Waiting)
                {
                    try
                    {
                        if (Directory.Exists(P("fit-gif-stop")))
                            foreach (string f in Directory.GetFiles(P("fit-gif-stop"))) if (f.Contains(Converter.PartMark)) biggest = Math.Max(biggest, new FileInfo(f).Length);
                    }
                    catch { }
                    float now = gifJob.Progress;
                    if (now < last - 0.0001f) { back = true; lowest = now; }
                    last = Math.Max(last, now);
                    Thread.Sleep(15);
                }
            });
            Check("max size: a 20 s video -> gif under 600 KB: the unfinished file never grows far past the limit (the first try is stopped at it)",
                biggest > 0 && biggest < 1200000 && (gifJob.State == JobState.Done ? gifJob.OutBytes <= 600000 : gifJob.Error.Contains("cannot get")), Why(gifJob) + " biggest part file " + biggest);
            Check("the progress of a line never goes back, even between tries", !back, "went back to " + lowest);

            // freezing twice and thawing once leaves the engine running
            Process p = null;
            bool frozeIt = false, runsAgain = false;
            try
            {
                var psi = new ProcessStartInfo(ff) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (string a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-t", "120", "-f", "null", "-" }) psi.ArgumentList.Add(a);
                p = Process.Start(psi);
                Native.TieToUs(p);
                p.BeginErrorReadLine(); p.BeginOutputReadLine();
                Thread.Sleep(400);
                var cv = new Converter(new Job[0], new Options());
                cv.FreezeProc(p);
                cv.FreezeProc(p);
                Thread.Sleep(300);
                p.Refresh();
                TimeSpan t1 = p.TotalProcessorTime;
                Thread.Sleep(600);
                p.Refresh();
                frozeIt = p.TotalProcessorTime == t1;
                cv.ThawProc(p);
                Thread.Sleep(200);
                p.Refresh();
                TimeSpan t2 = p.TotalProcessorTime;
                Thread.Sleep(600);
                p.Refresh();
                runsAgain = p.TotalProcessorTime > t2;
            }
            catch { }
            finally { try { p?.Kill(true); } catch { } }
            Check("pause: frozen twice, one thaw is enough (freeze and thaw match)", frozeIt && runsAgain, "froze " + frozeIt + ", runs again " + runsAgain);

            // an unfinished file held by someone else: tried again, and said if it stays
            File.WriteAllText(P("held.part"), "x");
            bool gone;
            using (var hold = new FileStream(P("held.part"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var let = new Thread(() => { Thread.Sleep(350); hold.Dispose(); });
                let.Start();
                gone = Converter.Remove(P("held.part")) && !File.Exists(P("held.part"));
                let.Join();
            }
            File.WriteAllText(P("held2.part"), "x");
            bool stays;
            using (new FileStream(P("held2.part"), FileMode.Open, FileAccess.Read, FileShare.None)) stays = !Converter.Remove(P("held2.part"));
            File.Delete(P("held2.part"));
            Check("removing an unfinished file: tried again while something holds it a moment; says false when it stays held", gone && stays, gone + " " + stays);

            // "pdf, all in one": a book that cannot be written fails only its own pages, with the reason
            Directory.CreateDirectory(P("bookA"));
            Directory.CreateDirectory(P("bookB"));
            string pageA = P("pageA.jpg"), pageB = P("pageB.jpg");
            File.Copy(P("photo.jpg"), pageA);
            File.WriteAllText(pageB, "not a jpeg at all");
            MediaInfo photo = Prober.Read(P("photo.jpg"));
            var books = new List<Job> { new Job { Src = photo, Target = Formats.Find("pdf-all"), OutDir = P("bookA") }, new Job { Src = photo, Target = Formats.Find("pdf-all"), OutDir = P("bookB") } };
            var bc = new Converter(books, new Options());
            books[0].PageJpeg = pageA; books[1].PageJpeg = pageB;
            books[0].State = books[1].State = JobState.Running;
            bool threw = false;
            try { bc.FinishBooks(); } catch { threw = true; }
            Check("pdf, all in one: one folder's book failing does not stop the other; the failed pages say why", !threw && books[0].State == JobState.Done && File.Exists(P(@"bookA\photo.pdf"))
                && books[1].State == JobState.Failed && books[1].Error.Contains("pdf could not be written") && Directory.GetFiles(P("bookB")).Length == 0, Why(books[0]) + " | " + Why(books[1]));

            // a relative path (the engine works in another folder)
            string was = Environment.CurrentDirectory;
            Job rel;
            try
            {
                Environment.CurrentDirectory = W;
                rel = RunAll(new[] { new Job { Src = Prober.Read("clip.mp4"), Target = Formats.Find("mkv"), OutDir = "rel-out" } })[0];
            }
            finally { Environment.CurrentDirectory = was; }
            Check("a relative source and folder work (made absolute at once)", rel.State == JobState.Done && File.Exists(P(@"rel-out\clip.mkv")), Why(rel));

            // a file another program holds
            File.Copy(P("tone.wav"), P("locked.wav"));
            MediaInfo lk;
            using (new FileStream(P("locked.wav"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) lk = Prober.Read(P("locked.wav"));
            Check("a file held open by another program: says so (not 'not a format')", lk.Error.Contains("in use by another program"), lk.Error);

            // a name too long for Windows
            Job longName = To(P("tone.wav"), "mp3", new Options(), P(new string('d', 245)));
            Check("a result path over 260 characters: says the name is too long, makes nothing", longName.State == JobState.Failed && longName.Error.Contains("too long for Windows") && !Directory.Exists(P(new string('d', 245))), Why(longName));

            // plain words for a failed line, no success note on it
            File.WriteAllText(P("isfile"), "a file, not a folder");
            Job asFile = To(P("film.mkv"), "mp4", new Options(), P("isfile"));
            Job badName = To(P("film.mkv"), "mp4", new Options(), P("bad|name"));
            Check("a failed line says only why, in plain words: the folder is a file; the folder name is not valid", asFile.State == JobState.Failed && asFile.Error.Contains("is a file") && asFile.Note == ""
                && badName.State == JobState.Failed && badName.Error.Contains("not valid") && badName.Note == "" && !badName.Error.Contains("syntax"), Why(asFile) + " | " + Why(badName));

            // a result folder that was there before is never removed, even empty
            Directory.CreateDirectory(P("was-there"));
            Job none = To(P("long.mp4"), "mp4", new Options { MaxBytes = 30000 }, P("was-there"));
            Check("a failed run removes only the empty folder IT made: one that was there before stays", none.State == JobState.Failed && Directory.Exists(P("was-there")), Why(none));

            // names: odd signs, emoji, other alphabets; a name ffmpeg could take for a sequence ("%03d")
            string odd = "-dash %20 & ^ ! # [x] (y) a,b; c 😀 жё";
            File.Copy(P("tone.wav"), P(odd + ".wav"));
            Job oj = To(P(odd + ".wav"), "mp3", new Options(), P("odd"));
            Check("names with a leading dash, % & ^ ! # brackets, comma, semicolon, emoji and other alphabets", oj.State == JobState.Done && Path.GetFileName(oj.OutPath) == odd + ".mp3", Why(oj));
            File.Copy(P("glass.png"), P("shot%03d.png"));
            Job sj = To(P("shot%03d.png"), "jpg", new Options(), P("seq"));
            Check("a picture named like a sequence (shot%03d.png) -> jpg, under its own name", sj.State == JobState.Done && Path.GetFileName(sj.OutPath) == "shot%03d.jpg", Why(sj));

            // a taken name that differs only by case is still taken
            Directory.CreateDirectory(P("case"));
            File.WriteAllText(P(@"case\GOOD.mp3"), "someone else's");
            File.Copy(P("tone.wav"), P("good.wav"));
            Job cj = To(P("good.wav"), "mp3", new Options(), P("case"));
            Check("never overwrites, also when the names differ only by case: good.wav -> good (2).mp3 next to GOOD.mp3", cj.State == JobState.Done && Path.GetFileName(cj.OutPath) == "good (2).mp3"
                && File.ReadAllText(P(@"case\GOOD.mp3")) == "someone else's", Why(cj) + " " + cj.OutPath);

            // the command line: an output folder ending in \" swallows its quote; mended, never a window that never ends
            string[] mended = Entry.Mend(new[] { "--convert", "mp3", @"C:\a.wav", "C:\\out\" C:\\res.txt" });
            string[] stray = Entry.Mend(new[] { "--convert", "mp3", "C:\\a.wav\"", @"C:\out", @"C:\res.txt" });
            Check("command line: 'C:\\out\\\" \"C:\\res.txt' (one argument short) is split back; a stray quote is trimmed", mended.Length == 5 && mended[3] == @"C:\out" && mended[4] == @"C:\res.txt"
                && stray[2] == @"C:\a.wav", string.Join(" | ", mended));
        }

        // ---------------------------------------------------------------- the fixes after the real-use test (2026-12-12)
        static void RealUse(string hw)
        {
            // D. tracks that do not come along are said, before (the plan) and after (the line)
            bool made = Make("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=2", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-f", "lavfi", "-i", "sine=frequency=660:duration=2",
                             "-i", P("words.srt"), "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "srt", "-shortest", P("tracks.mkv"));
            MediaInfo tracks = Prober.Read(P("tracks.mkv"));
            string toAvi = Recipe.Build(tracks, Formats.Find("avi"), new Options()).LeftOut, toTs = Recipe.Build(tracks, Formats.Find("ts"), new Options()).LeftOut,
                   toMkv = Recipe.Build(tracks, Formats.Find("mkv"), new Options()).LeftOut, toMp3 = Recipe.Build(tracks, Formats.Find("mp3"), new Options()).LeftOut;
            Check("left out, said before: 2 sound tracks + subtitles -> avi keeps 1 track and no subtitles; ts no subtitles; mkv everything; mp3 one track",
                made && tracks.AudioStreams == 2 && tracks.SubCodecs.Count == 1 && toAvi == "1 of 2 sound tracks kept  ·  subtitles left out: avi cannot hold it" && toTs == "subtitles left out: ts cannot hold it"
                && toMkv == "" && toMp3 == "1 of 2 sound tracks kept", toAvi + " | " + toTs + " | " + toMkv + " | " + toMp3);
            Job ta = To(P("tracks.mkv"), "avi", new Options { Quality = 0 }, P("tracks"));
            MediaInfo tar = ta.State == JobState.Done ? Prober.Read(ta.OutPath) : new MediaInfo();
            Job tm = To(P("tracks.mkv"), "mp3", new Options(), P("tracks"));
            Check("left out, said after: the avi line and the mp3 line say what was left out", ta.State == JobState.Done && ta.Note.Contains("1 of 2 sound tracks kept  ·  subtitles left out: avi cannot hold it")
                && tar.AudioStreams == 1 && tar.SubCodecs.Count == 0 && tm.State == JobState.Done && tm.Note.Contains("1 of 2 sound tracks kept"), Why(ta) + " | " + Why(tm));

            // B. a video cut short (a third of a 6 s mkv): done, the result kept, the line says only 2 s of 6 s could be read
            made = Make("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=6", "-f", "lavfi", "-i", "sine=duration=6", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("whole.mkv"));
            byte[] all = File.ReadAllBytes(P("whole.mkv"));
            File.WriteAllBytes(P("cut.mkv"), all.Take(all.Length / 3).ToArray());
            Job cut = To(P("cut.mkv"), "mp4", new Options(), P("cut"));
            Job fine = To(P("whole.mkv"), "mp4", new Options(), P("cut"));
            Check("a damaged source (a third of a 6 s mkv): kept, and the line says 'only ... of 6 s could be read: the file is damaged or cut'; a whole one says nothing",
                made && cut.State == JobState.Done && File.Exists(cut.OutPath) && cut.Warn.StartsWith("only ") && cut.Warn.Contains(" of 6 s could be read: the file is damaged or cut")
                && fine.State == JobState.Done && fine.Warn == "", Why(cut) + " warn: " + cut.Warn + " | whole warn: " + fine.Warn);

            // A. what a size limit will make of a file, said BEFORE (the engine's own maths), and after
            // round 3: gifs and pictures are forecast by the engine itself (on a 3 s piece of a moving one); the tester's
            // three cases, rebuilt as silent made-up files: a 17 s video and a 17 s ultra-wide one -> gif under 500 KB,
            // a photo-sized picture -> png under 50 KB. Forecast and real result within 15 %
            Make("-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=24:duration=17,noise=alls=6:allf=t", "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p", P("film.mp4"));
            Make("-f", "lavfi", "-i", "testsrc2=size=2560x1072:rate=24:duration=17,noise=alls=6:allf=t", "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p", P("wide.mp4"));
            Make("-f", "lavfi", "-i", "testsrc2=size=1480x1110,noise=alls=10:allf=u", "-frames:v", "1", P("photo-big.png"));
            var cases = new[] { new { file = "film.mp4", id = "gif", max = 500000L }, new { file = "wide.mp4", id = "gif", max = 500000L }, new { file = "photo-big.png", id = "png", max = 50000L } };
            string said3 = "";
            string used3 = "";
            bool full3 = true;
            bool near3 = true;
            foreach (var cs in cases)
            {
                MediaInfo info = Prober.Read(P(cs.file));
                var opt = new Options { MaxBytes = cs.max };
                Foresight fore = Converter.Measure(info, Formats.Find(cs.id), opt);
                Job real = To(P(cs.file), cs.id, opt, P("fore-" + cs.file));
                MediaInfo got = real.State == JobState.Done ? Prober.Read(real.OutPath) : new MediaInfo();
                double off = got.Width > 0 ? Math.Abs(fore.Width - got.Width) / (double)got.Width : 1;
                double k0 = Recipe.UsualScale(info, Formats.Find(cs.id), opt);
                bool realSmall = got.Width > 0 && (got.Width < info.Width * k0 / 4 || (cs.id == "gif" && Math.Max(got.Width, got.Height) < 320));
                near3 &= off <= 0.15 && fore.Small == realSmall && (fore.Small ? fore.Text.EndsWith(": very small") : fore.Text == "");
                said3 += cs.file + ": said " + fore.Width + "x" + fore.Height + (fore.Small ? " (very small)" : "") + ", got " + got.Width + "x" + got.Height + (realSmall ? " (very small)" : "")
                       + " = " + (off * 100).ToString("0") + "% off  ";
                used3 += cs.file + " " + real.OutBytes / 1000 + " of " + cs.max / 1000 + " KB  ";
                full3 &= real.State == JobState.Done && real.OutBytes <= cs.max && real.OutBytes >= cs.max * 0.8;
            }
            // round 3: when it had to shrink, the result uses most of the limit (at least 80 %), never more
            Make("-f", "lavfi", "-i", "sine=frequency=500:duration=60", "-ac", "2", P("minute.wav"));
            Job snd80 = To(P("minute.wav"), "mp3", new Options { MaxBytes = 500000 }, P("fit-used"));
            used3 += "sound " + snd80.OutBytes / 1000 + " of 500 KB";
            full3 &= snd80.State == JobState.Done && snd80.OutBytes <= 500000 && snd80.OutBytes >= 400000;
            Check("a result made to fit uses at least 80 % of its limit and never more (two gifs, a png, a sound)", full3, used3);
            Check("forecast = the engine's own run: the tester's three cases (two gifs under 500 KB, a png under 50 KB) within 15 % of the real result, 'very small' only when it is", near3, said3);
            // a video already under its limit can still be shrunk by the engine: the forecast says so (it was silent)
            var phone = new MediaInfo { Path = P("phone 4k.mp4"), Kind = Kind.Video, Width = 3840, Height = 2160, Duration = 60, Fps = 30, VideoCodec = "hevc", AudioCodec = "aac", AudioStreams = 1, AudioChannels = 2, Size = 4000000 };
            Foresight ph = Converter.Foresee(phone, Formats.Find("mp4"), new Options { MaxBytes = 4000000 });
            Check("a 4K phone video of 4 MB -> mp4 under 4 MB: the shrinking is said before (no 'already under the limit' silence)", ph.Small && ph.Text.EndsWith(": very small"), ph.Text);
            var tight = new Options { MaxBytes = 150000 };
            MediaInfo longInfo = Prober.Read(P("long.mp4"));
            Foresight said = Converter.Foresee(longInfo, Formats.Find("mp4"), tight);
            Job shrunk = To(P("long.mp4"), "mp4", tight, P("tiny"));
            MediaInfo shr = shrunk.State == JobState.Done ? Prober.Read(shrunk.OutPath) : new MediaInfo();
            Check("before and after: a 20 s 1280x720 video -> mp4 under 150 KB: the size said before is the size it gets; the done line keeps 'very small'",
                said.Small && shrunk.State == JobState.Done && Math.Abs(shr.Width - said.Width) <= 2 && Math.Abs(shr.Height - said.Height) <= 2
                && shrunk.Warn == "to fit 150 KB it became " + shr.Width + "x" + shr.Height + ": very small", said.Text + " | " + Why(shrunk) + " warn: " + shrunk.Warn);
            Foresight snd = Converter.Foresee(Prober.Read(P("tone.wav")), Formats.Find("opus"), new Options { MaxBytes = 6000 });
            Job sj = To(P("tone.wav"), "opus", new Options { MaxBytes = 6000 }, P("tiny"));
            Foresight never = Converter.Foresee(longInfo, Formats.Find("mp4"), new Options { MaxBytes = 30000 });
            Check("before and after: sound squeezed under 48 kb/s says 'very low quality'; an impossible limit says so before",
                snd.Small && snd.Text.StartsWith("to fit 6 KB the sound becomes about ") && sj.State == JobState.Done && sj.Warn.Contains("very low quality")
                && never.Impossible && never.Text == "too long to fit 30 KB: pick a bigger size", snd.Text + " | " + sj.Warn + " | " + never.Text);

            // F. a picture or a sound broken past its header is found when it is added (a quick look inside)
            var rnd = new Random(7);
            Make("-f", "lavfi", "-i", "sine=duration=3", P("ok.flac"));
            foreach (string n in new[] { "photo.jpg", "glass.png", "ok.flac" })
            {
                byte[] head = File.ReadAllBytes(P(n)).Take(n.EndsWith(".flac") ? 4000 : 120).ToArray(), junk = new byte[30000];
                rnd.NextBytes(junk);
                File.WriteAllBytes(P("broken-" + n), head.Concat(junk).ToArray());
            }
            MediaInfo bp = Prober.Read(P("broken-glass.png")), bf = Prober.Read(P("broken-ok.flac")), gp = Prober.Read(P("glass.png")), gf = Prober.Read(P("ok.flac")), gv = Prober.Read(P("clip.mp4"));
            bool readFine = bp.Error == "" && bf.Error == "";            // the header alone looks fine: that is the trouble
            Prober.QuickLook(bp); Prober.QuickLook(bf); Prober.QuickLook(gp); Prober.QuickLook(gf); Prober.QuickLook(gv);
            MediaInfo bj = Prober.Read(P("broken-photo.jpg"));
            Prober.QuickLook(bj);
            Check("a broken picture / sound is found when added: 'damaged: the ... inside cannot be read'; good files pass",
                readFine && bp.Error == "damaged: the picture inside cannot be read" && bf.Error == "damaged: the sound inside cannot be read" && gp.Error == "" && gf.Error == "" && gv.Error == "" && bj.Error.Length > 0,
                bp.Error + " | " + bf.Error + " | " + gp.Error + gf.Error + gv.Error + " | jpg: " + bj.Error);

            // a name ending with a dot or a space (legal on the disk; Windows' usual handling cuts it off and finds nothing)
            File.Copy(P("tone.wav"), @"\\?\" + P("dot.wav."));
            File.Copy(P("tone.wav"), @"\\?\" + P("space.wav "));
            var oddJobs = new[] { "dot.wav.", "space.wav " }.Select(n => new Job { Src = Prober.Read(ExactPath.Full(P(n))), Target = Formats.Find("mp3"), OutDir = P("odd-names") }).ToList();
            RunAll(oddJobs);
            Check("a name ending with a dot or a space: read and converted as it is, the result gets a normal name, the original stays",
                ExactPath.Full(P("dot.wav.")) == P("dot.wav.") && oddJobs.All(j => j.Src.Error == "" && j.Src.Kind == Kind.Audio && j.State == JobState.Done)
                && Path.GetFileName(oddJobs[0].OutPath) == "dot.mp3" && Path.GetFileName(oddJobs[1].OutPath) == "space.mp3"
                && File.Exists(@"\\?\" + P("dot.wav.")) && File.Exists(@"\\?\" + P("space.wav ")), string.Join(" | ", oddJobs.Select(j => j.Src.Error + " " + Why(j) + " " + j.OutPath)));

            // round 3: both spellings (plain and "\\?\"), a folder whose name ends with a dot, a results folder ending with a
            // dot (refused), and a result whose name would be the odd original's plain name (gets "(2)")
            Directory.CreateDirectory(@"\\?\" + P("odd dir."));
            File.Copy(P("tone.wav"), @"\\?\" + P(@"odd dir.\inside.wav"));
            File.Copy(P("tone.wav"), @"\\?\" + P("same.wav."));
            MediaInfo longDot = Prober.Read(@"\\?\" + P("dot.wav.")), inOdd = Prober.Read(P(@"odd dir.\inside.wav")), inOddLong = Prober.Read(@"\\?\" + P(@"odd dir.\inside.wav"));
            Job fromOdd = To(@"\\?\" + P(@"odd dir.\inside.wav"), "mp3", new Options(), P("odd-names"));
            Job toOdd = To(P("dot.wav."), "mp3", new Options(), P("outdot."));
            Job besideOdd = To(P("odd dir.") + @"\inside.wav", "mp3", new Options(), "");
            Job same = RunAll(new[] { new Job { Src = Prober.Read(P("same.wav.")), Target = Formats.Find("wav"), OutDir = "" } })[0];
            Check("odd names in both spellings, inside a folder ending with a dot; results folders ending with a dot refused in plain words; 'same.wav.' -> 'same (2).wav'",
                longDot.Error == "" && longDot.Path == P("dot.wav.") && inOdd.Error == "" && inOdd.Kind == Kind.Audio && inOddLong.Error == ""
                && fromOdd.State == JobState.Done && Path.GetFileName(fromOdd.OutPath) == "inside.mp3"
                && toOdd.State == JobState.Failed && toOdd.Error.Contains("ends with a dot or a space") && !Directory.Exists(P("outdot"))
                && besideOdd.State == JobState.Failed && besideOdd.Error.Contains("choose 'one folder'")
                && same.State == JobState.Done && Path.GetFileName(same.OutPath) == "same (2).wav",
                longDot.Error + " | " + inOdd.Error + " | " + Why(fromOdd) + " | " + Why(toOdd) + " | " + Why(besideOdd) + " | " + Why(same) + " " + same.OutPath);

            foreach (string n in new[] { "dot.wav.", "space.wav ", @"odd dir.\inside.wav", "same.wav." }) try { File.Delete(@"\\?\" + P(n)); } catch { }       // the folder can be wiped again
            try { Directory.Delete(@"\\?\" + P("odd dir.")); } catch { }
            // safety: work folders left in %TEMP% by a Morpher that was killed are removed (here in a pretend temp folder);
            // ours, a running one's and anything else are left alone
            int dead = 999990;
            while (Process.GetProcesses().Any(pr => pr.Id == dead)) dead--;
            string fakeTemp = P("fake-temp");
            foreach (string n in new[] { "morpher-" + dead + "-a1b2c3", "morpher-" + Environment.ProcessId + "-a1b2c3", "morpher-" + dead + "-notmine", "other-" + dead + "-a1b2c3" })
            {
                Directory.CreateDirectory(Path.Combine(fakeTemp, n));
                File.WriteAllText(Path.Combine(fakeTemp, n, "x.png"), "x");
            }
            int swept = Converter.SweepTemp(fakeTemp);
            Check("work folders of a Morpher that no longer runs are swept from the temp folder; ours and other names stay",
                swept == 1 && !Directory.Exists(Path.Combine(fakeTemp, "morpher-" + dead + "-a1b2c3")) && Directory.GetDirectories(fakeTemp).Length == 3, swept + " swept");

            // C. round 3: the card aims at the bit rate the processor gives on a sample of the same video, so its result
            // is about the processor's size at each quality (here quality "balanced", a silent 1920x1080 clip; the whole
            // table, three qualities and two sizes, comes from --cardtable and is in NOTES)
            if (hw.Length > 0)
            {
                Make("-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30:duration=8", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", "-pix_fmt", "yuv420p", P("hd.mkv"));
                string table = "";
                bool near = true;
                foreach (string id in new[] { "mp4", "mp4-h265" })
                {
                    if (id == "mp4-h265" && !Converter.CardWorks(hw, true)) continue;
                    Job cpu = To(P("hd.mkv"), id, new Options { Copy = false, Quality = 1 }, P("card-cpu-" + id));
                    Job gpu = To(P("hd.mkv"), id, new Options { Copy = false, Quality = 1, Hw = hw }, P("card-gpu-" + id));
                    double ratio = cpu.OutBytes > 0 ? gpu.OutBytes / (double)cpu.OutBytes : 0;
                    near &= cpu.State == JobState.Done && gpu.State == JobState.Done && ratio > 0.8 && ratio < 1.2 && gpu.Note.Contains("graphics card");
                    table += id + ": card " + Fmt.Size(gpu.OutBytes) + " / processor " + Fmt.Size(cpu.OutBytes) + " = " + ratio.ToString("0.00") + "  ";
                }
                Check("graphics card (" + hw + "): about the processor's size (within 20 %) on a silent 1920x1080 clip", near, table);
            }
            else Skip("graphics card size against the processor", "no usable graphics card encoder on this PC");

            // a card that fails: the same file is made once more by the processor, and the line says so
            string absent = !Converter.CardWorks("amf", false) ? "amf" : !Converter.CardWorks("qsv", false) ? "qsv" : "";
            if (absent.Length > 0)
            {
                Job fb = To(P("clip.mp4"), "mp4", new Options { Copy = false, Hw = absent }, P("card-fallback"));
                Check("a card encode that fails (" + absent + " is not on this PC): made again by the processor, the line says so", fb.State == JobState.Done && Prober.Read(fb.OutPath).VideoCodec == "h264"
                    && fb.Note.Contains("the card could not make it: made by the processor"), Why(fb));
            }
            else Skip("card fallback", "every card encoder works on this PC");
        }

        // Morpher.exe --cardtable <work folder> <result file>: the card against the processor, at each quality, on silent
        // made-up 3440x1440 and 1920x1080 clips (12 s, so the card's sample is three pieces, not the whole clip)
        public static int CardTable(string work, string outFile)
        {
            var text = new List<string>();
            int code = 1;
            try
            {
                W = Path.GetFullPath(work);
                if (!W.Contains("morpher", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'morpher' in its path (it gets wiped)");
                FreshTestFolder(W);
                string hw = Converter.DetectHw();
                if (hw.Length == 0) throw new Exception("no graphics card encoder on this PC");
                text.Add("card: " + hw + "   (sizes in MB; ratio = card / processor)");
                foreach (string size in new[] { "3440x1440", "1920x1080" })
                    foreach (string look in new[] { "clean", "grain" })
                    {
                        string clip = P(size + "-" + look + ".mkv");
                        Make("-f", "lavfi", "-i", "testsrc2=size=" + size + ":rate=30:duration=12" + (look == "grain" ? ",noise=alls=8:allf=t+u" : ""),
                             "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", "-pix_fmt", "yuv420p", clip);
                        foreach (string id in new[] { "mp4", "mp4-h265" })
                        {
                            string row = size + " " + look + " " + (id == "mp4" ? "h264" : "h265") + ":";
                            for (int q = 0; q < 3; q++)
                            {
                                Job cpu = To(clip, id, new Options { Copy = false, Quality = q }, P("cpu"));
                                Job gpu = To(clip, id, new Options { Copy = false, Quality = q, Hw = hw }, P("gpu"));
                                row += "  " + new[] { "small", "balanced", "best" }[q] + " " + Fmt.Num(gpu.OutBytes / 1e6, "0.0") + "/" + Fmt.Num(cpu.OutBytes / 1e6, "0.0")
                                     + " = " + (cpu.OutBytes > 0 ? Fmt.Num(gpu.OutBytes / (double)cpu.OutBytes, "0.00") : "?") + (gpu.Note.Contains("graphics card") ? "" : " (not by the card)");
                                foreach (string f in new[] { cpu.OutPath, gpu.OutPath }) try { if (File.Exists(f)) File.Delete(f); } catch { }
                            }
                            text.Add(row);
                        }
                        try { File.Delete(clip); } catch { }
                    }
                code = 0;
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { text.Add("ERROR " + ex.Message); }
            try { File.WriteAllLines(outFile, text); } catch { }
            return code;
        }

        // Morpher.exe --sweep <list file> <output folder> <report file>
        // REAL files (one path per line, only read), a few targets each, in two runs: as they are (no re-encode when it
        // fits), then made small by the graphics card. The report says what each became, or why not.
        public static int Sweep(string listFile, string outDir, string reportFile)
        {
            var text = new List<string>();
            int bad = 0, good = 0;
            var clock = Stopwatch.StartNew();
            try
            {
                string hw = Converter.DetectHw();
                var infos = File.ReadAllLines(listFile).Select(l => l.Trim().Trim('"')).Where(l => l.Length > 0).Select(Prober.Read).ToList();
                foreach (MediaInfo m in infos) text.Add("READ  " + (m.Error.Length > 0 ? "?" : m.Kind.ToString()) + "  " + m.Name + "  ·  " + m.Describe());
                text.Add("");
                for (int pass = 0; pass < 2; pass++)
                {
                    var jobs = new List<Job>();
                    foreach (MediaInfo m in infos)
                    {
                        string[] to = new string[0];
                        if (pass == 0)
                            to = m.Kind == Kind.Video ? new[] { "mkv", "mp4", "m4a", "mp3" } : m.Kind == Kind.Audio ? new[] { "flac", "opus", "m4a", "ogg" }
                               : m.Kind == Kind.Picture ? new[] { "jpg", "png", "webp", "ico", "pdf", "tiff" } : m.Kind == Kind.Animation ? new[] { "mp4", "webp-anim", "png" }
                               : m.Kind == Kind.Subtitle ? new[] { "srt", "vtt" } : to;
                        else
                            to = m.Kind == Kind.Video ? (m.Duration <= 30 ? new[] { "mp4", "mp4-h265", "webm", "gif" } : new[] { "mp4", "mp4-h265" })
                               : m.Kind == Kind.Picture ? new[] { "avif", "jpg" } : m.Kind == Kind.Audio ? new[] { "mp3", "wav" } : to;
                        foreach (string id in to) jobs.Add(new Job { Src = m, Target = Formats.Find(id), OutDir = Path.Combine(outDir, "pass" + pass + "-" + id) });
                    }
                    Options o = pass == 0 ? new Options() : new Options { Hw = hw, MaxSide = 480, Quality = 0 };
                    text.Add(pass == 0 ? "--- as they are (no re-encode when it fits), balanced quality" : "--- small: 480 on the short side, small files, graphics card '" + hw + "'");
                    var t = Stopwatch.StartNew();
                    RunAll(jobs, o);
                    foreach (Job j in jobs)
                    {
                        MediaInfo r = j.State == JobState.Done ? Prober.Read(j.OutPath) : null;
                        bool ok = r != null && r.Error.Length == 0 && new FileInfo(j.OutPath).Length > 0;
                        if (j.State == JobState.Done && j.Target.Ext == "pdf")
                        {
                            string pdf = Encoding.Latin1.GetString(File.ReadAllBytes(j.OutPath));
                            ok = pdf.StartsWith("%PDF-1.4") && pdf.TrimEnd().EndsWith("%%EOF") && pdf.Contains("/Count 1") && pdf.Contains("/DCTDecode");
                            r = new MediaInfo { Path = j.OutPath, Size = pdf.Length, Kind = Kind.Picture, Width = j.Src.Width, Height = j.Src.Height, VideoCodec = "pdf" };
                        }
                        if (ok) good++; else bad++;
                        text.Add((ok ? "OK    " : "FAIL  ") + j.Src.Name + " -> " + j.Target.Label + "  ·  " + (ok ? r.Describe() + "  ·  " + Fmt.Time(j.Seconds) : j.State + ": " + j.Error)
                            + (j.Note.Length > 0 ? "  ·  (" + j.Note + ")" : ""));
                    }
                    text.Add("    " + jobs.Count + " conversions in " + Fmt.Time(t.Elapsed.TotalSeconds));
                    text.Add("");
                }
                bool clean = !Directory.Exists(outDir) || Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).All(f => !f.Contains(Converter.PartMark));
                if (!clean) { bad++; text.Add("FAIL  an unfinished file was left behind"); }
            }
            catch (Exception ex) { bad++; text.Add("ERROR " + ex); }
            text.Add((bad == 0 ? "SWEEP PASS" : "SWEEP FAIL (" + bad + " failed)") + ": " + good + " conversions of real files worked, in " + Fmt.Time(clock.Elapsed.TotalSeconds));
            try { File.WriteAllLines(reportFile, text); } catch { }
            return bad == 0 ? 0 : 1;
        }

        // Morpher.exe --convert <target id> <source file> <output folder> <result file> : one conversion, no window
        public static int Headless(string target, string source, string outDir, string resultFile)
        {
            var text = new List<string>();
            int code = 1;
            try
            {
                Target t = Formats.Find(target);
                if (t == null) throw new Exception("unknown target: " + target);
                source = Path.GetFullPath(source);
                outDir = Path.GetFullPath(outDir);
                MediaInfo src = Prober.Read(source);
                text.Add("source: " + src.Kind + "  ·  " + src.Describe());
                var clock = Stopwatch.StartNew();
                Job j = RunAll(new[] { new Job { Src = src, Target = t, OutDir = outDir } })[0];
                // a failed line says only why; the note is for a success
                text.Add(j.State + (j.Error.Length > 0 ? ": " + j.Error : "") + (j.State == JobState.Done && j.Note.Length > 0 ? " (" + j.Note + ")" : ""));
                if (j.State == JobState.Done)
                {
                    text.Add("result: " + j.OutPath);
                    text.Add(Prober.Read(j.OutPath).Describe() + " in " + Fmt.Time(clock.Elapsed.TotalSeconds));
                    code = 0;
                }
            }
            catch (Exception ex) { text.Add("ERROR " + ex.Message); }
            try { File.WriteAllLines(resultFile, text); } catch { }
            return code;
        }
    }
}
