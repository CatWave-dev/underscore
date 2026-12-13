using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Cutter
{
    // The Recycle Bin: where the old version goes when SAVE puts the edited one in its place.
    internal static class Bin
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int StrCmpLogicalW(string a, string b);

        // names in the order Explorer shows them ("photo 2" before "photo 10")
        public static int Natural(string a, string b)
        {
            try { return StrCmpLogicalW(a ?? "", b ?? ""); }
            catch { return string.Compare(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string root, ref SHQUERYRBINFO info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, int size);

        // How many things are in the Recycle Bin of the drive of this path; -1 = it cannot be told.
        public static long Count(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBinW(root, ref info) == 0 ? info.i64NumItems : -1;
            }
            catch { return -1; }
        }

        // "" = the Recycle Bin of the drive of this path can take a file of that many bytes; else why not, in plain words.
        // Windows destroys a file (or asks to) when its drive has no bin, when the bin is switched off, or when the file is
        // bigger than the bin: SAVE must know that BEFORE it lets go of the original. Only READS the bin's settings.
        public static string Room(string path, long bytes)
        {
            string fits = PathFits(path);
            if (fits.Length > 0) return fits;
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
                if (root.StartsWith(@"\\")) return Decide(false, false, 0, 0, 0, bytes);
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed) return Decide(false, false, 0, 0, 0, bytes);
                bool known = false;
                int nuke = 0;
                long maxMB = 0;
                var name = new StringBuilder(80);
                if (GetVolumeNameForVolumeMountPointW(root, name, name.Capacity))
                {
                    string v = name.ToString();
                    int a = v.IndexOf('{'), b = v.IndexOf('}');
                    if (a >= 0 && b > a)
                        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + v.Substring(a, b - a + 1), false))
                            if (k != null)
                            {
                                known = true;
                                nuke = Convert.ToInt32(k.GetValue("NukeOnDelete", 0));
                                maxMB = Convert.ToInt64(k.GetValue("MaxCapacity", 0));
                            }
                }
                return Decide(true, known, nuke, maxMB, drive.TotalSize, bytes);
            }
            catch { return Lang.K("the Recycle Bin of this drive could not be checked"); }
        }

        // The Recycle Bin works with paths of at most 259 letters (Windows' old limit, 260 with the end mark): a longer
        // one is destroyed instead of recycled (seen by the real-use test, 2 of 2). "" = the path is short enough.
        public const int MaxBinPath = 259;
        public static string PathFits(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { return Lang.K("the path of this file is too long for the Recycle Bin"); }
            if (full.StartsWith(@"\\?\")) full = full.Substring(4);
            return full.Length > MaxBinPath ? Lang.K("the path of this file is too long for the Recycle Bin") : "";
        }

        // The rule itself, apart from Windows (so it can be tested with made-up numbers). hasBin = a fixed drive;
        // known = the bin's settings were found (else Windows' default: about 5% of the drive).
        public static string Decide(bool hasBin, bool known, int nukeOnDelete, long maxMB, long driveBytes, long fileBytes)
        {
            if (!hasBin) return Lang.K("this drive has no Recycle Bin");
            if (known && nukeOnDelete == 1) return Lang.K("the Recycle Bin is switched off for this drive");
            long room = known && maxMB > 0 ? maxMB * 1024 * 1024 : driveBytes / 20;
            if (fileBytes > room) return Lang.K("the original is too big for this drive's Recycle Bin");
            return "";
        }

        // Takes back out of the Recycle Bin exactly the file that was just sent there: the one that was at this place, of
        // this size, sent at or after 'since' (UTC). Never an older one of the same name. Reads the bin's "$I" notes of the
        // user (8: size, 16: when, then the place it came from); true = it is back where it was.
        public static bool TakeBack(string original, DateTime since, long size)
        {
            try
            {
                original = Path.GetFullPath(original);
                if (File.Exists(original)) return false;
                string best = Note(original, since, size);
                if (best == null) return false;
                string kept = Path.Combine(Path.GetDirectoryName(best), "$R" + Path.GetFileName(best).Substring(2));
                if (!File.Exists(kept) || new FileInfo(kept).Length != size) return false;
                File.Move(kept, original);
                try { File.Delete(best); } catch { }
                return true;
            }
            catch { }
            return false;
        }

        // Is this file (sent at or after 'since', of this size) in the Recycle Bin? Judged by the bin's own note for it
        // ("$I"), never by how many things the bin holds (a full bin drops old things to take a new one).
        public static bool InBin(string original, DateTime since, long size)
        {
            try
            {
                string note = Note(Path.GetFullPath(original), since, size);
                return note != null && File.Exists(Path.Combine(Path.GetDirectoryName(note), "$R" + Path.GetFileName(note).Substring(2)));
            }
            catch { return false; }
        }

        // the bin's note ("$I...") for exactly this file: the newest one of that place and size sent since 'since'
        static string Note(string original, DateTime since, long size)
        {
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                string dir = Path.Combine(Path.GetPathRoot(original), "$Recycle.Bin", sid);
                string best = null;
                long bestWhen = 0;
                long from = since.AddSeconds(-2).ToFileTimeUtc();
                foreach (string note in Directory.GetFiles(dir, "$I*"))
                {
                    byte[] b = File.ReadAllBytes(note);
                    if (b.Length < 28) continue;
                    long version = BitConverter.ToInt64(b, 0), bytes = BitConverter.ToInt64(b, 8), when = BitConverter.ToInt64(b, 16);
                    string was = version == 2 ? Encoding.Unicode.GetString(b, 28, Math.Min(b.Length - 28, BitConverter.ToInt32(b, 24) * 2))
                                              : Encoding.Unicode.GetString(b, 24, Math.Min(b.Length - 24, 520));
                    int nul = was.IndexOf('\0');
                    if (nul >= 0) was = was.Substring(0, nul);
                    if (!string.Equals(was, original, StringComparison.OrdinalIgnoreCase) || bytes != size || when < from) continue;
                    if (best == null || when > bestWhen) { best = note; bestWhen = when; }
                }
                return best;
            }
        }

        // Sends ONE file to the Recycle Bin, as Explorer does, without a window. When Windows cannot recycle it (a drive
        // without a bin, a file too big for it), Windows itself asks whether it may be destroyed: Cutter never answers that.
        // "" = done, else a short reason ("cancelled" = the answer was no). Call it from the window's own thread.
        // quiet = no question at all: ONLY for the self-test, on its own throwaway file.
        public static string Send(string path, IntPtr owner, bool quiet = false)
        {
            try
            {
                const uint FO_DELETE = 3;
                const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
                ushort flags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI;
                if (!quiet) flags |= FOF_WANTNUKEWARNING;
                var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = flags };
                int code = SHFileOperationW(ref op);
                if (op.fAnyOperationsAborted) return Lang.K("cancelled");
                return code == 0 ? "" : code == 32 || code == 1223 ? Lang.K("it is in use") : "Windows refused, code " + code;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
