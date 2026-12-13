using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Wheel
{
    // The part that stays in the background: `Underscore.exe --wheel`. It asks Windows about 30 times a second whether
    // the left button and Shift are down (no hook, nothing put into other programs), and opens the wheel when Shift is
    // pressed during a drag that began in a file window. One icon near the clock; one copy at a time.
    public static class Host
    {
        public const string DefaultName = "Underscore.Wheel";

        // the names a wheel may run under: the real one, or a test's own ("Underscore.Wheel.Test.<letters>")
        public static bool ValidName(string name)
        {
            if (name == DefaultName) return true;
            string test = DefaultName + ".Test.";
            if (name == null || !name.StartsWith(test, StringComparison.Ordinal) || name.Length == test.Length || name.Length > test.Length + 40) return false;
            foreach (char c in name.Substring(test.Length)) if (!char.IsLetterOrDigit(c)) return false;
            return true;
        }

        static Mutex mutex;
        static System.Windows.Forms.NotifyIcon tray;
        internal static Action<string> starter = path => { using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = false })) { } };       // a test puts a recorder here

        // the app itself (the tiles), from the icon near the clock
        internal static void OpenUnderscore(string exe)
        {
            try { starter(exe); } catch { }
        }
        static WheelWindow wheel;
        static QuickRun pending;
        static string exePath = "", holdRoot = "", dataRoot = "";
        static IntPtr downWindow;
        static readonly Watcher watcher = new Watcher();
        static readonly List<ResultWindow> open = new List<ResultWindow>();

        public static bool Running(string name)
        {
            try
            {
                Mutex m;
                if (!Mutex.TryOpenExisting("Local\\" + name, out m)) return false;
                m.Dispose();
                return true;
            }
            catch { return false; }
        }

        // asks a running wheel to end, and waits until it has
        public static void Stop(string name, int waitMs = 4000)
        {
            try
            {
                EventWaitHandle quit;
                if (EventWaitHandle.TryOpenExisting("Local\\" + name + ".Quit", out quit)) { quit.Set(); quit.Dispose(); }
            }
            catch { }
            var t = Stopwatch.StartNew();
            while (Running(name) && t.ElapsedMilliseconds < waitMs) Thread.Sleep(60);
        }

        public static void Launch(string exe, string name, bool quiet = false)
        {
            var si = new ProcessStartInfo(exe) { UseShellExecute = false };
            si.ArgumentList.Add("--wheel");
            si.ArgumentList.Add(name);
            if (quiet) si.ArgumentList.Add("quiet");
            using (Process.Start(si)) { }
        }

        public static string Title(Slice s)
        {
            string id = s.Id, arg = id.Contains(":") ? id.Substring(id.IndexOf(':') + 1) : "";
            // a Windows folder's own name ("Pictures") is said the way the wheel's slice says it
            if (id.StartsWith("copy:", StringComparison.Ordinal)) return Lang.F("copy to {0}", Path.IsPathRooted(arg) ? Path.GetFileName(arg.TrimEnd('\\')) : Lang.T(arg));
            if (id.StartsWith("convert:", StringComparison.Ordinal)) return Lang.F("convert to {0}", s.ShownLabel);
            if (id.StartsWith("shrink:", StringComparison.Ordinal)) return arg == "half" ? Lang.T("smaller: half the size") : Lang.F("smaller: {0} MB or less", arg);
            if (id.StartsWith("pack:", StringComparison.Ordinal)) return Lang.F("pack into a {0}", arg);
            if (id.StartsWith("open:", StringComparison.Ordinal)) return Lang.F("open {0}", s.Sub);
            if (id == "unpack") return Lang.T("unpack");
            return s.ShownLabel;
        }

        static void Note(string text)
        {
            try
            {
                Directory.CreateDirectory(dataRoot);
                File.AppendAllText(Path.Combine(dataRoot, "wheel-log.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
            }
            catch { }
        }

        // quiet = no icon, no watching, nothing swept: only "is one running / stop it" (for the tests)
        public static void Run(Application app, string exe, string dataDir, string name, bool quiet)
        {
            bool first;
            mutex = new Mutex(true, "Local\\" + name, out first);
            if (!first) { app.Shutdown(0); return; }
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            exePath = exe;
            dataRoot = dataDir;
            holdRoot = Path.Combine(dataDir, "hold");
            var quit = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\" + name + ".Quit");
            quit.Reset();           // a wheel that was just asked to end may have left it set: this one is new
            var waiter = new Thread(() => { quit.WaitOne(); app.Dispatcher.BeginInvoke(new Action(() => Quit(app))); }) { IsBackground = true };
            waiter.Start();
            if (quiet) return;

            // one thing going wrong must never end the wheel (it would be gone until Windows starts again)
            app.DispatcherUnhandledException += (s, e) => { Note(e.Exception.ToString()); e.Handled = true; };
            if (name == DefaultName) Sweep();
            wheel = new WheelWindow();
            wheel.Chosen += OnChosen;
            wheel.Gone += OnGone;
            try
            {
                tray = new System.Windows.Forms.NotifyIcon { Text = Lang.T("Underscore wheel: hold shift while you drag files"), Visible = true };
                try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exe); } catch { tray.Icon = System.Drawing.SystemIcons.Application; }
                var menu = new System.Windows.Forms.ContextMenuStrip();
                EventHandler open = (s, e) => OpenUnderscore(exe);
                var openItem = new System.Windows.Forms.ToolStripMenuItem(Lang.F("open {0}", "Underscore"), null, open);
                openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);        // bold = what a double-click does
                menu.Items.Add(openItem);
                menu.Items.Add(Lang.T("hold shift while you drag files")).Enabled = false;
                menu.Items.Add(Lang.T("stop the wheel (until Underscore is opened or Windows starts again)"), null, (s, e) => Quit(app));
                tray.ContextMenuStrip = menu;
                tray.DoubleClick += open;               // his wish: a double-click on the icon opens Underscore
            }
            catch { }
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (s, e) => Poll();
            timer.Start();
        }

        static void Poll()
        {
            try
            {
                Win.POINT p;
                if (!Win.GetCursorPos(out p)) return;
                // the window the button went down in is remembered; whose it is, is only asked when Shift is pressed in a drag
                // the button that drags: the left one, or the right one when Windows has the buttons swapped (a
                // left-handed mouse: Windows only swaps what programs are told, not what the button itself reports)
                bool openNow = watcher.Tick(Win.Down(Win.PrimaryButton()), Win.Down(Win.VK_SHIFT), p.X, p.Y, () => Win.ProgramOf(downWindow), () => downWindow = Win.WindowFromPoint(p));
                if (openNow && !wheel.IsVisible) wheel.ShowAt(p.X, p.Y);
            }
            catch (Exception ex) { Note("poll: " + ex.Message); }
        }

        static void OnChosen(Slice s, string[] paths)
        {
            pending = new QuickRun { What = s, Paths = paths, Exe = exePath, Hold = Path.Combine(holdRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N").Substring(0, 6)) };
            if (s.Id.StartsWith("open:", StringComparison.Ordinal)) pending.Work();          // at once: whether it opened is known right away
            else pending.Start();
        }

        // the files were let go of: what was started shows in its small window, where the wheel was
        static void OnGone()
        {
            QuickRun run = pending;
            pending = null;
            if (run == null) return;
            if (run.Opened && run.Error.Length == 0 && run.AllOpened) return;       // the program is there: nothing to add
            var w = new ResultWindow(run, Title(run.What));
            open.Add(w);
            w.Closed += (s, e) => open.Remove(w);
            w.Show();
            Win.Centre(w, wheel.CentreX, wheel.CentreY);
        }

        // What an earlier run made and nobody took: gone. Only folders directly inside the wheel's own "hold" place, and
        // never through a link.
        static void Sweep()
        {
            try
            {
                var root = new DirectoryInfo(holdRoot);
                if (!root.Exists || !string.Equals(root.Name, "hold", StringComparison.OrdinalIgnoreCase) || (root.Attributes & FileAttributes.ReparsePoint) != 0) return;
                foreach (DirectoryInfo d in root.GetDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    try { d.Delete(true); } catch { }
                }
            }
            catch { }
        }

        static void Quit(Application app)
        {
            if (pending != null) { try { pending.Cancel(); } catch { } }
            foreach (ResultWindow w in open.ToArray()) { try { w.Close(); } catch { } }
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); } } catch { }
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
            app.Shutdown(0);
        }
    }
}
