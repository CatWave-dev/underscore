using System;
using System.IO;
using System.Windows;

namespace Renamer
{
    // Where settings.json, logs\ and undo\ live: next to the exe for the project build, %LOCALAPPDATA%\Renamer for a
    // one-file exe. The hub (Underscore) points it at its own data folder with Use().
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
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Renamer");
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
            if (Directory.Exists(full))
            {
                // a link (junction) is never a test folder: wiping "inside" it would wipe what it points at
                if ((new DirectoryInfo(full).Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("REFUSED: " + full + " is a link (junction), not a folder a test made. Nothing was touched.");
                bool empty = Directory.GetFileSystemEntries(full).Length == 0;
                if (!empty && !File.Exists(Path.Combine(full, Mark)))
                    throw new InvalidOperationException("REFUSED: " + full + " is not a folder a test made (no " + Mark + " in it). Nothing was touched.");
                if (!empty)
                {
                    // read-only marks off, never going through a link inside (.NET then removes a link as a link)
                    var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (string f in Directory.EnumerateFiles(full, "*", o)) { try { File.SetAttributes(f, FileAttributes.Normal); } catch { } }
                    Directory.Delete(full, true);
                }
            }
            Directory.CreateDirectory(full);
            File.WriteAllText(Path.Combine(full, Mark), "made by a test of Renamer; a test may wipe this folder");
        }
    }

    // Starts Renamer inside a WPF application: its own exe (App.xaml.cs), or the hub.
    public static class Entry
    {
        public static Window Start(Application app, string[] a)
        {
            a = a ?? new string[0];
            // a test mode with the wrong number of arguments: say how it is used and end; the window is never opened then
            if (a.Length > 0 && ((a[0] == "--selftest" || a[0] == "--uitest") && a.Length != 3 || a[0] == "--shot" && (a.Length < 2 || a.Length > 3)))
            {
                string text = "renamer: wrong arguments for " + a[0] + ". usage: Renamer.exe --selftest <work folder> <result file> | --uitest <work folder> <result file> | --shot <png> [state]";
                Native.TellConsole(text);
                // the usage goes into the last argument only when it names a .txt that does not exist yet: a wrong call
                // that names a file of his never overwrites it
                try
                {
                    if (a.Length > 1 && a[a.Length - 1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        string f = Path.GetFullPath(a[a.Length - 1].Trim('"'));
                        if (!File.Exists(f) && !Directory.Exists(f))
                            using (var fs = new FileStream(f, FileMode.CreateNew, FileAccess.Write)) { byte[] b = new System.Text.UTF8Encoding(false).GetBytes(text + Environment.NewLine); fs.Write(b, 0, b.Length); }
                    }
                }
                catch { }
                app.Shutdown(2);
                return null;
            }
            // F8: a test never writes over a file that is already there (its result, or a picture): one line why, exit 2
            if (a.Length > 1 && (a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--shot"))
            {
                string output = a[0] == "--shot" ? a[1] : a[a.Length - 1];
                string full = "";
                try { full = Path.GetFullPath(output.Trim('"')); } catch { }
                if (full.Length == 0 || File.Exists(full) || Directory.Exists(full))
                {
                    Native.TellConsole("renamer: " + output + " is already there: a test never writes over a file. give a new name.");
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

            MainWindow w;
            try { w = new MainWindow(); }
            catch (Exception ex)
            {
                // a window that cannot even be built: leave a trace, say so, end
                try
                {
                    string dir = Path.Combine(AppPaths.Data, "logs");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "crash.txt"), DateTime.Now + "\r\n" + ex + "\r\n\r\n");
                }
                catch { }
                Native.TellConsole("renamer could not open its window: " + ex.Message);
                app.Shutdown(3);
                return null;
            }
            app.MainWindow = w;
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "ready"); return w; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return w; }
            w.Show();
            w.AddFromCommandLine(a);        // Renamer.exe "C:\a file.jpg" "C:\a folder" ...
            return w;
        }
    }
}
