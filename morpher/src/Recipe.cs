using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Morpher
{
    public sealed class Options
    {
        public int Quality = 1;        // 0 small files, 1 balanced, 2 best quality
        public int MaxSide = 0;        // 0 = same size; else the short side is brought down to this (1080, 720...)
        public bool Copy = true;       // no re-encode when the new format can hold the picture / sound as they are
        public string Hw = "";         // "", "nvenc", "amf", "qsv": the graphics card makes the H.264 / H.265
        public bool Plain;             // second try after a failure: no stream copy, no album art, no subtitles
        public long MaxBytes;          // 0 = no limit; else no result may be bigger than this
        public string Way = "auto";    // how a result is made to fit: "auto", "quality" (same picture size), "picture" (smaller picture)
        public double CardKbps;        // > 0: the graphics card aims at this bit rate (what the processor gave on a sample of the same video)

        public Options Clone() { return (Options)MemberwiseClone(); }
    }

    // One attempt at getting a result under a size limit: what is turned down, and by how much.
    public sealed class Fit
    {
        public double VideoKbps;       // > 0: the picture gets exactly this many kilobits per second
        public int AudioKbps;          // > 0: the sound gets this many
        public double Scale = 1;       // both sides of the picture are multiplied by this
        public double Fps;             // > 0: at most this many pictures per second
        public int Pass;               // 0 = one run; 1, 2 = the two runs of a two-pass encode
        public string PassLog = "";    // the name of the notes the first pass leaves for the second (no folder: ffmpeg runs in the temp folder)
        public int Step;               // pictures: how many notches the quality is lowered
        public int Colors;             // png / gif: at most this many colours (0 = as usual)

        public Fit Clone() { return (Fit)MemberwiseClone(); }
    }

    // How one file is turned into one target: the ffmpeg arguments, and what the estimate needs to know.
    public sealed class Plan
    {
        public List<string> Mid = new List<string>();   // between "-i input" and the output file
        public string Ext = "";          // the extension of the file ffmpeg writes
        public string Special = "";      // "", "ico", "pdf", "pdf-all": more work after (or instead of) one ffmpeg run
        public string Class = "picture"; // for the time estimate: "video", "sound", "picture", "copy"
        public double Units = 1;         // amount of work, in the unit of its class
        public bool Copied;              // a stream is taken as it is (if that fails there is a second, plain try)
        public bool Fragile;             // has extras (album art, subtitles) that a second, plain try leaves out
        public string Note = "";
        public string Error = "";        // it cannot be done: why
        public string LeftOut = "";      // what of the source does not come along: "1 of 2 sound tracks kept  ·  subtitles left out: avi cannot hold them"
    }

    public static class Recipe
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly HashSet<string> TextSubs = new HashSet<string> { "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text" };
        static readonly HashSet<string> BitmapSubs = new HashSet<string> { "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle" };

        static int Q(Options o) { return Math.Max(0, Math.Min(2, o.Quality)); }
        static string Pick(Options o, string small, string balanced, string best) { int q = Q(o); return q == 0 ? small : q == 1 ? balanced : best; }
        // clamped before the cast: a very short file with a big limit would overflow an int
        static string K(double kbps) { return (int)Math.Round(Math.Max(8, Math.Min(double.IsNaN(kbps) ? 8 : kbps, 1000000))) + "k"; }
        static string N(double v) { return v.ToString("0.####", Inv); }

        // the short side comes down to 'side', the other follows; never enlarges. even = sizes video encoders accept
        static string Limit(int side, bool even)
        {
            string auto = even ? "-2" : "-1";
            return "scale='if(gt(iw,ih)," + auto + ",min(iw," + side + "))':'if(gt(iw,ih),min(ih," + side + ")," + auto + ")':flags=lanczos";
        }

        // both sides multiplied by 'scale' (to fit under a size limit)
        static string Shrunk(double scale, bool even)
        {
            string s = N(scale);
            return even ? "scale='max(2,trunc(iw*" + s + "/2)*2)':'max(2,trunc(ih*" + s + "/2)*2)':flags=lanczos"
                        : "scale='max(1,trunc(iw*" + s + "))':'max(1,trunc(ih*" + s + "))':flags=lanczos";
        }

        const string Even = "scale='trunc(iw/2)*2':'trunc(ih/2)*2'";
        // transparent parts on white, for formats without transparency
        const string OnWhite = "format=rgba,split[mbg][mfg];[mbg]drawbox=c=white@1:replace=1:t=fill[mbg2];[mbg2][mfg]overlay=format=auto";

        static bool Resizes(MediaInfo s, Options o) { return o.MaxSide > 0 && s.Width > 0 && Math.Min(s.Width, s.Height) > o.MaxSide; }

        // megapixels of the result (before any shrinking to fit a size limit)
        public static double OutMp(MediaInfo s, Options o)
        {
            double mp = Math.Max(0.05, s.Width * (double)s.Height / 1e6);
            if (Resizes(s, o)) { double k = o.MaxSide / (double)Math.Min(s.Width, s.Height); mp *= k * k; }
            return mp;
        }

        // how much smaller (each side) the usual result is than the source, before any size limit: the "size" option,
        // or the width a gif made from a video gets
        public static double UsualScale(MediaInfo s, Target t, Options o)
        {
            if (t != null && t.Group == "moving picture" && s.Kind != Kind.Picture) { double sc, fps; MovingBase(s, o, t.Id, out sc, out fps); return sc; }
            return Resizes(s, o) ? o.MaxSide / (double)Math.Min(s.Width, s.Height) : 1;
        }

        static double Frames(MediaInfo s, double fps) { return Math.Max(1, (s.Duration > 0 ? s.Duration : 10) * (fps > 0 ? fps : 25)); }

        public static Plan Build(MediaInfo s, Target t, Options o, Fit f = null)
        {
            var p = new Plan { Ext = t == null ? "" : t.Ext };
            if (s == null || t == null) { p.Error = Lang.T("nothing to do"); return p; }
            if (s.Error.Length > 0) { p.Error = s.Error; return p; }
            if (!Formats.For(s.Kind).Contains(t)) { p.Error = CannotBecome(s.Kind, t); return p; }
            switch (t.Group)
            {
                case "video": Video(s, t, o, p, f); break;
                case "moving picture": Moving(s, t, o, p, f); break;
                case "sound": Sound(s, t, o, p, f); break;
                case "picture": Picture(s, t, o, p, f); break;
                case "text": Text(t, p); break;
                default: p.Error = Lang.T("unknown target"); break;
            }
            return p;
        }

        // "a video cannot become wav": one whole sentence per kind
        static string CannotBecome(Kind k, Target t)
        {
            switch (k)
            {
                case Kind.Video: return Lang.F("a video cannot become {0}", t.Shown);
                case Kind.Audio: return Lang.F("a sound cannot become {0}", t.Shown);
                case Kind.Picture: return Lang.F("a picture cannot become {0}", t.Shown);
                case Kind.Animation: return Lang.F("a moving picture cannot become {0}", t.Shown);
                case Kind.Subtitle: return Lang.F("a subtitles cannot become {0}", t.Shown);
            }
            return Lang.F("a unknown cannot become {0}", t.Shown);
        }

        // "2 of 3 subtitles left out: avi cannot hold them" (ext null = no reason given: the plain second try)
        static string SubsLeftOut(int dropped, int all, string ext)
        {
            bool every = dropped == all, one = dropped == 1;
            if (ext == null) return every ? Lang.T("subtitles left out") : Lang.F("{0} of {1} subtitles left out", dropped, all);
            if (every) return one ? Lang.F("subtitles left out: {0} cannot hold it", ext) : Lang.F("subtitles left out: {0} cannot hold them", ext);
            return one ? Lang.F("{0} of {1} subtitles left out: {2} cannot hold it", dropped, all, ext) : Lang.F("{0} of {1} subtitles left out: {2} cannot hold them", dropped, all, ext);
        }

        // ------------------------------------------------------------------------------------------------ video

        sealed class Box
        {
            public string[] V, A;      // codecs it can hold as they are (null = anything)
            public bool ManyAudio;     // keeps every sound track
            public string Subs = "";   // "", "mkv", "mov_text", "webvtt"
        }

        static Box BoxOf(string id)
        {
            switch (id)
            {
                case "mp4": return new Box { V = new[] { "h264" }, A = new[] { "aac", "mp3" }, ManyAudio = true, Subs = "mov_text" };
                case "mp4-h265": return new Box { V = new[] { "hevc" }, A = new[] { "aac", "mp3" }, ManyAudio = true, Subs = "mov_text" };
                case "mkv": return new Box { V = null, A = null, ManyAudio = true, Subs = "mkv" };
                case "webm": return new Box { V = new[] { "vp8", "vp9", "av1" }, A = new[] { "opus", "vorbis" }, ManyAudio = true, Subs = "webvtt" };
                case "mov": return new Box { V = new[] { "h264", "hevc", "prores", "mjpeg" }, A = new[] { "aac", "mp3", "alac", "pcm_s16le", "pcm_s24le" }, ManyAudio = true, Subs = "mov_text" };
                case "avi": return new Box { V = new[] { "mpeg4" }, A = new[] { "mp3", "ac3" } };
                case "wmv": return new Box { V = new[] { "wmv2", "wmv3", "vc1" }, A = new[] { "wmav2" } };
                case "mpg": return new Box { V = new[] { "mpeg2video", "mpeg1video" }, A = new[] { "mp2", "ac3" } };
                case "ts": return new Box { V = new[] { "h264", "hevc", "mpeg2video" }, A = new[] { "aac", "mp3", "ac3", "mp2" }, ManyAudio = true };
                case "flv": return new Box { V = new[] { "h264" }, A = new[] { "aac", "mp3" } };
                case "3gp": return new Box { V = new string[0], A = new[] { "aac" } };
                case "ogv": return new Box { V = new[] { "theora" }, A = new[] { "vorbis" } };
            }
            return new Box { V = new string[0], A = new string[0] };
        }

        static bool IsH26x(string id) { return id == "mp4" || id == "mp4-h265" || id == "mkv" || id == "mov" || id == "flv" || id == "ts" || id == "3gp"; }

        // aiming at a size: these are encoded in two passes (the first one studies the video, so the bits go where they show)
        public static bool TwoPass(string id, Options o) { return id == "webm" || (IsH26x(id) && o.Hw.Length == 0); }

        // bits per pixel per frame under which the picture starts to look compressed; below it, a smaller picture looks better
        public static double BitsPerPixel(string id, Options o)
        {
            if (id == "mp4-h265" || id == "webm") return o.Hw.Length > 0 && id != "webm" ? 0.045 : 0.035;
            if (IsH26x(id)) return o.Hw.Length > 0 ? 0.07 : 0.055;
            return 0.11;
        }

        // quality mode: the usual constant-quality settings. size mode (f.VideoKbps): exactly that many bits per second.
        static double VideoEncoder(List<string> a, string id, Options o, Fit f)
        {
            bool size = f != null && f.VideoKbps > 0;
            string br = size ? K(f.VideoKbps) : "";
            switch (id)
            {
                case "mp4-h265": return H26x(a, o, true, f);
                case "webm":
                    if (size) a.AddRange(new[] { "-c:v", "libvpx-vp9", "-b:v", br, "-row-mt", "1", "-deadline", "good", "-cpu-used", f.Pass == 1 ? "4" : "2" });
                    else a.AddRange(new[] { "-c:v", "libvpx-vp9", "-crf", Pick(o, "40", "33", "26"), "-b:v", "0", "-row-mt", "1", "-deadline", "good", "-cpu-used", Pick(o, "5", "4", "2") });
                    if (size && f.Pass > 0) a.AddRange(new[] { "-pass", f.Pass.ToString(), "-passlogfile", f.PassLog });
                    return 6;
                case "avi": a.AddRange(size ? new[] { "-c:v", "libxvid", "-b:v", br } : new[] { "-c:v", "libxvid", "-q:v", Pick(o, "9", "5", "3") }); return 0.5;
                case "wmv": a.AddRange(size ? new[] { "-c:v", "wmv2", "-b:v", br } : new[] { "-c:v", "wmv2", "-q:v", Pick(o, "9", "5", "3") }); return 0.5;
                case "mpg": a.AddRange(size ? new[] { "-c:v", "mpeg2video", "-b:v", br, "-maxrate", K(f.VideoKbps * 1.5), "-bufsize", K(f.VideoKbps * 2) } : new[] { "-c:v", "mpeg2video", "-q:v", Pick(o, "9", "5", "3") }); return 0.4;
                case "ogv": a.AddRange(size ? new[] { "-c:v", "libtheora", "-b:v", br } : new[] { "-c:v", "libtheora", "-q:v", Pick(o, "4", "6", "9") }); return 1.2;
                default: return H26x(a, o, false, f);
            }
        }

        static double H26x(List<string> a, Options o, bool hevc, Fit f)
        {
            bool size = f != null && f.VideoKbps > 0;
            string br = size ? K(f.VideoKbps) : "", max = size ? K(f.VideoKbps * 1.4) : "", buf = size ? K(f.VideoKbps * 2) : "";
            // the card's own quality numbers give files from 0.2 to 2 times the processor's, depending on the video: so the
            // card aims at the bit rate the processor gave on a sample of THIS video (Converter.Calibrate)
            if (!size && o.Hw.Length > 0 && o.CardKbps > 0)
            {
                size = true;
                br = K(o.CardKbps); max = K(o.CardKbps * 1.5); buf = K(o.CardKbps * 2);
            }
            double cost;
            if (o.Hw == "nvenc")
            {
                // the card's quality numbers are matched to x264 / x265 by size (measured 2026-12-12 on a made-up 3440x1440
                // clip: within about 15 % for small and balanced); the old ones gave files up to twice as big
                if (size) a.AddRange(new[] { "-c:v", hevc ? "hevc_nvenc" : "h264_nvenc", "-preset", "p6", "-rc", "vbr", "-b:v", br, "-maxrate", max, "-bufsize", buf, "-multipass", "fullres" });
                else a.AddRange(new[] { "-c:v", hevc ? "hevc_nvenc" : "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", hevc ? Pick(o, "35", "31", "25") : Pick(o, "34", "27", "20"), "-b:v", "0" });
                cost = 0.25;
            }
            else if (o.Hw == "amf")
            {
                string qp = Pick(o, "30", "25", "20");
                if (size) a.AddRange(new[] { "-c:v", hevc ? "hevc_amf" : "h264_amf", "-rc", "vbr_peak", "-b:v", br, "-maxrate", max, "-bufsize", buf, "-quality", "quality" });
                else a.AddRange(new[] { "-c:v", hevc ? "hevc_amf" : "h264_amf", "-rc", "cqp", "-qp_i", qp, "-qp_p", qp, "-quality", "balanced" });
                cost = 0.25;
            }
            else if (o.Hw == "qsv")
            {
                if (size) a.AddRange(new[] { "-c:v", hevc ? "hevc_qsv" : "h264_qsv", "-b:v", br, "-maxrate", max, "-bufsize", buf, "-preset", "medium" });
                else a.AddRange(new[] { "-c:v", hevc ? "hevc_qsv" : "h264_qsv", "-global_quality", Pick(o, "30", "25", "20"), "-preset", "medium" });
                cost = 0.25;
            }
            else if (hevc)
            {
                if (size)
                    a.AddRange(new[] { "-c:v", "libx265", "-preset", "medium", "-b:v", br, "-x265-params", "log-level=error" + (f.Pass > 0 ? ":pass=" + f.Pass + ":stats=" + f.PassLog + ".x265" : "") });
                else a.AddRange(new[] { "-c:v", "libx265", "-preset", Q(o) == 2 ? "medium" : "fast", "-crf", Pick(o, "30", "26", "22"), "-x265-params", "log-level=error" });
                cost = 3;
            }
            else
            {
                if (size)
                {
                    a.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-b:v", br });
                    if (f.Pass > 0) a.AddRange(new[] { "-pass", f.Pass.ToString(), "-passlogfile", f.PassLog });
                }
                else a.AddRange(new[] { "-c:v", "libx264", "-preset", Q(o) == 2 ? "medium" : "fast", "-crf", Pick(o, "28", "23", "18") });
                cost = 1;
            }
            if (hevc) a.AddRange(new[] { "-tag:v", "hvc1" });
            return cost;
        }

        static void SoundInVideo(List<string> a, string id, MediaInfo s, Options o, Fit f)
        {
            string b = f != null && f.AudioKbps > 0 ? f.AudioKbps + "k" : null;
            switch (id)
            {
                case "webm": a.AddRange(new[] { "-c:a", "libopus", "-b:a", b ?? Pick(o, "64k", "112k", "160k") }); if (s.AudioChannels > 2 || b != null) a.AddRange(new[] { "-ac", s.AudioChannels == 1 ? "1" : "2" }); break;
                case "avi": a.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", b ?? Pick(o, "128k", "192k", "256k"), "-ac", "2" }); break;
                case "wmv": a.AddRange(new[] { "-c:a", "wmav2", "-b:a", b ?? Pick(o, "96k", "128k", "192k"), "-ac", "2" }); break;
                case "mpg": a.AddRange(new[] { "-c:a", "mp2", "-b:a", b ?? Pick(o, "128k", "192k", "256k"), "-ac", "2" }); break;
                case "ogv": a.AddRange(b != null ? new[] { "-c:a", "libvorbis", "-b:a", b } : new[] { "-c:a", "libvorbis", "-q:a", Pick(o, "3", "5", "7") }); break;
                case "3gp": a.AddRange(new[] { "-c:a", "aac", "-b:a", b ?? Pick(o, "64k", "96k", "128k"), "-ac", "2" }); break;
                default: a.AddRange(new[] { "-c:a", "aac", "-b:a", b ?? Pick(o, "96k", "160k", "224k") }); if (b != null && s.AudioChannels > 2) a.AddRange(new[] { "-ac", "2" }); break;
            }
        }

        // Intel's encoder takes nv12 (the same 4:2:0 picture, laid out its way); everything else yuv420p
        static string PixFmt(string id, Options o) { return o.Hw == "qsv" && IsH26x(id) ? "nv12" : "yuv420p"; }

        // the graphics card makes this video (when it is not only copied)
        public static bool CardMakes(Target t, Options o) { return t != null && o != null && o.Hw.Length > 0 && t.Group == "video" && IsH26x(t.Id); }

        // what the PROCESSOR would use for this video's picture (filters, encoder, pixel format), for a sample whose
        // bit rate the card then aims at. vf = the filter chain.
        public static List<string> CpuVideoArgs(MediaInfo s, Target t, Options o, out string vf)
        {
            var cpu = o.Clone();
            cpu.Hw = "";
            cpu.CardKbps = 0;
            var list = new List<string>();
            if (Resizes(s, cpu)) list.Add(Limit(cpu.MaxSide, true));
            list.Add(Even);
            vf = string.Join(",", list);
            var a = new List<string>();
            VideoEncoder(a, t.Id, cpu, null);
            a.AddRange(new[] { "-pix_fmt", "yuv420p" });
            return a;
        }

        static bool StandardRate(double fps)
        {
            foreach (double r in new[] { 23.976, 24, 25, 29.97, 30, 50, 59.94, 60 }) if (Math.Abs(fps - r) < 0.02) return true;
            return false;
        }

        static void Video(MediaInfo s, Target t, Options o, Plan p, Fit f)
        {
            bool anim = s.Kind == Kind.Animation;
            Box box = BoxOf(t.Id);
            bool sound = s.AudioStreams > 0 && !anim;
            bool mayCopy = f == null && o.Copy && !o.Plain && !anim && s.Ext != t.Ext;     // same format again = the user wants it smaller
            bool copyV = mayCopy && !Resizes(s, o) && (box.V == null || box.V.Contains(s.VideoCodec));
            bool copyA = mayCopy && sound && (box.A == null || box.A.Contains(s.AudioCodec));
            var a = p.Mid;
            string map = anim ? "0:v:0" : "0:V:0", vfText = "";

            a.AddRange(new[] { "-map", map });
            bool allSound = box.ManyAudio && !o.Plain && f == null;
            if (sound) a.AddRange(new[] { "-map", allSound ? "0:a" : "0:a:0" });

            // subtitles: text ones are rewritten for the new container, picture ones only fit in mkv
            int kept = 0, dropped = o.Plain ? s.SubCodecs.Count : 0;
            if (!o.Plain)
                for (int i = 0; i < s.SubCodecs.Count; i++)
                {
                    string c = s.SubCodecs[i], how = null;
                    bool text = TextSubs.Contains(c);
                    if (box.Subs == "mkv") how = text ? (c == "ass" || c == "ssa" || c == "subrip" ? "copy" : "srt") : BitmapSubs.Contains(c) ? "copy" : null;
                    else if (box.Subs == "mov_text") how = text ? (c == "mov_text" ? "copy" : "mov_text") : null;
                    else if (box.Subs == "webvtt") how = text ? "webvtt" : null;
                    if (how == null) { dropped++; continue; }
                    a.AddRange(new[] { "-map", "0:s:" + i, "-c:s:" + kept, how });
                    kept++;
                }
            if (kept > 0) p.Fragile = true;
            a.Add("-dn");

            double cost = 0;
            if (copyV)
            {
                a.AddRange(new[] { "-c:v", "copy" });
                if (t.Id == "mp4-h265") a.AddRange(new[] { "-tag:v", "hvc1" });
            }
            else
            {
                var vf = new List<string>();
                if (f != null && f.Fps > 0 && (s.Fps <= 0 || f.Fps < s.Fps - 0.01)) vf.Add("fps=" + N(f.Fps));
                else if (t.Id == "mpg" && !StandardRate(s.Fps)) vf.Add("fps=25");
                if (Resizes(s, o)) vf.Add(Limit(o.MaxSide, true));
                if (f != null && f.Scale < 0.999) vf.Add(Shrunk(f.Scale, true));
                vf.Add(Even);
                vfText = string.Join(",", vf);
                a.AddRange(new[] { "-vf", vfText });
                cost = VideoEncoder(a, t.Id, o, f);
                a.AddRange(new[] { "-pix_fmt", PixFmt(t.Id, o) });
                if (t.Id == "3gp") a.AddRange(new[] { "-profile:v", "main" });
            }

            if (sound)
            {
                if (copyA) a.AddRange(new[] { "-c:a", "copy" });
                else SoundInVideo(a, t.Id, s, o, f);
            }

            if (t.Id == "mp4" || t.Id == "mp4-h265" || t.Id == "mov" || t.Id == "3gp") a.AddRange(new[] { "-movflags", "+faststart" });
            if (t.Id == "mpg") a.AddRange(new[] { "-f", "vob" });
            if (t.Id == "ts") a.AddRange(new[] { "-f", "mpegts" });

            if (f != null && f.Pass == 1)
            {
                // the first of two passes only studies the picture: no sound, nothing written
                var one = new List<string> { "-map", map, "-vf", vfText };
                VideoEncoder(one, t.Id, o, f);
                one.AddRange(new[] { "-pix_fmt", PixFmt(t.Id, o), "-an", "-sn", "-dn", "-f", "null" });
                p.Mid = one;
            }

            p.Copied = copyV || copyA;
            var notes = new List<string>();
            if (copyV && (copyA || !sound))
            {
                p.Class = "copy";
                p.Units = Math.Max(1, s.Size / 1048576.0);
                notes.Add(Lang.T("copied as it is: only the kind of file changes"));
            }
            else if (copyV)
            {
                p.Class = "sound";
                p.Units = s.Duration > 0 ? s.Duration : 60;
                notes.Add(Lang.T("picture kept as it is, sound converted"));
            }
            else
            {
                p.Class = "video";
                p.Units = Frames(s, s.Fps) * OutMp(s, o) * cost;
                if (copyA) notes.Add(Lang.T("sound kept as it is"));
                if (o.Hw.Length > 0 && IsH26x(t.Id)) notes.Add(Lang.T("made by the graphics card"));
            }
            // what does not come along is said, before and after
            var gone = new List<string>();
            if (sound && !allSound && s.AudioStreams > 1) gone.Add(Lang.F("1 of {0} sound tracks kept", s.AudioStreams));
            if (dropped > 0) gone.Add(SubsLeftOut(dropped, s.SubCodecs.Count, o.Plain ? null : t.Ext));
            p.LeftOut = string.Join("  ·  ", gone);
            if (p.LeftOut.Length > 0) notes.Add(p.LeftOut);
            p.Note = string.Join("  ·  ", notes);
        }

        // ------------------------------------------------------------------------------------------------ moving pictures

        // what a moving picture gets when no size limit is in play: the part of the source width it keeps, and its pace
        public static void MovingBase(MediaInfo s, Options o, string id, out double scale, out double fps)
        {
            double src = s.Fps > 0 ? s.Fps : 25;
            bool fromVideo = s.Kind == Kind.Video;
            fps = fromVideo && id != "apng" ? Math.Min(src, Q(o) == 0 ? 10 : Q(o) == 1 ? 15 : 24) : src;
            scale = 1;
            if (Resizes(s, o)) scale = o.MaxSide / (double)Math.Min(s.Width, s.Height);
            else if (fromVideo && id != "apng")
            {
                int w = Q(o) == 0 ? 320 : Q(o) == 1 ? 480 : 640;
                if (s.Width > w) scale = w / (double)s.Width;
            }
        }

        static void Moving(MediaInfo s, Target t, Options o, Plan p, Fit f)
        {
            var a = p.Mid;
            string colours = f != null && f.Colors > 0 ? ":max_colors=" + f.Colors : "";
            if (s.Kind == Kind.Picture)
            {
                // a still picture as a gif: 256 colours picked for THIS picture
                var one = new List<string>();
                if (Resizes(s, o)) one.Add(Limit(o.MaxSide, false));
                if (f != null && f.Scale < 0.999) one.Add(Shrunk(f.Scale, false));
                one.Add("split[mpa][mpb];[mpa]palettegen=reserve_transparent=1" + colours + "[mpp];[mpb][mpp]paletteuse");
                a.AddRange(new[] { "-vf", string.Join(",", one), "-frames:v", "1" });
                p.Class = "picture";
                p.Units = OutMp(s, o) * 1.5;
                return;
            }

            bool fromVideo = s.Kind == Kind.Video;
            double src = s.Fps > 0 ? s.Fps : 25, scale, fps;
            MovingBase(s, o, t.Id, out scale, out fps);
            if (f != null) { scale = f.Scale; if (f.Fps > 0) fps = Math.Min(src, f.Fps); }
            var vf = new List<string>();
            if (fps < src - 0.01) vf.Add("fps=" + N(fps));
            if (scale < 0.999) vf.Add("scale='max(16,trunc(iw*" + N(scale) + "))':-1:flags=lanczos");
            double mp = Math.Max(0.01, s.Width * (double)s.Height / 1e6 * scale * scale);
            a.AddRange(new[] { "-map", fromVideo ? "0:V:0" : "0:v:0", "-an", "-sn", "-dn" });
            double cost;
            if (t.Id == "gif")
            {
                vf.Add("split[mpa][mpb];[mpa]palettegen=stats_mode=diff" + colours + "[mpp];[mpb][mpp]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle");
                a.AddRange(new[] { "-vf", string.Join(",", vf), "-loop", "0" });
                cost = 0.8;
            }
            else if (t.Id == "webp-anim")
            {
                if (vf.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", vf) });
                int quality = Q(o) == 0 ? 50 : Q(o) == 1 ? 75 : 90;
                if (f != null) quality = Math.Max(20, quality - 12 * f.Step);
                a.AddRange(new[] { "-c:v", "libwebp_anim", "-lossless", "0", "-quality", quality.ToString(), "-loop", "0" });
                cost = 2.5;
            }
            else
            {
                if (vf.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", vf) });
                a.AddRange(new[] { "-c:v", "apng", "-plays", "0", "-f", "apng" });
                cost = 2;
            }
            p.Class = "video";
            p.Units = Frames(s, fps) * mp * cost;
        }

        // ------------------------------------------------------------------------------------------------ sound

        static string SoundCodec(string id)
        {
            switch (id)
            {
                case "mp3": return "mp3";
                case "m4a": return "aac";
                case "flac": return "flac";
                case "ogg": return "vorbis";
                case "opus": return "opus";
                case "wma": return "wmav2";
                case "ac3": return "ac3";
                case "alac": return "alac";
            }
            return "";
        }

        // formats whose size can be chosen (the others keep every bit of the sound)
        public static bool LossySound(string id) { return id == "mp3" || id == "m4a" || id == "ogg" || id == "opus" || id == "wma" || id == "ac3"; }

        // roughly what the usual settings give, in kilobits per second (0 = no telling)
        public static int UsualKbps(string id, Options o)
        {
            int q = Q(o);
            switch (id)
            {
                case "mp3": return new[] { 120, 190, 250 }[q];
                case "m4a": return new[] { 96, 160, 256 }[q];
                case "ogg": return new[] { 112, 160, 256 }[q];
                case "opus": return new[] { 64, 112, 192 }[q];
                case "wma": return new[] { 96, 128, 192 }[q];
                case "ac3": return new[] { 256, 448, 640 }[q];
            }
            return 0;
        }

        static void Sound(MediaInfo s, Target t, Options o, Plan p, Fit f)
        {
            if (s.AudioStreams == 0) { p.Error = Lang.T("there is no sound in it"); return; }
            var a = p.Mid;
            string have = s.AudioCodec;
            bool fits = t.Id == "wav" ? have == "pcm_s16le" || have == "pcm_s24le" || have == "pcm_u8" || have == "pcm_f32le"
                      : t.Id == "aiff" ? have == "pcm_s16be" || have == "pcm_s24be"
                      : have == SoundCodec(t.Id);
            bool copy = f == null && o.Copy && !o.Plain && fits && s.Ext != t.Ext;
            bool cover = !o.Plain && s.Kind == Kind.Audio && s.HasCover && (t.Id == "mp3" || t.Id == "flac" || t.Id == "m4a" || t.Id == "alac");

            a.AddRange(new[] { "-map", "0:a:0" });
            if (cover) { a.AddRange(new[] { "-map", "0:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic" }); p.Fragile = true; }
            else a.Add("-vn");
            a.AddRange(new[] { "-sn", "-dn" });

            bool stereoOnly = t.Id == "mp3" || t.Id == "wma" || t.Id == "opus";
            string b = f != null && f.AudioKbps > 0 ? f.AudioKbps + "k" : null;
            if (copy) a.AddRange(new[] { "-c:a", "copy" });
            else
            {
                switch (t.Id)
                {
                    case "mp3": a.AddRange(b != null ? new[] { "-c:a", "libmp3lame", "-b:a", b } : new[] { "-c:a", "libmp3lame", "-q:a", Pick(o, "6", "2", "0") }); break;
                    case "m4a": a.AddRange(new[] { "-c:a", "aac", "-b:a", b ?? Pick(o, "96k", "160k", "256k") }); break;
                    case "wav": a.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
                    case "flac": a.AddRange(new[] { "-c:a", "flac", "-compression_level", "8" }); break;
                    case "ogg": a.AddRange(b != null ? new[] { "-c:a", "libvorbis", "-b:a", b } : new[] { "-c:a", "libvorbis", "-q:a", Pick(o, "3", "5", "8") }); break;
                    case "opus": a.AddRange(new[] { "-c:a", "libopus", "-b:a", b ?? Pick(o, "64k", "112k", "192k") }); break;
                    case "wma": a.AddRange(new[] { "-c:a", "wmav2", "-b:a", b ?? Pick(o, "96k", "128k", "192k") }); break;
                    case "aiff": a.AddRange(new[] { "-c:a", "pcm_s16be" }); break;
                    case "ac3": a.AddRange(new[] { "-c:a", "ac3", "-b:a", b ?? (s.AudioChannels <= 2 ? Pick(o, "128k", "192k", "320k") : Pick(o, "256k", "448k", "640k")) }); break;
                    case "alac": a.AddRange(new[] { "-c:a", "alac" }); break;
                }
                if (stereoOnly && s.AudioChannels > 2) { a.AddRange(new[] { "-ac", "2" }); p.Note = Lang.T("surround sound mixed down to stereo"); }
                if (t.Id == "ac3" && s.AudioChannels > 6) a.AddRange(new[] { "-ac", "6" });
            }
            if (t.Id == "mp3") a.AddRange(new[] { "-id3v2_version", "3" });
            if (t.Id == "m4a" || t.Id == "alac") a.AddRange(new[] { "-movflags", "+faststart" });

            p.Copied = copy;
            if (s.AudioStreams > 1) p.LeftOut = Lang.F("1 of {0} sound tracks kept", s.AudioStreams);
            if (copy)
            {
                p.Class = "copy";
                p.Units = Math.Max(1, s.Size / 1048576.0);
                p.Note = Lang.T("the sound copied as it is: only the kind of file changes");
            }
            else
            {
                p.Class = "sound";
                p.Units = s.Duration > 0 ? s.Duration : 60;
            }
        }

        // ------------------------------------------------------------------------------------------------ pictures

        static readonly string[] JpegLadder = { "1", "2", "3", "5", "7", "10", "14", "19", "25", "31" };

        // how many notches a picture format's quality can be lowered (0 = it has no quality setting)
        public static int MaxStep(string id, Options o)
        {
            int q = Q(o);
            if (id == "jpg" || id == "pdf" || id == "pdf-all") return JpegLadder.Length - 1 - (q == 2 ? 0 : q == 1 ? 2 : 4);
            if (id == "webp") return 6;
            if (id == "avif") return 5;
            return 0;
        }

        static void Picture(MediaInfo s, Target t, Options o, Plan p, Fit f)
        {
            var a = p.Mid;
            var vf = new List<string>();
            int step = f == null ? 0 : f.Step;
            bool noAlpha = t.Id == "jpg" || t.Id == "bmp" || t.Id == "avif" || t.Id == "pdf" || t.Id == "pdf-all";
            if (s.HasAlpha && noAlpha) { vf.Add(OnWhite); p.Note = Lang.T("transparent parts become white"); }
            double cost = 1;
            if (t.Id == "ico")
            {
                // every size Windows asks for, each scaled from the full picture, centred on a transparent square
                p.Special = "ico";
                p.Class = "picture";
                p.Units = Math.Max(0.3, s.Width * (double)s.Height / 1e6) * 1.5;
                return;
            }
            if (Resizes(s, o)) vf.Add(Limit(o.MaxSide, false));
            if (f != null && f.Scale < 0.999) vf.Add(Shrunk(f.Scale, false));
            if (f != null && f.Colors > 0 && t.Id == "png")
                vf.Add("split[mpa][mpb];[mpa]palettegen=max_colors=" + f.Colors + ":reserve_transparent=1[mpp];[mpb][mpp]paletteuse=dither=sierra2_4a");
            if (s.Kind == Kind.Animation) a.AddRange(new[] { "-map", "0:v:0", "-an", "-sn" });
            if (vf.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", vf) });
            int jpegBase = Q(o) == 2 ? 0 : Q(o) == 1 ? 2 : 4;
            switch (t.Id)
            {
                case "jpg":
                    a.AddRange(new[] { "-c:v", "mjpeg", "-q:v", JpegLadder[Math.Min(JpegLadder.Length - 1, jpegBase + step)], "-pix_fmt", Q(o) == 2 && step == 0 ? "yuvj444p" : "yuvj420p", "-frames:v", "1", "-update", "1" });
                    break;
                case "png":
                    a.AddRange(new[] { "-c:v", "png", "-frames:v", "1", "-update", "1" });
                    cost = 1.3;
                    break;
                case "webp":
                    a.AddRange(new[] { "-c:v", "libwebp", "-quality", Math.Max(8, (Q(o) == 0 ? 60 : Q(o) == 1 ? 80 : 92) - 12 * step).ToString(), "-compression_level", "5", "-frames:v", "1" });
                    cost = 1.6;
                    break;
                case "bmp":
                    a.AddRange(new[] { "-c:v", "bmp", "-pix_fmt", "bgr24", "-frames:v", "1", "-update", "1" });
                    break;
                case "tiff":
                    a.AddRange(new[] { "-c:v", "tiff", "-compression_algo", "lzw", "-frames:v", "1", "-update", "1" });
                    break;
                case "tga":
                    a.AddRange(new[] { "-c:v", "targa", "-frames:v", "1", "-update", "1" });
                    break;
                case "avif":
                    a.AddRange(new[] { "-c:v", "libaom-av1", "-still-picture", "1", "-crf", Math.Min(62, (Q(o) == 0 ? 36 : Q(o) == 1 ? 26 : 16) + 6 * step).ToString(), "-cpu-used", "6", "-pix_fmt", "yuv420p", "-frames:v", "1" });
                    cost = 6;
                    break;
                case "pdf":
                case "pdf-all":
                    // the page holds a jpeg: ffmpeg makes it, the pdf is written around it
                    p.Special = t.Id;
                    p.Ext = "jpg";
                    a.AddRange(new[] { "-c:v", "mjpeg", "-q:v", JpegLadder[Math.Min(JpegLadder.Length - 1, jpegBase + step)], "-pix_fmt", "yuvj420p", "-frames:v", "1", "-update", "1" });
                    break;
                default:
                    p.Error = Lang.T("unknown picture target");
                    return;
            }
            p.Class = "picture";
            p.Units = Math.Max(0.3, OutMp(s, o)) * cost;
        }

        public static readonly int[] IconSizes = { 256, 128, 64, 48, 32, 24, 16 };

        // the arguments after "-i input" that write one png per icon size into 'dir' (256.png, 128.png, ...)
        public static List<string> IconArgs(string dir)
        {
            var a = new List<string>();
            string g = "[0:v]scale=256:256:force_original_aspect_ratio=decrease:flags=lanczos,format=rgba,pad=256:256:(ow-iw)/2:(oh-ih)/2:color=black@0,split=" + IconSizes.Length;
            foreach (int z in IconSizes) g += "[i" + z + "]";
            foreach (int z in IconSizes) if (z != 256) g += ";[i" + z + "]scale=" + z + ":" + z + ":flags=lanczos[o" + z + "]";
            a.AddRange(new[] { "-filter_complex", g });
            foreach (int z in IconSizes)
                a.AddRange(new[] { "-map", z == 256 ? "[i256]" : "[o" + z + "]", "-frames:v", "1", "-update", "1", System.IO.Path.Combine(dir, z + ".png") });
            return a;
        }

        // ------------------------------------------------------------------------------------------------ subtitles

        static void Text(Target t, Plan p)
        {
            p.Mid.AddRange(new[] { "-map", "0:s:0", "-c:s", t.Id == "srt" ? "srt" : t.Id == "vtt" ? "webvtt" : "ass" });
            p.Class = "picture";
            p.Units = 0.2;
        }
    }
}
