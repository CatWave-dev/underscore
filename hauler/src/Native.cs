using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Hauler
{
    // The few Windows calls the engine needs.
    internal static class Native
    {
        public const uint COPY_FILE_FAIL_IF_EXISTS = 0x1;
        public const uint COPY_FILE_NO_BUFFERING = 0x1000;
        public const uint PROGRESS_CONTINUE = 0;
        public const uint PROGRESS_CANCEL = 1;
        public const uint MOVEFILE_REPLACE_EXISTING = 0x1;

        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_NOT_SAME_DEVICE = 17;
        public const int ERROR_HANDLE_DISK_FULL = 39;
        public const int ERROR_FILE_EXISTS = 80;
        public const int ERROR_DISK_FULL = 112;
        public const int ERROR_ALREADY_EXISTS = 183;

        public delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize,
            long streamBytesTransferred, uint streamNumber, uint callbackReason, IntPtr hSourceFile,
            IntPtr hDestinationFile, IntPtr lpData);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CopyFileExW(string existingFileName, string newFileName,
            CopyProgressRoutine progressRoutine, IntPtr data, ref int cancel, uint copyFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveFileExW(string existingFileName, string newFileName, uint flags);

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

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        // Keeps the PC from going to sleep while a run is active. Call on and off from the same thread.
        public static void KeepAwake(bool on)
        {
            try { SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FlashWindowEx(ref FLASHWINFO info);

        // Blinks the taskbar button until the window comes to the front.
        public static void Flash(IntPtr hwnd)
        {
            try
            {
                var f = new FLASHWINFO { hwnd = hwnd, dwFlags = 0x3 | 0xC, uCount = uint.MaxValue, dwTimeout = 0 };
                f.cbSize = (uint)Marshal.SizeOf<FLASHWINFO>();
                FlashWindowEx(ref f);
            }
            catch { }
        }

        // ---- a window place remembered from an earlier run: used again only if it still fits one screen (as Finder)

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

        // ---- what this program has written so far, in bytes (the self-test's pause measure)

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
        [DllImport("kernel32.dll")]
        static extern bool GetProcessIoCounters(IntPtr process, out IO_COUNTERS counters);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        public static long BytesWritten()
        {
            try { IO_COUNTERS c; return GetProcessIoCounters(GetCurrentProcess(), out c) ? (long)c.WriteTransferCount : -1; }
            catch { return -1; }
        }

        // ---- a window that never comes to the front and is not in alt+tab (the tests' off-screen window, as Renamer's)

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

        // true = hard drive (seeks are slow), false = SSD, null = could not tell (network, some USB boxes)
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

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FlushFileBuffers(SafeFileHandle file);

        static bool Identity(string path, out ulong volume, out ulong index)
        {
            volume = 0; index = 0;
            try
            {
                // read attributes only, share everything, follow links, directories allowed
                using (SafeFileHandle h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!GetFileInformationByHandle(h, out info)) return false;
                    volume = info.VolumeSerialNumber;
                    index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                    return true;
                }
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandle")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandleRaw(IntPtr file, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] buffer, uint size, uint flags);

        // The identity (volume, file index) of an open handle, as one number pair packed in a string. null = could not tell.
        public static string IdOfHandle(IntPtr h)
        {
            try
            {
                BY_HANDLE_FILE_INFORMATION info;
                if (h == IntPtr.Zero || !GetFileInformationByHandleRaw(h, out info)) return null;
                ulong index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                if (index == 0) return null;
                return info.VolumeSerialNumber + ":" + index;
            }
            catch { return null; }
        }

        // The identity of the file at this path (the file itself, links not followed). null = could not tell.
        public static string IdOfPath(string path)
        {
            try
            {
                // read attributes only, share everything, do NOT follow a link (0x00200000), directories allowed
                using (SafeFileHandle h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!GetFileInformationByHandle(h, out info)) return null;
                    ulong index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                    if (index == 0) return null;
                    return info.VolumeSerialNumber + ":" + index;
                }
            }
            catch { return null; }
        }

        // Where a path really leads, every link on the way resolved ("F:\real\folder"). null = it cannot be opened.
        public static string FinalPath(string path)
        {
            try
            {
                using (SafeFileHandle h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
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

        // Are these two paths the very same file or folder on disk (through a link, a subst drive, another spelling)?
        // null = could not tell.
        public static bool? SameFile(string a, string b)
        {
            ulong va, ia, vb, ib;
            if (!Identity(a, out va, out ia) || !Identity(b, out vb, out ib)) return null;
            if (ia == 0 || ib == 0) return null;
            return va == vb && ia == ib;
        }

        // Forces a file's data onto the disk. Throws Win32Exception.
        public static void Flush(string path)
        {
            using (SafeFileHandle h = CreateFileW(Long(path), 0x40000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (!FlushFileBuffers(h)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        // Windows needs this prefix for paths longer than 260 characters.
        public static string Long(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }
    }
}
