using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace Finder
{
    // Where settings.json and logs\ live: next to the exe for the project build, %LOCALAPPDATA%\Finder for a one-file
    // exe. The hub (Underscore) points it at its own data folder with Use().
    public static class AppPaths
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
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Finder");
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { return AppContext.BaseDirectory; }
        }
    }

    // Starts Finder inside a WPF application: its own exe (App.xaml.cs), or the hub.
    public static class Entry
    {
        public static Window Start(Application app, string[] a)
        {
            a = a ?? new string[0];
            // a test mode with the wrong number of arguments: say how it is used and end; the window is never opened then
            if (a.Length > 0 && ((a[0] == "--selftest" || a[0] == "--uitest") && a.Length != 3 || a[0] == "--shot" && (a.Length < 2 || a.Length > 3)))
            {
                string text = "finder: wrong arguments for " + a[0] + ". usage: Finder.exe --selftest <work folder> <result file> | --uitest <work folder> <result file> | --shot <png> [state]";
                Native.TellConsole(text);
                // the usage goes into the last argument only if it names a .txt file that does not exist yet: never over a
                // file of someone's (the console line and exit code 2 say it anyway)
                try
                {
                    string target = a.Length > 1 && a[a.Length - 1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(a[a.Length - 1].TrimEnd('"')) : null;
                    if (target != null && !File.Exists(target)) using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) using (var sw = new StreamWriter(fs)) sw.WriteLine(text);
                }
                catch { }
                app.Shutdown(2);
                return null;
            }
            // F8 (round 3): a test output never replaces a file that is there (someone's photo or notes): refused, exit 2
            string output = a.Length > 0 && (a[0] == "--selftest" || a[0] == "--uitest" || a[0] == "--speed") && a.Length == 3 ? a[2]
                          : a.Length > 1 && a[0] == "--shot" ? a[1] : null;
            if (output != null)
            {
                bool there;
                try { string full = Path.GetFullPath(output.Trim('"')); there = File.Exists(full) || Directory.Exists(full); } catch { there = true; }
                if (there)
                {
                    Native.TellConsole("finder: " + output + " is there already: it is not written over. give a name that is not taken");
                    app.Shutdown(2);
                    return null;
                }
            }
            if (a.Length > 2 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(a[1], a[2])); return null; }
            if (a.Length == 3 && a[0] == "--speed") { app.Shutdown(Speed(a[1], a[2])); return null; }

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
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(a[1], a.Length > 2 ? a[2] : "results"); return null; }
            if (a.Length > 2 && a[0] == "--uitest") { w.UiTest(a[1], a[2]); return null; }
            w.Show();
            w.BeginWith(a);         // Finder.exe "C:\a folder" = look only in there; a file = its folder, its name in the box
            return w;
        }

        // Finder.exe --speed <folder> <result file>: reads one folder (no window, nothing written but the result) and
        // says how fast, how much memory, how fast a search is. For a manual check by hand only.
        static int Speed(string folder, string outFile)
        {
            try
            {
                long before = GC.GetTotalMemory(true);
                var r = new Reader(new[] { folder }, false);
                r.Run();
                long after = GC.GetTotalMemory(true);
                var lines = new List<string>
                {
                    "place   " + folder + (r.Error.Length > 0 ? "   (" + r.Error + ")" : ""),
                    "things  " + Fmt.N(r.Store.Count) + " in " + r.Seconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s with " + r.Workers + " workers"
                        + "  (" + Fmt.N((long)(r.Store.Count / Math.Max(0.001, r.Seconds))) + " a second; " + r.Denied + " folders closed, " + r.Links + " links not entered)",
                    "memory  " + Fmt.Size(after - before) + " (" + ((after - before) / (double)Math.Max(1, r.Store.Count)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " bytes a thing)"
                };
                foreach (string text in new[] { "a", "notes", ".png", "check" })
                {
                    Search.Run(r.Store, Query.Parse(text), SortBy.Best, false, System.Threading.CancellationToken.None);
                    Result s = Search.Run(r.Store, Query.Parse(text), SortBy.Best, false, System.Threading.CancellationToken.None);
                    lines.Add("search  \"" + text + "\" " + s.Ms.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms, " + Fmt.N(s.Total) + " found");
                }
                File.WriteAllLines(outFile, lines);
                return 0;
            }
            catch (Exception ex) { try { File.WriteAllText(outFile, ex.ToString()); } catch { } return 1; }
        }
    }

    // The hub sets Exe to its own exe; then the right-click menu offers to hand things to the other tools:
    // "<Exe> --tool <id> <path> <path> ...". Empty = Finder runs as its own exe and offers nothing of the kind.
    public static class HubLink
    {
        public static string Exe = "";

        // how a program is started; the window test puts a recorder here, so nothing is really started
        public static Action<string, List<string>> Starter = (exe, args) =>
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (string x in args) psi.ArgumentList.Add(x);
            Process.Start(psi);
        };

        public static bool Inside { get { return !string.IsNullOrEmpty(Exe); } }

        public static void Send(string toolId, IEnumerable<string> paths)
        {
            if (!Inside) return;
            var args = new List<string> { "--tool", toolId };
            args.AddRange(paths);
            Starter(Exe, args);
        }

        // what each tool accepts: renamer / hauler / squeezer anything, morpher pictures-video-sound,
        // cutter ONE picture-video-sound, sizer ONE folder
        internal static bool Fits(string toolId, IList<bool> folders, IList<Kind> kinds)
        {
            int n = folders.Count;
            if (n == 0) return false;
            bool media = true;
            for (int i = 0; i < n; i++) if (folders[i] || !Kinds.IsMedia(kinds[i])) media = false;
            switch (toolId)
            {
                case "renamer": case "hauler": case "squeezer": return true;
                case "morpher": return media;
                case "cutter": return n == 1 && media;
                case "sizer": return n == 1 && folders[0];
                default: return false;
            }
        }

        // the entries of the right-click menu, in this order: (tool id, words)
        internal static readonly string[][] Tools =
        {
            new[] { "renamer", Lang.K("rename…") }, new[] { "hauler", Lang.K("copy or move…") }, new[] { "squeezer", Lang.K("pack…") },
            new[] { "morpher", Lang.K("convert…") }, new[] { "cutter", Lang.K("edit…") }, new[] { "sizer", Lang.K("size of this folder…") }
        };
    }

    // Everything that leaves the program goes through here, so the window test can put recorders in front:
    // the clipboard, opening a thing, showing it in its folder.
    public static class Hooks
    {
        public static Action<string> SetClipboard = text => Clipboard.SetText(text);
        public static Action<string> Open = path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        public static Action<IList<string>> ShowInFolder = paths => Native.ShowInFolder(paths);
    }
}
