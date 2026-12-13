using System;
using System.IO;
using System.Windows;

namespace Squeezer
{
    // Where settings.json and logs\ live: next to the exe for the project build, %LOCALAPPDATA%\Squeezer for a one-file
    // exe. The hub (Underscore) points it at its own data folder with Use(). The engines (7-Zip, ffmpeg) are unpacked
    // into Morpher.AppPaths.Engines: one folder for the whole family.
    internal static class AppPaths
    {
        static string data;

        public static string Data { get { return data ?? (data = Find()); } }

        public static void Use(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { }
            data = dir;
        }

        static string Find()
        {
            try
            {
                if (!string.IsNullOrEmpty(typeof(AppPaths).Assembly.Location)) return AppContext.BaseDirectory;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Squeezer");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // Starts Squeezer inside a WPF application: its own exe (App.xaml.cs), or the hub.
    public static class Entry
    {
        public static Window Start(Application app, string[] a)
        {
            a = a ?? new string[0];
            // a test mode with the wrong number of arguments: say how it is used and end; the window is never opened then
            if (a.Length > 0 && ((a[0] == "--selftest" || a[0] == "--uitest") && a.Length != 3 || a[0] == "--shot" && (a.Length < 2 || a.Length > 3)))
            {
                string text = "squeezer: wrong arguments for " + a[0] + ". usage: Squeezer.exe --selftest <work folder> <result file> | --uitest <work folder> <result file> | --shot <png> [state]";
                Morpher.Native.TellConsole(text);
                // only into a NEW file: a wrong call that names an existing file of his never overwrites it (CreateNew fails then)
                try
                {
                    if (a.Length > 1 && a[a.Length - 1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                        using (var f = new FileStream(Path.GetFullPath(a[a.Length - 1].TrimEnd('"')), FileMode.CreateNew, FileAccess.Write))
                        using (var sw = new StreamWriter(f)) sw.WriteLine(text);
                }
                catch { }
                app.Shutdown(2);
                return null;
            }
            // a test's output never replaces a file that is already there (family rule F8): one line why, code 2
            if (a.Length > 1 && (a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--shot"))
            {
                string output = a[0] == "--shot" ? a[1] : a.Length > 2 ? a[2] : "";
                bool there;
                try { there = output.Length > 0 && (File.Exists(output) || Directory.Exists(output)); } catch { there = true; }
                if (there)
                {
                    Morpher.Native.TellConsole("squeezer: " + output + " is already there: a test never writes over a file. remove it first, or name a new one");
                    app.Shutdown(2);
                    return null;
                }
            }
            if (a.Length > 2 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a[1], a[2])); return null; }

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
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "ready"); return w; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return w; }
            w.Show();
            w.AddFromCommandLine(a);        // Squeezer.exe "C:\a folder" "C:\an archive.7z" ...
            return w;
        }
    }
}
