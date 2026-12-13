using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Renamer
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // ---- the rename itself. Windows does it in one step and REFUSES when the new name is taken: no flag here
        // ---- allows replacing anything, and none allows a copy to another drive.

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
        static extern bool MoveFileEx(string from, string to, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributes(string path);

        // long paths and names Windows would otherwise "tidy" (a dot or a space at the end) are handed over as they are
        public static string Long(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        public static bool Exists(string path)
        {
            return GetFileAttributes(Long(path)) != 0xFFFFFFFF;
        }

        public static bool IsFolder(string path)
        {
            uint a = GetFileAttributes(Long(path));
            return a != 0xFFFFFFFF && (a & 0x10) != 0;
        }

        // true = renamed. taken = the new name is held by something (nothing was touched).
        public static bool Rename(string from, string to, out string why, out bool taken)
        {
            int code;
            return Rename(from, to, out why, out taken, out code);
        }

        // code: Windows' own error number (0 = renamed); why: the same in plain words, in the window's language
        public static bool Rename(string from, string to, out string why, out bool taken, out int code)
        {
            why = "";
            taken = false;
            code = 0;
            if (MoveFileEx(Long(from), Long(to), 0)) return true;
            int e = Marshal.GetLastWin32Error();
            code = e;
            taken = e == 183 || e == 80;
            switch (e)
            {
                case 2: case 3: why = Lang.T("it is no longer there"); break;
                case 5: why = Lang.T("Windows refuses: it is protected, or open in another program"); break;
                case 32: case 33: why = Lang.T("it is open in another program"); break;
                case 80: case 183: why = Lang.T("this name is already taken in its folder"); break;
                case 123: why = Lang.T("Windows does not accept this name"); break;
                case 206: why = Lang.T("the name or the path is too long for Windows"); break;
                case 19: why = Lang.T("the disk is write-protected"); break;
                default: why = Lang.F("Windows refused it ({0}): try again, or rename it in Explorer", new Win32Exception(e).Message.TrimEnd('.')); break;
            }
            return false;
        }

        // ---- which file a name stands for: the volume serial and the file index, in hex ("" = cannot tell).
        // ---- Read with attributes-only access and every sharing allowed, so a file open in another program still answers.

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        struct ByHandleInfo
        {
            public uint Attributes, Made1, Made2, Seen1, Seen2, Written1, Written2, Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(IntPtr handle, out ByHandleInfo info);

        public static string FileId(string path)
        {
            try
            {
                // FILE_READ_ATTRIBUTES, share read | write | delete, OPEN_EXISTING, BACKUP_SEMANTICS (folders) | OPEN_REPARSE_POINT (the link itself)
                IntPtr h = CreateFile(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
                if (h == new IntPtr(-1) || h == IntPtr.Zero) return "";
                try
                {
                    ByHandleInfo i;
                    if (!GetFileInformationByHandle(h, out i)) return "";
                    return i.Serial.ToString("X8") + i.IndexHigh.ToString("X8") + i.IndexLow.ToString("X8");
                }
                finally { CloseHandle(h); }
            }
            catch { return ""; }
        }

        // ---- 8.3 short names (PHOTO~1.JPG) turned into the real names; the path as it was when that is not possible

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetLongPathNameW")]
        static extern uint GetLongPathName(string shortPath, System.Text.StringBuilder buffer, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetShortPathNameW")]
        static extern uint GetShortPathName(string longPath, System.Text.StringBuilder buffer, uint size);

        static string Unlong(string p)
        {
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + p.Substring(8);
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p.Substring(4);
            return p;
        }

        public static string LongName(string path)
        {
            try
            {
                string l = Long(path);
                var b = new System.Text.StringBuilder(1024);
                uint n = GetLongPathName(l, b, (uint)b.Capacity);
                if (n >= b.Capacity) { b = new System.Text.StringBuilder((int)n + 2); n = GetLongPathName(l, b, (uint)b.Capacity); }
                if (n == 0 || n >= b.Capacity) return path;
                return Unlong(b.ToString());
            }
            catch { return path; }
        }

        // for the tests: the short name Windows keeps for a path (the path itself when it keeps none)
        public static string ShortName(string path)
        {
            try
            {
                string l = Long(path);
                var b = new System.Text.StringBuilder(1024);
                uint n = GetShortPathName(l, b, (uint)b.Capacity);
                if (n == 0 || n >= b.Capacity) return path;
                return Unlong(b.ToString());
            }
            catch { return path; }
        }

        // ---- the taskbar button blinks until the window comes to the front (FLASHW_ALL | FLASHW_TIMERNOFG)

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }
        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FlashInfo info);

        public static void FlashUntilFront(IntPtr hwnd)
        {
            try
            {
                var f = new FlashInfo { Hwnd = hwnd, Flags = 3 | 12, Count = uint.MaxValue, Timeout = 0 };
                f.Size = (uint)Marshal.SizeOf<FlashInfo>();
                FlashWindowEx(ref f);
            }
            catch { }
        }

        // ---- a window that never comes to the front and is not in alt+tab (the tests' off-screen window)

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        public static void NeverActive(IntPtr hwnd)
        {
            try
            {
                long ex = GetWindowLongPtr(hwnd, -20).ToInt64();                       // GWL_EXSTYLE
                SetWindowLongPtr(hwnd, -20, new IntPtr(ex | 0x08000000L | 0x80L));     // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            }
            catch { }
        }

        // the order Explorer shows names in: "file 2" before "file 10"
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);

        // ---- a window place remembered from an earlier run: used again only if it still fits one screen

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public uint Size; public Rect32 Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        // the usable part (no taskbar) of the screen a window is on, in pixels (empty when it cannot be told)
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        public static System.Windows.Rect WorkArea(IntPtr hwnd)
        {
            try
            {
                IntPtr mon = MonitorFromWindow(hwnd, 2);         // MONITOR_DEFAULTTONEAREST
                var mi = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return System.Windows.Rect.Empty;
                return new System.Windows.Rect(mi.Work.Left, mi.Work.Top, mi.Work.Right - mi.Work.Left, mi.Work.Bottom - mi.Work.Top);
            }
            catch { return System.Windows.Rect.Empty; }
        }

        public static bool FitsAScreen(int left, int top, int right, int bottom)
        {
            try
            {
                if (right - left < 100 || bottom - top < 100) return false;
                var r = new Rect32 { Left = left, Top = top, Right = right, Bottom = bottom };
                IntPtr mon = MonitorFromRect(ref r, 0);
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
                if (!AttachConsole(-1)) return;
                using (var err = new System.IO.StreamWriter(Console.OpenStandardError()) { AutoFlush = true }) err.WriteLine(Environment.NewLine + text);
            }
            catch { }
        }
    }
}
