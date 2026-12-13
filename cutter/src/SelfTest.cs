using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Morpher;

namespace Cutter
{
    // Cutter.exe --selftest <workFolder> <resultFile>
    // Real films are rendered from small samples and read back; pictures are edited and their pixels looked at.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;
        static string W;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (!string.IsNullOrEmpty(detail) ? "   [" + detail + "]" : ""));
        }

        static string P(string name) { return Path.Combine(W, name); }
        static bool Near(double a, double b, double tol) { return Math.Abs(a - b) <= tol; }

        static bool Make(params string[] args)
        {
            var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            full.AddRange(args);
            Ffmpeg.Result r = Ffmpeg.Capture(full, 120000);
            if (r.ExitCode != 0) lines.Add("      sample failed: " + r.Errors.Trim());
            return r.ExitCode == 0;
        }

        static string lastError = "";

        // renders a project into a file of that name; null when it failed
        static MediaInfo Film(Project p, string name)
        {
            string file = P(Path.Combine("out", name + "." + Render.OutExt(p)));
            Directory.CreateDirectory(P("out"));
            if (File.Exists(file)) File.Delete(file);
            Ffmpeg.Result r = Ffmpeg.Run(Render.Args(p, file), null, null);
            lastError = r.Errors;
            if (r.ExitCode != 0 || !File.Exists(file)) return new MediaInfo { Error = "render failed: " + r.Errors };
            return Prober.Read(file);
        }

        static Clip Of(string file) { return Project.Make(Prober.Read(P(file))); }

        static string Info(MediaInfo m) { return m.Error.Length > 0 ? m.Error : m.Width + "x" + m.Height + " " + m.Duration.ToString("0.00") + "s " + m.VideoCodec + "+" + m.AudioCodec; }

        static byte[] Pixel(BitmapSource b, int x, int y)
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            byte[] px = new byte[4];
            c.CopyPixels(new Int32Rect(Math.Max(0, Math.Min(b.PixelWidth - 1, x)), Math.Max(0, Math.Min(b.PixelHeight - 1, y)), 1, 1), px, 4, 0);
            return px;       // b g r a
        }

        // a picture whose four quarters have four colours: red, green / blue, white
        static BitmapSource Quarters(int w, int h)
        {
            byte[] px = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    bool left = x < w / 2, top = y < h / 2;
                    px[i] = (byte)(!top && left || !top && !left ? 255 : 0);                 // blue: bottom
                    px[i + 1] = (byte)(top && !left || !top && !left ? 255 : 0);             // green: right
                    px[i + 2] = (byte)(top && left || !top && !left ? 255 : 0);              // red: top-left, and white
                    px[i + 3] = 255;
                }
            BitmapSource b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            b.Freeze();
            return b;
        }

        static string Colour(byte[] p) { return p[2] > 200 && p[1] > 200 && p[0] > 200 ? "white" : p[2] > 200 && p[1] < 60 && p[0] < 60 ? "red" : p[1] > 200 && p[2] < 60 && p[0] < 60 ? "green" : p[0] > 200 && p[1] < 60 && p[2] < 60 ? "blue" : "?"; }

        public static int Run(string work, string outFile)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                W = Path.GetFullPath(work);
                TestFolder.Fresh(W);

                var langBad = Lang.Check();
                Check("the French table is clean (Lang.Check)", langBad.Count == 0, string.Join(" | ", langBad.Take(5)));
                // the bin's reasons are ids in English in every language (SAVE compares one of them, the save log writes
                // them); only what is SHOWN is in the language of the window
                string was = Lang.Current;
                string tooBigEn = Bin.Decide(true, true, 0, 1, 1L << 40, 5L << 20), offEn = Bin.Decide(true, true, 1, 0, 1L << 40, 10);
                Lang.Set("fr");
                bool sameInFr = Bin.Decide(true, true, 0, 1, 1L << 40, 5L << 20) == tooBigEn && Bin.Decide(true, true, 1, 0, 1L << 40, 10) == offEn
                                && tooBigEn == "the original is too big for this drive's Recycle Bin";
                string shownFr = MainWindow.Why(offEn), refusedFr = MainWindow.Why("Windows refused, code 5");
                Lang.Set(was);
                Check("the Recycle Bin's reasons are the same ids in English and in French; only the shown line is French", sameInFr && shownFr == Lang.Table("fr").First(kv => kv.Key == offEn).Value
                      && refusedFr != "Windows refused, code 5" && refusedFr.EndsWith("5") && MainWindow.Why(offEn) == offEn, shownFr + " | " + refusedFr);

                bool ok = Make("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=4", "-f", "lavfi", "-i", "sine=frequency=440:duration=4", "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("wide.mp4"));
                ok &= Make("-f", "lavfi", "-i", "testsrc2=size=360x640:rate=30:duration=3", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("tall.mp4"));
                // a video as a phone held upright makes it: the pictures lie on their side, the file says "turn me"
                ok &= Make("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("phone-flat.mp4"));
                ok &= Make("-display_rotation", "-90", "-i", P("phone-flat.mp4"), "-c", "copy", P("phone.mp4"));
                ok &= Make("-f", "lavfi", "-i", "testsrc=size=800x600", "-frames:v", "1", P("pic.png"));
                ok &= Make("-f", "lavfi", "-i", "sine=frequency=220:duration=6", "-c:a", "libmp3lame", P("music.mp3"));
                ok &= Make("-f", "lavfi", "-i", "sine=frequency=660:duration=3", P("tone.wav"));
                Check("samples made with the engine", ok);
                string wideHash;
                using (var s = File.OpenRead(P("wide.mp4"))) wideHash = Convert.ToHexString(SHA256.HashData(s));

                // ---------------------------------------------------------------- reading, and the model
                Clip wide = Of("wide.mp4"), tall = Of("tall.mp4"), pic = Of("pic.png"), tone = Of("tone.wav"), phone = Of("phone.mp4");
                Check("files become clips: a video and a sound whole, a picture for 4 seconds", wide.Kind == ClipKind.Video && Near(wide.Out, 4, 0.1) && tall.Kind == ClipKind.Video && pic.Kind == ClipKind.Picture
                    && pic.Length == 4 && tone.Kind == ClipKind.Sound && Near(tone.Length, 3, 0.1) && Project.Make(new MediaInfo { Error = "x" }) == null);
                Check("a video filmed with the phone turned is known by its shown size", phone != null && phone.Info.Width == 360 && phone.Info.Height == 640, phone == null ? "null" : phone.Info.Width + "x" + phone.Info.Height + " rot " + phone.Info.Rotation);

                var pr = new Project();
                pr.Clips.Add(wide.Clone());
                pr.Clips.Add(tall.Clone());
                double into;
                Check("the timeline: lengths add up, a moment falls in the right clip", Near(pr.Length, 7, 0.15) && pr.ClipAt(5, out into) == 1 && Near(into, 1, 0.1) && pr.ClipAt(1, out into) == 0 && Near(pr.StartOf(1), 4, 0.1));
                bool split = pr.Split(1.5);
                Check("split: one clip becomes two that add up to the same; too close to an end is refused", split && pr.Clips.Count == 3 && Near(pr.Clips[0].Out, 1.5, 0.01) && Near(pr.Clips[1].In, 1.5, 0.01)
                    && Near(pr.Clips[1].Out, wide.Out, 0.01) && Near(pr.Length, 7, 0.15) && !pr.Split(1.5 + 0.01) && !pr.Split(0.01), pr.Clips.Count + " clips");
                var turn = new Clip { CropX = 0.1, CropY = 0.2, CropW = 0.3, CropH = 0.4 };
                turn.TurnRight();
                bool r1 = Near(turn.CropX, 0.4, 1e-9) && Near(turn.CropY, 0.1, 1e-9) && Near(turn.CropW, 0.4, 1e-9) && Near(turn.CropH, 0.3, 1e-9) && turn.Turns == 1;
                turn.TurnLeft();
                bool r2 = Near(turn.CropX, 0.1, 1e-9) && Near(turn.CropY, 0.2, 1e-9) && turn.Turns == 0;
                turn.Flip(); turn.Flip();
                Check("turning and mirroring carry the crop rectangle along, and come back", r1 && r2 && Near(turn.CropX, 0.1, 1e-9) && !turn.Mirror && turn.Turns == 0);

                // ---------------------------------------------------------------- one video: cut, reframe
                var one = new Project();
                Clip c = wide.Clone();
                c.In = 1; c.Out = 3;
                one.Clips.Add(c);
                MediaInfo f = Film(one, "cut");
                Check("cut: seconds 1 to 3 of a video -> a 2 second mp4, same picture size, with its sound", f.Error == "" && Near(f.Duration, 2, 0.15) && f.Width == 640 && f.Height == 360 && f.VideoCodec == "h264" && f.AudioCodec == "aac", Info(f));
                one.Fast = true;
                MediaInfo ff = Film(one, "fastcut");
                Check("fast cut: no re-encode, about 2 seconds (it starts on the key picture before)", one.CanBeFast && ff.Error == "" && ff.Duration > 1.8 && ff.Duration < 3.2 && ff.VideoCodec == "h264", Info(ff));
                one.Fast = false;
                foreach (var kv in new Dictionary<string, int[]> { { "9:16", new[] { 202, 360 } }, { "1:1", new[] { 360, 360 } }, { "4:5", new[] { 288, 360 } } })
                {
                    one.Frame = kv.Key;
                    MediaInfo r = Film(one, "frame-" + kv.Key.Replace(":", "x"));
                    Check("reframe a wide video to " + kv.Key + " (filled)", r.Error == "" && r.Width == kv.Value[0] && r.Height == kv.Value[1] && Near(r.Duration, 2, 0.15), Info(r));
                }
                one.Fill = false;
                one.Frame = "1:1";
                MediaInfo bars = Film(one, "bars");
                Check("reframe to 1:1 with black bars instead: the whole picture fits in a 640 square", bars.Error == "" && bars.Width == 640 && bars.Height == 640, Info(bars));
                one.Fill = true;
                one.Frame = "";

                c.CropX = 0.25; c.CropY = 0.25; c.CropW = 0.5; c.CropH = 0.5;
                MediaInfo cr = Film(one, "crop");
                Check("crop to the middle half -> 320x180", cr.Error == "" && cr.Width == 320 && cr.Height == 180, Info(cr));
                c.CropX = c.CropY = 0; c.CropW = c.CropH = 1;
                c.TurnRight();
                MediaInfo tr = Film(one, "turn");
                Check("turn right -> 360x640", tr.Error == "" && tr.Width == 360 && tr.Height == 640, Info(tr));
                c.TurnLeft();
                c.Speed = 2;
                MediaInfo sp = Film(one, "speed");
                Check("twice as fast -> 1 second", sp.Error == "" && Near(sp.Duration, 1, 0.15) && Near(c.Length, 1, 0.01), Info(sp));
                c.Speed = 1;
                c.Mute = true; c.Look = "bw"; c.Light = 20; c.Contrast = 10; c.Colour = -20; c.FadeIn = 0.5; c.FadeOut = 0.5; c.Flip();
                MediaInfo fx = Film(one, "looks");
                Check("mute, black and white, light / contrast / colour, mirror, fades: it renders", fx.Error == "" && Near(fx.Duration, 2, 0.15) && fx.Width == 640, Info(fx) + " " + lastError);
                MediaInfo phoneFilm = Film(new Project { Clips = { phone.Clone() } }, "phone");
                Check("a phone video stays upright (360x640)", phoneFilm.Error == "" && phoneFilm.Width == 360 && phoneFilm.Height == 640, Info(phoneFilm));

                // ---------------------------------------------------------------- several clips, a picture, a sound under
                var many = new Project();
                many.Clips.Add(wide.Clone());
                many.Clips.Add(tall.Clone());
                Clip still = pic.Clone();
                still.Out = 2;
                many.Clips.Add(still);
                MediaInfo j = Film(many, "joined");
                Check("a wide video + an upright video + a picture for 2 s -> one 9 second film in the size of the first", j.Error == "" && Near(j.Duration, 9, 0.3) && j.Width == 640 && j.Height == 360 && j.AudioCodec == "aac", Info(j) + " " + lastError);
                many.Sounds.Add(new Sound { Path = P("music.mp3"), Info = Prober.Read(P("music.mp3")), In = 1, Out = 5, At = 2, Volume = 60, FadeIn = 0.5, FadeOut = 1 });
                MediaInfo m2 = Film(many, "music");
                Check("a sound laid under it from second 2: the film keeps its length", m2.Error == "" && Near(m2.Duration, 9, 0.3) && m2.AudioCodec == "aac", Info(m2) + " " + lastError);
                many.Clips.RemoveAt(0);
                many.Sounds[0].At = 30;
                MediaInfo m3 = Film(many, "reordered");
                Check("a clip taken away, a sound that would start after the end: 5 seconds, in the size of the new first clip", m3.Error == "" && Near(m3.Duration, 5, 0.3) && m3.Width == 360 && m3.Height == 640, Info(m3) + " " + lastError);
                string png = P(@"out\frame.png");
                Ffmpeg.Result fr = Ffmpeg.Capture(new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" }.Concat(Render.FrameArgs(many, 3.5, png, 200)).ToList());
                MediaInfo frame = File.Exists(png) ? Prober.Read(png) : new MediaInfo { Error = fr.Errors };
                Check("one exact picture of the film at a moment, for the preview", frame.Error == "" && frame.Height == 200 && frame.Width == 112, Info(frame));

                // ---------------------------------------------------------------- sound only
                var snd = new Project();
                Clip t1 = tone.Clone();
                t1.In = 0.5; t1.Out = 1.5; t1.FadeOut = 0.3;
                snd.Clips.Add(t1);
                snd.Clips.Add(Of("music.mp3"));
                snd.Clips[1].Out = 2;
                MediaInfo sf = Film(snd, "sound");
                Check("two sounds cut and joined -> one 3 second wav (the format of the first)", snd.SoundOnly && Render.OutExt(snd) == "wav" && sf.Error == "" && sf.Kind == Kind.Audio && Near(sf.Duration, 3, 0.15) && sf.AudioCodec == "pcm_s16le", Info(sf) + " " + lastError);
                Check("nothing on the timeline: refused with a word", Throws(() => Render.Args(new Project(), P("x.mp4"))));

                // ---------------------------------------------------------------- one picture
                BitmapSource q = Quarters(400, 200);
                BitmapSource turned = Imaging.Apply(q, new Clip { Turns = 1 });
                Check("picture: turn right -> 200x400, the red corner is now top right", turned.PixelWidth == 200 && turned.PixelHeight == 400 && Colour(Pixel(turned, 180, 20)) == "red" && Colour(Pixel(turned, 20, 20)) == "blue",
                    Colour(Pixel(turned, 180, 20)) + " " + Colour(Pixel(turned, 20, 20)));
                var e = new Clip { CropX = 0.5, CropY = 0, CropW = 0.5, CropH = 0.5 };           // the green quarter
                BitmapSource green = Imaging.Apply(q, e);
                e.TurnRight();
                BitmapSource greenTurned = Imaging.Apply(q, e);
                e.Flip();
                BitmapSource greenFlipped = Imaging.Apply(q, e);
                Check("picture: a crop stays on the same part when the picture is turned, then mirrored", green.PixelWidth == 200 && green.PixelHeight == 100 && Colour(Pixel(green, 100, 50)) == "green"
                    && greenTurned.PixelWidth == 100 && greenTurned.PixelHeight == 200 && Colour(Pixel(greenTurned, 50, 100)) == "green" && Colour(Pixel(greenTurned, 5, 5)) == "green"
                    && Colour(Pixel(greenFlipped, 50, 100)) == "green" && Colour(Pixel(greenFlipped, 95, 195)) == "green", Colour(Pixel(greenTurned, 50, 100)) + " " + Colour(Pixel(greenFlipped, 50, 100)));
                BitmapSource whole = Imaging.Apply(q, e, 0, 0, true);
                Check("picture: for the screen the crop can be left as a rectangle over the whole picture", whole.PixelWidth == 200 && whole.PixelHeight == 400);
                BitmapSource small = Imaging.Apply(q, new Clip(), 100, 50);
                BitmapSource bw = Imaging.Apply(q, new Clip { Look = "bw" });
                BitmapSource dark = Imaging.Apply(q, new Clip { Light = -60 });
                byte[] g1 = Pixel(bw, 300, 50), d1 = Pixel(dark, 300, 150);
                Check("picture: resize, black and white, darker", small.PixelWidth == 100 && small.PixelHeight == 50 && Colour(Pixel(small, 25, 12)) == "red" && g1[0] == g1[1] && g1[1] == g1[2] && g1[1] > 100 && g1[1] < 200
                    && d1[2] < 220 && d1[2] > 100, "grey " + g1[1] + ", dark " + d1[2]);
                Directory.CreateDirectory(P("pics"));
                bool saved = true;
                foreach (string ext in new[] { "jpg", "png", "bmp", "tiff", "gif", "webp", "avif" })
                {
                    string file = P(@"pics\q." + ext);
                    try { Imaging.Save(greenTurned, file); } catch (Exception ex) { saved = false; lines.Add("      " + ext + ": " + ex.Message); continue; }
                    BitmapSource back = null;
                    try { back = Imaging.Load(file); } catch { }
                    if (back == null || back.PixelWidth != 100 || back.PixelHeight != 200 || Colour(Pixel(back, 50, 100)) != "green") { saved = false; lines.Add("      " + ext + ": read back wrong"); }
                }
                Check("picture: saved as jpg, png, bmp, tiff, gif, webp and avif, and each reads back the same", saved);
                Check("picture: its own format when that can be written, else png", Imaging.OutExt("a.JPEG") == "jpg" && Imaging.OutExt("a.webp") == "webp" && Imaging.OutExt("a.heic") == "png" && Imaging.OutExt("a.tif") == "tiff");
                var meta = new BitmapMetadata("jpg");
                meta.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
                var enc = new JpegBitmapEncoder { QualityLevel = 95 };
                enc.Frames.Add(BitmapFrame.Create(q, null, meta, null));
                using (var o = File.Create(P(@"pics\sideways.jpg"))) enc.Save(o);
                BitmapSource up = Imaging.Load(P(@"pics\sideways.jpg"));
                Check("picture: a photo taken sideways opens upright", up.PixelWidth == 200 && up.PixelHeight == 400, up.PixelWidth + "x" + up.PixelHeight);
                BitmapSource viaEngine = Imaging.Load(P("pic.png"));
                BitmapSource tiny = Imaging.Shrink(viaEngine, 200);
                Check("picture: a smaller copy for the screen keeps its shape", viaEngine.PixelWidth == 800 && tiny.PixelWidth == 200 && tiny.PixelHeight == 150);

                // ---------------------------------------------------------------- helpers of the timeline
                Check("a small picture of a video at a moment; the shape of a sound", Media.Thumb(P("wide.mp4"), 2, 54, P(@"out\thumb.png")) && Prober.Read(P(@"out\thumb.png")).Height == 54
                    && Media.Wave(P("music.mp3"), 600, 48, "#4DD8FF", P(@"out\wave.png")) && Prober.Read(P(@"out\wave.png")).Width == 600);
                MediaInfo mkv = null;
                ok = Make("-i", P("wide.mp4"), "-c:v", "libvpx-vp9", "-b:v", "300k", "-cpu-used", "8", "-c:a", "libopus", P("odd.webm"));
                if (ok) mkv = Prober.Read(P("odd.webm"));
                bool proxied = ok && !Media.PlaysDirect(mkv) && Media.PlaysDirect(wide.Info) && Media.Proxy(P("odd.webm"), mkv, P(@"out\proxy.mp4"), "", null, null);
                MediaInfo px = proxied ? Prober.Read(P(@"out\proxy.mp4")) : new MediaInfo { Error = "no proxy" };
                Check("a format Windows' player cannot show gets a small copy it can (the saved film still uses the original)", proxied && px.VideoCodec == "h264" && px.AudioCodec == "aac" && Near(px.Duration, 4, 0.2), Info(px));

                ok = Make("-f", "lavfi", "-i", "testsrc2=size=400x300:rate=10:duration=3", P("anim.gif"));
                var gp = new Project();
                Clip gc = ok ? Of("anim.gif") : null;
                if (gc != null) { gc.In = 1; gc.Out = 2.5; gc.CropX = 0.5; gc.CropW = 0.5; gp.Clips.Add(gc); }
                MediaInfo gm = gc != null ? Film(gp, "anim cut") : new MediaInfo { Error = "no gif" };
                Check("a gif stays a gif: cut to 1.5 s and cropped to its right half, no fast cut offered", gc != null && gp.GifOnly && !gp.CanBeFast && Render.OutExt(gp) == "gif" && gm.Error == "" && gm.Ext == "gif"
                    && gm.Width == 200 && gm.Height == 300 && Near(gm.Duration, 1.5, 0.25), Info(gm));
                var vg = new Project();
                Clip vgc = Of("wide.mp4");
                vgc.Out = 2;
                vg.Clips.Add(vgc);
                Directory.CreateDirectory(P("out"));
                Ffmpeg.Result vr = Ffmpeg.Run(Render.Args(vg, P(@"out\wide.gif")), null, null);
                MediaInfo vm = vr.ExitCode == 0 ? Prober.Read(P(@"out\wide.gif")) : new MediaInfo { Error = vr.Errors };
                Check("a film saved as .gif: no sound, 2 seconds, brought down to 640 on its long side", vm.Error == "" && vm.Ext == "gif" && Math.Max(vm.Width, vm.Height) <= 640 && vm.AudioStreams == 0 && Near(vm.Duration, 2, 0.25), Info(vm));

                // ---- black where there is no clip
                var gapP = new Project();
                Clip gapA = Of("wide.mp4"), gapB = Of("wide.mp4");
                gapA.Out = 1; gapB.In = 2; gapB.Out = 3; gapB.Gap = 1.5;
                gapP.Clips.Add(gapA); gapP.Clips.Add(gapB);
                double gInto;
                bool gapMath = Near(gapP.Length, 3.5, 0.001) && Near(gapP.StartOf(1), 2.5, 0.001) && gapP.ClipAt(1.7, out gInto) == -1 && gapP.ClipAt(2.6, out gInto) == 1 && Near(gInto, 0.1, 0.001)
                    && gapP.ClipAt(0.5, out gInto) == 0 && !gapP.CanBeFast;
                MediaInfo gapM = Film(gapP, "gap");
                bool gapDark = false;
                if (gapM.Error == "" && Media.Thumb(P(@"out\gap.mp4"), 1.75, 90, P(@"out\gap-frame.png")))
                {
                    byte[] gpx = Pixel(Imaging.Load(P(@"out\gap-frame.png")), 80, 45);
                    gapDark = gpx[0] < 30 && gpx[1] < 30 && gpx[2] < 30;
                }
                Check("a clip moved away leaves black (and silence) where nothing is: 1 s, 1.5 s of black, 1 s", gapMath && gapM.Error == "" && Near(gapM.Duration, 3.5, 0.2) && gapDark && gapM.AudioCodec == "aac", Info(gapM));

                // ---- a picture and words OVER the film
                Render.TextDir = P("words");
                ok = Make("-f", "lavfi", "-i", "color=c=red:s=200x100", "-frames:v", "1", P("badge.png"));
                var ovP = new Project();
                Clip oc = Of("wide.mp4");
                oc.Out = 3;
                oc.Look = "bw";                 // a grey film under it: red can only come from the ovBadge
                ovP.Clips.Add(oc);
                ovP.Overs.Add(new Over { Path = P("badge.png"), Info = Prober.Read(P("badge.png")), At = 1, Len = 1.5, X = 0.25, Y = 0.25, Size = 0.25, Moves = true, X2 = 0.75, Y2 = 0.75 });
                Func<Project, double, string, BitmapSource> still1 = (pr, t, name) =>
                {
                    string f = P(@"out\" + name + ".png");
                    return Make(Render.FrameArgs(pr, t, f, 360).ToArray()) ? Imaging.Load(f) : Quarters(640, 360);
                };
                BitmapSource ovBefore = still1(ovP, 0.5, "ov-before"), atStart = still1(ovP, 1.0, "ov-start"), atEnd = still1(ovP, 2.45, "ov-end");
                bool ovBadge = ok && Colour(Pixel(ovBefore, 160, 90)) != "red" && Colour(Pixel(atStart, 160, 90)) == "red" && Colour(Pixel(atStart, 470, 264)) != "red"
                          && Colour(Pixel(atEnd, 470, 264)) == "red" && Colour(Pixel(atEnd, 160, 90)) != "red";
                MediaInfo ovM = Film(ovP, "over");
                bool ovInFilm = ovM.Error == "" && Media.Thumb(P(@"out\over.mp4"), 1.05, 360, P(@"out\over-frame.png")) && Colour(Pixel(Imaging.Load(P(@"out\over-frame.png")), 165, 95)) == "red";
                Check("a picture laid over the film shows only during its time, where it was put, and travels to its second place (the exact picture and the saved film agree)",
                    ovBadge && ovInFilm && Near(ovM.Duration, 3, 0.2) && !ovP.CanBeFast, Info(ovM) + " " + Colour(Pixel(atStart, 160, 90)) + "/" + Colour(Pixel(atEnd, 470, 264)) + " " + lastError);
                var txP = new Project();
                Clip tc = Of("wide.mp4");
                tc.Out = 2;
                tc.Look = "bw";
                tc.Light = -60;
                txP.Clips.Add(tc);
                BitmapSource txPlain = still1(txP, 1, "tx-plain");
                txP.Overs.Add(new Over { IsText = true, Text = "it's 100% a test: [yes], ok; \\ done", Colour = "yellow", At = 0.5, Len = 1, X = 0.5, Y = 0.5, Size = 0.14 });
                BitmapSource txWorded = still1(txP, 1, "tx-words"), txLater = still1(txP, 1.8, "tx-later");
                Func<BitmapSource, int> ylw = b =>
                {
                    int count = 0;
                    for (int x = 20; x < b.PixelWidth - 20; x += 3) { byte[] q = Pixel(b, x, b.PixelHeight / 2); if (q[2] > 200 && q[1] > 180 && q[0] < 140) count++; }
                    return count;
                };
                MediaInfo txM = Film(txP, "words");
                Check("words laid over the film (any letters, quotes and signs) are drawn in their colour during their time only, in the exact picture and in the saved film",
                    ylw(txPlain) == 0 && ylw(txWorded) > 8 && ylw(txLater) == 0 && txM.Error == "" && Near(txM.Duration, 2, 0.2), ylw(txPlain) + " / " + ylw(txWorded) + " / " + ylw(txLater) + " " + Info(txM) + " " + lastError);

                // ---- effects
                var fxP = new Project();
                Clip fc = Of("wide.mp4");
                fc.Out = 2;
                fc.Fx = "blur,grain,edges,pixels,sharp,zoom";
                fc.Sfx = "even,clean,echo,deep";
                fc.Look = "vintage";
                fxP.Clips.Add(fc);
                MediaInfo fxM = Film(fxP, "effects");
                BitmapSource fxShot = still1(fxP, 1.5, "fx-frame");
                bool fxLooks = true;
                foreach (string look in new[] { "faded", "cinema", "negative" }) { fc.Look = look; fc.Fx = ""; fxLooks &= still1(fxP, 0.5, "look-" + look).PixelWidth == 640; }
                fc.Sfx = "high";
                MediaInfo fxM2 = Film(fxP, "effects2");
                Check("every effect on the picture and on the sound, and every look, goes through the engine", fxM.Error == "" && Near(fxM.Duration, 2, 0.2) && fxM.Width == 640 && fxShot.PixelWidth == 640 && fxLooks
                    && fxM2.Error == "" && Near(fxM2.Duration, 2, 0.2) && !fc.OnlyCut && Clip.Toggle("blur,zoom", "blur") == "zoom" && Clip.Toggle("zoom", "grain") == "zoom,grain", Info(fxM) + " | " + Info(fxM2) + " " + lastError);

                // ---- a photo from a camera: taken on its side, with its date written in the file
                var camMeta = new BitmapMetadata("jpg");
                camMeta.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
                camMeta.SetQuery("/app1/ifd/exif/{ushort=36867}", "2024:05:01 10:00:00");
                var camEnc = new JpegBitmapEncoder { QualityLevel = 90 };
                camEnc.Frames.Add(BitmapFrame.Create(Quarters(600, 400), null, camMeta, null));
                using (var cf = File.Create(P("camera.jpg"))) camEnc.Save(cf);
                Imaging.Kept camKept = Imaging.Keep(P("camera.jpg"));
                BitmapSource camUp = Imaging.Load(P("camera.jpg"));
                Imaging.Save(Imaging.Apply(camUp, new Clip { CropX = 0, CropY = 0, CropW = 1, CropH = 0.5 }), P(@"out\camera cut.jpg"), camKept);
                Imaging.Kept camBack = Imaging.Keep(P(@"out\camera cut.jpg"));
                BitmapSource camAgain = Imaging.Load(P(@"out\camera cut.jpg"));
                object camWhen = null, camTurn = null;
                try { camWhen = camBack.Meta.GetQuery("/app1/ifd/exif/{ushort=36867}"); camTurn = camBack.Meta.GetQuery("/app1/ifd/{ushort=274}"); } catch { }
                Check("a photo saved after an edit keeps what the camera wrote (its date), and is stored upright so no viewer turns it twice",
                    camKept.Meta != null && camUp.PixelWidth == 400 && camUp.PixelHeight == 600 && camAgain.PixelWidth == 400 && camAgain.PixelHeight == 300 && (camWhen as string) == "2024:05:01 10:00:00" && Convert.ToInt32(camTurn ?? 0) == 1,
                    camUp.PixelWidth + "x" + camUp.PixelHeight + " -> " + camAgain.PixelWidth + "x" + camAgain.PixelHeight + " date " + camWhen + " camTurn " + camTurn);
                MediaInfo camInfo = Prober.Read(P("camera.jpg"));
                var camP = new Project();
                Clip camClip = Project.Make(camInfo);
                camP.Clips.Add(camClip);
                BitmapSource camFrame = Make(Render.FrameArgs(camP, 0.5, P(@"out\camera frame.png"), 720).ToArray()) ? Imaging.Load(P(@"out\camera frame.png")) : Quarters(2, 2);
                Check("that photo used as a clip of a film stands upright there too, as it does in the preview", camInfo.Width == 400 && camInfo.Height == 600 && camFrame.PixelHeight > camFrame.PixelWidth
                    && Colour(Pixel(camFrame, camFrame.PixelWidth / 4, camFrame.PixelHeight / 4)) == Colour(Pixel(camUp, 100, 150)),
                    camInfo.Width + "x" + camInfo.Height + " film " + camFrame.PixelWidth + "x" + camFrame.PixelHeight + " " + Colour(Pixel(camFrame, camFrame.PixelWidth / 4, camFrame.PixelHeight / 4)) + " vs " + Colour(Pixel(camUp, 100, 150)));

                string after;
                using (var s = File.OpenRead(P("wide.mp4"))) after = Convert.ToHexString(SHA256.HashData(s));
                Check("the originals were only ever read", after == wideHash);
                string spare = P("cutter self-test (can be deleted).txt");
                File.WriteAllText(spare, "made by Cutter's self-test");
                long inBin = Bin.Count(spare), spareSize = new FileInfo(spare).Length;
                DateTime sentAt = DateTime.UtcNow;
                string binSays = Bin.Send(spare, IntPtr.Zero, true);
                long inBinAfter = Bin.Count(spare);
                bool noteSays = Bin.InBin(spare, sentAt, spareSize) && !Bin.InBin(spare, sentAt, spareSize + 1);           // judged by the bin's own note
                bool notOlder = !Bin.TakeBack(spare, sentAt.AddMinutes(10), spareSize) && !Bin.TakeBack(spare, sentAt, spareSize + 1);     // never one sent before, never another size
                bool tookBack = notOlder && Bin.TakeBack(spare, sentAt, spareSize);
                long inBinAgain = Bin.Count(spare);
                bool backHome = File.Exists(spare);
                try { File.Delete(spare); } catch { }
                Check("the Recycle Bin takes a file and then holds one more thing (that is how SAVE knows the old version is there); the test takes its throwaway file back out",
                    binSays == "" && inBin >= 0 && inBinAfter == inBin + 1 && noteSays && tookBack && !Bin.InBin(spare, sentAt, spareSize) && backHome && inBinAgain == inBin && Bin.Room(spare, 10) == "",
                    binSays + " " + inBin + " -> " + inBinAfter + " -> " + inBinAgain + " back " + tookBack + " room '" + Bin.Room(spare, 10) + "'");
                Func<int, string> pathOf = n => @"F:\" + new string('p', n - 7) + ".mp4";
                Check("the Recycle Bin is never asked to take a path longer than 259 letters (Windows destroys it instead): 259 goes, 260 and 261 are refused",
                    pathOf(259).Length == 259 && Bin.PathFits(pathOf(259)) == "" && Bin.PathFits(pathOf(260)) != "" && Bin.PathFits(pathOf(261)) != "" && Bin.Room(pathOf(261), 10) != "",
                    Bin.PathFits(pathOf(260)));
                string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                Func<string, string> fontOf = t => Path.GetFileName(Render.FontFor(t)).ToLowerInvariant();
                Check("words in Chinese, Japanese or Korean get a font of Windows that can draw them (else Cutter says so before saving); latin words keep Segoe UI",
                    fontOf("你好") .StartsWith("msyh") && (fontOf("こんにちは").StartsWith("yugoth") || fontOf("こんにちは").StartsWith("meiryo")) && fontOf("안녕하세요").StartsWith("malgun")
                    && fontOf("hello") == "segoeuib.ttf" && Render.Undrawable("你好") == "",
                    fontOf("你好") + " " + fontOf("こんにちは") + " " + fontOf("안녕하세요") + " " + fontOf("hello"));
                long GB = 1L << 30, MB = 1L << 20;
                Check("the bin's rule, with made-up numbers: no bin, bin switched off, a file too big for the bin, or for 5% of the drive when its settings are unknown, is refused; the rest goes",
                    Bin.Decide(false, false, 0, 0, 0, 1) == "this drive has no Recycle Bin"
                    && Bin.Decide(true, true, 1, 50000, 1000 * GB, 1) == "the Recycle Bin is switched off for this drive"
                    && Bin.Decide(true, true, 0, 100, 1000 * GB, 101 * MB) == "the original is too big for this drive's Recycle Bin"
                    && Bin.Decide(true, true, 0, 100, 1000 * GB, 99 * MB) == ""
                    && Bin.Decide(true, false, 0, 0, 100 * GB, 6 * GB) == "the original is too big for this drive's Recycle Bin"
                    && Bin.Decide(true, false, 0, 0, 100 * GB, 4 * GB) == ""
                    && Bin.Decide(true, true, 0, 0, 100 * GB, 4 * GB) == "");
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { Check("self-test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add((failed == 0 ? "SELFTEST PASS (" + passed + " checks" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed") + ") in " + Fmt.Time(clock.Elapsed.TotalSeconds));
            try { File.WriteAllLines(outFile, lines); } catch { }
            return failed == 0 ? 0 : 1;
        }

        static bool Throws(Action a)
        {
            try { a(); return false; }
            catch { return true; }
        }
    }
}
