using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Morpher;

namespace Cutter
{
    // Editing ONE picture: the preview and the saved file go through the same code, so what you see is what you get.
    // The edit itself is a Clip (turns, mirror, crop, look, light / contrast / colour), plus a size.
    public static class Imaging
    {
        static BitmapSource Bgra(BitmapSource b)
        {
            if (b.Format == PixelFormats.Bgra32) return b;
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            c.Freeze();
            return c;
        }

        // The picture as it should be seen: a photo taken with the camera turned comes upright.
        // What a picture file carries besides its dots: what the camera wrote into it (the date, the place, the lens),
        // its colour profile, and how many pictures it holds.
        public sealed class Kept
        {
            public BitmapMetadata Meta;
            public System.Collections.ObjectModel.ReadOnlyCollection<ColorContext> Colours;
            public int Frames = 1;
        }

        public static Kept Keep(string path)
        {
            var k = new Kept();
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    BitmapDecoder d = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    k.Frames = d.Frames.Count;
                    BitmapFrame f = d.Frames[0];
                    try { var m = f.Metadata as BitmapMetadata; if (m != null) k.Meta = m.Clone(); } catch { }
                    try { if (f.ColorContexts != null && f.ColorContexts.Count > 0) k.Colours = f.ColorContexts; } catch { }
                }
            }
            catch { }
            return k;
        }

        // how a camera said its photo must be turned to stand upright (quarter turns to the right, and a mirror)
        public static void Orientation(string path, out int turns, out bool mirror)
        {
            turns = 0;
            mirror = false;
            string ext = Formats.ExtOf(path);
            if (ext != "jpg" && ext != "jpeg" && ext != "jfif" && ext != "tif" && ext != "tiff") return;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    BitmapFrame f = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                    var meta = f.Metadata as BitmapMetadata;
                    object o = meta == null ? null : meta.GetQuery(ext.StartsWith("tif") ? "/ifd/{ushort=274}" : "/app1/ifd/{ushort=274}");
                    int v = o == null ? 1 : Convert.ToInt32(o);
                    turns = v == 6 ? 1 : v == 3 ? 2 : v == 8 ? 3 : 0;
                    mirror = v == 2;
                }
            }
            catch { }
        }

        // jpg, jpeg and jfif are one kind of file; so are tif and tiff
        public static string Family(string path)
        {
            string e = Formats.ExtOf(path);
            return e == "jpeg" || e == "jfif" ? "jpg" : e == "tif" ? "tiff" : e;
        }

        public static BitmapSource Load(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    BitmapFrame f = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                    BitmapSource b = Bgra(f);
                    int turn = 0;
                    bool mirror = false;
                    string ext = Formats.ExtOf(path);
                    if (ext == "jpg" || ext == "jpeg" || ext == "jfif" || ext == "tif" || ext == "tiff")
                    {
                        try
                        {
                            var meta = f.Metadata as BitmapMetadata;
                            object o = meta == null ? null : meta.GetQuery(ext.StartsWith("tif") ? "/ifd/{ushort=274}" : "/app1/ifd/{ushort=274}");
                            int v = o == null ? 1 : Convert.ToInt32(o);
                            turn = v == 6 ? 1 : v == 3 ? 2 : v == 8 ? 3 : 0;
                            mirror = v == 2;
                        }
                        catch { }
                    }
                    if (turn != 0 || mirror) b = Apply(b, new Clip { Turns = turn, Mirror = mirror });
                    b.Freeze();
                    return b;
                }
            }
            catch
            {
                // not something Windows reads: ffmpeg turns it into a png first
                string tmp = Path.Combine(Path.GetTempPath(), "cutter-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
                try
                {
                    Ffmpeg.Result r = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", path, "-frames:v", "1", "-update", "1", tmp }, 60000);
                    if (r.ExitCode != 0 || !File.Exists(tmp)) throw new Exception(Lang.K("this picture cannot be read"));
                    using (var fs = File.OpenRead(tmp))
                    {
                        BitmapSource b = Bgra(BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0]);
                        b.Freeze();
                        return b;
                    }
                }
                finally { try { File.Delete(tmp); } catch { } }
            }
        }

        // a smaller copy for the screen (the saved file is made from the full picture)
        public static BitmapSource Shrink(BitmapSource b, int maxSide)
        {
            int big = Math.Max(b.PixelWidth, b.PixelHeight);
            if (big <= maxSide) return b;
            double k = maxSide / (double)big;
            return Resize(b, Math.Max(1, (int)Math.Round(b.PixelWidth * k)), Math.Max(1, (int)Math.Round(b.PixelHeight * k)));
        }

        public static BitmapSource Resize(BitmapSource b, int w, int h)
        {
            var v = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
            using (DrawingContext dc = v.RenderOpen()) dc.DrawImage(b, new Rect(0, 0, w, h));
            var r = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            r.Render(v);
            BitmapSource o = Bgra(r);
            o.Freeze();
            return o;
        }

        // the crop rectangle of an edit, in pixels of a turned picture of that size
        public static Int32Rect CropPixels(Clip e, int w, int h)
        {
            int x = Math.Max(0, Math.Min(w - 1, (int)Math.Round(e.CropX * w))), y = Math.Max(0, Math.Min(h - 1, (int)Math.Round(e.CropY * h)));
            int cw = Math.Max(1, Math.Min(w - x, (int)Math.Round(e.CropW * w))), ch = Math.Max(1, Math.Min(h - y, (int)Math.Round(e.CropH * h)));
            return new Int32Rect(x, y, cw, ch);
        }

        // Mirror, turn, crop, look and light, then the size. 'keepUncropped' = the crop is not cut out (the screen draws
        // its rectangle over the whole picture instead).
        public static BitmapSource Apply(BitmapSource src, Clip e, int outW = 0, int outH = 0, bool keepUncropped = false)
        {
            BitmapSource b = Bgra(src);
            if (e.Mirror) b = new TransformedBitmap(b, new ScaleTransform(-1, 1));
            if (e.Turns % 4 != 0) b = new TransformedBitmap(b, new RotateTransform(90 * (e.Turns % 4)));
            if (e.HasCrop && !keepUncropped) b = new CroppedBitmap(b, CropPixels(e, b.PixelWidth, b.PixelHeight));
            if (e.Look != "" || e.Light != 0 || e.Contrast != 0 || e.Colour != 0) b = Tone(b, e);
            if (outW > 0 && outH > 0 && (outW != b.PixelWidth || outH != b.PixelHeight)) b = Resize(b, outW, outH);
            if (b.CanFreeze && !b.IsFrozen) b.Freeze();
            return b;
        }

        static byte Clamp(double v) { return (byte)(v < 0 ? 0 : v > 255 ? 255 : v + 0.5); }

        // looks, light, contrast, colour: plain arithmetic on every pixel
        static BitmapSource Tone(BitmapSource b, Clip e)
        {
            b = Bgra(b);
            int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
            byte[] px = new byte[stride * h];
            b.CopyPixels(px, stride, 0);
            double light = e.Light / 100.0 * 0.35 * 255, contrast = 1 + e.Contrast / 100.0 * 0.6, colour = Math.Max(0, 1 + e.Colour / 100.0);
            string look = e.Look ?? "";
            if (look == "vivid") { colour *= 1.35; contrast *= 1.08; }
            for (int i = 0; i < px.Length; i += 4)
            {
                double bl = px[i], g = px[i + 1], r = px[i + 2];
                if (look == "bw") { double y = 0.299 * r + 0.587 * g + 0.114 * bl; r = g = bl = y; }
                else if (look == "sepia")
                {
                    double nr = .393 * r + .769 * g + .189 * bl, ng = .349 * r + .686 * g + .168 * bl, nb = .272 * r + .534 * g + .131 * bl;
                    r = nr; g = ng; bl = nb;
                }
                else if (look == "warm") { r *= 1.08; bl *= 0.90; }
                else if (look == "cold") { r *= 0.90; bl *= 1.08; }
                if (colour != 1)
                {
                    double y = 0.299 * r + 0.587 * g + 0.114 * bl;
                    r = y + (r - y) * colour; g = y + (g - y) * colour; bl = y + (bl - y) * colour;
                }
                if (contrast != 1) { r = (r - 128) * contrast + 128; g = (g - 128) * contrast + 128; bl = (bl - 128) * contrast + 128; }
                if (light != 0) { r += light; g += light; bl += light; }
                px[i] = Clamp(bl); px[i + 1] = Clamp(g); px[i + 2] = Clamp(r);
            }
            BitmapSource o = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            o.Freeze();
            return o;
        }

        // what an edited picture is saved as: its own format when that can be written, else png
        public static string OutExt(string sourcePath)
        {
            string e = Formats.ExtOf(sourcePath);
            if (e == "jpeg" || e == "jfif") return "jpg";
            if (e == "tif") return "tiff";
            return e == "jpg" || e == "png" || e == "bmp" || e == "tiff" || e == "gif" || e == "webp" || e == "avif" ? e : "png";
        }

        static BitmapSource OnWhite(BitmapSource b)
        {
            b = Bgra(b);
            int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
            byte[] px = new byte[stride * h];
            b.CopyPixels(px, stride, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                int a = px[i + 3];
                if (a == 255) continue;
                px[i] = (byte)((px[i] * a + 255 * (255 - a)) / 255);
                px[i + 1] = (byte)((px[i + 1] * a + 255 * (255 - a)) / 255);
                px[i + 2] = (byte)((px[i + 2] * a + 255 * (255 - a)) / 255);
                px[i + 3] = 255;
            }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        }

        // writes the picture; the extension of 'path' decides the format
        // 'keep' = what the original carried (see Kept): it goes into the new file when that is the same kind of file
        public static void Save(BitmapSource b, string path, Kept keep = null)
        {
            string ext = Formats.ExtOf(path);
            if (ext == "webp" || ext == "avif")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "cutter-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
                try
                {
                    Save(b, tmp);
                    var a = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", tmp };
                    if (ext == "webp") a.AddRange(new[] { "-c:v", "libwebp", "-quality", "92", "-compression_level", "5", "-frames:v", "1" });
                    else a.AddRange(new[] { "-vf", OnWhiteFilter, "-c:v", "libaom-av1", "-still-picture", "1", "-crf", "18", "-cpu-used", "6", "-pix_fmt", "yuv420p", "-frames:v", "1" });
                    a.Add(path);
                    Ffmpeg.Result r = Ffmpeg.Capture(a, 120000);
                    if (r.ExitCode != 0 || !File.Exists(path)) throw new Exception(Lang.F("the picture could not be written as {0}", ext));
                }
                finally { try { File.Delete(tmp); } catch { } }
                return;
            }
            if (ext == "jpg" || ext == "jpeg" || ext == "bmp") b = OnWhite(b);
            BitmapFrame carried = null;
            if (keep != null && (keep.Meta != null || keep.Colours != null) && (ext == "jpg" || ext == "jpeg" || ext == "tiff" || ext == "tif" || ext == "png"))
            {
                try
                {
                    BitmapMetadata meta = keep.Meta != null ? keep.Meta.Clone() : null;
                    if (meta != null)
                    {
                        // the picture is saved upright: the note "turn me when showing" must not be obeyed a second time
                        foreach (string q in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
                            try { if (meta.ContainsQuery(q)) meta.SetQuery(q, (ushort)1); } catch { }
                        // the small picture inside the file still showed the old one: gone (viewers make their own)
                        try { if (meta.ContainsQuery("/app1/thumb")) meta.RemoveQuery("/app1/thumb"); } catch { }
                    }
                    carried = BitmapFrame.Create(b, null, meta, keep.Colours);
                }
                catch { carried = null; }
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                BitmapEncoder enc;
                if (ext == "jpg" || ext == "jpeg") enc = new JpegBitmapEncoder { QualityLevel = 93 };
                else if (ext == "bmp") enc = new BmpBitmapEncoder();
                else if (ext == "tiff" || ext == "tif") enc = new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw };
                else if (ext == "gif") enc = new GifBitmapEncoder();
                else enc = new PngBitmapEncoder();
                BitmapFrame frame = attempt == 0 ? carried : null;
                try
                {
                    enc.Frames.Add(frame ?? BitmapFrame.Create(b));
                    using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) enc.Save(fs);
                    return;
                }
                catch (Exception) when (frame != null)
                {
                    // what the original carried could not go along: the picture is saved without it (path is our own unfinished file)
                    try { File.Delete(path); } catch { }
                }
            }
        }

        const string OnWhiteFilter = "format=rgba,split[mbg][mfg];[mbg]drawbox=c=white@1:replace=1:t=fill[mbg2];[mbg2][mfg]overlay=format=auto";
    }

    // Small helpers around ffmpeg for the timeline: little pictures of a video, the shape of a sound, a copy that
    // Windows' own player can show, and which graphics card can make video.
    internal static class Media
    {
        static string N(double v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }

        public static bool Thumb(string path, double at, int height, string outPng)
        {
            Ffmpeg.Result r = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-ss", N(Math.Max(0, at)), "-i", path, "-frames:v", "1", "-update", "1",
                                                     "-vf", "scale=-2:" + height, outPng }, 30000);
            return r.ExitCode == 0 && File.Exists(outPng);
        }

        public static bool Wave(string path, int w, int h, string hexColor, string outPng)
        {
            Ffmpeg.Result r = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", path, "-filter_complex",
                                                     "[0:a:0]aformat=channel_layouts=mono,showwavespic=s=" + w + "x" + h + ":colors=" + hexColor, "-frames:v", "1", "-update", "1", outPng }, 120000);
            return r.ExitCode == 0 && File.Exists(outPng);
        }

        // what Windows' own player (the one the preview uses) shows without help
        public static bool PlaysDirect(MediaInfo m)
        {
            if (m == null) return false;
            string e = m.Ext;
            if (m.Kind == Kind.Audio) return (e == "mp3" || e == "wav" || e == "m4a" || e == "wma") && (m.AudioCodec == "mp3" || m.AudioCodec == "aac" || m.AudioCodec.StartsWith("pcm_") || m.AudioCodec.StartsWith("wma"));
            if (m.Kind != Kind.Video) return false;
            bool box = e == "mp4" || e == "m4v" || e == "mov" || e == "wmv";
            bool picture = m.VideoCodec == "h264" || m.VideoCodec == "wmv2" || m.VideoCodec == "wmv3" || m.VideoCodec == "vc1";
            bool sound = m.AudioStreams == 0 || m.AudioCodec == "aac" || m.AudioCodec == "mp3" || m.AudioCodec.StartsWith("wma");
            return box && picture && sound && !(m.PixFmt ?? "").Contains("10");
        }

        // a small copy (h264 + aac, a key picture every half second) that the preview can play and jump around in
        public static bool Proxy(string path, MediaInfo m, string outFile, string card, Action<Process> started, Action<double> progress)
        {
            var a = new List<string> { "-i", path };
            if (m.Kind == Kind.Audio) a.AddRange(new[] { "-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", "160k" });
            else
            {
                a.AddRange(new[] { "-map", "0:V:0", "-map", "0:a:0?", "-vf", "scale=-2:'min(ih,540)'" });
                if (card == "nvenc") a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p1", "-rc", "vbr", "-cq", "28", "-b:v", "0", "-g", "15" });
                else a.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", "26", "-g", "15" });
                a.AddRange(new[] { "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart" });
            }
            a.Add(outFile);
            double total = m.Duration;
            Ffmpeg.Result r = Ffmpeg.Run(a, started, (seconds, size, speed) => { if (total > 0) progress?.Invoke(Math.Min(1, seconds / total)); });
            return r.ExitCode == 0 && File.Exists(outFile) && new FileInfo(outFile).Length > 0;
        }

        // which graphics card encoder works on this PC ("" = none): a tiny real encode decides
        public static string Card()
        {
            foreach (string[] c in new[] { new[] { "nvenc", "h264_nvenc" }, new[] { "amf", "h264_amf" }, new[] { "qsv", "h264_qsv" } })
            {
                try
                {
                    Ffmpeg.Result r = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=640x360:r=25:d=0.4", "-c:v", c[1], "-f", "null", "-" }, 20000);
                    if (r.ExitCode == 0) return c[0];
                }
                catch { }
            }
            return "";
        }
    }
}
