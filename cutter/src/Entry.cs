using System;
using System.IO;
using System.Linq;
using System.Windows;
using Morpher;

namespace Cutter
{
    // Where settings.json and logs\ live: next to the exe for the project build, %LOCALAPPDATA%\Cutter for a one-file exe.
    // The hub (Underscore) points it at its own data folder with Use(). ffmpeg is unpacked into Morpher.AppPaths.Engines.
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
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cutter");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // A folder a test may fill and wipe: one that does not exist yet, or one that a test made before (it then holds
    // the mark). Any other folder is refused: a test must never be able to wipe something that is not its own.
    internal static class TestFolder
    {
        const string Mark = ".underscore-test";

        public static void Fresh(string folder)
        {
            if (Directory.Exists(folder))
            {
                if ((new DirectoryInfo(folder).Attributes & FileAttributes.ReparsePoint) != 0) throw new Exception("this folder is a link to another place, so it is not used by a test: " + folder);
                if (!File.Exists(Path.Combine(folder, Mark))) throw new Exception("this folder was not made by a test, so it is not wiped: " + folder);
                Directory.Delete(folder, true);
            }
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, Mark), "made by a test of Underscore: the next test may wipe this folder");
        }
    }

    // Starts Cutter inside a WPF application: its own exe (App.xaml.cs), or the hub.
    public static class Entry
    {
        // the test switches, how many arguments each takes (the word included: least, most), and how it is used
        static readonly (string Word, int Min, int Max, string Usage)[] Modes =
        {
            ("--selftest", 3, 3, "Cutter.exe --selftest <work folder> <result file>"),
            ("--uitest", 3, 3, "Cutter.exe --uitest <work folder> <result file>"),
            ("--playtest", 3, 3, "Cutter.exe --playtest <work folder> <result file>"),
            ("--savetest", 3, 3, "Cutter.exe --savetest <work folder> <result file>"),
            ("--shot", 2, 3, "Cutter.exe --shot <png> [state]"),
        };

        // A test switch with the wrong number of arguments: one line on the console, exit code 2, NEVER a window (a
        // script waiting for the program would wait for ever), and nothing written over: the line goes into the last
        // argument only when it ends in .txt AND no such file exists yet.
        internal static int Refuse(string[] a, string usage)
        {
            string text = "cutter: wrong arguments for " + a[0] + " (" + (a.Length - 1) + " given). usage: " + usage;
            Native.TellConsole(text);
            string last = a.Length > 1 ? a[a.Length - 1] : "";
            try
            {
                if (last.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    using (var f = new FileStream(Path.GetFullPath(last), FileMode.CreateNew, FileAccess.Write))
                    using (var w = new StreamWriter(f)) w.WriteLine(text);
            }
            catch { }
            return 2;
        }

        public static Window Start(Application app, string[] a)
        {
            a = a ?? new string[0];
            if (a.Length > 0)
                foreach (var m in Modes)
                    if (a[0] == m.Word && (a.Length < m.Min || a.Length > m.Max)) { app.Shutdown(Refuse(a, m.Usage)); return null; }
            // F8: a test never writes over a file that is already there (its result file, or the picture of --shot)
            if (a.Length > 1 && Modes.Any(m => m.Word == a[0]))
            {
                string output = a[0] == "--shot" ? a[1] : a[a.Length - 1];
                bool there = false;
                try { there = File.Exists(Path.GetFullPath(output)) || Directory.Exists(Path.GetFullPath(output)); } catch { }
                if (there)
                {
                    Native.TellConsole("cutter: " + output + " is already there: a test never writes over a file. give a new name");
                    app.Shutdown(2);
                    return null;
                }
            }
            if (a.Length == 3 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a[1], a[2])); return null; }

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
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "video"); return w; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return w; }
            if (a.Length > 2 && a[0] == "--playtest") { w.PlayTest(a[1], a[2]); return w; }
            if (a.Length > 2 && a[0] == "--savetest") { w.SaveTest(a[1], a[2]); return w; }
            w.Show();
            w.AddFromCommandLine(a);        // Cutter.exe "C:\a video.mp4" ...
            return w;
        }
    }
}
