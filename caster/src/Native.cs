using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Caster
{
    // Windows' own calls: the screens, the window, the keys that work everywhere, the icon near the clock.
    // No hooks, nothing that reaches into another program.
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect32 { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Pt { public int X, Y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInfoEx
        {
            public uint Size;
            public Rect32 Monitor, Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        delegate bool MonitorEnum(IntPtr monitor, IntPtr dc, ref Rect32 rect, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(Pt pt, uint flags);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Pt pt);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect32 value, int size);

        // ---- the screens: Windows' own list, in physical pixels

        public sealed class Mon { public IntPtr Handle; public string Device, Key; public int X, Y, W, H; public bool Main; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DisplayDevice
        {
            public uint Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
            public uint State;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")]
        static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice dd, uint flags);

        // the monitor's own device path (EDD_GET_DEVICE_INTERFACE_NAME): one per monitor and port, it stays when the
        // monitor's size, place or turn changes, or when the DISPLAY numbers are dealt again
        public static string MonitorPath(string adapter)
        {
            try
            {
                for (uint i = 0; i < 8; i++)
                {
                    var dd = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>() };
                    if (!EnumDisplayDevices(adapter, i, ref dd, 1)) break;
                    if ((dd.State & 1) != 0 && !string.IsNullOrEmpty(dd.Id)) return dd.Id;       // DISPLAY_DEVICE_ACTIVE
                }
            }
            catch { }
            return "";
        }

        public static List<Mon> Monitors()
        {
            var list = new List<Mon>();
            MonitorEnum cb = (IntPtr m, IntPtr dc, ref Rect32 r, IntPtr d) =>
            {
                var mi = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfo(m, ref mi))
                    list.Add(new Mon { Handle = m, Device = mi.Device ?? "", Key = MonitorPath(mi.Device ?? ""), X = mi.Monitor.Left, Y = mi.Monitor.Top, W = mi.Monitor.Right - mi.Monitor.Left, H = mi.Monitor.Bottom - mi.Monitor.Top, Main = (mi.Flags & 1) != 0 });
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }

        // the part of the window people see (without Windows' invisible resize border), physical pixels
        public static Rect32 VisibleRect(IntPtr hwnd)
        {
            Rect32 r;
            if (DwmGetWindowAttribute(hwnd, 9, out r, Marshal.SizeOf<Rect32>()) == 0 && r.Right > r.Left) return r;
            GetWindowRect(hwnd, out r);
            return r;
        }

        // ---- a window place remembered from an earlier run: used again only if it still fits one screen

        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserObjectInformationW")] static extern bool GetUserObjectInformation(IntPtr obj, int index, System.Text.StringBuilder info, int length, out int needed);

        // the settings window of ANOTHER Caster, brought to the front (a second Caster was started)
        public static void ShowOther(string title)
        {
            try
            {
                uint me = (uint)Process.GetCurrentProcess().Id;
                IntPtr h = IntPtr.Zero;
                for (int i = 0; i < 200; i++)
                {
                    h = FindWindowEx(IntPtr.Zero, h, null, title);
                    if (h == IntPtr.Zero) return;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (pid == me) continue;
                    if (Minimized(h)) ShowWindow(h, 9);      // SW_RESTORE
                    SetForegroundWindow(h);
                    return;
                }
            }
            catch { }
        }

        // the name of the desktop this program runs on ("Default" = his real one; the test desktop has its own name)
        public static string DesktopName()
        {
            try
            {
                var sb = new System.Text.StringBuilder(256);
                int needed;
                return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, sb, 512, out needed) ? sb.ToString() : "";
            }
            catch { return ""; }
        }

        // the device path of the monitor a handle leads to now ("" if none)
        public static string PathOfMonitor(IntPtr monitor)
        {
            try
            {
                var mi = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
                if (!GetMonitorInfo(monitor, ref mi)) return "";
                return MonitorPath(mi.Device ?? "");
            }
            catch { return ""; }
        }

        // a window place that lies on a screen (within a few pixels of its edges): used for coming back
        public static bool OnAScreen(Rect32 r)
        {
            if (r.Right - r.Left < 100 || r.Bottom - r.Top < 100) return false;
            const int slack = 16;
            return Monitors().Any(m => r.Left >= m.X - slack && r.Top >= m.Y - slack && r.Right <= m.X + m.W + slack && r.Bottom <= m.Y + m.H + slack);
        }

        public static bool FitsAScreen(int left, int top, int right, int bottom)
        {
            try
            {
                if (right - left < 100 || bottom - top < 100) return false;
                var r = new Rect32 { Left = left, Top = top, Right = right, Bottom = bottom };
                IntPtr mon = MonitorFromRect(ref r, 0);
                if (mon == IntPtr.Zero) return false;
                var mi = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
                if (!GetMonitorInfo(mon, ref mi)) return false;
                const int slack = 12;
                return left >= mi.Work.Left - slack && top >= mi.Work.Top - slack && right <= mi.Work.Right + slack && bottom <= mi.Work.Bottom + slack;
            }
            catch { return false; }
        }

        // ---- moving the window without taking the keyboard

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public const uint NoSize = 0x1, NoMove = 0x2, NoZOrder = 0x4, NoActivate = 0x10, NoOwnerZ = 0x200, ShowIt = 0x40;
        public static readonly IntPtr Top = IntPtr.Zero, Bottom = new IntPtr(1), TopMost = new IntPtr(-1), NoTopMost = new IntPtr(-2);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pt pt);

        // hand the keyboard to the window under ours (what Windows does when a window is minimized)
        public static void GiveAwayFocus(IntPtr mine)
        {
            try
            {
                if (GetForegroundWindow() != mine) return;
                IntPtr w = mine;
                for (int i = 0; i < 400; i++)
                {
                    w = GetWindow(w, 2);        // GW_HWNDNEXT
                    if (w == IntPtr.Zero) break;
                    if (!IsWindowVisible(w) || IsIconic(w)) continue;
                    int ex = GetWindowLong(w, -20);
                    if ((ex & 0x80) != 0 || (ex & 0x08000000) != 0) continue;     // tool windows, no-activate windows
                    Rect32 r;
                    GetWindowRect(w, out r);
                    if (r.Right - r.Left < 50 || r.Bottom - r.Top < 50) continue;
                    if (SetForegroundWindow(w)) return;
                }
                SetForegroundWindow(GetShellWindow());
            }
            catch { }
        }

        public static void ComeForward(IntPtr hwnd)
        {
            try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); } catch { }
        }

        // the top-level window under a point (to know whether the pointer is over ours)
        public static IntPtr TopWindowAt(Pt p)
        {
            IntPtr w = WindowFromPoint(p);
            return w == IntPtr.Zero ? w : GetAncestor(w, 2);   // GA_ROOT
        }

        // ---- the live preview: Windows draws the stream window into the control window (a DWM thumbnail)

        [StructLayout(LayoutKind.Sequential)]
        public struct ThumbProps
        {
            public uint Flags;
            public Rect32 Dest, Source;
            public byte Opacity;
            public int Visible, ClientOnly;
        }

        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref ThumbProps props);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int WindowLong(IntPtr h, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextLengthW")] public static extern int TitleLength(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindow")] public static extern IntPtr Owner(IntPtr h, uint cmd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        // a top-level window of THIS process with that title (another Caster he has open is never taken for ours)
        public static IntPtr FindOwn(string title)
        {
            uint me = (uint)Process.GetCurrentProcess().Id;
            IntPtr h = IntPtr.Zero;
            for (int i = 0; i < 500; i++)
            {
                h = FindWindowEx(IntPtr.Zero, h, null, title);
                if (h == IntPtr.Zero) return h;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == me) return h;
            }
            return IntPtr.Zero;
        }

        // the tests a window picker usually makes (Discord's own list cannot be seen from here): visible, not minimized,
        // has a title, not a tool window, not owned by another window, not cloaked by the window manager
        public static string PickerSays(IntPtr h)
        {
            int cloaked;
            if (DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0) cloaked = 0;
            int ex = WindowLong(h, -20);
            return (Visible(h) ? "visible" : "NOT visible") + ", " + (Minimized(h) ? "MINIMIZED" : "not minimized") + ", " + (TitleLength(h) > 0 ? "has a title" : "NO title") + ", "
                + ((ex & 0x80) != 0 ? "TOOL window" : "not a tool window") + ", " + (Owner(h, 4) != IntPtr.Zero ? "OWNED" : "not owned") + ", " + (cloaked != 0 ? "CLOAKED" : "not cloaked")
                + ((ex & 0x40000) != 0 ? ", app window (taskbar button)" : "");
        }

        public static bool PickerLists(IntPtr h) { return !PickerSays(h).Contains("NOT") && !PickerSays(h).Contains("MINIMIZED") && !PickerSays(h).Contains("NO ") && !PickerSays(h).Contains("TOOL") && !PickerSays(h).Contains("OWNED") && !PickerSays(h).Contains("CLOAKED"); }

        // ---- the overlay over the preview: a layered window (per-pixel alpha), click-through
        [StructLayout(LayoutKind.Sequential)] struct Blend { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct Size2 { public int W, H; }
        [StructLayout(LayoutKind.Sequential)]
        struct BitmapInfoHeader { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPels, YPels; public uint ClrUsed, ClrImportant; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Pt pos, ref Size2 size, IntPtr src, ref Pt srcPos, int key, ref Blend blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader bi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        // puts a premultiplied BGRA picture (w x h) on a layered window at x, y (screen pixels)
        public static bool Layered(IntPtr h, int x, int y, int w, int hh, byte[] bgra)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bits, old = IntPtr.Zero, bmp = IntPtr.Zero;
            try
            {
                var bi = new BitmapInfoHeader { Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = w, Height = -hh, Planes = 1, BitCount = 32 };
                bmp = CreateDIBSection(mem, ref bi, 0, out bits, IntPtr.Zero, 0);
                if (bmp == IntPtr.Zero) return false;
                Marshal.Copy(bgra, 0, bits, Math.Min(bgra.Length, w * hh * 4));
                old = SelectObject(mem, bmp);
                var pos = new Pt { X = x, Y = y };
                var size = new Size2 { W = w, H = hh };
                var src = new Pt();
                var blend = new Blend { Op = 0, Flags = 0, Alpha = 255, Format = 1 };      // AC_SRC_OVER, AC_SRC_ALPHA
                return UpdateLayeredWindow(h, screen, ref pos, ref size, mem, ref src, 0, ref blend, 2);   // ULW_ALPHA
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (bmp != IntPtr.Zero) DeleteObject(bmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // a top-level window with this title that belongs to THIS program (a Caster the user has open does not count)
        public static bool OwnWindowTitled(string title)
        {
            IntPtr h = IntPtr.Zero;
            uint me = (uint)Environment.ProcessId;
            for (int i = 0; i < 200; i++)
            {
                h = FindWindowEx(IntPtr.Zero, h, null, title);
                if (h == IntPtr.Zero) return false;
                uint owner;
                GetWindowThreadProcessId(h, out owner);
                if (owner == me) return true;
            }
            return false;
        }

        // ---- the keys that work everywhere: Windows' own RegisterHotKey, nothing else

        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        public const uint ModAlt = 1, ModCtrl = 2, ModNoRepeat = 0x4000;

        // ---- the tiles' own child windows (each gets a picture from the graphics card)

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WndClassEx
        {
            public uint Size, Style;
            public IntPtr Proc;
            public int ClsExtra, WndExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string Menu, Name;
            public IntPtr IconSm;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW")] static extern ushort RegisterClassEx(ref WndClassEx wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
        public static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);

        static string tileClass;

        public delegate IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] public static extern IntPtr DefWindowProc(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", EntryPoint = "IsWindowVisible")] public static extern bool Visible(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "IsIconic")] public static extern bool Minimized(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref Pt p);
        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);

        static string overlayClass;

        // the overlay's class: nothing to paint (the layered picture is all), Windows' own procedure
        public static string OverlayClass()
        {
            if (overlayClass != null) return overlayClass;
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                Proc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
                Instance = GetModuleHandle(null),
                Name = "CasterOverlay" + Process.GetCurrentProcess().Id
            };
            RegisterClassEx(ref wc);
            overlayClass = wc.Name;
            return overlayClass;
        }

        // the stream window's class: black brush (it erases itself), our own procedure (kept alive by the caller)
        public static string StreamClass(WndProc proc)
        {
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                Style = 0x0003,                     // CS_HREDRAW | CS_VREDRAW
                Proc = Marshal.GetFunctionPointerForDelegate(proc),
                Instance = GetModuleHandle(null),
                Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
                Background = GetStockObject(4),     // BLACK_BRUSH
                Name = "CasterStream" + Process.GetCurrentProcess().Id
            };
            RegisterClassEx(ref wc);
            return wc.Name;
        }

        // a plain window class whose procedure is Windows' own DefWindowProc (the tile host handles what matters)
        public static string TileClass()
        {
            if (tileClass != null) return tileClass;
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                Style = 0,
                Proc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
                Instance = GetModuleHandle(null),
                Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
                Background = GetStockObject(4),     // black before its first picture
                Name = "CasterTile" + Process.GetCurrentProcess().Id
            };
            RegisterClassEx(ref wc);
            tileClass = wc.Name;
            return tileClass;
        }

        // ---- the icon near the clock (Shell_NotifyIcon)

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NotifyIconData
        {
            public uint Size;
            public IntPtr Hwnd;
            public uint Id, Flags, CallbackMessage;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid Item;
            public IntPtr BalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] static extern bool Shell_NotifyIcon(uint msg, ref NotifyIconData data);
        [DllImport("user32.dll")] static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int w, int h, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")] static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint n);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);

        public const int TrayMessage = 0x8000 + 0x43;      // WM_APP + 0x43

        public static bool TrayAdd(IntPtr hwnd, IntPtr icon, string tip)
        {
            var d = new NotifyIconData { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = hwnd, Id = 1, Flags = 1 | 2 | 4, CallbackMessage = TrayMessage, Icon = icon, Tip = tip, Info = "", InfoTitle = "" };
            bool ok = Shell_NotifyIcon(0, ref d);       // NIM_ADD
            return ok;
        }

        public static void TrayRemove(IntPtr hwnd)
        {
            var d = new NotifyIconData { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = hwnd, Id = 1, Tip = "", Info = "", InfoTitle = "" };
            Shell_NotifyIcon(2, ref d);                 // NIM_DELETE
        }

        // a 32 px picture from an .ico file's bytes (its PNG entries), or the exe's own icon
        public static IntPtr IconFrom(byte[] ico, int want)
        {
            try
            {
                if (ico != null && ico.Length > 6)
                {
                    int n = BitConverter.ToUInt16(ico, 4), best = -1, bestSize = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int s = ico[6 + i * 16]; if (s == 0) s = 256;
                        if (best < 0 || (s >= want && (bestSize < want || s < bestSize)) || (bestSize < want && s > bestSize)) { best = i; bestSize = s; }
                    }
                    if (best >= 0)
                    {
                        int len = BitConverter.ToInt32(ico, 6 + best * 16 + 8), off = BitConverter.ToInt32(ico, 6 + best * 16 + 12);
                        var bits = new byte[len];
                        Array.Copy(ico, off, bits, 0, len);
                        IntPtr h = CreateIconFromResourceEx(bits, (uint)len, true, 0x00030000, want, want, 0);
                        if (h != IntPtr.Zero) return h;
                    }
                }
                var small = new IntPtr[1];
                ExtractIconEx(Process.GetCurrentProcess().MainModule.FileName, 0, null, small, 1);
                return small[0];
            }
            catch { return IntPtr.Zero; }
        }

        // ---- counts for the tests: handles and memory of this process

        [DllImport("kernel32.dll")] static extern bool GetProcessHandleCount(IntPtr process, out uint count);
        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process, uint flags);

        public static uint Handles()
        {
            uint n;
            GetProcessHandleCount(Process.GetCurrentProcess().Handle, out n);
            return n;
        }

        public static uint GdiUser() { IntPtr p = Process.GetCurrentProcess().Handle; return GetGuiResources(p, 0) + GetGuiResources(p, 1); }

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

        // ---- a steady clock for the picture thread: Windows' high-resolution waitable timer

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW")] static extern IntPtr CreateWaitableTimerEx(IntPtr attr, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

        public static IntPtr NewTimer()
        {
            IntPtr t = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x1F0003);      // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
            if (t == IntPtr.Zero) t = CreateWaitableTimerEx(IntPtr.Zero, null, 0, 0x1F0003);
            return t;
        }

        // waits about ms milliseconds (falls back to Sleep when there is no timer)
        public static void Wait(IntPtr timer, double ms)
        {
            if (ms <= 0) return;
            if (timer == IntPtr.Zero) { System.Threading.Thread.Sleep((int)Math.Ceiling(ms)); return; }
            long due = -(long)(ms * 10000);
            if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 1000);
            else System.Threading.Thread.Sleep((int)Math.Ceiling(ms));
        }
    }
}
