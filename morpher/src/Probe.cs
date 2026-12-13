using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Morpher
{
    // What a file really is, read from the file itself (not from its name).
    public sealed class MediaInfo
    {
        public string Path = "";
        public long Size;
        public Kind Kind = Kind.Unknown;
        public string Format = "";              // ffmpeg's name of the container: "matroska,webm", "png_pipe"...
        public double Duration;                 // seconds, 0 when it has none
        public int Width, Height;               // as it is SHOWN (a phone video filmed upright is already turned here)
        public int Rotation;                    // what the file asks the player to do, in degrees (0 for most files)
        public double Fps;
        public string VideoCodec = "", PixFmt = "";
        public bool HasAlpha;                   // the picture has transparency
        public string AudioCodec = "";
        public int AudioChannels, AudioStreams;
        public bool HasCover;                   // a sound file with a picture inside (album art)
        public List<string> SubCodecs = new List<string>();
        public bool ViaWindows;                 // ffmpeg cannot read it, Windows' own codecs can (heic, camera raw)
        public string Error = "";               // why it cannot be read

        public string Ext { get { return Formats.ExtOf(Path); } }
        public string Name { get { try { return System.IO.Path.GetFileName(Path); } catch { return Path; } } }

        // one line for the list: "1920x1080  ·  2m 14s  ·  h264 + aac  ·  148 MB"
        public string Describe()
        {
            if (Error.Length > 0) return Error;
            return string.Join("  ·  ", Facts().Select(f => f.Key));
        }

        // the facts of Describe, each with how much it matters when a line is short (higher = kept longer):
        // codecs 0, extras 2, counts 3, the length 7, the picture size 8, the file size 9
        public List<KeyValuePair<string, int>> Facts()
        {
            var parts = new List<KeyValuePair<string, int>>();
            Action<string, int> add = (text, rank) => parts.Add(new KeyValuePair<string, int>(text, rank));
            if (Width > 0 && Height > 0 && Kind != Kind.Audio) add(Width + "x" + Height, 8);
            if (Duration > 0 && Kind != Kind.Picture) add(Fmt.Time(Duration), 7);
            string codecs = string.Join(" + ", new[] { Kind == Kind.Audio ? "" : VideoCodec, AudioCodec }.Where(c => !string.IsNullOrEmpty(c)));
            if (codecs.Length > 0) add(codecs, 0);
            if (AudioStreams > 1) add(Lang.F("{0} sound tracks", AudioStreams), 3);
            if (Kind == Kind.Audio && HasCover) add(Lang.T("with a cover"), 2);
            if (SubCodecs.Count > 0 && Kind == Kind.Video) add(Lang.N(SubCodecs.Count, "{0} subtitle", "{0} subtitles"), 3);
            if (HasAlpha && (Kind == Kind.Picture || Kind == Kind.Animation)) add(Lang.T("transparent"), 2);
            if (ViaWindows) add(Lang.T("read by Windows"), 2);
            add(Fmt.Size(Size), 9);
            return parts;
        }
    }

    public static class Prober
    {
        static readonly Regex RxInput = new Regex(@"^Input #0, (\S+), from ", RegexOptions.Compiled);
        static readonly Regex RxDuration = new Regex(@"^\s*Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex RxStream = new Regex(@"^\s*Stream #0:(\d+)[^:]*: (Video|Audio|Subtitle|Data|Attachment): (\S+?)(?=[,\s]|$)", RegexOptions.Compiled);
        static readonly Regex RxPixFmt = new Regex(@"Video: \S+(?: \([^)]*\))*, (\w+)", RegexOptions.Compiled);
        static readonly Regex RxDims = new Regex(@", (\d{1,5})x(\d{1,5})(?=[,\s\[]|$)", RegexOptions.Compiled);
        static readonly Regex RxTurn = new Regex(@"display ?matrix: rotation of (-?[\d.]+) degrees", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex RxFps = new Regex(@", ([\d.]+) fps", RegexOptions.Compiled);
        static readonly Regex RxChannels = new Regex(@" Hz, ([^,]+)", RegexOptions.Compiled);
        static readonly HashSet<string> AlphaFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "rgba", "bgra", "argb", "abgr", "ya8", "ya16be", "ya16le", "pal8", "rgba64be", "rgba64le", "bgra64be", "bgra64le",
            "gbrap", "gbrap10le", "gbrap12le", "gbrap16le", "yuva420p", "yuva422p", "yuva444p", "yuva420p10le", "yuva444p10le", "yuva444p16le"
        };

        // how long the first try to read a file may take (a test makes it tiny); then once more, for 3 minutes
        internal static int FirstWaitMs = 30000;
        // the converter is slow to answer (its first start): the window says "still starting…"
        public static event Action<string> Slow;
        public static int Waiting;                 // reads waiting for a slow converter right now

        public static bool IsAlpha(string pixFmt) { return AlphaFormats.Contains(pixFmt ?? ""); }

        public static MediaInfo Read(string path)
        {
            path = ExactPath.Strip(path);           // "\\?\C:\a.mp4." is read as "C:\a.mp4." (opened in the "\\?\" form again below)
            var m = new MediaInfo { Path = path };
            try
            {
                string io = ExactPath.Io(path);         // a name ending with a dot or a space is opened as it is
                var fi = new FileInfo(io);
                if (!fi.Exists) { m.Error = Lang.T("the file is not there any more"); return m; }
                m.Size = fi.Length;
                if (m.Size == 0) { m.Error = Lang.T("the file is empty"); return m; }
                string busy = CannotRead(io);
                if (busy.Length > 0) { m.Error = busy; return m; }

                bool windowsFirst = Formats.IsWindowsFirst(path);
                if (windowsFirst && Wic.TryRead(io, m)) return m;
                var args = new[] { "-hide_banner", "-nostdin", "-i", io };
                Ffmpeg.Result r = Ffmpeg.Capture(args, FirstWaitMs);
                if (r.Errors == Ffmpeg.TooLong)
                {
                    // the first start of the converter can be slow (a virus scanner checking it): that is not a broken
                    // file. Said, and waited for once more, much longer
                    Interlocked.Increment(ref Waiting);
                    try { Slow?.Invoke(path); r = Ffmpeg.Capture(args, 180000); }
                    finally { Interlocked.Decrement(ref Waiting); }
                    if (r.Errors == Ffmpeg.TooLong) { m.Error = Lang.T("the converter did not answer in 3 minutes: close other programs, then add it again"); return m; }
                }
                Parse(r.Errors, m);
                // avif and heic live in a video container: with a picture's name and no sound, it is a picture
                if (m.Kind == Kind.Video && m.AudioStreams == 0 && Formats.IsPictureName(path)) { m.Kind = Kind.Picture; m.Duration = 0; }
                if (m.Kind == Kind.Unknown && !windowsFirst && Formats.IsPictureName(path) && Wic.TryRead(io, m)) { m.Error = ""; return m; }
                if (m.Kind == Kind.Unknown && m.Error.Length == 0) m.Error = Lang.T("nothing in it that can be converted");
            }
            catch (Exception ex) { m.Error = ex.Message; }
            return m;
        }

        // A quick look inside a picture or a sound that reads well from its header: the first picture, or the first two
        // seconds of sound, are really decoded. A file broken past its header is marked (m.Error) when it is added,
        // not when it is converted. Other kinds, and pictures read by Windows, are left as they are.
        public static void QuickLook(MediaInfo m)
        {
            if (m == null || m.Error.Length > 0 || m.ViaWindows || (m.Kind != Kind.Picture && m.Kind != Kind.Audio)) return;
            bool pic = m.Kind == Kind.Picture;
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "warning", "-i", ExactPath.Io(m.Path), "-map", pic ? "0:v:0" : "0:a:0" };
            args.AddRange(pic ? new[] { "-frames:v", "1" } : new[] { "-t", "2" });
            args.AddRange(new[] { "-f", "null", "-" });
            Ffmpeg.Result r;
            try { r = Ffmpeg.Capture(args, 30000); } catch { return; }
            if (r.Errors == Ffmpeg.TooLong) return;                          // slow is not broken
            if (r.ExitCode != 0 || r.Errors.Contains("Output file is empty"))
                m.Error = pic ? Lang.T("damaged: the picture inside cannot be read") : Lang.T("damaged: the sound inside cannot be read");
        }

        // "" when the file can be opened for reading; else why not, in plain words (a file held by another program
        // would otherwise come back from the engine as "not a format Morpher can read")
        public static string CannotRead(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1)) { }
                return "";
            }
            catch (UnauthorizedAccessException) { return Lang.T("Windows does not allow reading it (access denied)"); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33) { return Lang.T("the file is in use by another program"); }
            catch (Exception) { return ""; }        // anything else: the engine will say what it is
        }

        // reads what "ffmpeg -i file" prints
        public static void Parse(string text, MediaInfo m)
        {
            bool realVideo = false, anyVideo = false;
            bool turnHere = false;                      // the stream line just read is the one kept in m (a rotation below it is its own)
            string lastError = "";
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                Match x = RxInput.Match(line);
                if (x.Success) { m.Format = x.Groups[1].Value.TrimEnd(','); continue; }
                x = RxDuration.Match(line);
                if (x.Success)
                {
                    m.Duration = int.Parse(x.Groups[1].Value) * 3600 + int.Parse(x.Groups[2].Value) * 60
                               + double.Parse(x.Groups[3].Value, CultureInfo.InvariantCulture);
                    continue;
                }
                x = RxStream.Match(line);
                if (x.Success)
                {
                    string type = x.Groups[2].Value, codec = x.Groups[3].Value;
                    turnHere = false;
                    if (type == "Video")
                    {
                        bool attached = line.Contains("(attached pic)");
                        if (attached) { m.HasCover = true; if (anyVideo) continue; }
                        if (realVideo) continue;                         // only the first real picture stream counts
                        anyVideo = true;
                        if (!attached) { realVideo = true; turnHere = true; m.Rotation = 0; }
                        m.VideoCodec = codec;
                        Match p = RxPixFmt.Match(line);
                        m.PixFmt = p.Success ? p.Groups[1].Value : "";
                        m.HasAlpha = IsAlpha(m.PixFmt);
                        Match d = RxDims.Match(line);
                        if (d.Success) { m.Width = int.Parse(d.Groups[1].Value); m.Height = int.Parse(d.Groups[2].Value); }
                        Match f = RxFps.Match(line);
                        m.Fps = f.Success ? double.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                    }
                    else if (type == "Audio")
                    {
                        m.AudioStreams++;
                        if (m.AudioStreams == 1)
                        {
                            m.AudioCodec = codec;
                            Match c = RxChannels.Match(line);
                            m.AudioChannels = c.Success ? Channels(c.Groups[1].Value) : 2;
                        }
                    }
                    else if (type == "Subtitle") m.SubCodecs.Add(codec);
                    continue;
                }
                x = RxTurn.Match(line);
                if (x.Success)
                {
                    if (turnHere && m.Rotation == 0) m.Rotation = (int)Math.Round(double.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture));
                    continue;
                }
                if (line.Contains("Error opening input") || line.Contains("Invalid data") || line.Contains("No such file")) lastError = line;
            }

            // ffmpeg turns such a video itself before anything else sees it: so the size that counts is the turned one
            if (Math.Abs(m.Rotation) % 180 == 90) { int t = m.Width; m.Width = m.Height; m.Height = t; }

            string f0 = m.Format;
            bool pictureFormat = f0.EndsWith("_pipe", StringComparison.Ordinal) || f0 == "image2" || f0 == "ico";
            if (f0 == "gif" || f0 == "apng") m.Kind = realVideo ? Kind.Animation : Kind.Unknown;
            else if (pictureFormat) m.Kind = realVideo ? Kind.Picture : Kind.Unknown;
            else if (realVideo) m.Kind = Kind.Video;
            else if (m.AudioStreams > 0) m.Kind = Kind.Audio;
            else if (m.SubCodecs.Count > 0) m.Kind = Kind.Subtitle;
            else m.Kind = Kind.Unknown;

            if (m.Kind == Kind.Audio && !m.HasCover) { m.VideoCodec = ""; m.Width = m.Height = 0; }
            if (m.Kind == Kind.Picture) m.Duration = 0;
            if (m.Kind == Kind.Unknown && m.Format.Length == 0)
                m.Error = lastError.Contains("Invalid data") ? Lang.T("damaged, or not what its name says")
                        : lastError.Contains("No such file") ? Lang.T("the file is not there any more")
                        : Lang.T("not a format Morpher can read");
        }

        static int Channels(string word)
        {
            word = word.Trim();
            if (word.StartsWith("mono")) return 1;
            if (word.StartsWith("stereo")) return 2;
            if (word.StartsWith("quad")) return 4;
            if (word.StartsWith("hexadecagonal")) return 16;
            if (word.StartsWith("hexagonal")) return 6;
            if (word.StartsWith("octagonal")) return 8;
            if (word.StartsWith("downmix")) return 2;
            // "5.1", "7.1", "5.1.2", "7.1.4", "22.2", "5.1(side)": every number counts (5.1.2 = 8 speakers)
            Match d = Regex.Match(word, @"^(\d+)\.(\d+)(?:\.(\d+))?");
            if (d.Success) return int.Parse(d.Groups[1].Value) + int.Parse(d.Groups[2].Value) + (d.Groups[3].Success ? int.Parse(d.Groups[3].Value) : 0);
            Match n = Regex.Match(word, @"^(\d+) channels");
            return n.Success ? int.Parse(n.Groups[1].Value) : 2;
        }
    }
}
