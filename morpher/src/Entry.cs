using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace Morpher
{
    // Starts Morpher inside a WPF application: its own exe (App.xaml.cs), or the hub.
    // Returns the window, or null when a mode without a window ran and asked the application to end.
    public static class Entry
    {
        // the modes without a normal window, and how many arguments each needs (the word included)
        static readonly Dictionary<string, int> Modes = new Dictionary<string, int>
        {
            { "--selftest", 3 }, { "--convert", 5 }, { "--sweep", 4 }, { "--uitest", 3 }, { "--shot", 2 }, { "--cardtable", 3 }
        };

        // where each test mode writes its result (the argument's place): never over an existing file
        static readonly Dictionary<string, int> Outputs = new Dictionary<string, int>
        {
            { "--selftest", 2 }, { "--convert", 4 }, { "--sweep", 3 }, { "--uitest", 2 }, { "--shot", 1 }, { "--cardtable", 2 }
        };

        static readonly Dictionary<string, string> Usage = new Dictionary<string, string>
        {
            { "--selftest", "Morpher.exe --selftest <work folder> <result file>" },
            { "--convert", "Morpher.exe --convert <target> <source file> <output folder> <result file>" },
            { "--sweep", "Morpher.exe --sweep <list file> <output folder> <report file>" },
            { "--uitest", "Morpher.exe --uitest <work folder> <result file>" },
            { "--shot", "Morpher.exe --shot <png> [state]" },
            { "--cardtable", "Morpher.exe --cardtable <work folder> <result file>" }
        };

        // Forgiving with the arguments of a mode: a stray trailing quote is trimmed, and "C:\out\" "C:\res.txt" (the
        // backslash before the closing quote swallowed it, so Windows gives ONE argument: C:\out" C:\res.txt) is split
        // back into two when exactly one argument is missing.
        internal static string[] Mend(string[] a)
        {
            if (a == null || a.Length == 0) return a ?? new string[0];
            int want;
            if (!Modes.TryGetValue(a[0], out want)) return a;
            var list = a.ToList();
            if (list.Count == want - 1)
                for (int i = 1; i < list.Count; i++)
                {
                    int at = list[i].IndexOf("\" ", StringComparison.Ordinal);
                    if (at < 0) continue;
                    string left = list[i].Substring(0, at), right = list[i].Substring(at + 2);
                    list[i] = left;
                    list.Insert(i + 1, right);
                    break;
                }
            for (int i = 1; i < list.Count; i++) list[i] = list[i].Trim().TrimEnd('"').TrimStart('"');
            return list.ToArray();
        }

        // a mode word with the wrong number of arguments: say how it is used and end with an error code; the window is
        // NEVER opened then (a script waiting for the program would wait for ever)
        static int Refuse(string[] a)
        {
            string text = "morpher: wrong arguments for " + a[0] + " (" + (a.Length - 1) + " given). usage: " + Usage[a[0]];
            Native.TellConsole(text);
            string last = a.Length > 1 ? a[a.Length - 1] : "";
            // only into a NEW file: a wrong call that names an existing file of his never overwrites it (CreateNew fails then)
            try
            {
                if (last.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    using (var f = new FileStream(Path.GetFullPath(last), FileMode.CreateNew, FileAccess.Write))
                    using (var w = new StreamWriter(f)) w.WriteLine(text);
            }
            catch { }
            return 2;
        }

        static string Full(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

        public static Window Start(Application app, string[] a)
        {
            a = Mend(a ?? new string[0]);
            int want;
            if (a.Length > 0 && Modes.TryGetValue(a[0], out want) && (a.Length < want || (a[0] != "--shot" && a.Length > want) || (a[0] == "--shot" && a.Length > 3)))
            {
                app.Shutdown(Refuse(a));
                return null;
            }
            // a test's output file is never written over: an existing one is refused (exit 2, one line why)
            if (a.Length > 1 && Outputs.ContainsKey(a[0]) && Outputs[a[0]] < a.Length && File.Exists(Full(a[Outputs[a[0]]])))
            {
                string why = "morpher: " + Full(a[Outputs[a[0]]]) + " already exists and is never written over: give a new file name";
                Native.TellConsole(why);
                app.Shutdown(2);
                return null;
            }
            // every path absolute as soon as it comes in (the engine works in another folder)
            if (a.Length == 3 && a[0] == "--selftest") { app.Shutdown(SelfTest.Run(Full(a[1]), Full(a[2]))); return null; }
            if (a.Length == 5 && a[0] == "--convert") { app.Shutdown(SelfTest.Headless(a[1], Full(a[2]), Full(a[3]), Full(a[4]))); return null; }
            if (a.Length == 3 && a[0] == "--cardtable") { app.Shutdown(SelfTest.CardTable(Full(a[1]), Full(a[2]))); return null; }
            if (a.Length == 4 && a[0] == "--sweep") { app.Shutdown(SelfTest.Sweep(Full(a[1]), Full(a[2]), Full(a[3]))); return null; }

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
            if (a.Length > 1 && a[0] == "--shot") { w.Shot(Full(a[1]), a.Length > 2 ? a[2] : "ready"); return w; }
            if (a.Length == 3 && a[0] == "--uitest") { w.UiTest(Full(a[1]), Full(a[2])); return w; }
            w.Show();
            w.AddFromCommandLine(a);        // Morpher.exe [--to mp3] "C:\a file.wav" "C:\a folder" ...
            return w;
        }
    }
}
