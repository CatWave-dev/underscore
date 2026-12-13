using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Morpher
{
    public enum Kind { Unknown, Video, Audio, Picture, Animation, Subtitle }

    // Something a file can be turned into.
    public sealed class Target
    {
        public string Id;        // "mp4-h265"
        public string Ext;       // "mp4": the extension of the result
        public string Label;     // on the button
        public string Hint;      // the tooltip
        public string Group;     // "video", "moving picture", "sound", "picture", "text"
        public bool Many;        // many files become ONE result (pictures into one pdf)
        public override string ToString() { return Label; }
        // Label and Hint stay English (data, ids for the logic); these are what is SHOWN, in the language of the window.
        // A plain format name ("mp4") has no words: it is shown as it is.
        public string Shown { get { return Lang.Has(Label) ? Lang.T(Label) : Label; } }
        public string Tip { get { return Lang.T(Hint); } }
    }

    public static class Formats
    {
        static Target T(string id, string ext, string label, string group, string hint, bool many = false)
        {
            return new Target { Id = id, Ext = ext, Label = label, Group = group, Hint = hint, Many = many };
        }

        // Every entry here is produced for real in --selftest: do not add one without adding its test.
        public static readonly Target[] All =
        {
            T("mp4", "mp4", "mp4", "video", Lang.K("H.264 + AAC: plays everywhere")),
            T("mp4-h265", "mp4", "mp4 h265", "video", Lang.K("H.265: about half the size of H.264, needs a recent player")),
            T("mkv", "mkv", "mkv", "video", Lang.K("keeps every sound track and subtitle")),
            T("webm", "webm", "webm", "video", Lang.K("VP9 + Opus: for the web. slow to make")),
            T("mov", "mov", "mov", "video", Lang.K("QuickTime: for Apple software and editors")),
            T("avi", "avi", "avi", "video", Lang.K("Xvid + MP3: for old players")),
            T("wmv", "wmv", "wmv", "video", Lang.K("Windows Media: for old Windows software")),
            T("mpg", "mpg", "mpg", "video", Lang.K("MPEG-2: for old players and DVD tools")),
            T("ts", "ts", "ts", "video", Lang.K("transport stream: for TV boxes and streaming tools")),
            T("flv", "flv", "flv", "video", Lang.K("Flash video: for old web tools")),
            T("3gp", "3gp", "3gp", "video", Lang.K("for old phones")),
            T("ogv", "ogv", "ogv", "video", Lang.K("Theora + Vorbis: free formats")),
            T("gif", "gif", "gif", "moving picture", Lang.K("a moving picture without sound")),
            T("webp-anim", "webp", Lang.K("animated webp"), "moving picture", Lang.K("like a gif, far smaller, modern browsers and chats")),
            T("apng", "png", "apng", "moving picture", Lang.K("a moving png: full colours, big files")),
            T("mp3", "mp3", "mp3", "sound", Lang.K("plays everywhere")),
            T("m4a", "m4a", "m4a", "sound", Lang.K("AAC: better than mp3 at the same size")),
            T("wav", "wav", "wav", "sound", Lang.K("no compression: big, for editing")),
            T("flac", "flac", "flac", "sound", Lang.K("no quality loss, about half the size of wav")),
            T("ogg", "ogg", "ogg", "sound", Lang.K("Vorbis: free format, games use it")),
            T("opus", "opus", "opus", "sound", Lang.K("the best quality for small files")),
            T("wma", "wma", "wma", "sound", Lang.K("Windows Media: for old Windows software")),
            T("aiff", "aiff", "aiff", "sound", Lang.K("no compression: the Apple cousin of wav")),
            T("ac3", "ac3", "ac3", "sound", Lang.K("Dolby Digital: for home cinema gear")),
            T("alac", "m4a", Lang.K("m4a lossless"), "sound", Lang.K("Apple lossless: no quality loss, for Apple devices")),
            T("jpg", "jpg", "jpg", "picture", Lang.K("photos: small files. no transparency")),
            T("png", "png", "png", "picture", Lang.K("no quality loss, keeps transparency")),
            T("webp", "webp", "webp", "picture", Lang.K("smaller than jpg and png, keeps transparency")),
            T("bmp", "bmp", "bmp", "picture", Lang.K("no compression: for old software")),
            T("tiff", "tiff", "tiff", "picture", Lang.K("no quality loss: for print and scans")),
            T("ico", "ico", "ico", "picture", Lang.K("a Windows icon with every size inside (16 to 256)")),
            T("avif", "avif", "avif", "picture", Lang.K("the smallest files, recent browsers. slow to make")),
            T("tga", "tga", "tga", "picture", Lang.K("for game engines and 3D tools")),
            T("pdf", "pdf", "pdf", "picture", Lang.K("each picture becomes its own pdf")),
            T("pdf-all", "pdf", Lang.K("pdf, all in one"), "picture", Lang.K("every picture of the list becomes a page of ONE pdf, in the order of the list"), true),
            T("srt", "srt", "srt", "text", Lang.K("the common subtitle format")),
            T("vtt", "vtt", "vtt", "text", Lang.K("subtitles for web video")),
            T("ass", "ass", "ass", "text", Lang.K("subtitles with styles")),
        };

        public static Target Find(string id)
        {
            foreach (Target t in All) if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        static readonly string[] VideoTo = { "mp4", "mp4-h265", "mkv", "webm", "mov", "avi", "wmv", "mpg", "ts", "flv", "3gp", "ogv", "gif", "webp-anim", "mp3", "m4a", "wav", "flac", "ogg", "opus" };
        static readonly string[] AudioTo = { "mp3", "m4a", "wav", "flac", "ogg", "opus", "wma", "aiff", "ac3", "alac" };
        static readonly string[] PictureTo = { "jpg", "png", "webp", "bmp", "gif", "tiff", "ico", "avif", "tga", "pdf", "pdf-all" };
        static readonly string[] AnimationTo = { "mp4", "webm", "mkv", "mov", "gif", "webp-anim", "apng", "png", "jpg" };
        static readonly string[] SubtitleTo = { "srt", "vtt", "ass" };

        // what a file of this kind can become, in the order the buttons are shown
        public static List<Target> For(Kind k)
        {
            string[] ids = k == Kind.Video ? VideoTo : k == Kind.Audio ? AudioTo : k == Kind.Picture ? PictureTo
                         : k == Kind.Animation ? AnimationTo : k == Kind.Subtitle ? SubtitleTo : new string[0];
            return ids.Select(Find).Where(t => t != null).ToList();
        }

        static readonly HashSet<string> VideoExt = Set("mp4 m4v mkv mov avi webm wmv flv mpg mpeg m2v ts mts m2ts 3gp 3g2 ogv vob asf divx f4v mxf rm rmvb dv");
        static readonly HashSet<string> AudioExt = Set("mp3 wav flac m4a m4b aac ogg oga opus wma aiff aif ac3 eac3 amr ape mka wv mp2 dts caf au");
        static readonly HashSet<string> PictureExt = Set("jpg jpeg jfif png webp bmp tif tiff ico tga heic heif avif jp2 j2k psd dds exr hdr qoi pcx ppm pgm pbm pam sgi");
        // read by Windows' own picture codecs first (ffmpeg knows them badly or not at all)
        static readonly HashSet<string> WindowsFirst = Set("heic heif cr2 cr3 nef nrw arw srf sr2 dng orf rw2 raf pef srw erf kdc dcr mrw 3fr x3f wdp jxr hdp");
        static readonly HashSet<string> AnimationExt = Set("gif apng");
        static readonly HashSet<string> SubtitleExt = Set("srt vtt ass ssa");

        static HashSet<string> Set(string words)
        {
            return new HashSet<string>(words.Split(' '), StringComparer.OrdinalIgnoreCase);
        }

        public static string ExtOf(string path)
        {
            try { return Path.GetExtension((path ?? "").TrimEnd('.', ' ')).TrimStart('.').ToLowerInvariant(); }      // "a.wav." is a wav
            catch { return ""; }
        }

        // a first guess from the name alone (instant); the real answer comes from reading the file
        public static Kind GuessKind(string path)
        {
            string e = ExtOf(path);
            if (VideoExt.Contains(e)) return Kind.Video;
            if (AudioExt.Contains(e)) return Kind.Audio;
            if (AnimationExt.Contains(e)) return Kind.Animation;
            if (PictureExt.Contains(e) || WindowsFirst.Contains(e)) return Kind.Picture;
            if (SubtitleExt.Contains(e)) return Kind.Subtitle;
            return Kind.Unknown;
        }

        public static bool Known(string path) { return GuessKind(path) != Kind.Unknown; }
        public static bool IsWindowsFirst(string path) { return WindowsFirst.Contains(ExtOf(path)); }
        public static bool IsPictureName(string path) { string e = ExtOf(path); return PictureExt.Contains(e) || WindowsFirst.Contains(e); }

        // what a new line starts with, before the user picks
        public static Target Default(Kind k, string sourceExt)
        {
            sourceExt = (sourceExt ?? "").ToLowerInvariant();
            switch (k)
            {
                case Kind.Video: return Find("mp4");
                case Kind.Audio: return Find(sourceExt == "mp3" ? "wav" : "mp3");
                case Kind.Picture: return Find(sourceExt == "jpg" || sourceExt == "jpeg" || sourceExt == "jfif" ? "png" : "jpg");
                case Kind.Animation: return Find("mp4");
                case Kind.Subtitle: return Find(sourceExt == "srt" ? "vtt" : "srt");
            }
            return null;
        }

        // The target that keeps a file in its own format (to make it smaller without changing what it is).
        // null when that format cannot be written, or keeps every bit of the sound (wav, flac...: nothing to gain).
        public static Target Same(MediaInfo m)
        {
            if (m == null || m.Error.Length > 0) return null;
            string e = m.Ext, id = null;
            switch (m.Kind)
            {
                case Kind.Video: id = e == "mp4" || e == "m4v" ? (m.VideoCodec == "hevc" ? "mp4-h265" : "mp4") : e == "mpeg" ? "mpg" : e == "m2ts" || e == "mts" ? "ts" : e; break;
                case Kind.Audio:
                    id = e == "oga" ? "ogg" : e == "m4b" ? "m4a" : e;
                    if (id == "wav" || id == "flac" || id == "aiff" || id == "aif" || (id == "m4a" && m.AudioCodec == "alac")) id = null;
                    break;
                case Kind.Picture: id = e == "jpeg" || e == "jfif" ? "jpg" : e == "tif" ? "tiff" : e == "ico" ? null : e; break;
                case Kind.Animation: id = e == "gif" ? "gif" : e == "apng" ? "apng" : null; break;
            }
            Target t = id == null ? null : Find(id);
            return t != null && For(m.Kind).Contains(t) ? t : null;
        }

        public static string KindWord(Kind k)
        {
            switch (k)
            {
                case Kind.Video: return "video";
                case Kind.Audio: return "sound";
                case Kind.Picture: return "picture";
                case Kind.Animation: return "moving picture";
                case Kind.Subtitle: return "subtitles";
            }
            return "unknown";
        }
    }

    public static class Fmt
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Size(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes + " " + Lang.Unit("B");
            double v = bytes;
            string[] u = { "KB", "MB", "GB", "TB" };
            int i = -1;
            do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
            return Show(v, v < 10 ? "0.00" : v < 100 ? "0.0" : "0") + " " + Lang.Unit(u[i]);
        }

        // a length of media or of waiting: "2h 05m", "3m 20s", "12s", "0.4s" (French: "2 h 05 min", "3 min 20 s")
        public static string Time(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "?";
            if (seconds < 1) return Lang.F("{0}s", Show(seconds, "0.0"));
            long s = (long)Math.Round(seconds);
            if (s < 60) return Lang.F("{0}s", s);
            if (s < 3600) return Lang.F("{0}m {1}s", s / 60, (s % 60).ToString("00", Inv));
            return Lang.F("{0}h {1}m", s / 3600, ((s % 3600) / 60).ToString("00", Inv));
        }

        // for the engine's arguments and for files: always the invariant way ("1.5"). Never for what is shown.
        public static string Num(double v, string format = "0.#") { return v.ToString(format, Inv); }

        // a number to SHOW, in the language's way: "1.5" / "1,5" (formats without thousands signs only)
        public static string Show(double v, string format = "0.#")
        {
            string s = v.ToString(format, Inv);
            return Lang.Dec == "," ? s.Replace('.', ',') : s;
        }

        // A number typed by hand: "1.5", "1,5" (a comma followed by one or two digits is a decimal comma) and "1,000"
        // (a comma followed by exactly three digits separates thousands, so "1,000" is a thousand, not one).
        // A typed size, read the way THIS PC writes numbers (its own decimal sign): on a PC that writes 1,5 "1,500" is
        // 1.5; on one that writes 1.5 it is 1500. A sign that cannot be a thousands sign there ("1,5", "1.25") is the
        // decimal sign; with both signs, the last one is the decimal sign.
        public static bool ReadSize(string text, out double v, CultureInfo culture = null)
        {
            v = 0;
            string dec = (culture ?? CultureInfo.CurrentCulture).NumberFormat.NumberDecimalSeparator == "," ? "," : ".";
            string t = (text ?? "").Trim().Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace("'", "").Replace("’", "");
            if (t.Length == 0) return false;
            bool comma = t.Contains(','), dot = t.Contains('.');
            if (comma && dot)
            {
                char last = t.LastIndexOf(',') > t.LastIndexOf('.') ? ',' : '.';
                t = t.Replace(last == ',' ? "." : ",", "").Replace(last, '.');
            }
            else if (comma || dot)
            {
                char sign = comma ? ',' : '.';
                bool thousands = sign.ToString() != dec && System.Text.RegularExpressions.Regex.IsMatch(t, @"^-?\d{1,3}(" + System.Text.RegularExpressions.Regex.Escape(sign.ToString()) + @"\d{3})+$");
                t = thousands ? t.Replace(sign.ToString(), "") : t.Replace(sign, '.');
            }
            return double.TryParse(t, NumberStyles.Float, Inv, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
        }

        public static bool ReadNumber(string text, out double v)
        {
            v = 0;
            string t = (text ?? "").Trim().Replace(" ", "").Replace(" ", "").Replace("'", "");
            if (t.Length == 0) return false;
            t = System.Text.RegularExpressions.Regex.Replace(t, @",(?=\d{3}(?!\d))", "");
            t = t.Replace(',', '.');
            return double.TryParse(t, NumberStyles.Float, Inv, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
        }
    }
}
