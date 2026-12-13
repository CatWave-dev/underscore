using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace Hauler
{
    // Where settings.json and logs\ live: next to the exe for the project build (F:\underscore\hauler\app), and in
    // %LOCALAPPDATA%\Hauler for the single-file exe that gets passed around (it may sit on a desktop).
    // The hub (Underscore) points it at its own data folder with Use().
    internal static class AppPaths
    {
        static string chosen;

        public static string Data { get { return chosen ?? (chosen = Find()); } }

        public static void Use(string dir)
        {
            Directory.CreateDirectory(dir);
            chosen = dir;
        }

        static string Find()
        {
            try
            {
                bool singleFile = string.IsNullOrEmpty(typeof(AppPaths).Assembly.Location);
                if (!singleFile) return AppContext.BaseDirectory;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hauler");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // Starts Hauler inside a WPF application: its own exe (App.xaml.cs), or the hub.
    // Returns the window, or null when a mode without a window ran and asked the application to end.
    public static class Entry
    {
        public static Window Start(Application app, string[] a)
        {
            // the modes for a command line (--run) and the engine's self-test speak English, whatever the language on screen:
            // they are read by whoever typed the command, and by scripts
            if (a.Length > 0 && (a[0] == "--run" || a[0] == "--selftest")) Lang.Set("en");

            // a test switch with wrong arguments: one usage line, exit 2, no window, no test run
            string usage = TestArgsProblem(a);
            if (usage != null) { app.Shutdown(BadArgs(usage, ResultFileOf(a), true)); return null; }

            // modes without a window, used by tools\check.ps1 and tools\bench.ps1
            if (a.Length > 0 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a)); return null; }
            if (a.Length > 0 && a[0] == "--run") { app.Shutdown(Headless.Run(a)); return null; }

            app.DispatcherUnhandledException += (s, ev) =>
            {
                try
                {
                    string dir = Path.Combine(AppPaths.Data, "logs");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "crash.txt"), DateTime.Now + "\r\n" + ev.Exception + "\r\n\r\n");
                }
                catch { }
            };

            if (a.Length > 0 && a[0] == "--uitest") Lang.Watch = true;      // the window test lists any text that had no words
            var w = new MainWindow();
            app.MainWindow = w;
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "idle"); return w; }
            if (a.Length > 3 && a[0] == "--uitest") { w.UiTest(a[1], a[2], a[3]); return w; }
            if (a.Length > 3 && a[0] == "--starttest") { w.StartTest(a[1], a[2], a[3]); return w; }
            RealStart(w, a);
            return w;
        }

        // What a real start does once the window exists: show it, then take the paths (and --move / --copy / --to)
        // given on the command line (the hub hands the right-click menu's list over this way). The start test runs
        // this very code, off screen.
        internal static void RealStart(MainWindow w, string[] a)
        {
            w.Show();
            if (a.Length > 0) w.AddFromCommandLine(a);
        }

        public const string StartTestUsage = "usage: Hauler.exe --starttest <list file, one path per line> <file to make once shown> <result file>";

        public const string SelfTestUsage = "usage: Hauler.exe --selftest <new test folder A> <another new test folder B> <result file>";
        public const string UiTestUsage = "usage: Hauler.exe --uitest <folder A with a src folder> <folder B> <result file>";
        public const string ShotUsage = "usage: Hauler.exe --shot <picture.png> [empty|idle|running]";

        static bool Blank(string s) { return string.IsNullOrWhiteSpace(s); }

        // null = the arguments of a test switch are fine (or it is no test switch); else the usage line to show
        internal static string TestArgsProblem(string[] a)
        {
            string usage = ArgsProblem(a);
            if (usage != null) return usage;
            // a test never writes over a file that is already there (his photo, an old result): it refuses instead
            if (a.Length == 0) return null;
            string[] outputs = a[0] == "--selftest" || a[0] == "--uitest" ? new[] { a[3] }
                             : a[0] == "--shot" ? new[] { a[1] }
                             : a[0] == "--starttest" ? new[] { a[2], a[3] } : new string[0];
            foreach (string o in outputs)
                if (Exists(o)) return "refused: " + o + " is already there and a test never writes over a file. remove it first";
            return null;
        }

        // a test's result: written only as a NEW file (if something took that name meanwhile, it is left alone)
        internal static void WriteNew(string path, IEnumerable<string> lines)
        {
            try
            {
                using (var w = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write), new System.Text.UTF8Encoding(false)))
                    foreach (string l in lines) w.WriteLine(l);
            }
            catch { }
        }

        static bool Exists(string p)
        {
            try { string f = Path.GetFullPath(p); return File.Exists(f) || Directory.Exists(f); }
            catch { return false; }
        }

        static string ArgsProblem(string[] a)
        {
            if (a.Length == 0) return null;
            if (a[0] == "--selftest")
            {
                if (a.Length < 4 || Blank(a[1]) || Blank(a[2]) || Blank(a[3])) return SelfTestUsage;
                try
                {
                    string x = Path.GetFullPath(a[1]).TrimEnd('\\'), y = Path.GetFullPath(a[2]).TrimEnd('\\');
                    // the test wipes both folders: they must be two different ones, neither inside the other
                    if (string.Equals(x, y, StringComparison.OrdinalIgnoreCase)
                        || y.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase) || x.StartsWith(y + "\\", StringComparison.OrdinalIgnoreCase))
                        return SelfTestUsage + " (A and B must be two different folders, neither inside the other)";
                }
                catch { return SelfTestUsage; }
                return null;
            }
            if (a[0] == "--uitest") return a.Length < 4 || Blank(a[1]) || Blank(a[2]) || Blank(a[3]) ? UiTestUsage : null;
            if (a[0] == "--starttest") return a.Length < 4 || Blank(a[1]) || Blank(a[2]) || Blank(a[3]) || !File.Exists(a[1]) ? StartTestUsage : null;
            if (a[0] == "--shot")
            {
                if (a.Length < 2 || Blank(a[1])) return ShotUsage;
                if (a.Length > 2 && a[2] != "empty" && a[2] != "idle" && a[2] != "running") return ShotUsage;
                return null;
            }
            return null;
        }

        static string ResultFileOf(string[] a)
        {
            return a.Length > 3 && (a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--starttest") ? a[3] : null;
        }

        // Says the usage line (to the console that started us, if any) and returns exit code 2. The usage goes into
        // the result file too, but ONLY when that file does not exist yet: nothing of his is ever overwritten.
        internal static int BadArgs(string usage, string resultFile, bool console)
        {
            if (console) Native.TellConsole(usage);
            if (!Blank(resultFile))
            {
                try
                {
                    string f = Path.GetFullPath(resultFile);
                    string dir = Path.GetDirectoryName(f);
                    if (!File.Exists(f) && !Directory.Exists(f) && dir != null && Directory.Exists(dir))
                        using (var w = new FileStream(f, FileMode.CreateNew, FileAccess.Write))
                        using (var sw = new StreamWriter(w)) sw.WriteLine(usage);
                }
                catch { }
            }
            return 2;
        }
    }
}
