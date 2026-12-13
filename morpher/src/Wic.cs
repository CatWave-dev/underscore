using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Morpher
{
    // Windows' own picture codecs: iPhone photos (heic), camera raw files, and whatever codec the PC has installed.
    // Used to READ a picture ffmpeg cannot; the picture then goes through ffmpeg as a png.
    internal static class Wic
    {
        static BitmapFrame Open(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                BitmapDecoder dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                BitmapFrame f = dec.Frames[0];
                f.Freeze();
                return f;
            }
        }

        public static bool TryRead(string path, MediaInfo m)
        {
            try
            {
                BitmapFrame f = Open(path);
                if (f.PixelWidth <= 0 || f.PixelHeight <= 0) return false;
                m.Kind = Kind.Picture;
                m.ViaWindows = true;
                m.Format = "windows";
                m.Width = f.PixelWidth;
                m.Height = f.PixelHeight;
                m.VideoCodec = Formats.ExtOf(path);
                m.HasAlpha = f.Format == PixelFormats.Bgra32 || f.Format == PixelFormats.Pbgra32 || f.Format == PixelFormats.Rgba64 || f.Format == PixelFormats.Prgba64;
                m.PixFmt = m.HasAlpha ? "rgba" : "rgb24";
                m.Error = "";
                return true;
            }
            catch { return false; }
        }

        // the picture as a png file (no loss), for ffmpeg to take over
        public static void ToPng(string path, string png)
        {
            BitmapFrame f = Open(path);
            BitmapSource src = f;
            // keep it to formats every png reader knows: 8 bits per channel, with or without transparency
            bool alpha = f.Format == PixelFormats.Bgra32 || f.Format == PixelFormats.Pbgra32 || f.Format == PixelFormats.Rgba64 || f.Format == PixelFormats.Prgba64;
            PixelFormat want = alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr24;
            if (f.Format != want)
            {
                var conv = new FormatConvertedBitmap(f, want, null, 0);
                conv.Freeze();
                src = conv;
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var o = File.Create(png)) enc.Save(o);
        }
    }
}
