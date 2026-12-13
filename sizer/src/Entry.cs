using System;
using System.IO;
using System.Windows;

namespace Sizer
{
    // Where settings.json and logs\ live: next to the exe for the project build (F:\underscore\sizer\app), and in
    // %LOCALAPPDATA%\Sizer for the single-file exe that gets passed around.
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
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sizer");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // Set by the hub: how to start Hauler when both tools live in one program ("Underscore.exe --tool hauler ...").
    public static class HubLink
    {
        public static string Exe;
        public static string[] Prefix = new string[0];
    }

    // Starts Sizer inside a WPF application: its own exe (App.xaml.cs), or the hub.
    // Returns the window, or null when a mode without a window ran and asked the application to end.
    public static class Entry
    {
        public const string Usage = "usage: Sizer.exe [folder]  |  --selftest <new folder> <result file>  |  --uitest <new folder> <result file>  |  --scan <folder> <result file>  |  --shot <png> [empty|scan|delete]";

        // a test switch with the wrong arguments: one line to the console, exit code 2, no window, nothing written
        static bool WrongArgs(string[] a)
        {
            if (a.Length == 0 || !a[0].StartsWith("--", StringComparison.Ordinal)) return false;
            switch (a[0])
            {
                case "--selftest":
                case "--uitest":
                case "--scan": return a.Length != 3 || a[1].Trim().Length == 0 || a[2].Trim().Length == 0;
                case "--shot": return (a.Length != 2 && a.Length != 3) || a[1].Trim().Length == 0 || (a.Length == 3 && a[2] != "empty" && a[2] != "scan" && a[2] != "delete");
                default: return false;           // not a test switch (the hub may pass its own): the window opens as before
            }
        }

        public static Window Start(Application app, string[] a)
        {
            a = a ?? new string[0];
            if (WrongArgs(a)) { Native.TellConsole(Usage); app.Shutdown(2); return null; }
            string outFile = Output(a);
            if (outFile != null && (File.Exists(outFile) || Directory.Exists(outFile)))
            {
                // F8: a test output never replaces a file: one line why, exit 2, nothing written
                Native.TellConsole("sizer: " + outFile + " already exists: a test never writes over a file. remove it, or give another name");
                app.Shutdown(2);
                return null;
            }
            if (a.Length > 0 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a)); return null; }
            if (a.Length > 0 && a[0] == "--scan") { app.Shutdown(SelfTest.ScanReport(a[1], a[2])); return null; }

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

            var w = new MainWindow();
            app.MainWindow = w;
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "scan"); return w; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return w; }
            w.Show();
            if (a.Length > 0 && !a[0].StartsWith("--", StringComparison.Ordinal))
            {
                w.StartScan(a[0]);     // Sizer.exe "F:\some folder"
                string extra = ExtraNote(a);
                if (extra.Length > 0) w.Say(extra);
            }
            return w;
        }

        // the file a test switch writes (null = none)
        static string Output(string[] a)
        {
            if (a.Length == 0) return null;
            if ((a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--scan") && a.Length == 3) return a[2];
            if (a[0] == "--shot" && a.Length >= 2) return a[1];
            return null;
        }

        // Sizer shows one folder: when several were given, say so instead of dropping the others without a word
        public static string ExtraNote(string[] a)
        {
            int n = 0;
            foreach (string s in a) if (!string.IsNullOrWhiteSpace(s) && !s.StartsWith("--", StringComparison.Ordinal)) n++;
            return n > 1 ? Lang.F("{0} folders were given: showing the first ({1})", Lang.Count(n), a[0]) : "";
        }
    }
}
