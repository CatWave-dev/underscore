using System;
using System.IO;
using System.Windows;

namespace Caster
{
    // Where settings.json and logs\ live: next to the exe for the project build, %LOCALAPPDATA%\Caster for a
    // one-file exe. The hub (Underscore) points it at its own data folder with Use().
    // Nothing captured from the screens is ever written here (or anywhere).
    public static class AppPaths
    {
        static string data;

        public static string Data { get { return data ?? (data = Find()); } }

        public static void Use(string dataFolder)
        {
            try { Directory.CreateDirectory(dataFolder); } catch { }
            data = dataFolder;
        }

        static string Find()
        {
            try
            {
                if (!string.IsNullOrEmpty(typeof(AppPaths).Assembly.Location)) return AppContext.BaseDirectory;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Caster");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // A test only ever wipes a folder that a test made: it holds this mark. (The family's rule since 2026-12-11.)
    internal static class TestFolder
    {
        public const string Mark = ".underscore-test";

        public static void Fresh(string folder)
        {
            string full = Path.GetFullPath(folder);
            if (Directory.Exists(full) && (new DirectoryInfo(full).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("REFUSED: " + full + " is a link (junction) to another place. Nothing was touched.");
            if (Directory.Exists(full))
            {
                bool empty = Directory.GetFileSystemEntries(full).Length == 0;
                if (!empty && !File.Exists(Path.Combine(full, Mark)))
                    throw new InvalidOperationException("REFUSED: " + full + " is not a folder a test made (no " + Mark + " in it). Nothing was touched.");
                if (!empty)
                {
                    // never through a link (junction): its files are not the test's
                    var opt = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                    foreach (string f in Directory.GetFiles(full, "*", opt)) { try { File.SetAttributes(f, FileAttributes.Normal); } catch { } }
                    Directory.Delete(full, true);
                }
            }
            Directory.CreateDirectory(full);
            File.WriteAllText(Path.Combine(full, Mark), "made by a test of Caster; a test may wipe this folder");
        }
    }

    // Starts Caster inside a WPF application: its own exe (App.xaml.cs), or the hub.
    public static class Entry
    {
        public static Window Start(Application app, string[] args)
        {
            string[] a = args ?? new string[0];
            // a test mode with the wrong number of arguments: say how it is used and end; the window is never opened then
            if (a.Length > 0 && ((a[0] == "--selftest" || a[0] == "--uitest") && a.Length != 3 || a[0] == "--shot" && (a.Length < 2 || a.Length > 3)))
            {
                string text = "caster: wrong arguments for " + a[0] + ". usage: Caster.exe --selftest <work folder> <result file> | --uitest <work folder> <result file> | --shot <png> [all|one|follow|big|arrange]";
                Native.TellConsole(text);
                // the usage goes into the named result file only if that file does not exist yet: a wrong call never overwrites a file of his
                try
                {
                    if (a.Length > 1 && a[a.Length - 1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        string f = Path.GetFullPath(a[a.Length - 1].TrimEnd('"'));
                        if (!File.Exists(f) && !Directory.Exists(f)) using (var fs = new FileStream(f, FileMode.CreateNew)) { byte[] b = System.Text.Encoding.UTF8.GetBytes(text + Environment.NewLine); fs.Write(b, 0, b.Length); }
                    }
                }
                catch { }
                app.Shutdown(2);
                return null;
            }
            // F8: a test's output never replaces a file that is there already (exit 2, one line why)
            if (a.Length > 1 && (a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--shot"))
            {
                string outFile = a[0] == "--shot" ? a[1] : a[2];
                string full = "";
                try { full = Path.GetFullPath(outFile.Trim('"')); } catch { }
                if (full.Length > 0 && (File.Exists(full) || Directory.Exists(full)))
                {
                    Native.TellConsole("caster: " + full + " is there already: a test never writes over a file. remove it first, or name another one.");
                    app.Shutdown(2);
                    return null;
                }
            }
            if (a.Length > 2 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a[1], a[2])); return null; }

            app.DispatcherUnhandledException += (s, ev) =>
            {
                Crash(ev.Exception);
                ev.Handled = true;          // one bad moment must not end the stream: it is written down, the window goes on
            };

            // only one Caster: a second one brings the first one's settings window to the front and ends (tests and pictures are not limited)
            if (a.Length == 0 || !a[0].StartsWith("--", StringComparison.Ordinal))
            {
                if (!TakeOnly(@"Local\Underscore.Caster.Running"))
                {
                    foreach (string title in MainWindow.SettingsTitles()) Native.ShowOther(title);     // its title in any language
                    app.Shutdown(0);
                    return null;
                }
            }

            if (a.Length > 0 && a[0] == "--uitest") Lang.Watch = true;      // the window test lists any text that has no words
            MainWindow w;
            try { w = new MainWindow(); }
            catch (Exception ex)
            {
                // a window that cannot even be built: leave a trace, say so, end
                Crash(ex);
                Native.TellConsole("caster could not open its window: " + ex.Message);
                app.Shutdown(3);
                return null;
            }
            app.MainWindow = w;
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "all"); return w; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return w; }
            w.Show();
            return w;
        }

        static System.Threading.Mutex only;

        // true: this is the only one holding that name (kept until the program ends)
        internal static bool TakeOnly(string name)
        {
            try
            {
                bool created;
                var m = new System.Threading.Mutex(true, name, out created);
                if (!created) { m.Dispose(); return false; }
                only = m;
                return true;
            }
            catch { return true; }      // cannot tell: do not stand in the way
        }

        internal static void LetGoOnly() { try { if (only != null) { only.ReleaseMutex(); only.Dispose(); } } catch { } only = null; }

        internal static void Crash(Exception ex)
        {
            try
            {
                string dir = Path.Combine(AppPaths.Data, "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.txt"), DateTime.Now + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }
    }
}
