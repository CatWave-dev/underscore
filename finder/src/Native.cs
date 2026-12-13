using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Finder
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }
        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FlashInfo info);

        // a long job ended while the window was behind another: its taskbar button blinks until it is looked at
        public static void FlashUntilFront(IntPtr hwnd)
        {
            try
            {
                var f = new FlashInfo { Hwnd = hwnd, Flags = 3 | 12, Count = uint.MaxValue, Timeout = 0 };          // FLASHW_ALL | FLASHW_TIMERNOFG
                f.Size = (uint)Marshal.SizeOf<FlashInfo>();
                FlashWindowEx(ref f);
            }
            catch { }
        }

        // ---- a window place remembered from an earlier run: used again only if it still fits one screen

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public uint Size; public Rect32 Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        // in screen pixels; a few pixels of slack for the invisible borders Windows puts around a window
        public static bool FitsAScreen(int left, int top, int right, int bottom)
        {
            try
            {
                if (right - left < 100 || bottom - top < 100) return false;
                var r = new Rect32 { Left = left, Top = top, Right = right, Bottom = bottom };
                IntPtr mon = MonitorFromRect(ref r, 0);                       // MONITOR_DEFAULTTONULL
                if (mon == IntPtr.Zero) return false;
                var mi = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(mon, ref mi)) return false;
                const int slack = 12;
                return left >= mi.Work.Left - slack && top >= mi.Work.Top - slack && right <= mi.Work.Right + slack && bottom <= mi.Work.Bottom + slack;
            }
            catch { return false; }
        }

        // ---- a few words for whoever started us from a console (the program itself has no console window)

        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        public static void TellConsole(string text)
        {
            try
            {
                if (!AttachConsole(-1)) return;                                // ATTACH_PARENT_PROCESS
                using (var err = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true }) err.WriteLine(Environment.NewLine + text);
            }
            catch { }
        }

        // ---- hard drive or SSD (a hard drive is read with fewer workers: its head cannot be in two places)

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY inBuffer, int inSize,
            out DEVICE_SEEK_PENALTY_DESCRIPTOR outBuffer, int outSize, out int returned, IntPtr overlapped);

        [StructLayout(LayoutKind.Sequential)]
        struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public byte Additional; }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVICE_SEEK_PENALTY_DESCRIPTOR { public int Version; public int Size; [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty; }

        // true = hard drive, false = SSD, null = could not tell
        public static bool? HasSeekPenalty(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                using (SafeFileHandle h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    var query = new STORAGE_PROPERTY_QUERY { PropertyId = 7, QueryType = 0 };
                    DEVICE_SEEK_PENALTY_DESCRIPTOR answer;
                    int returned;
                    if (!DeviceIoControl(h, 0x002D1400, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(), out answer,
                            Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out returned, IntPtr.Zero))
                        return null;
                    return answer.IncursSeekPenalty;
                }
            }
            catch { return null; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, int inSize, byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

        // which physical disk a drive letter lives on (two partitions of one hard disk must not be read at once); -1 = unknown
        public static int DiskNumber(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return -1;
                using (SafeFileHandle h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return -1;
                    var buf = new byte[256];
                    int returned;
                    if (!DeviceIoControl(h, 0x00560000, IntPtr.Zero, 0, buf, buf.Length, out returned, IntPtr.Zero)) return -1;    // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS
                    if (BitConverter.ToInt32(buf, 0) < 1) return -1;
                    return BitConverter.ToInt32(buf, 8);
                }
            }
            catch { return -1; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformationW(string root, IntPtr name, int nameSize, out uint serial, out uint maxLen, out uint flags, IntPtr fs, int fsSize);

        // the drive's serial number: a saved reading of D:\ is not used for another disk that got the letter D:; 0 = unknown
        public static uint VolumeSerial(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return 0;
                if (!root.EndsWith("\\", StringComparison.Ordinal)) root += "\\";
                uint serial, maxLen, flags;
                return GetVolumeInformationW(root, IntPtr.Zero, 0, out serial, out maxLen, out flags, IntPtr.Zero, 0) ? serial : 0;
            }
            catch { return 0; }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]      // FILETIME is two DWORDs: no 8-byte alignment
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

        // who a file really is (the same physical file reached under two names has the same identity), its size and its
        // changed time (UTC), from an open handle. false = Windows did not say.
        public static bool FileIdentity(SafeFileHandle h, out uint volume, out ulong index, out long size, out DateTime writeUtc)
        {
            volume = 0; index = 0; size = 0; writeUtc = DateTime.MinValue;
            BY_HANDLE_FILE_INFORMATION i;
            if (!GetFileInformationByHandle(h, out i)) return false;
            // the volume is named by its own id (\\?\Volume{guid}) AND its serial: a cloned drive keeps the serial and the
            // file numbers, so the serial alone made a copy on the clone "the same file" (round 3). No id = not known:
            // false (a guess here could make one file look like two, and the copy that stays could be the one deleted)
            uint key = VolumeKey(h, i.VolumeSerial);
            if (key == 0) return false;
            volume = key;
            index = ((ulong)i.IndexHigh << 32) | i.IndexLow;
            size = ((long)i.SizeHigh << 32) | i.SizeLow;
            writeUtc = DateTime.FromFileTimeUtc(i.LastWriteTime);
            return true;
        }

        // a Windows error in plain words first (round 3, F5: a raw error text is never shown alone); Windows' own words
        // only after it, in brackets
        public static string PlainError(Exception ex)
        {
            if (ex == null) return Lang.T("something went wrong");
            string plain;
            int code = ex.HResult & 0xFFFF;
            if (ex is UnauthorizedAccessException) plain = Lang.T("Windows did not allow it");
            else if (ex is FileNotFoundException || ex is DirectoryNotFoundException) plain = Lang.T("it is not there any more");
            else if (ex is PathTooLongException) plain = Lang.T("the path is too long");
            else if (ex is IOException && (code == 32 || code == 33)) plain = Lang.T("another program is using it");
            else if (ex is System.ComponentModel.Win32Exception w && w.NativeErrorCode == 1223) plain = Lang.T("it was cancelled");
            else if (ex is System.ComponentModel.Win32Exception w2 && w2.NativeErrorCode == 2) plain = Lang.T("Windows could not find it");
            else plain = Lang.T("Windows refused");
            string raw = (ex.Message ?? "").Trim().TrimEnd('.');
            return raw.Length > 0 && raw.Length <= 80 ? plain + " (" + raw + ")" : plain;
        }

        // "online only" (OneDrive and the like): offline 0x1000, recall on open 0x40000, recall on data access 0x400000.
        // Reading such a file downloads it, so it is never read unasked (F9). The attributes come from the name (no opening).
        public const int CloudBits = 0x1000 | 0x40000 | 0x400000;
        internal static Func<string, int> AttributesOf = path =>
        {
            var d = new WIN32_FILE_ATTRIBUTE_DATA();
            return GetFileAttributesExW(Store.Long(path), 0, ref d) ? (int)d.Attributes : -1;
        };
        public static bool InCloud(string path)
        {
            int a;
            try { a = AttributesOf(path); } catch { return false; }
            return a != -1 && (a & CloudBits) != 0;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct WIN32_FILE_ATTRIBUTE_DATA { public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetFileAttributesExW(string name, int level, ref WIN32_FILE_ATTRIBUTE_DATA data);

        // FNV-1a over the volume's own id and its serial; 0 = the id could not be read (a network place, for one)
        internal static Func<SafeFileHandle, string> VolumeIdOf = h =>
        {
            var buf = new char[512];
            uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 1);           // VOLUME_NAME_GUID
            if (n > buf.Length) { buf = new char[n + 1]; n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 1); }
            if (n == 0 || n > buf.Length) return null;
            string p = new string(buf, 0, (int)n);
            int end = p.IndexOf('}');
            return p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) && end > 0 ? p.Substring(0, end + 1).ToLowerInvariant() : null;
        };

        static uint VolumeKey(SafeFileHandle h, uint serial)
        {
            string id;
            try { id = VolumeIdOf(h); } catch { id = null; }
            if (string.IsNullOrEmpty(id)) return 0;
            uint x = 2166136261;
            foreach (char ch in id + "|" + serial.ToString("x8")) { x ^= ch; x *= 16777619; }
            return x == 0 ? 1u : x;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_BASIC_INFO { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes, Pad; }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FILE_BASIC_INFO info, int size);

        // the same, plus the NTFS change time: a program can put the "changed" date back after writing (VeraCrypt does by
        // default, tag editors can), but this one moves with every write. 0 = Windows did not say (then nothing is trusted)
        public static bool FileIdentity(SafeFileHandle h, out uint volume, out ulong index, out long size, out DateTime writeUtc, out long changeTicks)
        {
            changeTicks = 0;
            if (!FileIdentity(h, out volume, out index, out size, out writeUtc)) return false;
            try
            {
                FILE_BASIC_INFO b;
                if (GetFileInformationByHandleEx(h, 0, out b, Marshal.SizeOf<FILE_BASIC_INFO>())) changeTicks = b.ChangeTime;      // FileBasicInfo
            }
            catch { }
            return true;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref FILE_BASIC_INFO info, int size);

        // the tests only: put back a file's "changed" date AND its NTFS change time after its content was changed (what a
        // tool can do on purpose), to prove that "delete for good" does not trust them
        public static bool SetBothTimes(string path, long writeFileTime, long changeFileTime)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    var b = new FILE_BASIC_INFO { LastWriteTime = writeFileTime, ChangeTime = changeFileTime };
                    return SetFileInformationByHandle(fs.SafeFileHandle, 0, ref b, Marshal.SizeOf<FILE_BASIC_INFO>());
                }
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

        // the self-test only: a second name for one file, in its own test folder
        public static bool HardLink(string link, string existing) { try { return CreateHardLinkW(link, existing, IntPtr.Zero); } catch { return false; } }

        // ---- deleting copies in the duplicates view (the one place the Finder changes something, on his click)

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

        public const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
        // To the Recycle Bin: undo allowed, no "are you sure", no progress window, no error window. WANTNUKEWARNING stays as
        // the last guard: if Windows ever had to destroy instead of recycle, it would ask rather than do it silently. The
        // Finder refuses beforehand everything the bin cannot take (DupDelete.WhyNotPlace / BinTakes), so it never comes to that.
        public const ushort RecycleFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING;

        // One file to the Recycle Bin, exactly as Explorer does it ("" = done). One file per call, never a list.
        public static string Recycle(string path, IntPtr owner)
        {
            try
            {
                const uint FO_DELETE = 3;
                var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = RecycleFlags };
                int code = SHFileOperationW(ref op);
                if (op.fAnyOperationsAborted) return Lang.T("stopped");
                return code == 0 ? "" : Lang.F("Windows refused (code {0})", code);
            }
            catch (Exception ex) { return PlainError(ex); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string rootPath, ref SHQUERYRBINFO info);

        public static bool HasRecycleBin(string root)
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBinW(root, ref info) == 0;
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, int size);

        // Would the bin of this drive take a file of this size, or would Windows destroy it ("" = it takes it)? Read from
        // the bin's own settings (HKCU ...\BitBucket\Volume\{id}: NukeOnDelete, MaxCapacity in MB).
        public static string BinRefuses(string root, long size)
        {
            try
            {
                var buf = new char[64];
                if (!GetVolumeNameForVolumeMountPointW(root.EndsWith("\\", StringComparison.Ordinal) ? root : root + "\\", buf, buf.Length)) return "";
                string vol = new string(buf).TrimEnd('\0');
                int a = vol.IndexOf('{'), b = vol.IndexOf('}');
                if (a < 0 || b < a) return "";
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + vol.Substring(a, b - a + 1)))
                {
                    if (k == null) return "";
                    if (k.GetValue("NukeOnDelete") is int nuke && nuke != 0) return Lang.T("that drive's Recycle Bin is set to delete at once");
                    if (k.GetValue("MaxCapacity") is int mb && mb > 0 && size > (long)mb * 1024 * 1024) return Lang.T("it is bigger than that drive's Recycle Bin");
                }
                return "";
            }
            catch { return ""; }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] buffer, uint size, uint flags);

        // where a path really leads, every link on the way resolved; null = it cannot be opened
        public static string FinalPath(string path)
        {
            try
            {
                string p = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
                using (SafeFileHandle h = CreateFileW(p, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    foreach (uint flags in new uint[] { 0, 1 })
                    {
                        var buf = new char[1024];
                        uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, flags);
                        if (n > buf.Length) { buf = new char[n + 1]; n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, flags); }
                        if (n == 0 || n > buf.Length) continue;
                        string s = new string(buf, 0, (int)n);
                        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s.Substring(8);
                        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal) && flags == 0) s = s.Substring(4);
                        if (s.Length > 3) s = s.TrimEnd('\\');
                        return s;
                    }
                    return null;
                }
            }
            catch { return null; }
        }

        // ---- "show in its folder": Explorer opens the folder with the things selected

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr ILCreateFromPathW(string path);
        [DllImport("shell32.dll")]
        static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")]
        static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] items, uint flags);

        public static void ShowInFolder(IList<string> paths)
        {
            foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(p) ?? p, StringComparer.OrdinalIgnoreCase).Take(8))
            {
                IntPtr folder = IntPtr.Zero;
                var items = new List<IntPtr>();
                bool ok = false;
                try
                {
                    folder = ILCreateFromPathW(group.Key);
                    foreach (string p in group) { IntPtr i = ILCreateFromPathW(p); if (i != IntPtr.Zero) items.Add(i); }
                    if (folder != IntPtr.Zero && items.Count > 0) ok = SHOpenFolderAndSelectItems(folder, (uint)items.Count, items.ToArray(), 0) == 0;
                }
                catch { }
                finally
                {
                    foreach (IntPtr i in items) ILFree(i);
                    if (folder != IntPtr.Zero) ILFree(folder);
                }
                if (!ok)
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + group.First() + "\"") { UseShellExecute = false }); } catch { }
                }
            }
        }
    }
}
