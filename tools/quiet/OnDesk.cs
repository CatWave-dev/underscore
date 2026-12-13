// ondesk.exe: starts a program on a SECOND Windows desktop that is never shown.
//
// Why: a test that drives the real programs opens real windows. On the desktop the user is looking at, every new
// window takes the keyboard for a moment, adds a taskbar button and makes the taskbar pop up over a full-screen film.
// On a desktop of its own, all of that happens where nobody sees it: windows, taskbar buttons (there is no taskbar
// there), keyboard focus, dialogs. Everything the started program starts lands on that desktop too.
//
//   ondesk.exe [--limit <seconds>] <desktop name> <program> [arguments...]
//        waits for the program, returns its exit code. Default limit: 7200 s (two hours).
//   ondesk.exe --list <desktop name>                         prints the titles of the windows on that desktop
//
// Everything the program starts (and what those start) is held in one Windows "job": when the program ends, when the
// time limit is reached, or when ondesk itself is stopped, ALL of it ends with it. Nothing is left running on the
// invisible desktop (a left-over window there is never seen, so nobody would ever close it), and a dialog that waits
// for a click nobody can give cannot hold a test for ever. Time limit reached: exit code 258, one line on the console.
//
// It changes nothing on the PC: the desktop exists only while something runs on it. The clipboard is shared with the
// real desktop (Windows keeps one per session), so tests must still not use it.
// Built by build.ps1 (next to this file) with the C# compiler that is part of Windows (.NET Framework, C# 5).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

static class OnDesk
{
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenDesktopW(string name, int flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr desktop, EnumProc proc, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string app, StringBuilder commandLine, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(IntPtr job, uint code);

    const uint GENERIC_ALL = 0x10000000;
    const uint CREATE_SUSPENDED = 0x00000004, CREATE_NO_WINDOW = 0x08000000;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    const int JobObjectExtendedLimitInformation = 9;
    const int TimeLimitCode = 258;

    // Windows' own desktops (and the ones it may make): a test never runs on one of them
    static readonly string[] WindowsOwn = { "Default", "Winlogon", "Disconnect", "Screen-saver", "Screensaver" };

    static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var b = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in a)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { b.Append('\\', slashes * 2 + 1); b.Append('"'); slashes = 0; continue; }
            b.Append('\\', slashes); slashes = 0; b.Append(c);
        }
        b.Append('\\', slashes * 2);
        b.Append('"');
        return b.ToString();
    }

    static int Usage()
    {
        Console.Error.WriteLine("ondesk.exe [--limit <seconds>] <desktop name> <program> [arguments...]   |   ondesk.exe --list <desktop name>");
        return 2;
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == "--list")
            {
                IntPtr d = OpenDesktopW(args[1], 0, false, GENERIC_ALL);
                if (d == IntPtr.Zero) { Console.WriteLine("(no such desktop: nothing runs on it)"); return 0; }
                var seen = new List<string>();
                EnumDesktopWindows(d, (h, l) =>
                {
                    var t = new StringBuilder(300);
                    GetWindowTextW(h, t, 300);
                    if (IsWindowVisible(h) && t.Length > 0) seen.Add(t.ToString());
                    return true;
                }, IntPtr.Zero);
                foreach (string s in seen) Console.WriteLine(s);
                CloseDesktop(d);
                return 0;
            }
            int at = 0;
            uint limitMs = 7200u * 1000;
            if (args.Length > 0 && args[0] == "--limit")
            {
                int seconds;
                if (args.Length < 2 || !int.TryParse(args[1], out seconds) || seconds < 1 || seconds > 7 * 24 * 3600) return Usage();
                limitMs = (uint)seconds * 1000;
                at = 2;
            }
            if (args.Length - at < 2) return Usage();
            string name = args[at];
            foreach (char c in name) if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') { Console.Error.WriteLine("the desktop's name may only hold letters, digits, - and _"); return 2; }
            foreach (string own in WindowsOwn)
                if (string.Equals(name, own, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("that is one of Windows' own desktops: pick another name"); return 2; }

            // the job first: what the program starts is in it from the very first moment
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            IntPtr desk = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);       // opens it when it is already there
            if (desk == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var cmd = new StringBuilder();
            for (int i = at + 1; i < args.Length; i++) { if (i > at + 1) cmd.Append(' '); cmd.Append(Quote(args[i])); }
            var si = new STARTUPINFO { lpDesktop = "WinSta0\\" + name };
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            // started asleep, put into the job, then woken: it cannot start anything outside the job in between
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_SUSPENDED | CREATE_NO_WINDOW, IntPtr.Zero, Environment.CurrentDirectory, ref si, out pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!AssignProcessToJobObject(job, pi.hProcess))
            {
                int why = Marshal.GetLastWin32Error();
                TerminateProcess(pi.hProcess, 1);
                CloseHandle(pi.hThread); CloseHandle(pi.hProcess); CloseHandle(job); CloseDesktop(desk);
                throw new Win32Exception(why);
            }
            ResumeThread(pi.hThread);
            uint waited = WaitForSingleObject(pi.hProcess, limitMs);
            int result;
            if (waited != 0)
            {
                TerminateJobObject(job, TimeLimitCode);
                WaitForSingleObject(pi.hProcess, 10000);
                Console.Error.WriteLine("ondesk: time limit reached (" + (limitMs / 1000) + " s): everything it had started was ended");
                result = TimeLimitCode;
            }
            else
            {
                uint code;
                GetExitCodeProcess(pi.hProcess, out code);
                result = (int)code;
            }
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            // what the program started and left running ends here, with the job
            TerminateJobObject(job, 1);
            CloseHandle(job);
            CloseDesktop(desk);
            return result;
        }
        catch (Exception ex) { Console.Error.WriteLine("ondesk: " + ex.Message); return 1; }
    }
}
