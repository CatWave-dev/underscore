using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sizer
{
    internal static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY inBuffer,
            int inSize, out DEVICE_SEEK_PENALTY_DESCRIPTOR outBuffer, int outSize, out int returned, IntPtr overlapped);

        [StructLayout(LayoutKind.Sequential)]
        struct STORAGE_PROPERTY_QUERY
        {
            public int PropertyId;
            public int QueryType;
            public byte Additional;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVICE_SEEK_PENALTY_DESCRIPTOR
        {
            public int Version;
            public int Size;
            [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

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

        // Sends a file or folder to the Recycle Bin, exactly as Explorer does. Windows shows its own progress window,
        // and asks by itself if the thing cannot be recycled (too big for the bin): Sizer never answers that for you.
        // Returns "" when Windows reports success, else a short reason. Call it from an STA thread.
        // quiet = no window and no question at all: ONLY for the self-test, on its own throwaway folder.
        public static string Recycle(string path, IntPtr owner, bool quiet)
        {
            try
            {
                const uint FO_DELETE = 3;
                const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
                ushort flags = FOF_ALLOWUNDO | FOF_WANTNUKEWARNING;
                if (quiet) flags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI;
                var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = flags };
                int code = SHFileOperationW(ref op);
                if (op.fAnyOperationsAborted) return Lang.T("stopped");
                return code == 0 ? "" : Lang.F("Windows refused (code {0})", code);
            }
            catch (Exception ex) { return Lang.F("Windows could not start it: {0}", ex.Message); }
        }

        // Deletes a file or a whole folder at once, NOT through the Recycle Bin: it cannot be brought back.
        // Only ever called after the window asked and got a clear yes for exactly this path.
        // A link (junction, symbolic link) found inside is removed as a link: what it points to is never entered and
        // never touched. Each folder is held open (a handle that does not let anyone rename, delete or swap it) while
        // its contents are listed and removed, so it cannot be replaced by a link half-way.
        // scanUtc: anything inside written or made after the scan is KEPT (and reported as still there).
        // Returns "" when nothing is left, else what is still there and why.
        public static string Erase(string path, DateTime scanUtc)
        {
            string p = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
            var st = new EraseState { ScanUtc = scanUtc };
            NothingWent = false;
            EraseOne(p, st, true);
            if (st.Left == 0) return "";
            // nothing at all went: say so, not "part of it". The window decides by NothingWent, never by the words.
            if (st.Removed == 0) { NothingWent = true; return Lang.F("could not delete it: {0}", st.First); }
            return Lang.N(st.Left, "{0} thing is still there: {1}", "{0} things are still there: {1}", Lang.Count(st.Left), st.First);
        }

        // set by Erase on the thread that called it: true when it left everything as it was (nothing deleted at all)
        [ThreadStatic] public static bool NothingWent;

        public static string Erase(string path) { return Erase(path, DateTime.MaxValue); }

        // the self-test's way into the moment between "this folder is checked" and "its contents are listed"
        internal static Action<string> eraseHook;

        sealed class EraseState { public DateTime ScanUtc; public int Left, Removed; public string First = ""; }

        static void Keep(EraseState st, string p, string why)
        {
            st.Left++;
            if (st.First.Length == 0) st.First = Path.GetFileName(p) + " (" + why + ")";
        }

        static void EraseOne(string p, EraseState st, bool top)
        {
            FileAttributes a;
            DateTime written, made;
            try
            {
                var fi = new FileInfo(p);
                a = fi.Attributes;
                if ((int)a == -1) return;                              // not there (any more): nothing to do
                written = fi.LastWriteTimeUtc; made = fi.CreationTimeUtc;
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) { Keep(st, p, Plain(ex)); return; }
            bool dir = (a & FileAttributes.Directory) != 0, link = (a & FileAttributes.ReparsePoint) != 0;
            // something saved or made after the scan is not what he said yes to. A folder's own write date changes
            // when we delete inside it, so for a folder only the date it was made counts.
            if (made > st.ScanUtc || (!dir && written > st.ScanUtc) || (dir && link && written > st.ScanUtc))
            { Keep(st, p, Lang.T("it changed after the scan")); return; }
            bool unmarked = false;                                       // the read-only mark was taken off: put it back if it stays
            try
            {
                if ((a & FileAttributes.ReadOnly) != 0) { File.SetAttributes(p, a & ~FileAttributes.ReadOnly); unmarked = true; }
                if (dir && !link)
                {
                    int before = st.Left;
                    bool emptied;
                    string why;
                    using (SafeFileHandle h = HoldFolder(p, out why))
                    {
                        if (h == null) { Keep(st, p, why); Remark(p, a, unmarked); return; }
                        if (eraseHook != null) eraseHook(p);
                        foreach (string child in Directory.GetFileSystemEntries(p)) EraseOne(child, st, false);
                        emptied = st.Left == before;
                    }
                    if (emptied) { Directory.Delete(p, false); st.Removed++; }      // empty now; if something inside stayed, the folder stays too and is not counted again
                    else Remark(p, a, unmarked);
                }
                else if (dir) { Directory.Delete(p, false); st.Removed++; }          // a link to a folder: the link only
                else { File.Delete(p); st.Removed++; }
            }
            catch (Exception ex) { Keep(st, p, Plain(ex)); Remark(p, a, unmarked); }
        }

        // a delete that failed leaves the thing exactly as it was: its read-only mark goes back on
        static void Remark(string p, FileAttributes a, bool unmarked)
        {
            if (!unmarked) return;
            try { if ((int)File.GetAttributes(p) != -1) File.SetAttributes(p, a); } catch { }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetCompressedFileSizeW(string name, out uint high);

        // A file's other names (hard links: deleting one name frees nothing) and its real size on the disk (sparse or
        // compressed files take less than their length). links = 0 when it cannot be told.
        public static void FileFacts(string path, out int links, out long onDisk)
        {
            links = 0; onDisk = -1;
            try
            {
                string p = Scanner.Exact(path);
                using (SafeFileHandle h = CreateFileW(p, 0x80, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
                {
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!h.IsInvalid && GetFileInformationByHandle(h, out info)) links = (int)info.Links;
                }
                uint high;
                uint low = GetCompressedFileSizeW(p, out high);
                if (low != 0xFFFFFFFF || Marshal.GetLastWin32Error() == 0) onDisk = ((long)high << 32) | low;
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

        // Opens a folder ITSELF (a link is not followed), so that nobody can rename, delete or replace it while the
        // handle is open (no FILE_SHARE_DELETE; list access, so the sharing rules apply). Checked on the handle: a real
        // folder, not a link, and the path we are about to list leads to THIS folder: compared by the folder's identity
        // (drive serial + file number), not by how the path is spelled, so a scan through a subst drive, a short 8.3
        // name or a drive mounted on a folder still works. null = refuse, with the true reason in 'why'.
        static SafeFileHandle HoldFolder(string p, out string why)
        {
            const uint FILE_LIST_DIRECTORY = 0x1, FILE_READ_ATTRIBUTES = 0x80, SHARE_READ_WRITE = 0x3, SHARE_ALL = 0x7, OPEN_EXISTING = 3;
            const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
            why = "";
            SafeFileHandle h = CreateFileW(p, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES, SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                why = err == 32 ? Lang.T("another program has it open: close it, then try again")
                    : err == 5 ? Lang.T("Windows refuses: it is protected")
                    : Lang.F("Windows could not open it (error {0})", err);
                return null;
            }
            BY_HANDLE_FILE_INFORMATION held;
            if (!GetFileInformationByHandle(h, out held)) { h.Dispose(); why = Lang.T("Windows could not read it"); return null; }
            if ((held.Attributes & (uint)FileAttributes.Directory) == 0 || (held.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            { h.Dispose(); why = Lang.T("it was swapped for a link while it was being deleted"); return null; }
            // the path, as the listing will follow it (links on the way included), must lead to the very folder we hold
            using (SafeFileHandle again = CreateFileW(p, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                BY_HANDLE_FILE_INFORMATION seen;
                if (again.IsInvalid || !GetFileInformationByHandle(again, out seen)
                    || seen.Volume != held.Volume || seen.IndexHigh != held.IndexHigh || seen.IndexLow != held.IndexLow)
                { h.Dispose(); why = Lang.T("it was moved or replaced while it was being deleted"); return null; }
            }
            return h;
        }

        static string PathOf(SafeFileHandle h, uint flags)
        {
            var buf = new char[1024];
            uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, flags);
            if (n > buf.Length) { buf = new char[n + 1]; n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, flags); }
            if (n == 0 || n > buf.Length) return null;
            string s = new string(buf, 0, (int)n);
            if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + s.Substring(8);
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal) && flags == 0) return s.Substring(4);
            return s;
        }

        static string Plain(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return Lang.T("Windows refuses: it is protected, or open in another program");
            if (ex is IOException) return Lang.T("it is open in another program");
            return Lang.F("Windows refused: {0}", ex.Message);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string rootPath, ref SHQUERYRBINFO info);

        // Does this drive have a Recycle Bin Windows can use? ("F:\")
        public static bool HasRecycleBin(string root)
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBinW(root, ref info) == 0;
            }
            catch { return false; }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        // the Downloads folder as Windows knows it (it can be moved away from the profile). "" = could not tell.
        public static string Downloads()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) != 0) return "";
                return (Marshal.PtrToStringUni(p) ?? "").TrimEnd('\\');
            }
            catch { return ""; }
            finally { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
        }

        // how many things are in this drive's Recycle Bin right now (-1 = cannot tell)
        public static long BinItems(string root)
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBinW(root, ref info) == 0 ? info.i64NumItems : -1;
            }
            catch { return -1; }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] name, uint size);

        // The bin's own settings for this drive, read (never written) from where Explorer keeps them.
        // off = "don't move files to the Recycle Bin"; capacity in bytes. Without a setting: Windows' default, about 5 % of the drive.
        public static void BinSettings(string root, out bool off, out long capacity)
        {
            off = false;
            capacity = -1;
            try
            {
                long total = new DriveInfo(root).TotalSize;
                capacity = total / 20;
                var buf = new char[64];
                if (!GetVolumeNameForVolumeMountPointW(root.EndsWith("\\") ? root : root + "\\", buf, (uint)buf.Length)) return;
                string vol = new string(buf).TrimEnd('\0');                     // \\?\Volume{guid}\
                int a = vol.IndexOf('{'), b = vol.IndexOf('}');
                if (a < 0 || b < a) return;
                string guid = vol.Substring(a, b - a + 1);
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + guid, false))
                {
                    if (key == null) return;
                    object nuke = key.GetValue("NukeOnDelete"), max = key.GetValue("MaxCapacity");
                    if (nuke is int n && n == 1) off = true;
                    if (max is int m && m > 0) capacity = (long)m << 20;
                }
            }
            catch { }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FlashWindowEx(ref FlashInfo info);

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags; public uint Count; public uint Timeout; }

        // a scan ended while the window was behind another: its taskbar button blinks until it is looked at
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

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public uint Size; public Rect32 Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        // a window place remembered from an earlier run is used again only if it still fits one screen (as Finder).
        // In screen pixels; a few pixels of slack for the invisible borders Windows puts around a window.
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

        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        // a few words for whoever started us from a console (the program itself has no console window)
        public static void TellConsole(string text)
        {
            try
            {
                if (!AttachConsole(-1)) return;                                // ATTACH_PARENT_PROCESS
                using (var err = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true }) err.WriteLine(Environment.NewLine + text);
            }
            catch { }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] buffer, uint size, uint flags);

        // Where a path really leads, every link on the way resolved ("F:\real\folder"). null = it cannot be opened.
        public static string FinalPath(string path)
        {
            try
            {
                string p = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
                using (SafeFileHandle h = CreateFileW(p, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    foreach (uint flags in new uint[] { 0, 1 })          // drive letter form, else the volume GUID form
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

        // true = hard drive (seeks are slow), false = SSD, null = could not tell
        public static bool? HasSeekPenalty(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                string volume = @"\\.\" + root.TrimEnd('\\');
                using (SafeFileHandle h = CreateFileW(volume, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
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
            catch
            {
                return null;
            }
        }
    }
}
