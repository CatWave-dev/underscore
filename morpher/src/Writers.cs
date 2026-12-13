using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Morpher
{
    internal static class Jpeg
    {
        // width, height and number of colour channels of a jpeg, read from its header
        public static bool ReadSize(byte[] d, out int w, out int h, out int channels)
        {
            w = h = channels = 0;
            if (d == null || d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return false;
            int i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                int marker = d[i + 1];
                if (marker == 0xFF) { i++; continue; }
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
                int len = (d[i + 2] << 8) | d[i + 3];
                bool frame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                if (frame)
                {
                    h = (d[i + 5] << 8) | d[i + 6];
                    w = (d[i + 7] << 8) | d[i + 8];
                    channels = d[i + 9];
                    return w > 0 && h > 0;
                }
                if (len < 2) return false;
                i += 2 + len;
            }
            return false;
        }
    }

    // A pdf made of pictures: one page per jpeg, each page exactly the shape of its picture (A4 wide).
    internal static class PdfWriter
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Write(string pdfPath, IList<string> jpegFiles)
        {
            if (jpegFiles == null || jpegFiles.Count == 0) throw new Exception(Lang.T("no picture for the pdf"));
            using (var f = new FileStream(pdfPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                int n = jpegFiles.Count, objects = 2 + 3 * n;
                var offsets = new long[objects + 1];
                Action<string> text = t => { byte[] b = Encoding.Latin1.GetBytes(t); f.Write(b, 0, b.Length); };

                text("%PDF-1.4\n%âãÏÓ\n");
                offsets[1] = f.Position;
                text("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                offsets[2] = f.Position;
                var kids = new StringBuilder();
                for (int k = 0; k < n; k++) kids.Append(3 + 3 * k).Append(" 0 R ");
                text("2 0 obj\n<< /Type /Pages /Kids [ " + kids + "] /Count " + n + " >>\nendobj\n");

                for (int k = 0; k < n; k++)
                {
                    byte[] jpg = File.ReadAllBytes(jpegFiles[k]);
                    int w, h, ch;
                    if (!Jpeg.ReadSize(jpg, out w, out h, out ch)) throw new Exception(Lang.T("a page could not be read back"));
                    double pw = h >= w ? 595.28 : 841.89, ph = pw * h / w;
                    string W = pw.ToString("0.##", Inv), H = ph.ToString("0.##", Inv);
                    int page = 3 + 3 * k, content = page + 1, image = page + 2;

                    offsets[page] = f.Position;
                    text(page + " 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + W + " " + H + "] /Resources << /XObject << /Im0 " + image
                        + " 0 R >> /ProcSet [/PDF /ImageB /ImageC] >> /Contents " + content + " 0 R >>\nendobj\n");
                    string draw = "q " + W + " 0 0 " + H + " 0 0 cm /Im0 Do Q";
                    offsets[content] = f.Position;
                    text(content + " 0 obj\n<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream\nendobj\n");
                    string space = ch == 1 ? "/DeviceGray" : ch == 4 ? "/DeviceCMYK /Decode [1 0 1 0 1 0 1 0]" : "/DeviceRGB";
                    offsets[image] = f.Position;
                    text(image + " 0 obj\n<< /Type /XObject /Subtype /Image /Width " + w + " /Height " + h + " /ColorSpace " + space
                        + " /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpg.Length + " >>\nstream\n");
                    f.Write(jpg, 0, jpg.Length);
                    text("\nendstream\nendobj\n");
                }

                long xref = f.Position;
                var x = new StringBuilder();
                x.Append("xref\n0 ").Append(objects + 1).Append("\n0000000000 65535 f \n");
                for (int i = 1; i <= objects; i++) x.Append(offsets[i].ToString("0000000000", Inv)).Append(" 00000 n \n");
                x.Append("trailer\n<< /Size ").Append(objects + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
                text(x.ToString());
            }
        }
    }

    // A Windows icon: several png pictures (one per size) in one .ico file.
    internal static class IcoWriter
    {
        public static void Write(string icoPath, IList<int> sizes, IList<byte[]> pngs)
        {
            using (var f = new FileStream(icoPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new BinaryWriter(f))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Count);
                int offset = 6 + 16 * sizes.Count;
                for (int i = 0; i < sizes.Count; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write((uint)pngs[i].Length); w.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                foreach (byte[] p in pngs) w.Write(p);
            }
        }
    }
}
