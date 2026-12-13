using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Morpher
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool FlashWindow(IntPtr hwnd, bool invert);

        public static void Flash(IntPtr hwnd) { try { FlashWindow(hwnd, true); } catch { } }

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }
        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FlashInfo info);

        // the taskbar button blinks until the window comes to the front (FLASHW_ALL | FLASHW_TIMERNOFG)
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

        // ---- a window place remembered from an earlier run: used again only if it still fits one screen

        [StructLayout(LayoutKind.Sequential)]
        struct Rect32 { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public uint Size; public Rect32 Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        // the usable area (without the taskbar) of the screen a window is on, in screen pixels; false = not known
        public static bool WorkAreaOf(IntPtr hwnd, out int left, out int top, out int right, out int bottom)
        {
            left = top = right = bottom = 0;
            try
            {
                IntPtr mon = MonitorFromWindow(hwnd, 2);                     // MONITOR_DEFAULTTONEAREST
                var mi = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;
                left = mi.Work.Left; top = mi.Work.Top; right = mi.Work.Right; bottom = mi.Work.Bottom;
                return right > left && bottom > top;
            }
            catch { return false; }
        }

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
                using (var err = new System.IO.StreamWriter(Console.OpenStandardError()) { AutoFlush = true }) err.WriteLine(Environment.NewLine + text);
            }
            catch { }
        }

        // ---- pause: the whole ffmpeg process is frozen and thawed

        [DllImport("ntdll.dll")]
        static extern int NtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll")]
        static extern int NtResumeProcess(IntPtr process);

        // NtSuspendProcess counts: a process frozen twice needs two thaws. Callers that may freeze the same process
        // more than once keep their own "frozen" set (see Converter.FreezeProc / Runner) so freeze and thaw match.
        public static void Freeze(Process p) { try { if (p != null && !p.HasExited) NtSuspendProcess(p.Handle); } catch { } }
        public static void Thaw(Process p) { try { if (p != null && !p.HasExited) NtResumeProcess(p.Handle); } catch { } }

        // ---- the PC does not go to sleep in the middle of a conversion

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        public static void KeepAwake(bool on)
        {
            try { SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); } catch { }     // ES_CONTINUOUS (| ES_SYSTEM_REQUIRED)
        }

        // ---- every ffmpeg we start dies with us (crash, task manager, power cut of the app): no orphan eating the CPU

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong A, B, C, D, E, F; }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static IntPtr job;
        static readonly object jobGate = new object();

        public static void TieToUs(Process p)
        {
            try
            {
                lock (jobGate)
                {
                    if (job == IntPtr.Zero)
                    {
                        job = CreateJobObject(IntPtr.Zero, null);
                        var info = new ExtendedLimits();
                        info.Basic.LimitFlags = 0x2000;                 // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimits>());
                    }
                }
                if (job != IntPtr.Zero) AssignProcessToJobObject(job, p.Handle);
            }
            catch { }
        }
    }
}
