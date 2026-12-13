using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Underscore
{
    // One exe, three faces:
    //   "Underscore Setup.exe" (any name with "setup" in it, or --setup)   the setup program, never the app
    //   Underscore.exe                                                      the app: tools + settings
    //   Underscore.exe --tool <id> [...]                                    one tool, as its own process
    // Also: --uninstall (what Windows' list of installed apps runs: the setup program on its uninstall page),
    //       --ping <file> (proof that an installed copy starts), --hold <file>, and the test modes used by tools\check.ps1,
    //       which always get a sandbox folder: --selftest, --uitest, --uitest-setup, --shot.
    public partial class App : Application
    {
        public static bool IsSetupName(string exe)
        {
            return Path.GetFileNameWithoutExtension(exe ?? "").IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // which window a plain start shows: "setup", "uninstall" or "app"
        public static string Face(string exe, string firstArgument)
        {
            if (firstArgument == "--uninstall") return "uninstall";
            if (firstArgument == "--setup" || IsSetupName(exe)) return "setup";
            return "app";
        }

        // "@C:\...\Temp\underscore-menu-xxxx.txt": the right-click helper hands over many paths in a small file of its
        // own (they would not fit on a command line). It is read, then removed. ONLY a file with that name that lies
        // right in the temporary folder, where the helper writes it: anything else that starts with @ is left as it is,
        // never read as a list and never removed. A line is taken exactly as it is (a name may end with a space).
        internal static string[] ExpandLists(string[] args)
        {
            var all = new List<string>();
            foreach (string a in args)
            {
                if (a.Length > 1 && a[0] == '@')
                {
                    try
                    {
                        string file = Path.GetFullPath(a.Substring(1)), name = Path.GetFileName(file);
                        string folder = (Path.GetDirectoryName(file) ?? "").TrimEnd('\\'), temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
                        if (name.StartsWith("underscore-menu-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(folder, temp, StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                        {
                            foreach (string line in File.ReadAllLines(file)) if (line.Trim().Length > 0) all.Add(line);
                            try { File.Delete(file); } catch { }
                            continue;
                        }
                    }
                    catch { }
                }
                all.Add(a);
            }
            return all.ToArray();
        }

        static bool Exists(string path)
        {
            try { return File.Exists(path) || Directory.Exists(path); } catch { return true; }
        }

        // a call that makes no sense: a line for whoever typed it, exit code 2, never a window
        void Refuse(string why = "")
        {
            Native.TellConsole((why.Length > 0 ? why + Environment.NewLine : "") + "Underscore.exe [--tool <hauler|sizer|morpher|squeezer|cutter|renamer|finder|caster> [files]]   |   --setup   |   --uninstall");
            Shutdown(2);
        }

        // Which language this start uses, before anything else is decided (Lang.Start: a test's UNDERSCORE_LANG, else the
        // stored choice, else Windows' own). ONE stored choice for the app, every tool, the wheel and the uninstall page
        // (Installer.LanguageFile). A test mode with a sandbox reads the sandbox's file, never the real one. The setup:
        // the stored choice only when Underscore is installed (an update), else Windows' language.
        internal static void StartLanguage(string[] a, string exe, string first)
        {
            try
            {
                bool sandboxFirst = a.Length > 1 && (first == "--selftest" || first == "--uitest" || first == "--uitest-setup" || first == "--shot"
                                                     || first == "--wheel-test" || first == "--wheel-dragtest");
                if (sandboxFirst) { Lang.Start(Installer.ForTest(a[1]).LanguageFile); return; }
                if (first.StartsWith("-", StringComparison.Ordinal) && first != "--setup" && first != "--uninstall" && first != "--tool" && first != "--wheel") { Lang.Start(null); return; }
                if (a.Length == 0 || first == "--setup" || first == "--uninstall")
                {
                    string face = Face(exe, first);
                    if (face == "setup") { Installer.Real().SetupLanguage(); return; }
                }
                Lang.Start(Installer.Real().LanguageFile);
            }
            catch { Lang.Start(null); }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            string[] a = e.Args;
            string exe = Environment.ProcessPath ?? "";
            string first = a.Length > 0 ? a[0] : "";
            StartLanguage(a, exe, first);

            if (first == "--tool")
            {
                string[] rest = ExpandLists(a.Skip(2).ToArray());       // the helper's list is read and removed even when the tool is not one
                ToolInfo t = a.Length > 1 ? Tools.Find(a[1]) : null;
                if (t == null) { Refuse(); return; }
                Native.SetAppId("Underscore." + t.Id);
                Window w = t.Start(this, rest, Installer.DataFor(exe, t.Id), exe);
                if (w != null)
                {
                    try { w.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/icons/" + t.Id + ".ico")); } catch { }
                }
                return;
            }
            if (first == "--wheel" || first == "--wheel-test" || first == "--wheel-shot" || first == "--wheel-dragtest")
            {
                // the wheel uses the engines of the tools: they are told where their things are, as when a tool starts
                // (the wheel's own test puts them inside its test folder itself: hub review 7)
                string data = Installer.DataFor(exe, "wheel");
                string root = Path.GetDirectoryName(Path.GetDirectoryName(data)) ?? data;
                if (first != "--wheel-test")
                {
                    Morpher.AppPaths.Use(Path.Combine(root, "data", "morpher"), Path.Combine(root, "engines"));
                    Squeezer.AppPaths.Use(Path.Combine(root, "data", "squeezer"));
                }
                if (first == "--wheel")
                {
                    // only the real wheel's name, or a test's ("Underscore.Wheel.Test...."): never a second real wheel
                    // under a name of somebody's choosing (hub review 6)
                    string name = a.Length > 1 ? a[1] : Wheel.Host.DefaultName;
                    if (!Wheel.Host.ValidName(name) || a.Length > 3 || (a.Length > 2 && a[2] != "stop" && a[2] != "quiet")) { Refuse("the wheel's name is " + Wheel.Host.DefaultName + " (or a test's: " + Wheel.Host.DefaultName + ".Test.<letters>)"); return; }
                    if (a.Length > 2 && a[2] == "stop") { Wheel.Host.Stop(name); Shutdown(0); return; }
                    Native.SetAppId("Underscore.Wheel");
                    Wheel.Host.Run(this, exe, data, name, a.Length > 2 && a[2] == "quiet");
                    return;
                }
                if (first == "--wheel-test" && a.Length == 3)
                {
                    if (Exists(a[2])) { Refuse("the result file is already there: a test never writes over a file (" + a[2] + ")"); return; }
                    try { Installer.Pretend(a[1]); } catch (Exception ex) { Refuse(ex.Message); return; }
                    // its small test windows close on the way: the last one closing must not end the program with "0"
                    // before the test has said how it went (it did: a failed wheel test still ended with exit code 0)
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    Shutdown(Wheel.WheelTest.Run(a[1], a[2], exe));
                    return;
                }
                if (first == "--wheel-dragtest" && a.Length == 3)
                {
                    // it holds the real mouse for a few seconds: only by hand, with a test's own folder (hub review 6)
                    if (Exists(a[2])) { Refuse("the result file is already there: a test never writes over a file (" + a[2] + ")"); return; }
                    try { Installer.Pretend(a[1]); } catch (Exception ex) { Refuse(ex.Message); return; }
                    string folder = a[1], to = a[2];
                    Dispatcher.BeginInvoke(new Action(() => Wheel.WheelTest.DragTry(this, folder, to)));
                    return;
                }
                if (first == "--wheel-shot" && a.Length == 3)
                {
                    if (Exists(a[1])) { Refuse("the picture is already there: a test never writes over a file (" + a[1] + ")"); return; }
                    Wheel.WheelTest.Shot(this, a[1], a[2]);
                    return;
                }
                Refuse();       // a test switch with too few (or too many) words must never start the real wheel
                return;
            }
            if (first == "--ping" && a.Length > 1)
            {
                // proof that this copy starts: a NEW file only (a file that is already there is never written over)
                bool wrote = false;
                try { if (!File.Exists(a[1]) && !Directory.Exists(a[1])) { File.WriteAllText(a[1], "ok " + Installer.Version); wrote = true; } } catch { }
                Shutdown(wrote ? 0 : 2);
                return;
            }
            if (first == "--hold" && a.Length > 1)
            {
                // stays open (no window) while the file exists, 30 s at most: the self-test's "a copy is still open"
                for (int i = 0; i < 300 && File.Exists(a[1]); i++) System.Threading.Thread.Sleep(100);
                Shutdown(0);
                return;
            }
            if (first == "--selftest" && a.Length == 3)
            {
                if (Exists(a[2])) { Refuse("the result file is already there: a test never writes over a file (" + a[2] + ")"); return; }
                Shutdown(SelfTest.Run(a[1], a[2], exe));
                return;
            }

            // test modes: <sandbox folder> comes first, and it must be a test's own folder (Installer.Sandbox checks)
            if ((first == "--uitest" && a.Length == 3) || (first == "--uitest-setup" && a.Length == 3) || (first == "--shot" && a.Length == 4))
            {
                // the result (or the picture) is always a NEW file (family rule F8)
                if (Exists(a[2])) { Refuse("the result file is already there: a test never writes over a file (" + a[2] + ")"); return; }
                Installer pretend;
                try { pretend = Installer.Pretend(a[1]); }
                catch (Exception ex) { Refuse(ex.Message); return; }
                if (first == "--uitest") { var h = new HubWindow(pretend, exe); MainWindow = h; h.UiTest(a[2]); }
                else if (first == "--uitest-setup") { var s = new SetupWindow(pretend, exe, false); MainWindow = s; s.UiTest(a[2]); }
                else if (a[3].StartsWith("setup", StringComparison.Ordinal)) { var s = new SetupWindow(pretend, exe, false); MainWindow = s; s.Shot(a[2], a[3]); }
                else { var h = new HubWindow(pretend, exe); MainWindow = h; h.Shot(a[2], a[3]); }
                return;
            }
            // any other switch, or a known one with too few arguments: never a window (and never the real install)
            // (also "-tool" with one dash, a file name, anything: a plain start has NO words after the program's name)
            if (a.Length > 0 && first != "--setup" && first != "--uninstall") { Refuse(); return; }

            string face = Face(exe, first);
            if (face != "app")
            {
                Native.SetAppId("Underscore.Setup");
                var setup = new SetupWindow(Installer.Real(), exe, face == "uninstall");
                MainWindow = setup;
                setup.Show();
                return;
            }

            Native.SetAppId("Underscore.Hub");
            Installer real = Installer.Real();
            var hub = new HubWindow(real, exe);
            MainWindow = hub;
            hub.UsePlace();             // where it was last time, never bigger than the screen
            hub.Show();
            real.WheelWake();           // a wheel that is on but does not start with Windows starts when Underscore is opened
        }
    }
}
