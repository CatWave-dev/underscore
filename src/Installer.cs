using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Underscore
{
    // What the setup window lets you choose. The program itself is always in the Start menu.
    public sealed class InstallOptions
    {
        public bool HubDesktop;             // Underscore on the desktop
        public bool ToolsStart = true;      // every tool in the Start menu
        public bool ToolsDesktop;           // every tool on the desktop
        public bool Wheel = true;           // the wheel on, starting with Windows (the user's choice, 2026-12-11); settings can turn it off
        public string Language;             // "en", "fr": stored by the install or update (null: what is stored stays)
    }

    // Puts Underscore on the PC for the current user (no administrator), and takes it off again.
    // Everything it touches is listed here: one folder, shortcuts it made itself, one registry key.
    public sealed class Installer
    {
        public const string ExeName = "Underscore.exe";
        public const string Version = "0.10.0";

        public string InstallDir, StartMenuDir, DesktopDir, DataDir, RegistryKey;
        // the stored choice of language (Lang.FileName), ONE file for the app, every tool, the wheel and the uninstall
        // page: in the data folder of all tools (the folder that holds data\<tool>, see DataFor); a test's in its sandbox
        public string LanguageFile;
        public string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";       // Windows' own list of what starts with it
        public string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";     // where Task Manager keeps "off" for a line of that list
        public string WheelName = Wheel.Host.DefaultName;                              // the name the running wheel is known by
        public bool Sandbox;

        public string InstalledExe { get { return Path.Combine(InstallDir, ExeName); } }

        // Installed = the program is there AND its line in Windows' list of installed apps points at it AND no uninstall
        // is waiting to remove its folder. A folder left without its line (a first install that failed half way, an
        // uninstall whose folder could not go yet) is NOT installed: the next setup is a first install, every choice
        // offered (round 3, hub review 1).
        public bool IsInstalled { get { return File.Exists(InstalledExe) && HasEntry && !BeingRemoved; } }

        public bool HasEntry
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegistryKey))
                    {
                        string u = k == null ? null : k.GetValue("UninstallString") as string;
                        return u != null && u.IndexOf(InstalledExe, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch { return false; }
            }
        }

        // an uninstall left its mark in the folder: the folder goes once the program that did it has closed
        public bool BeingRemoved { get { return File.Exists(Path.Combine(InstallDir, RemovingMark)); } }

        // the real places
        public static Installer Real()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new Installer
            {
                InstallDir = Path.Combine(local, "Programs", "Underscore"),
                StartMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Underscore"),
                DesktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                DataDir = Path.Combine(local, "Underscore"),
                LanguageFile = Path.Combine(DataRoot(), Lang.FileName),
                RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Underscore"
            };
        }

        // a pretend PC inside one folder, with its own registry key: for the tests
        // Each folder has a registry key of ITS OWN (named by the folder's path), and its own name for the wheel: two
        // tests that run at the same time (two checks from two sessions) never touch each other's.
        public const string TestKeys = @"Software\UnderscoreSelfTest";
        public string TestKeyRoot = "", TestFolder = "";

        public static string TestKey(string dir) { return TestKeys + "\\" + Fnv(Path.GetFullPath(dir).TrimEnd('\\')); }

        // the same eight letters for the same path, in every program (tools\check.ps1 has the same sum)
        internal static string Fnv(string text)
        {
            uint h = 2166136261;
            foreach (char c in text.ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return h.ToString("x8");
        }

        public static Installer ForTest(string dir)
        {
            string root = TestKey(dir);
            return new Installer
            {
                Sandbox = true,
                TestKeyRoot = root,
                TestFolder = Path.GetFullPath(dir).TrimEnd('\\'),
                InstallDir = Path.Combine(dir, "Programs", "Underscore"),
                StartMenuDir = Path.Combine(dir, "StartMenu", "Underscore"),
                DesktopDir = Path.Combine(dir, "Desktop"),
                DataDir = Path.Combine(dir, "Data", "Underscore"),
                LanguageFile = Path.Combine(dir, "Data", "Underscore", Lang.FileName),
                RegistryKey = root + @"\Uninstall\Underscore",
                RunKey = root + @"\Run",
                ApprovedKey = root + @"\StartupApproved\Run",
                ClassesKey = root + @"\Classes",
                WheelName = Wheel.Host.DefaultName + ".Test." + root.Substring(root.Length - 8)
            };
        }

        // a test's registry key goes, and the parent too once no other test has one in it
        public void RemoveTestKey()
        {
            if (!Sandbox || !TestKeyRoot.StartsWith(TestKeys + "\\", StringComparison.Ordinal)) return;
            try { Registry.CurrentUser.DeleteSubKeyTree(TestKeyRoot, false); } catch { }
            try
            {
                bool empty;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(TestKeys)) empty = k != null && k.SubKeyCount == 0 && k.ValueCount == 0;
                if (empty) Registry.CurrentUser.DeleteSubKey(TestKeys, false);
            }
            catch { }       // another test made its key in the meantime: it stays
        }

        // A test mode is over: its registry key goes, and the folder it was given (it was new, or held only its mark:
        // Pretend) is removed again, so that the next test finds it new.
        public void EndTest()
        {
            if (!Sandbox) return;
            RemoveTestKey();
            try { WipeTestFolder(TestFolder); } catch { }
        }

        // A test's result or picture is always a NEW file: one that is already there is never written over (F8).
        internal static bool WriteNew(string file, IEnumerable<string> lines)
        {
            try
            {
                string full = Path.GetFullPath(file);
                Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
                using (var f = new FileStream(full, FileMode.CreateNew, FileAccess.Write))
                using (var w = new StreamWriter(f, new UTF8Encoding(false)))
                    foreach (string l in lines) w.WriteLine(l);
                return true;
            }
            catch { return false; }
        }

        // A test's folder is wiped: never through a link (a junction inside it would otherwise lead the clean-up to
        // files elsewhere: their read-only mark would be taken off). Links are removed as links first.
        internal static void WipeTestFolder(string dir)
        {
            if (!Directory.Exists(dir)) return;
            if (!File.Exists(Path.Combine(dir, TestMark))) throw new Exception("this folder was not made by a test, so it is not wiped: " + dir);
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new Exception("this folder is a link, so it is not wiped: " + dir);
            var walk = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = true };
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                string d = pending.Pop();
                foreach (string e in Directory.EnumerateFileSystemEntries(d, "*", walk))
                {
                    FileAttributes a;
                    try { a = File.GetAttributes(e); } catch { continue; }
                    if ((a & FileAttributes.ReparsePoint) != 0)
                    {
                        // the link itself goes; what it points at is never entered
                        try { if ((a & FileAttributes.Directory) != 0) Directory.Delete(e, false); else { File.SetAttributes(e, FileAttributes.Normal); File.Delete(e); } } catch { }
                        continue;
                    }
                    if ((a & FileAttributes.Directory) != 0) { pending.Push(e); continue; }
                    if ((a & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0) { try { File.SetAttributes(e, FileAttributes.Normal); } catch { } }
                }
            }
            Directory.Delete(dir, true);
        }

        // A test's pretend PC, CHECKED: the folder must be a test's own. It has "underscore" in its path, it is not a
        // link, it is new, empty, or carries a test's mark, and none of its places is a real one. Throws with the reason.
        // (Every test mode goes through here: a wrong folder on a command line must never reach the real Underscore.)
        public const string TestMark = ".underscore-test";

        public static Installer Pretend(string dir) { return Pretend(dir, Real()); }

        // 'real' = where the real Underscore is (the self-test passes a made-up one, so that the check "this folder holds
        // the real Underscore" is really tried). The places are looked at FIRST, before what is in the folder.
        internal static Installer Pretend(string dir, Installer real)
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\');
            if (full.IndexOf("underscore", StringComparison.OrdinalIgnoreCase) < 0) throw new Exception("the sandbox folder must have 'underscore' in its path: " + full);
            Installer t = ForTest(full);
            // not inside the real Underscore's folders either (a new folder in there would pass every check above), and
            // not a folder that holds them
            foreach (string his in new[] { real.InstallDir, real.DataDir, real.StartMenuDir })
                if (Within(full, his) || Within(his, full)) throw new Exception("this folder is inside the real Underscore (or holds it), so it is not used: " + full);
            foreach (string his in new[] { real.InstallDir, real.DataDir, real.StartMenuDir, real.DesktopDir })
            {
                if (Same(full, his)) throw new Exception("this is a real folder of Underscore or of Windows, so it is not used: " + full);
                foreach (string mine in new[] { t.InstallDir, t.DataDir, t.StartMenuDir, t.DesktopDir })
                    if (Same(mine, his)) throw new Exception("this folder holds the real Underscore, so it is not used: " + full);
            }
            if (File.Exists(full)) throw new Exception("this is a file, not a folder: " + full);
            if (Directory.Exists(full))
            {
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) throw new Exception("this folder is a link, so it is not used: " + full);
                string[] inside = Directory.GetFileSystemEntries(full);
                bool marked = File.Exists(Path.Combine(full, TestMark));
                if (!marked && inside.Length > 0) throw new Exception("this folder was not made by a test, so it is not used: " + full);
                // a test's own folder is used again only when nothing but its mark is in it: whatever is there now may have
                // been put there by somebody since (a test removes what it made when it ends)
                if (marked && inside.Length > 1) throw new Exception("this test folder holds things a test did not leave in it, so it is not used (empty it first): " + full);
            }
            Directory.CreateDirectory(full);
            string mark = Path.Combine(full, TestMark);
            if (!File.Exists(mark)) File.WriteAllText(mark, "made by a test of Underscore: the next test may wipe this folder");
            return t;
        }

        // path is folder itself, or lies somewhere inside it
        static bool Within(string path, string folder)
        {
            try
            {
                string p = Path.GetFullPath(path).TrimEnd('\\'), f = Path.GetFullPath(folder).TrimEnd('\\');
                return string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }      // cannot tell: treated as inside (refused)
        }

        static bool Same(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        public bool RunningInstalled(string exe) { return !string.IsNullOrEmpty(exe) && Same(exe, InstalledExe); }

        // other running copies of the installed program: the app, or a tool in the middle of a job
        public int OthersRunning()
        {
            int n = 0, me = Environment.ProcessId;
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
            {
                try { if (p.Id != me && Same(p.MainModule.FileName, InstalledExe)) n++; }
                catch { }
                finally { p.Dispose(); }
            }
            return n;
        }

        // ---------------------------------------------------------------- the wheel (the part that stays in the background)

        const string RunValue = "Underscore Wheel";
        string WheelOffFile { get { return Path.Combine(DataDir, "wheel.off"); } }
        string WheelNoStartFile { get { return Path.Combine(DataDir, "wheel.nostart"); } }

        // His choice in settings (2026-12-12): the wheel is on, but it is not a startup app. It then runs from the moment
        // Underscore is opened until Windows is shut down.
        public bool WheelNoStart { get { return File.Exists(WheelNoStartFile); } }

        // the wheel is wanted: settings did not turn it off (it may or may not start with Windows)
        public bool WheelOn { get { return IsInstalled && !WheelTurnedOff && (WheelStarts || WheelNoStart); } }

        // It runs although it is not "on" for us: Task Manager switched its start off, and it was started anyway (it ran
        // already, or he started it). Settings then say "on, not a startup app", never "off" (hub review 8).
        public bool WheelRunsAnyway { get { return IsInstalled && !WheelTurnedOff && !WheelOn && WheelRunning; } }

        // Start with Windows, or not. "" or why not.
        public string SetWheelStart(bool start)
        {
            try
            {
                if (!IsInstalled) return Lang.T("install Underscore first");
                Directory.CreateDirectory(DataDir);
                if (start)
                {
                    try { File.Delete(WheelNoStartFile); } catch { }
                    ForgetStartupChoice();          // he ticks it HERE: an "off" set in Task Manager no longer stands
                    if (!WheelTurnedOff) using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(RunValue, "\"" + InstalledExe + "\" --wheel");
                }
                else
                {
                    File.WriteAllText(WheelNoStartFile, "the wheel does not start with Windows (chosen in settings)");
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true)) { if (k != null) k.DeleteValue(RunValue, false); }
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Underscore was opened: a wheel that is on but is not a startup app starts now
        public void WheelWake()
        {
            try { if (!Sandbox && WheelOn && !WheelRunning) Wheel.Host.Launch(InstalledExe, WheelName); } catch { }
        }

        // it starts with Windows: the line in Windows' list is there and points at the installed program
        public bool WheelStarts
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    {
                        string v = k == null ? null : k.GetValue(RunValue) as string;
                        if (v == null || v.IndexOf(InstalledExe, StringComparison.OrdinalIgnoreCase) < 0) return false;
                    }
                    return !WheelOffInWindows;
                }
                catch { return false; }
            }
        }

        // Switched off in Task Manager's "Startup" list: Windows keeps that in a key of its own (first byte odd = off).
        // Then it is off for us too: an update must not start it behind the user's back.
        public bool WheelOffInWindows
        {
            get
            {
                try
                {
                    using (RegistryKey a = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                    {
                        byte[] b = a == null ? null : a.GetValue(RunValue) as byte[];
                        return b != null && b.Length > 0 && (b[0] & 1) == 1;
                    }
                }
                catch { return false; }
            }
        }

        // What Task Manager noted about OUR line (on or off) is dropped: when he turns the wheel on in settings, and
        // when Underscore is uninstalled (a note about a line that is gone would make the next install start "off").
        void ForgetStartupChoice()
        {
            try { using (RegistryKey a = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) { if (a != null) a.DeleteValue(RunValue, false); } }
            catch { }
        }

        // our line in Windows' list of what starts with it: taken out only if it is ours (it starts the installed program)
        void RemoveRunLine()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                string v = k == null ? null : k.GetValue(RunValue) as string;
                if (v != null && v.IndexOf(InstalledExe, StringComparison.OrdinalIgnoreCase) >= 0) k.DeleteValue(RunValue, false);
            }
        }

        public bool WheelRunning { get { return Wheel.Host.Running(WheelName); } }
        public bool WheelTurnedOff { get { return File.Exists(WheelOffFile); } }

        // On: it starts now, and with Windows unless he chose otherwise. Off: it stops now and stays off (also after an
        // update). "" or why not.
        public string SetWheel(bool on)
        {
            try
            {
                if (on)
                {
                    if (!IsInstalled) return Lang.T("install Underscore first");
                    // (an update only comes here when Task Manager did NOT switch it off: see Install)
                    if (!WheelNoStart) { ForgetStartupChoice(); using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(RunValue, "\"" + InstalledExe + "\" --wheel"); }
                    try { File.Delete(WheelOffFile); } catch { }
                    if (!Sandbox && !WheelRunning) Wheel.Host.Launch(InstalledExe, WheelName);
                }
                else
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true)) { if (k != null) k.DeleteValue(RunValue, false); }
                    try { Directory.CreateDirectory(DataDir); File.WriteAllText(WheelOffFile, "the wheel was turned off in settings"); } catch { }
                    Wheel.Host.Stop(WheelName);
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        public string IconFile(string id) { return Path.Combine(InstallDir, "icons", id + ".ico"); }

        // where a tool keeps its settings and logs
        public static string DataFor(string exe, string toolId)
        {
            return Path.Combine(DataRoot(), "data", toolId);
        }

        // the folder that holds data\<tool> (and the stored language): %LOCALAPPDATA%\Underscore for the one-file
        // program; the project build stays in its own folder
        public static string DataRoot()
        {
            bool singleFile = string.IsNullOrEmpty(typeof(Installer).Assembly.Location);
            return singleFile ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Underscore")
                              : AppContext.BaseDirectory.TrimEnd('\\');
        }

        // the language a setup opens in: the stored choice when Underscore is installed (an update), else Windows' own
        // (a test's UNDERSCORE_LANG first, as at every start)
        public string SetupLanguage() { return Lang.Start(IsInstalled ? LanguageFile : null); }

        // the wheel is running: it is started again (so that its words change), the way its on/off switch does it.
        // A test's sandbox never starts a real one: there it is only asked to end.
        public void WheelRestart()
        {
            try
            {
                if (!WheelRunning) return;
                Wheel.Host.Stop(WheelName);
                if (!Sandbox && WheelOn && !WheelRunning) Wheel.Host.Launch(InstalledExe, WheelName);
            }
            catch { }
        }

        // ---------------------------------------------------------------- shortcuts

        // Made with Windows' own shortcut object, in its Unicode form: a user name or a folder with letters outside
        // the PC's old code page (Chinese, emoji ...) works too. (The scripting object used before could not save those.)

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkObject { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr idList);
            void SetIDList(IntPtr idList);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relative, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        internal static void MakeShortcut(string file, string target, string arguments, string icon, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var link = (IShellLinkW)new ShellLinkObject();
            try
            {
                link.SetPath(target);
                link.SetArguments(arguments ?? "");
                link.SetWorkingDirectory(Path.GetDirectoryName(target));
                link.SetDescription(description ?? "");
                if (File.Exists(icon)) link.SetIconLocation(icon, 0);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(file, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        // what a shortcut starts: the program and its arguments ("" when it cannot be read)
        public static string[] ReadShortcut(string file)
        {
            try
            {
                if (!File.Exists(file)) return new[] { "", "" };
                var link = (IShellLinkW)new ShellLinkObject();
                try
                {
                    ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(file, 0);
                    var path = new StringBuilder(2048);
                    var args = new StringBuilder(4096);
                    link.GetPath(path, path.Capacity, IntPtr.Zero, 4);          // 4 = as it is written (not looked up, not shortened)
                    link.GetArguments(args, args.Capacity);
                    return new[] { path.ToString(), args.ToString() };
                }
                finally { Marshal.FinalReleaseComObject(link); }
            }
            catch { return new[] { "", "" }; }
        }

        // a shortcut that Underscore made: it starts OUR exe. Anything else with the same name is left alone.
        bool IsOurs(string file)
        {
            return File.Exists(file) && Same(ReadShortcut(file)[0], InstalledExe);
        }

        string ToolLink(string dir, ToolInfo t) { return Path.Combine(dir, t.Name + ".lnk"); }
        string HubLink(string dir) { return Path.Combine(dir, "Underscore.lnk"); }

        public bool HasToolStart(ToolInfo t) { return IsOurs(ToolLink(StartMenuDir, t)); }
        public bool HasToolDesktop(ToolInfo t) { return IsOurs(ToolLink(DesktopDir, t)); }
        public bool HasHubDesktop { get { return IsOurs(HubLink(DesktopDir)); } }

        // an install is under way: its shortcuts are made before its line in Windows' list is written
        bool installing;

        // "" or why it could not be done
        string Switch(string file, bool on, string arguments, string iconId, string description)
        {
            try
            {
                if (!IsInstalled && !(installing && File.Exists(InstalledExe))) return Lang.T("install Underscore first");
                if (File.Exists(file) && !IsOurs(file)) return Lang.F("another shortcut with that name is already there ({0}): it was left alone", file);
                if (on) MakeShortcut(file, InstalledExe, arguments, IconFile(iconId), description);
                else if (File.Exists(file)) File.Delete(file);
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // a shortcut's description (the tip Windows shows on it) is in the language of the moment it is made
        public string SetToolStart(ToolInfo t, bool on) { return Switch(ToolLink(StartMenuDir, t), on, "--tool " + t.Id, t.Id, t.Name + ": " + Lang.T(t.Tagline)); }
        public string SetToolDesktop(ToolInfo t, bool on) { return Switch(ToolLink(DesktopDir, t), on, "--tool " + t.Id, t.Id, t.Name + ": " + Lang.T(t.Tagline)); }
        public string SetHubDesktop(bool on) { return Switch(HubLink(DesktopDir), on, "", "underscore", HubDescription()); }
        static string HubDescription() { return "Underscore: " + Lang.T("small tools, one place"); }

        // ---------------------------------------------------------------- "Underscore" in Explorer's right-click menu
        //
        // His wish (2026-12-12): "could you add the underscore app to right click on folders/files?", switched on and off
        // in the app's settings, not in the setup program. It is written for this user only (no administrator), and only
        // by the installed program when HE installs, updates or flips the switch.
        // Each line starts the small helper (UnderscoreMenu.exe) with a tool and the thing that was clicked: Explorer
        // starts one helper per selected file, and the helpers gather into ONE tool window (see ..\menu\Stub.cs).
        // On Windows 11 such lines sit under "Show more options" (or shift + right click): only packaged apps get into
        // the short menu.

        public string ClassesKey = @"Software\Classes";
        public string MenuExe { get { return Path.Combine(InstallDir, "UnderscoreMenu.exe"); } }
        string MenuOffFile { get { return Path.Combine(DataDir, "menu.off"); } }
        public bool MenuTurnedOff { get { return File.Exists(MenuOffFile); } }

        sealed class MenuLine
        {
            public readonly string Key, Words, Tool;          // Words: the English (Lang.K); written in the chosen language
            public MenuLine(string key, string words, string tool) { Key = key; Words = words; Tool = tool; }
        }

        static readonly MenuLine[] ForFiles =
        {
            new MenuLine("1rename", Lang.K("rename"), "renamer"), new MenuLine("2compress", Lang.K("pack or make smaller"), "squeezer"), new MenuLine("3convert", Lang.K("convert"), "morpher"),
            new MenuLine("4edit", Lang.K("edit"), "cutter"), new MenuLine("5move", Lang.K("copy or move"), "hauler")
        };
        static readonly MenuLine[] ForFolders =
        {
            new MenuLine("1rename", Lang.K("rename"), "renamer"), new MenuLine("2compress", Lang.K("pack"), "squeezer"), new MenuLine("3size", Lang.K("what takes the space"), "sizer"),
            new MenuLine("4find", Lang.K("find inside"), "finder"), new MenuLine("5move", Lang.K("copy or move"), "hauler")
        };
        static readonly MenuLine[] ForInside =
        {
            new MenuLine("1find", Lang.K("find in this folder"), "finder"), new MenuLine("2size", Lang.K("what takes the space here"), "sizer")
        };
        static readonly string[] MenuPlaces = { "*", "Directory", @"Directory\Background" };

        // it is in the menu, and its lines start OUR helper
        public bool MenuOn
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ClassesKey + @"\*\shell\Underscore\shell\1rename\command"))
                    {
                        string v = k == null ? null : k.GetValue("") as string;
                        return v != null && v.IndexOf(MenuExe, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch { return false; }
            }
        }

        // the helper is written out of this program (and refreshed at every install and update)
        void WriteMenuHelper()
        {
            using (Stream from = typeof(Installer).Assembly.GetManifestResourceStream("UnderscoreMenu.exe"))
            {
                if (from == null) return;
                string part = MenuExe + ".new";
                using (var to = File.Create(part)) from.CopyTo(to);
                for (int i = 0; ; i++)
                {
                    try { File.Move(part, MenuExe, true); break; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // a helper that is just running lets go within a second (Windows says "in use" or "access denied")
                        if (i >= 20) { try { File.Delete(part); } catch { } break; }
                        System.Threading.Thread.Sleep(100);
                    }
                }
            }
        }

        void WriteMenu(string place, MenuLine[] lines, string what)
        {
            string top = ClassesKey + "\\" + place + @"\shell\Underscore";
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(top))
            {
                k.SetValue("MUIVerb", "Underscore");
                k.SetValue("Icon", InstalledExe);
                k.SetValue("SubCommands", "");                  // its lines are the keys under "shell"
                k.SetValue("MultiSelectModel", "Player");       // offered for any number of selected things
            }
            foreach (MenuLine l in lines)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(top + @"\shell\" + l.Key))
                {
                    k.SetValue("MUIVerb", Lang.T(l.Words));
                    k.SetValue("Icon", IconFile(l.Tool));
                    k.SetValue("MultiSelectModel", "Player");
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(top + @"\shell\" + l.Key + @"\command"))
                    k.SetValue("", "\"" + MenuExe + "\" " + l.Tool + " \"" + what + "\"");
            }
        }

        // only the three keys called "Underscore" that WriteMenu makes
        void RemoveMenuKeys()
        {
            foreach (string place in MenuPlaces)
                Registry.CurrentUser.DeleteSubKeyTree(ClassesKey + "\\" + place + @"\shell\Underscore", false);
        }

        // On: "Underscore" is in the right-click menu of files and folders. Off: it is taken out and stays out (also after
        // an update). "" or why not.
        public string SetMenu(bool on)
        {
            try
            {
                if (on && !IsInstalled) return Lang.T("install Underscore first");
                RemoveMenuKeys();
                Directory.CreateDirectory(DataDir);
                if (on)
                {
                    if (!File.Exists(MenuExe)) WriteMenuHelper();
                    if (!File.Exists(MenuExe)) return Lang.T("the small helper for the menu could not be written");
                    WriteMenu("*", ForFiles, "%1");
                    WriteMenu("Directory", ForFolders, "%1");
                    WriteMenu(@"Directory\Background", ForInside, "%V");
                    try { File.Delete(MenuOffFile); } catch { }
                }
                else File.WriteAllText(MenuOffFile, "the right-click menu was turned off in settings");
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ---------------------------------------------------------------- Windows 11: the full right-click menu at once
        //
        // Windows 11 puts other programs' lines under "Show more options". A setting of Windows itself, for this user,
        // brings the full menu back at once, for EVERY right-click, not only for our lines. He asked whether there was
        // a way and chose it ("Yes, add the switch", 2026-12-12). It is off unless he ticks it in settings, it shows
        // after he signs out and in again, and unticking (or uninstalling, if we were the ones who set it) puts
        // Windows' short menu back.

        const string FullMenuClsid = "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
        string FullMenuFile { get { return Path.Combine(DataDir, "fullmenu.on"); } }
        public static bool IsWindows11 { get { return Environment.OSVersion.Version.Build >= 22000; } }

        public bool FullMenu
        {
            get
            {
                // The key alone does nothing: Windows only obeys when its (Default) value is SET, to an empty text.
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ClassesKey + @"\CLSID\" + FullMenuClsid + @"\InprocServer32")) return k != null && k.GetValue("") is string; }
                catch { return false; }
            }
        }

        // Only what Underscore itself wrote is ever taken back (SAFETY AUDIT 4: on his PC this setting was there a month
        // before Underscore). The mark says WHAT was written: "key" (the whole entry was not there), "sub" (only its
        // inner key), "value" (the key was there, without its value). Already set = nothing is written, no mark.
        // A mark of an older version (other words in it) cannot tell: then nothing is removed.
        public static readonly string FullMenuKept = Lang.K("left on: Windows' full menu was there before Underscore (only what Underscore set is ever taken back)");

        static bool KeyThere(string key)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k != null;
        }

        public string SetFullMenu(bool on)
        {
            try
            {
                string key = ClassesKey + @"\CLSID\" + FullMenuClsid, sub = key + @"\InprocServer32";
                Directory.CreateDirectory(DataDir);
                if (on)
                {
                    if (FullMenu) return "";
                    string made = !KeyThere(key) ? "key" : !KeyThere(sub) ? "sub" : "value";
                    File.WriteAllText(FullMenuFile, made);         // written first: a crash in between leaves a mark, never a setting nobody knows was ours
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(sub)) k.SetValue("", "");
                }
                else
                {
                    string made = "";
                    try { if (File.Exists(FullMenuFile)) made = File.ReadAllText(FullMenuFile).Trim(); } catch { }
                    if (made == "key") Registry.CurrentUser.DeleteSubKeyTree(key, false);
                    else if (made == "sub") Registry.CurrentUser.DeleteSubKeyTree(sub, false);
                    else if (made == "value") { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(sub, true)) { if (k != null) k.DeleteValue("", false); } }
                    try { File.Delete(FullMenuFile); } catch { }
                    if (FullMenu) return Lang.T(FullMenuKept);
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ---------------------------------------------------------------- install

        void WriteIcons()
        {
            Directory.CreateDirectory(Path.Combine(InstallDir, "icons"));
            var ids = new List<string> { "underscore" };
            foreach (ToolInfo t in Tools.All) ids.Add(t.Id);
            foreach (string id in ids)
            {
                try
                {
                    var res = Application.GetResourceStream(new Uri("icons/" + id + ".ico", UriKind.Relative));
                    if (res == null) continue;
                    using (res.Stream)
                    using (var f = File.Create(IconFile(id))) res.Stream.CopyTo(f);
                }
                catch { }
            }
        }

        // Copies the program (the exe, and its side files when it is not a one-file build) into InstallDir, adds the
        // Start menu entries and the line in Windows' list of installed apps. Running it again = update: the choices
        // already made are kept, the options are only used the first time. Each thing done is told to 'say'.
        // "" or why it could not be done.
        // a wheel that was stopped for an install or uninstall that then did not happen is started again
        void WheelBack(bool wasRunning)
        {
            if (!wasRunning || Sandbox || WheelTurnedOff || !IsInstalled) return;
            try { if (!WheelRunning) Wheel.Host.Launch(InstalledExe, WheelName); } catch { }
        }

        // Copies the program's own files into InstallDir. "" or the real reason it could not (OTHER PC 4: a full drive or
        // a virus scanner used to be told as "Underscore is open").
        string CopyProgram(string sourceExe)
        {
            // Only the program's own files: the exe alone when it is the one-file program, else the exe and what was
            // built next to it under the same name. Never "everything called setup.*" beside a renamed setup.
            string from = Path.GetDirectoryName(sourceExe);
            string stem = Path.GetFileNameWithoutExtension(sourceExe);
            var files = new List<string> { sourceExe };
            if (File.Exists(Path.Combine(from, stem + ".dll")))
                foreach (string more in new[] { ".dll", ".deps.json", ".runtimeconfig.json", ".pdb" })
                    if (File.Exists(Path.Combine(from, stem + more))) files.Add(Path.Combine(from, stem + more));
            foreach (string f in files)
            {
                string ext = Path.GetFileName(f).Substring(stem.Length);
                string to = Path.Combine(InstallDir, "Underscore" + ext), fresh = to + ".new";
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        // written beside its place first, then put there in one step: a copy cut short (a full
                        // drive, a virus scanner) never leaves half a program where the shortcuts point
                        File.Copy(f, fresh, true);
                        File.Move(fresh, to, true);
                        break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // the place can be held for a moment (a scanner, or the wheel that was just asked to end and whose
                        // program is not quite gone: Windows then says "in use" or "access denied"): tried again for 5 s
                        int code = ex.HResult & 0xFFFF;
                        bool held = code == 32 || code == 33 || ex is UnauthorizedAccessException;
                        if (!held || attempt >= 14)
                        {
                            try { File.Delete(fresh); } catch { }
                            return CopyTrouble(ex, InstallDir, InUse(to) || OthersRunning() > 0);
                        }
                        System.Threading.Thread.Sleep(350);
                    }
                }
            }
            return "";
        }

        // the file is held by a program (Windows refuses to replace a running program with "access denied")
        static bool InUse(string file)
        {
            try
            {
                if (!File.Exists(file)) return false;
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (IOException ex) { int c = ex.HResult & 0xFFFF; return c == 32 || c == 33; }
            catch { return false; }
        }

        // what went wrong with a copy, in plain words, then what to do
        internal static string CopyTrouble(Exception ex, string dir, bool inUse = false)
        {
            int code = ex.HResult & 0xFFFF;
            if (code == 32 || code == 33 || inUse) return Lang.T("Underscore (or one of its tools) is open: close them, then try again");
            if (code == 112 || code == 39) return Lang.T("the drive is full: free some space on it, then try again");
            if (code == 225 || code == 226) return Lang.T("Windows' virus protection stopped the copy (it took the file for unsafe)");
            if (code == 2 || code == 3) return Lang.T("the setup file could not be read any more (a virus scanner may have taken it away): get it again, then try again");
            if (ex is UnauthorizedAccessException) return Lang.F("Windows did not allow writing into {0} (a virus scanner may be checking it): try again in a moment", dir);
            return Lang.F("the program could not be copied into {0} ({1}): try again", dir, ex.Message.TrimEnd('.'));
        }

        public string Install(string sourceExe, InstallOptions options = null, Action<string> say = null)
        {
            bool wheelWas = false;
            try
            {
                if (string.IsNullOrEmpty(sourceExe) || !File.Exists(sourceExe)) return Lang.T("cannot find the running program");
                if (say == null) say = text => { };
                if (options == null) options = new InstallOptions();
                bool first = !IsInstalled;
                string from = Path.GetDirectoryName(sourceExe);
                bool copying = !Same(from, InstallDir);
                // An uninstall is still waiting to remove this folder (its last page is open, or it was just closed). Its
                // mark only goes once the new copy is really in place (hub review 1): taken away first, a copy that then
                // fails would leave a folder that nobody removes any more, and the page's "the folder goes" untrue.
                if (BeingRemoved && copying)
                {
                    if (OthersRunning() > 0) return Lang.T("Underscore is still being taken off this PC: close its window (the one that says it was removed), then try again");
                    for (int i = 0; i < 30 && BeingRemoved; i++) System.Threading.Thread.Sleep(100);     // it looks once a second: let it finish
                }
                wheelWas = WheelRunning;
                if (wheelWas)
                {
                    Wheel.Host.Stop(WheelName);          // it is the installed program too: it must let go of the file
                    for (int i = 0; i < 30 && WheelRunning; i++) System.Threading.Thread.Sleep(100);
                }
                Directory.CreateDirectory(InstallDir);
                string mark = Path.Combine(InstallDir, RemovingMark);
                if (copying)
                {
                    string trouble = CopyProgram(sourceExe);
                    if (trouble.Length == 0 && File.Exists(mark))
                    {
                        // the new copy is in place: now the waiting uninstall may give up. It looks once a second; if it was
                        // just removing the program as the mark went, the copy is made once more.
                        try { File.Delete(mark); } catch { }
                        System.Threading.Thread.Sleep(1500);
                        if (!File.Exists(InstalledExe)) { Directory.CreateDirectory(InstallDir); trouble = CopyProgram(sourceExe); }
                    }
                    if (trouble.Length > 0) { WheelBack(wheelWas); return trouble; }
                }
                else { try { File.Delete(mark); } catch { } }
                say(Lang.F("the program is in  {0}", InstallDir));
                if (options.Language != null) Lang.Write(LanguageFile, options.Language);       // the language chosen in the setup
                installing = true;
                WriteIcons();
                MakeShortcut(HubLink(StartMenuDir), InstalledExe, "", IconFile("underscore"), HubDescription());
                var inStart = new List<string> { "Underscore" };
                var onDesktop = new List<string>();
                if (first)
                {
                    if (options.HubDesktop) SetHubDesktop(true);
                    foreach (ToolInfo t in Tools.All)
                    {
                        if (options.ToolsStart) SetToolStart(t, true);
                        if (options.ToolsDesktop) SetToolDesktop(t, true);
                    }
                }
                else
                {
                    // an update: refresh the shortcuts that are there, add none
                    if (HasHubDesktop) SetHubDesktop(true);
                    foreach (ToolInfo t in Tools.All) { if (HasToolStart(t)) SetToolStart(t, true); if (HasToolDesktop(t)) SetToolDesktop(t, true); }
                }
                if (HasHubDesktop) onDesktop.Add("Underscore");
                foreach (ToolInfo t in Tools.All) { if (HasToolStart(t)) inStart.Add(t.Name); if (HasToolDesktop(t)) onDesktop.Add(t.Name); }
                say(Lang.F("Start menu:  {0}", string.Join(", ", inStart)));
                say(Lang.F("desktop:  {0}", onDesktop.Count == 0 ? Lang.T("nothing") : string.Join(", ", onDesktop)));
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegistryKey))
                {
                    k.SetValue("DisplayName", "Underscore");
                    k.SetValue("DisplayVersion", Version);
                    k.SetValue("Publisher", "Underscore");
                    k.SetValue("InstallLocation", InstallDir);
                    k.SetValue("DisplayIcon", InstalledExe);
                    k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    long kb = 0;
                    foreach (string f in Directory.GetFiles(InstallDir, "*", SearchOption.AllDirectories)) kb += new FileInfo(f).Length / 1024;
                    k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
                }
                say(Lang.T("it is in Windows' list of installed apps"));
                if (options.Wheel && !WheelTurnedOff && !WheelOffInWindows)
                {
                    string w = SetWheel(true);
                    say(w.Length > 0 ? Lang.F("the wheel could not be turned on: {0}", w)
                        : WheelNoStart ? Lang.T("the wheel is on: hold shift while you drag files (it does not start with Windows: your choice in settings)")
                        : Lang.T("the wheel is on: hold shift while you drag files (it starts with Windows; settings can change that)"));
                }
                else say(Lang.T("the wheel is off (settings can turn it on)"));
                try { WriteMenuHelper(); } catch { }
                if (!MenuTurnedOff)
                {
                    string m = SetMenu(true);
                    say(m.Length == 0 ? Lang.T("right-click menu: \"Underscore\" is there for files and folders (settings can turn it off)") : Lang.F("the right-click menu could not be set: {0}", m));
                }
                else say(Lang.T("the right-click menu is off (settings can turn it on)"));
                return "";
            }
            catch (Exception ex)
            {
                try { foreach (string left in Directory.GetFiles(InstallDir, "*.new")) File.Delete(left); } catch { }      // no half copy stays behind
                WheelBack(wheelWas);
                return ex.Message;
            }
            finally { installing = false; }
        }

        // ---------------------------------------------------------------- uninstall

        // the folder is ours only if it is called Underscore, holds our exe, and sits where an install puts it
        bool LooksLikeOurs(string dir)
        {
            try
            {
                if (!string.Equals(Path.GetFileName(dir.TrimEnd('\\')), "Underscore", StringComparison.OrdinalIgnoreCase)) return false;
                if (!File.Exists(Path.Combine(dir, ExeName))) return false;
                string parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\')) ?? "";
                return string.Equals(Path.GetFileName(parent), "Programs", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // The small command that removes the program's folder once the program has closed. It looks once a second, for
        // as long as it takes (a day at most): the page that says "the program folder goes when this window closes"
        // may stay open for a long time. Each time it first checks that the folder still carries the mark the uninstall
        // left in it (an install into the same folder takes the mark away: then the command gives up); then it tries to
        // remove the program itself, which Windows refuses while it runs; only when that is gone does the folder go.
        // The folder is handed over in variables of its own, never glued into the command: whatever its name holds
        // (%, &, !, quotes), the command stays the same and can only ever mean that one folder.
        // /d: nothing of the user's own cmd set-up runs. /v:off: a "!" in a name is never read as a variable.
        internal const string RemovingMark = ".removing";

        internal static ProcessStartInfo RemoveLater(string folder)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/d /v:off /c for /l %i in (1,1,86400) do (ping -n 2 127.0.0.1 >nul & (if not exist \"%U_MARK%\" exit) & del /f /q \"%U_EXE%\" 2>nul & (if not exist \"%U_EXE%\" (rmdir /s /q \"%U_DIR%\" 2>nul & exit)))")
            {
                CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath()
            };
            psi.Environment["U_DIR"] = folder;
            psi.Environment["U_EXE"] = Path.Combine(folder, ExeName);
            psi.Environment["U_MARK"] = Path.Combine(folder, RemovingMark);
            return psi;
        }

        // Removes the shortcuts Underscore made, its line in Windows' list, its settings, and its folder.
        // Refused while another copy of the installed program is open (a tool could be in the middle of a job).
        // When the running program IS the installed one, the folder is removed once it has closed.
        // Each thing that was really done (or could not be) is told to 'say': the "removed" page shows only those, so it
        // never says something that is not true. "" or why nothing was done.
        public string Uninstall(string currentExe, Action<string> say = null)
        {
            try
            {
                if (say == null) say = text => { };
                if (!IsInstalled) return Lang.T("it is not installed");
                bool wheelWas = WheelRunning;
                if (wheelWas)
                {
                    // asked to end, it still needs a moment to be gone for good: it must not be counted as "still open"
                    Wheel.Host.Stop(WheelName);
                    for (int i = 0; i < 40 && OthersRunning() > 0; i++) System.Threading.Thread.Sleep(100);
                }
                if (OthersRunning() > 0)
                {
                    WheelBack(wheelWas);
                    return Lang.T("Underscore or one of its tools is still open: close them, then try again");
                }
                if (!LooksLikeOurs(InstallDir)) return Lang.F("{0} does not look like Underscore's folder: nothing was removed", InstallDir);
                // our line goes whenever it is ours, also when Task Manager had switched it off (it would point at nothing)
                try { RemoveRunLine(); } catch { }
                ForgetStartupChoice();
                try { RemoveMenuKeys(); } catch { }
                try { if (File.Exists(FullMenuFile)) SetFullMenu(false); } catch { }        // only what our switch itself set
                int left = 0;
                foreach (ToolInfo t in Tools.All)
                {
                    foreach (string file in new[] { ToolLink(StartMenuDir, t), ToolLink(DesktopDir, t) })
                        if (IsOurs(file)) { try { File.Delete(file); } catch { left++; } }
                }
                foreach (string file in new[] { HubLink(StartMenuDir), HubLink(DesktopDir) })
                    if (IsOurs(file)) { try { File.Delete(file); } catch { left++; } }
                try { if (Directory.Exists(StartMenuDir) && Directory.GetFileSystemEntries(StartMenuDir).Length == 0) Directory.Delete(StartMenuDir, false); } catch { }
                say(left == 0 ? Lang.T("the shortcuts Underscore made are gone") : Lang.F("{0} shortcut(s) Underscore made could not be removed: delete them by hand", left));
                Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, false);
                say(Lang.T("it is off Windows' list of installed apps"));

                // settings and logs: only a folder that is really ours
                bool dataGone = true;
                try
                {
                    if (Directory.Exists(DataDir) && string.Equals(Path.GetFileName(DataDir.TrimEnd('\\')), "Underscore", StringComparison.OrdinalIgnoreCase)) Directory.Delete(DataDir, true);
                }
                catch { }
                dataGone = !Directory.Exists(DataDir);
                say(dataGone ? Lang.T("the tools' settings are gone") : Lang.F("the tools' settings could not all be removed (a tool may still use them): {0}", DataDir));

                if (RunningInstalled(currentExe))
                {
                    // a program cannot remove its own exe: a small command looks once a second until we are gone
                    string mark = Path.Combine(InstallDir, RemovingMark);
                    bool started = false;
                    try
                    {
                        File.WriteAllText(mark, "Underscore was uninstalled: this folder goes when its window closes");
                        using (Process.Start(RemoveLater(InstallDir))) { }
                        started = true;
                    }
                    catch { try { File.Delete(mark); } catch { } }
                    say(started ? Lang.T("the program folder goes when this window closes") : Lang.F("the program folder could not be set to go: remove it by hand once this window is closed: {0}", InstallDir));
                }
                else
                {
                    string why = "";
                    try { Directory.Delete(InstallDir, true); } catch (Exception ex) { why = ex.Message.TrimEnd('.'); }
                    say(!Directory.Exists(InstallDir) ? Lang.T("the program folder is gone") : Lang.F("the program folder could not be removed ({0}): remove it by hand: {1}", why, InstallDir));
                }
                if (Sandbox) RemoveTestKey();          // the tests leave nothing behind
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
