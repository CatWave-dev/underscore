using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Underscore
{
    // Underscore.exe --selftest <sandboxFolder> <resultFile>
    // Installs, switches, updates and uninstalls inside a pretend PC (one folder + its own registry key).
    // The real Start menu, desktop and list of installed apps are never touched.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        // the pretend PC of a test is wiped only when a test made it (it then holds the mark): never any other folder
        const string TestMark = ".underscore-test";

        // never through a link (SAFETY AUDIT 5): see Installer.WipeTestFolder
        static void Clear(string dir) { Installer.WipeTestFolder(dir); }

        static int RunExe(string exe, params string[] args)
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        public static int Run(string sandbox, string outFile, string exe)
        {
            try
            {
                sandbox = Path.GetFullPath(sandbox);
                Installer.Pretend(sandbox);         // throws unless it is a test's own folder (the name, no link, new or marked, not a real place)
                Clear(sandbox);
                Directory.CreateDirectory(sandbox);
                File.WriteAllText(Path.Combine(sandbox, TestMark), "made by a test of Underscore: the next test may wipe this folder");
                Installer inst = Installer.ForTest(sandbox);
                inst.RemoveTestKey();           // only this folder's own key: another test running at the same time keeps its own
                ToolInfo hauler = Tools.Find("hauler"), sizer = Tools.Find("SIZER");

                Check("tools: listed, found by id whatever the case, each one startable", Tools.All.Count >= 2 && hauler != null && sizer != null && Tools.Find("nope") == null
                    && Tools.All.All(t => t.Start != null && t.Glyph.Length == 1) && Tools.All.Select(t => t.Id).Distinct().Count() == Tools.All.Count);

                // ---- one exe, three faces: the file's name decides between the setup program and the app
                Check("faces: a file called setup is the setup program, never the app", App.Face(@"C:\x\Underscore Setup.exe", "") == "setup" && App.Face(@"C:\x\underscore-setup (1).exe", "") == "setup"
                    && App.Face(@"C:\setup\Underscore.exe", "") == "app" && App.Face(@"C:\x\Underscore.exe", "--setup") == "setup"
                    && App.Face(@"C:\x\Underscore.exe", "--uninstall") == "uninstall" && App.Face(@"C:\x\Underscore Setup.exe", "--uninstall") == "uninstall");

                // ---- install
                Check("install: nothing there before", !inst.IsInstalled && !inst.HasToolStart(hauler) && inst.SetToolDesktop(hauler, true).Length > 0 && !File.Exists(Path.Combine(inst.DesktopDir, "Hauler.lnk")));
                string err = inst.Install(exe);
                Check("install: the program is copied", err == "" && inst.IsInstalled, err);
                Check("install: the icons are written", File.Exists(inst.IconFile("hauler")) && File.Exists(inst.IconFile("sizer")) && File.Exists(inst.IconFile("underscore")) && new FileInfo(inst.IconFile("hauler")).Length > 1000);
                string[] hub = Installer.ReadShortcut(Path.Combine(inst.StartMenuDir, "Underscore.lnk")), h = Installer.ReadShortcut(Path.Combine(inst.StartMenuDir, "Hauler.lnk"));
                Check("install: Start menu has the hub and every tool", Same(hub[0], inst.InstalledExe) && hub[1] == "" && Same(h[0], inst.InstalledExe) && h[1] == "--tool hauler" && inst.HasToolStart(sizer), hub[0] + " | " + h[0] + " " + h[1]);
                Check("install: nothing on the desktop unless asked", !inst.HasToolDesktop(hauler) && !inst.HasHubDesktop && (!Directory.Exists(inst.DesktopDir) || Directory.GetFiles(inst.DesktopDir).Length == 0));
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(inst.RegistryKey))
                    Check("install: the line in Windows' list of apps", k != null && (string)k.GetValue("DisplayName") == "Underscore" && (string)k.GetValue("UninstallString") == "\"" + inst.InstalledExe + "\" --uninstall"
                        && (string)k.GetValue("InstallLocation") == inst.InstallDir && (int)k.GetValue("EstimatedSize") > 0);

                // ---- the installed copy really starts
                string ping = Path.Combine(sandbox, "ping.txt");
                int code = RunExe(inst.InstalledExe, "--ping", ping);
                Check("installed copy: it starts", code == 0 && File.Exists(ping) && File.ReadAllText(ping) == "ok " + Installer.Version, "exit " + code);
                Check("installed copy: an unknown tool is refused", RunExe(inst.InstalledExe, "--tool", "nope") == 2);

                // ---- switches
                Check("switch: a tool on the desktop", inst.SetToolDesktop(sizer, true) == "" && inst.HasToolDesktop(sizer) && Installer.ReadShortcut(Path.Combine(inst.DesktopDir, "Sizer.lnk"))[1] == "--tool sizer");
                Check("switch: and off", inst.SetToolDesktop(sizer, false) == "" && !inst.HasToolDesktop(sizer) && !File.Exists(Path.Combine(inst.DesktopDir, "Sizer.lnk")));
                Check("switch: a tool out of the Start menu, the other stays", inst.SetToolStart(hauler, false) == "" && !inst.HasToolStart(hauler) && inst.HasToolStart(sizer));
                Check("switch: the hub on the desktop", inst.SetHubDesktop(true) == "" && inst.HasHubDesktop);

                // someone else's shortcut with the same name: not ours, never overwritten, never removed
                string foreign = Path.Combine(inst.DesktopDir, "Hauler.lnk");
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic lnk = sh.CreateShortcut(foreign);
                lnk.TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
                lnk.Save();
                Check("foreign shortcut: seen as not ours, left alone", !inst.HasToolDesktop(hauler) && inst.SetToolDesktop(hauler, true).Length > 0 && inst.SetToolDesktop(hauler, false).Length > 0
                    && Installer.ReadShortcut(foreign)[0].EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase));

                // ---- update: installing again keeps the choices
                inst.SetToolDesktop(sizer, true);
                err = inst.Install(exe);
                Check("update: choices are kept", err == "" && inst.HasToolDesktop(sizer) && !inst.HasToolStart(hauler) && inst.HasToolStart(sizer) && inst.HasHubDesktop, err);

                // ---- uninstall
                Directory.CreateDirectory(Path.Combine(inst.DataDir, "data", "hauler"));
                File.WriteAllText(Path.Combine(inst.DataDir, "data", "hauler", "settings.json"), "{}");
                err = inst.Uninstall(exe);
                Check("uninstall: the program and its settings are gone", err == "" && !inst.IsInstalled && !Directory.Exists(inst.InstallDir) && !Directory.Exists(inst.DataDir), err);
                Check("uninstall: its shortcuts are gone", !File.Exists(Path.Combine(inst.DesktopDir, "Sizer.lnk")) && !File.Exists(Path.Combine(inst.DesktopDir, "Underscore.lnk")) && !Directory.Exists(inst.StartMenuDir));
                Check("uninstall: the foreign shortcut is still there", File.Exists(foreign) && Installer.ReadShortcut(foreign)[0].EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase));
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(inst.RegistryKey))
                    Check("uninstall: the line in Windows' list is gone", k == null);
                Check("uninstall: a second time says so, harmlessly", inst.Uninstall(exe).Length > 0);

                // ---- the setup program's choices; and an open copy blocks the uninstall
                err = inst.Install(exe, new InstallOptions { HubDesktop = true, ToolsStart = false, ToolsDesktop = true });
                Check("install with choices: they are followed", err == "" && inst.HasHubDesktop && inst.HasToolDesktop(sizer) && !inst.HasToolStart(sizer) && !inst.HasToolStart(hauler)
                    && File.Exists(Path.Combine(inst.StartMenuDir, "Underscore.lnk")), err);
                Check("install with choices: the foreign shortcut is still not ours", !inst.HasToolDesktop(hauler) && Installer.ReadShortcut(foreign)[0].EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase));
                var said = new List<string>();
                err = inst.Install(exe, new InstallOptions { ToolsStart = true }, said.Add);
                Check("update: tells what it did, adds no shortcut", err == "" && said.Count == 6 && said[4].Contains("the wheel is on") && said[5].Contains("right-click menu") && said[1].StartsWith("Start menu:  Underscore") && said[2].Contains("Sizer") && !inst.HasToolStart(sizer), string.Join(" | ", said));
                bool starts = inst.WheelStarts && !inst.WheelTurnedOff;
                string off = inst.SetWheel(false);
                bool stopped = off == "" && !inst.WheelStarts && inst.WheelTurnedOff;
                var saidOff = new List<string>();
                inst.Install(exe, new InstallOptions(), saidOff.Add);
                bool staysOff = !inst.WheelStarts && saidOff.Count == 6 && saidOff[4].Contains("the wheel is off");
                string on = inst.SetWheel(true);
                Check("the wheel: an install turns it on (it starts with Windows); turned off in settings it stays off through an update; it can be turned on again",
                    starts && stopped && staysOff && on == "" && inst.WheelStarts && !inst.WheelTurnedOff, starts + " " + stopped + " " + staysOff + " " + on);
                // a startup app or not: his choice, kept through an update, and separate from on / off
                string noStart = inst.SetWheelStart(false);
                bool onNotStarting = noStart == "" && inst.WheelOn && !inst.WheelStarts && inst.WheelNoStart && !inst.WheelTurnedOff;
                var saidNo = new List<string>();
                inst.Install(exe, new InstallOptions(), saidNo.Add);
                bool keptNo = !inst.WheelStarts && inst.WheelOn && saidNo.Count == 6 && saidNo[4].Contains("does not start with Windows");
                inst.SetWheel(false);
                bool offNow = !inst.WheelOn && !inst.WheelStarts;
                inst.SetWheel(true);
                bool onStillNo = inst.WheelOn && !inst.WheelStarts;
                string yesStart = inst.SetWheelStart(true);
                Check("the wheel as a startup app is a choice of its own: unticked, the wheel stays on but nothing is in Windows' startup list, an update keeps it that way, off and on again too; ticked, the line is back",
                    onNotStarting && keptNo && offNow && onStillNo && yesStart == "" && inst.WheelStarts && inst.WheelOn && !inst.WheelNoStart,
                    onNotStarting + " " + keptNo + " " + offNow + " " + onStillNo + " " + yesStart + " | " + string.Join(" | ", saidNo));
                // "Underscore" in the right-click menu (in the test's own registry key)
                Func<string, string> cmd = sub =>
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(inst.ClassesKey + "\\" + sub + @"\command")) return k == null ? null : k.GetValue("") as string;
                };
                Func<string, bool> has = sub => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(inst.ClassesKey + "\\" + sub)) return k != null; };
                string q = "\"" + inst.MenuExe + "\" ";
                string top;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(inst.ClassesKey + @"\*\shell\Underscore"))
                    top = k == null ? "none" : k.GetValue("MUIVerb") + "/" + k.GetValue("MultiSelectModel") + "/" + ((k.GetValue("SubCommands") as string) == "" ? "lines below" : "?");
                bool there = inst.MenuOn && !inst.MenuTurnedOff && File.Exists(inst.MenuExe) && new FileInfo(inst.MenuExe).Length > 4000 && top == "Underscore/Player/lines below"
                    && cmd(@"*\shell\Underscore\shell\1rename") == q + "renamer \"%1\"" && cmd(@"*\shell\Underscore\shell\3convert") == q + "morpher \"%1\""
                    && cmd(@"Directory\shell\Underscore\shell\3size") == q + "sizer \"%1\"" && cmd(@"Directory\shell\Underscore\shell\4find") == q + "finder \"%1\""
                    && cmd(@"Directory\Background\shell\Underscore\shell\1find") == q + "finder \"%V\"" && cmd(@"*\shell\Underscore\shell\3size") == null;
                string mOff = inst.SetMenu(false);
                bool taken = mOff == "" && !inst.MenuOn && inst.MenuTurnedOff && !has(@"*\shell\Underscore") && !has(@"Directory\shell\Underscore") && !has(@"Directory\Background\shell\Underscore");
                var saidMenu = new List<string>();
                inst.Install(exe, new InstallOptions(), saidMenu.Add);
                bool staysOut = !inst.MenuOn && saidMenu.Count == 6 && saidMenu[5].Contains("right-click menu is off");
                string mOn = inst.SetMenu(true);
                Check("the right-click menu: an install puts \"Underscore\" there for files, folders and the inside of a folder, each line starting the small helper with the right tool; turned off it is gone and stays gone through an update; it can be turned on again",
                    there && taken && staysOut && mOn == "" && inst.MenuOn && !inst.MenuTurnedOff, there + " " + taken + " " + staysOut + " " + mOn + " | " + top + " | " + cmd(@"*\shell\Underscore\shell\1rename"));
                bool fullWas = inst.FullMenu;
                string fOn = inst.SetFullMenu(true);
                bool fullSet = inst.FullMenu && has(@"CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32");
                string fOff = inst.SetFullMenu(false);
                Check("Windows 11's full menu at once: off until asked for, on writes the key WITH its empty value (in the test's own registry), off removes what it wrote",
                    !fullWas && fOn == "" && fullSet && fOff == "" && !inst.FullMenu && !has(@"CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"), fullWas + " " + fOn + " " + fullSet + " " + fOff);
                string listFile = Path.Combine(Path.GetTempPath(), "underscore-menu-selftest-" + Guid.NewGuid().ToString("N") + ".txt");
                string outside = Path.Combine(sandbox, "underscore-menu-test.txt"), other = Path.Combine(sandbox, "something-else.txt");
                File.WriteAllLines(listFile, new[] { @"C:\a\one.jpg", "", @"C:\a\two words.jpg", @"D:\b\", @"C:\a\ends with a space " });
                File.WriteAllLines(outside, new[] { @"C:\not\read.jpg" });
                File.WriteAllText(other, "not a list of ours");
                string[] expanded = App.ExpandLists(new[] { "first", "@" + listFile, "@" + outside, "@" + other, "@nothing" });
                Check("many selected things arrive in a small file of the helper's, in the temporary folder: it is read and removed, each line exactly as it is (a space at the end stays); a file with that name anywhere else, and anything else that starts with @, is neither read nor removed",
                    string.Join("|", expanded) == @"first|C:\a\one.jpg|C:\a\two words.jpg|D:\b\|C:\a\ends with a space |@" + outside + "|@" + other + "|@nothing" && !File.Exists(listFile) && File.Exists(outside) && File.Exists(other), string.Join("|", expanded));
                try { File.Delete(listFile); } catch { }

                // ---- the check of a test's folder, which every test mode goes through
                Func<string, string> refused = d => { try { Installer.Pretend(d); return ""; } catch (Exception ex) { return ex.Message; } };
                string guard = Path.Combine(sandbox, "guard"), notOurs = Path.Combine(guard, "somebody's underscore folder"), precious = Path.Combine(notOurs, "precious.txt");
                string freshOne = Path.Combine(guard, "underscore-fresh"), linked = Path.Combine(guard, "underscore-link"), linkTarget = Path.Combine(guard, "target-of-link");
                string noName = Path.Combine(Path.GetTempPath(), "no-such-name-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(notOurs);
                Directory.CreateDirectory(linkTarget);
                File.WriteAllText(precious, "keep me");
                RunCmd("mklink /J \"" + linked + "\" \"" + linkTarget + "\"");
                Installer realOne = Installer.Real();
                bool dataWas = Directory.Exists(realOne.DataDir), linkMade = Directory.Exists(linked);
                string inHis = Path.Combine(realOne.DataDir, "underscore-new-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                string r1 = refused(notOurs), r2 = refused(noName), r3 = refused(linked), r4 = refused(realOne.DataDir), r5 = refused(Path.GetDirectoryName(realOne.InstallDir)), r6 = refused(freshOne), r7 = refused(inHis);
                // the check "this folder holds the real Underscore" is tried for real, against a made-up real Underscore whose
                // places have "underscore" in their path (the real one's never do above its own folder, so the name rule
                // alone refused r5)
                string fakeHome = Path.Combine(guard, "underscore-pc");
                Installer fakeReal = Installer.ForTest(fakeHome);
                fakeReal.Sandbox = false;
                Func<string, string> refusedHere = d => { try { Installer.Pretend(d, fakeReal); return ""; } catch (Exception ex) { return ex.Message; } };
                string r8 = refusedHere(fakeHome), r9 = refusedHere(Path.Combine(fakeReal.DataDir, "underscore-inside")), r10 = refusedHere(Path.Combine(guard, "underscore-beside"));
                bool holdsTried = r8.Contains("holds") && r9.Contains("inside the real") && r10 == "" && !Directory.Exists(fakeHome) && !Directory.Exists(fakeReal.DataDir);
                Check("a test folder is checked before any test mode touches it: a folder with somebody's file in it, a path without 'underscore', a link, and the real Underscore's own folders are refused and left exactly as they are; a new folder is taken and marked",
                    r1.Length > 0 && File.Exists(precious) && !File.Exists(Path.Combine(notOurs, Installer.TestMark)) && r2.Length > 0 && !Directory.Exists(noName)
                    && linkMade && r3.Length > 0 && !File.Exists(Path.Combine(linkTarget, Installer.TestMark))
                    && r4.Length > 0 && Directory.Exists(realOne.DataDir) == dataWas && !File.Exists(Path.Combine(realOne.DataDir, Installer.TestMark)) && r5.Length > 0
                    && r6 == "" && File.Exists(Path.Combine(freshOne, Installer.TestMark)) && r7.Length > 0 && !Directory.Exists(inHis) && holdsTried,
                    "[" + r1 + "] [" + r2 + "] link made " + linkMade + " [" + r3 + "] [" + r4 + "] [" + r5 + "] [" + r6 + "] [" + r7 + "] [" + r8 + "] [" + r9 + "] [" + r10 + "]");
                try { Directory.Delete(linked); } catch { }

                // ---- calls that make no sense open nothing (and never reach the real install or a real wheel)
                string list2 = Path.Combine(Path.GetTempPath(), "underscore-menu-selftest-" + Guid.NewGuid().ToString("N") + ".txt");
                string never1 = Path.Combine(sandbox, "never.txt"), never2 = Path.Combine(sandbox, "never.png");
                File.WriteAllLines(list2, new[] { @"C:\a\one.jpg" });
                int c1 = RunExe(exe, "--tool", "nope", "@" + list2), c2 = RunExe(exe, "--tool"), c3 = RunExe(exe, "--selftest", Path.Combine(sandbox, "x")),
                    c4 = RunExe(exe, "--wheel-test", Path.Combine(sandbox, "x")), c5 = RunExe(exe, "--no-such-switch"),
                    c6 = RunExe(exe, "--uitest", notOurs, never1), c7 = RunExe(exe, "--shot", notOurs, never2, "tools"),
                    c8 = RunExe(exe, "-tool", "renamer"), c9 = RunExe(exe, "--ping", precious), c10 = RunExe(exe, precious);
                Check("a call that makes no sense opens nothing and ends with code 2: a tool that is not one (its list file is still removed), --tool alone, a test switch with too few words, a switch that does not exist, a test mode pointed at a folder that is not a test's (which stays as it was)",
                    c1 == 2 && c2 == 2 && c3 == 2 && c4 == 2 && c5 == 2 && c6 == 2 && c7 == 2 && c8 == 2 && c9 == 2 && c10 == 2 && File.ReadAllText(precious) == "keep me" && !File.Exists(list2) && File.Exists(precious) && Directory.GetFileSystemEntries(notOurs).Length == 1 && !File.Exists(never1) && !File.Exists(never2),
                    c1 + " " + c2 + " " + c3 + " " + c4 + " " + c5 + " " + c6 + " " + c7);
                try { File.Delete(list2); } catch { }

                ProcessStartInfo later = Installer.RemoveLater(@"C:\Users\50%OFF% & co!\Programs\Underscore");
                Check("uninstall: the folder to remove later is handed over on its own, never glued into the command (a name with % & ! cannot change it)",
                    later.Arguments.StartsWith("/d /v:off /c ") && !later.Arguments.Contains("OFF") && later.Arguments.Contains("\"%U_DIR%\"") && later.Environment["U_DIR"] == @"C:\Users\50%OFF% & co!\Programs\Underscore"
                    && later.Environment["U_EXE"] == @"C:\Users\50%OFF% & co!\Programs\Underscore\Underscore.exe", later.Arguments);

                // ---- that command, run for real on made-up folders
                Func<string, string> madeUp = name =>
                {
                    string d = Path.Combine(sandbox, "later", name, "Programs", "Underscore");
                    Directory.CreateDirectory(Path.Combine(d, "icons"));
                    File.WriteAllText(Path.Combine(d, Installer.ExeName), "not really a program");
                    File.WriteAllText(Path.Combine(d, "icons", "x.ico"), "x");
                    return d;
                };
                string goneDir = madeUp("50% & co! (1)"), keptDir = madeUp("no mark"), busyDir = madeUp("still open");
                File.WriteAllText(Path.Combine(goneDir, Installer.RemovingMark), "x");
                File.WriteAllText(Path.Combine(busyDir, Installer.RemovingMark), "x");
                bool goneOk, keptOk, busyHeld, busyGone;
                using (Process a1 = Process.Start(Installer.RemoveLater(goneDir)))
                using (Process a2 = Process.Start(Installer.RemoveLater(keptDir)))
                {
                    bool e1 = a1.WaitForExit(20000), e2 = a2.WaitForExit(20000);
                    goneOk = e1 && !Directory.Exists(goneDir);
                    keptOk = e2 && File.Exists(Path.Combine(keptDir, Installer.ExeName)) && File.Exists(Path.Combine(keptDir, "icons", "x.ico"));
                    if (!e1) { try { a1.Kill(true); } catch { } }
                    if (!e2) { try { a2.Kill(true); } catch { } }
                }
                var stillOpen = new FileStream(Path.Combine(busyDir, Installer.ExeName), FileMode.Open, FileAccess.Read, FileShare.Read);
                using (Process a3 = Process.Start(Installer.RemoveLater(busyDir)))
                {
                    busyHeld = !a3.WaitForExit(3500) && File.Exists(Path.Combine(busyDir, "icons", "x.ico"));       // while the program is open, nothing of its folder goes
                    stillOpen.Dispose();
                    bool e3 = a3.WaitForExit(20000);
                    busyGone = e3 && !Directory.Exists(busyDir);
                    if (!e3) { try { a3.Kill(true); } catch { } }
                }
                Check("uninstall, the command run for real on made-up folders: a folder with the uninstall's mark goes (% & ! and brackets in its path); a folder WITHOUT the mark is left whole (an install into it took the mark away); while the program is still open nothing goes, and once it is closed the folder is gone",
                    goneOk && keptOk && busyHeld && busyGone, goneOk + " " + keptOk + " " + busyHeld + " " + busyGone);

                // ---- switched off in Task Manager (Windows keeps that in a key of its own; the test has its own copy of that key)
                Func<bool> offInTaskManager = () =>
                {
                    using (RegistryKey ap = Registry.CurrentUser.CreateSubKey(inst.ApprovedKey)) ap.SetValue("Underscore Wheel", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    return inst.WheelOffInWindows;
                };
                inst.SetWheelStart(true);
                inst.SetWheel(true);
                bool tmOff = inst.WheelOn && offInTaskManager() && !inst.WheelStarts && !inst.WheelOn;
                string tmTurnOn = inst.SetWheel(true);                      // "turn on" in settings
                bool tmBack = tmTurnOn == "" && !inst.WheelOffInWindows && inst.WheelStarts && inst.WheelOn;
                inst.SetWheelStart(false);
                bool tmOff2 = offInTaskManager() && inst.WheelOn && !inst.WheelStarts;      // on, but not a startup app: Task Manager's "off" changes nothing
                string tmTick = inst.SetWheelStart(true);                   // ticking "start it with Windows" in settings
                bool tmBack2 = tmTick == "" && !inst.WheelOffInWindows && inst.WheelStarts && inst.WheelOn;
                Check("the wheel switched off in Task Manager: it shows as off, and 'turn on' or the 'start it with Windows' tick in settings really turn it on again (Task Manager's note about our line is dropped)",
                    tmOff && tmBack && tmOff2 && tmBack2, tmOff + " " + tmBack + " " + tmOff2 + " " + tmBack2);
                string hold = Path.Combine(sandbox, "hold.txt");
                File.WriteAllText(hold, "x");
                var held = new ProcessStartInfo(inst.InstalledExe) { UseShellExecute = false };
                held.ArgumentList.Add("--hold"); held.ArgumentList.Add(hold);
                using (Process open = Process.Start(held))
                {
                    for (int i = 0; i < 50 && inst.OthersRunning() == 0; i++) System.Threading.Thread.Sleep(100);
                    err = inst.Uninstall(exe);
                    Check("uninstall: refused while a copy of it is open, nothing removed", err.Contains("open") && inst.IsInstalled && inst.HasHubDesktop && inst.HasToolDesktop(sizer)
                        && Registry.CurrentUser.OpenSubKey(inst.RegistryKey) != null, err);
                    File.Delete(hold);
                    open.WaitForExit(40000);
                }
                // the line that starts the wheel with Windows is there, and Task Manager has it switched off: uninstall takes
                // both away (looked at before the test's own registry key is wiped as a whole)
                inst.SetWheelStart(true);
                inst.SetWheel(true);
                bool lineThere = RegHas(inst.RunKey, "Underscore Wheel") && offInTaskManager();
                inst.Sandbox = false;           // only so that Uninstall does not wipe the test's whole registry key itself
                var saidGone = new List<string>();
                err = inst.Uninstall(exe, saidGone.Add);
                inst.Sandbox = true;
                Check("uninstall: goes through once it is closed, and says only what it did", err == "" && !inst.IsInstalled && !Directory.Exists(inst.InstallDir) && File.Exists(foreign)
                    && saidGone.Count == 4 && saidGone[3] == "the program folder is gone", err + " | " + string.Join(" / ", saidGone));
                Check("uninstall: the line that starts the wheel with Windows goes even when Task Manager had switched it off, and so does Task Manager's note about it (nothing is left pointing at a program that is gone)",
                    lineThere && !RegHas(inst.RunKey, "Underscore Wheel") && !RegHas(inst.ApprovedKey, "Underscore Wheel"), lineThere + " " + RegHas(inst.RunKey, "Underscore Wheel") + " " + RegHas(inst.ApprovedKey, "Underscore Wheel"));

                // ---- a folder that does not look like ours is never removed
                var odd = Installer.ForTest(sandbox);
                odd.InstallDir = Path.Combine(sandbox, "Programs", "SomethingElse");
                Directory.CreateDirectory(odd.InstallDir);
                File.WriteAllText(Path.Combine(odd.InstallDir, Installer.ExeName), "not really");
                File.WriteAllText(Path.Combine(odd.InstallDir, "precious.txt"), "keep me");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(odd.RegistryKey)) k.SetValue("UninstallString", "\"" + odd.InstalledExe + "\" --uninstall");      // it looks installed
                err = odd.Uninstall(exe);
                Registry.CurrentUser.DeleteSubKeyTree(odd.RegistryKey, false);
                Check("uninstall: refuses a folder that is not called Underscore", err.Length > 0 && File.Exists(Path.Combine(odd.InstallDir, "precious.txt")), err);

                // ---- a PC whose user name has Chinese letters, an emoji and an accent: install, shortcuts, uninstall
                var far = Installer.ForTest(Path.Combine(sandbox, "\u4E2D\u6587 \uD83D\uDE00 caf\u00E9"));
                string farErr = far.Install(exe, new InstallOptions { Wheel = false, ToolsDesktop = true, HubDesktop = true });
                string[] farLink = Installer.ReadShortcut(Path.Combine(far.DesktopDir, "Hauler.lnk"));
                bool farIn = farErr == "" && far.IsInstalled && far.HasToolStart(hauler) && far.HasToolDesktop(sizer) && far.HasHubDesktop && Same(farLink[0], far.InstalledExe) && farLink[1] == "--tool hauler";
                string farOut = far.Uninstall(exe);
                Check("a user name with Chinese letters, an emoji and an accent: it installs, its shortcuts are made and can be read back, and it uninstalls",
                    farIn && farOut == "" && !far.IsInstalled && !File.Exists(Path.Combine(far.DesktopDir, "Hauler.lnk")), farErr + " | " + string.Join(" | ", farLink) + " | " + farOut);

                // ---- round 3 (2026-12-12): the install / uninstall state
                // He uninstalls from settings and the "removed" page stays open (its program is still running: here a file
                // held open stands for it). He then runs Setup. The page said "the program folder goes when this window
                // closes": that must stay true, and the folder must not be left half there.
                var waits = Installer.ForTest(Path.Combine(sandbox, "uninstall waits"));
                string wIn = waits.Install(exe, new InstallOptions { Wheel = false });
                string waitMark = Path.Combine(waits.InstallDir, ".removing");
                string wOut, wAgain;
                bool wMarked, wKept, wGone = false;
                using (var pageOpen = new FileStream(waits.InstalledExe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    wOut = waits.Uninstall(waits.InstalledExe);            // as the installed program does it for itself
                    wMarked = File.Exists(waitMark);
                    wAgain = waits.Install(exe, new InstallOptions { Wheel = false });
                    wKept = File.Exists(waitMark) && !waits.IsInstalled;
                }
                for (int i = 0; i < 100 && !(wGone = !Directory.Exists(waits.InstallDir)); i++) System.Threading.Thread.Sleep(100);
                // the same, with the page's program really running (a copy of the installed program that holds itself open):
                // setup says at once that it is still being taken off, and touches nothing
                string wIn2 = waits.Install(exe, new InstallOptions { Wheel = false }), wOut2, wAgain2 = "";
                var saidOut = new List<string>();
                string pageFile = Path.Combine(sandbox, "page open.txt");
                File.WriteAllText(pageFile, "x");
                bool wGone2 = false, wKept2 = false;
                using (var pageOpen = new FileStream(waits.InstalledExe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    wOut2 = waits.Uninstall(waits.InstalledExe, saidOut.Add);
                    var hp = new ProcessStartInfo(waits.InstalledExe) { UseShellExecute = false };
                    hp.ArgumentList.Add("--hold"); hp.ArgumentList.Add(pageFile);
                    using (Process page = Process.Start(hp))
                    {
                        for (int i = 0; i < 50 && waits.OthersRunning() == 0; i++) System.Threading.Thread.Sleep(100);
                        pageOpen.Dispose();
                        wAgain2 = waits.Install(exe, new InstallOptions { Wheel = false });
                        wKept2 = File.Exists(waitMark) && !waits.IsInstalled;
                        File.Delete(pageFile);
                        page.WaitForExit(20000);
                    }
                }
                for (int i = 0; i < 100 && !(wGone2 = !Directory.Exists(waits.InstallDir)); i++) System.Threading.Thread.Sleep(100);
                bool saidTrue = string.Join("|", saidOut) == "the shortcuts Underscore made are gone|it is off Windows' list of installed apps|the tools' settings are gone|the program folder goes when this window closes";
                Check("an install while an uninstall still waits for its page to close: it is refused with its reason, the uninstall's mark stays, and once the page closes the folder really goes (what the page said is true)",
                    wIn == "" && wOut == "" && wMarked && wAgain.Length > 0 && wKept && wGone && wIn2 == "" && wOut2 == "" && wAgain2.Contains("still being taken off") && wKept2 && wGone2 && saidTrue,
                    wIn + " | " + wOut + " | " + wMarked + " | " + wAgain + " | " + wKept + " " + wGone + " || " + wAgain2 + " | " + wKept2 + " " + wGone2 + " | " + string.Join(" / ", saidOut));

                // a copy that fails says its real reason (here something that is not a file stands where the copy goes:
                // Windows refuses; before, every failure was told as "Underscore is open")
                var why = Installer.ForTest(Path.Combine(sandbox, "copy reason"));
                why.Install(exe, new InstallOptions { Wheel = false });
                Directory.CreateDirectory(why.InstalledExe + ".new");
                string whyErr = why.Install(exe, new InstallOptions { Wheel = false });
                Directory.Delete(why.InstalledExe + ".new");
                string whyHeld;
                using (new FileStream(why.InstalledExe, FileMode.Open, FileAccess.Read, FileShare.Read)) whyHeld = why.Install(exe, new InstallOptions { Wheel = false });
                why.Uninstall(exe);
                Check("a copy that fails says why: Windows refusing is not told as 'Underscore is open'; a program file in use is",
                    whyErr.Contains("could not be copied") && !whyErr.Contains("is open") && whyHeld.Contains("is open"), whyErr + " | " + whyHeld);

                // A first install that fails after the program was copied (here: a file where the Start menu folder goes)
                // leaves a folder without its line in Windows' list. That is NOT installed: the next setup is a first
                // install again, with every choice offered and followed.
                var half = Installer.ForTest(Path.Combine(sandbox, "fails after the copy"));
                Directory.CreateDirectory(Path.GetDirectoryName(half.StartMenuDir));
                File.WriteAllText(half.StartMenuDir, "a file where the Start menu folder goes");
                string hErr = half.Install(exe, new InstallOptions { Wheel = false, ToolsDesktop = true });
                bool hLeft = hErr.Length > 0 && File.Exists(half.InstalledExe);
                bool hNotIn = !half.IsInstalled;
                File.Delete(half.StartMenuDir);
                string hErr2 = half.Install(exe, new InstallOptions { Wheel = false, ToolsDesktop = true, ToolsStart = true });
                bool hFollowed = hErr2 == "" && half.IsInstalled && half.HasToolDesktop(hauler) && half.HasToolStart(hauler);
                half.Uninstall(exe);
                Check("a first install that failed after the copy: the folder it left is not 'installed', so the next setup is a first install whose choices are followed",
                    hLeft && hNotIn && hFollowed, hErr + " | " + hLeft + " " + hNotIn + " " + hFollowed + " | " + hErr2);

                // Windows 11's full menu: only ever removed when Underscore made it (SAFETY AUDIT 4). On his PC the setting
                // was there a month before Underscore.
                var fm = Installer.ForTest(Path.Combine(sandbox, "full menu"));
                fm.Install(exe, new InstallOptions { Wheel = false });
                string ck = fm.ClassesKey + @"\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", ckIn = ck + @"\InprocServer32";
                Func<string, bool> fmHas = key => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k != null; };
                Func<bool> fmValue = () => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ckIn)) return k != null && k.GetValue("") is string; };
                using (Registry.CurrentUser.CreateSubKey(ckIn)) { }            // the key alone, without its value (an unfinished try of somebody's)
                string bOn = fm.SetFullMenu(true);
                bool bSet = fm.FullMenu;
                string bOff = fm.SetFullMenu(false);
                bool bBack = fmHas(ckIn) && !fmValue();                          // put back exactly as it was: the key stays, without the value
                Registry.CurrentUser.DeleteSubKeyTree(ck, false);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ckIn)) k.SetValue("", "");      // HIS setting, made before Underscore
                string cOn = fm.SetFullMenu(true), cOff = fm.SetFullMenu(false);
                bool cKept = fm.FullMenu;
                fm.SetFullMenu(true);
                fm.Sandbox = false;             // only so that Uninstall does not wipe the test's registry key before it is looked at
                string cOut = fm.Uninstall(exe);
                fm.Sandbox = true;
                bool cKeptOut = fmValue();
                Registry.CurrentUser.DeleteSubKeyTree(ck, false);
                fm.RemoveTestKey();
                Check("Windows 11's full menu: a setting Underscore did not make is never removed (not by unticking, not by uninstalling); a key it only completed is put back as it was",
                    bOn == "" && bSet && bOff == "" && bBack && cOn == "" && cOff == Lang.T(Installer.FullMenuKept) && cKept && cOut == "" && cKeptOut, bOn + "/" + bSet + "/" + bOff + "/" + bBack + " | " + cOn + "/" + cOff + "/" + cKept + "/" + cOut + "/" + cKeptOut);

                // a test's clean-up never goes through a link (it would take the read-only mark off files elsewhere)
                string clearBox = Path.Combine(sandbox, "clear", "inner"), elsewhere = Path.Combine(sandbox, "clear", "elsewhere"), keep = Path.Combine(elsewhere, "read-only.txt");
                Directory.CreateDirectory(clearBox);
                Directory.CreateDirectory(elsewhere);
                File.WriteAllText(Path.Combine(clearBox, TestMark), "made by a test of Underscore: the next test may wipe this folder");
                File.WriteAllText(keep, "keep me read-only");
                File.SetAttributes(keep, FileAttributes.ReadOnly);
                RunCmd("mklink /J \"" + Path.Combine(clearBox, "link") + "\" \"" + elsewhere + "\"");
                bool clearLink = Directory.Exists(Path.Combine(clearBox, "link"));
                Clear(clearBox);
                bool stillRo = File.Exists(keep) && (File.GetAttributes(keep) & FileAttributes.ReadOnly) != 0;
                Check("a test's clean-up does not go through a link: a read-only file the link points at keeps its mark, the test's folder is gone",
                    clearLink && stillRo && !Directory.Exists(clearBox), clearLink + " " + stillRo);
                try { File.SetAttributes(keep, FileAttributes.Normal); } catch { }

                // a test's folder that holds something a test did not make is refused (and left as it is)
                string used = Path.Combine(sandbox, "guard", "underscore-used"), his = Path.Combine(used, "his notes.txt");
                string firstUse = refused(used);
                File.WriteAllText(his, "his");
                string secondUse = refused(used);
                Check("a test's folder that holds something a test did not make is refused, and what is in it stays",
                    firstUse == "" && secondUse.Length > 0 && File.Exists(his), "[" + firstUse + "] [" + secondUse + "]");

                // test outputs never replace an existing file
                string keepPng = Path.Combine(sandbox, "his picture.png");
                File.WriteAllText(keepPng, "not a picture of a test");
                int k1 = RunExe(exe, "--wheel-shot", keepPng, "first");
                Check("a test switch pointed at a file that is already there ends with code 2 and leaves the file as it was",
                    k1 == 2 && File.ReadAllText(keepPng) == "not a picture of a test", "exit " + k1);
                // a second real wheel under another name is never started from the command line (only the real name, or a test's)
                int k2 = RunExe(exe, "--wheel", "Underscore.Wheel.Other", "quiet");
                Check("--wheel with a name that is neither the real one nor a test's starts nothing and ends with code 2", k2 == 2, "exit " + k2);

                // ---- the language (2026-12-13)
                Installer lng = LanguageChecks(sandbox, exe);

                inst.RemoveTestKey();
                var keysLeft = new List<string>();
                foreach (Installer one in new[] { inst, far, waits, half, fm, fakeReal, why, lng })
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(one.TestKeyRoot)) { if (k != null) keysLeft.Add(one.TestKeyRoot); }
                Check("the test's own registry keys are cleaned up (only its own: another test's stay)", keysLeft.Count == 0, string.Join(" ", keysLeft));
                Clear(sandbox);
            }
            catch (Exception ex) { Check("self-test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(failed == 0 ? "SELFTEST PASS (" + passed + " checks)" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed)");
            // a result that cannot be written (or is already there) is a failure, never a silent "0"
            if (!Installer.WriteNew(outFile, lines)) return 1;
            return failed == 0 ? 0 : 1;
        }

        // The tables of the whole family have no fault (a clash between two tools shows here); the stored choice goes
        // through a pretend install, a pretend start and a pretend update; Windows' language is the default when nothing
        // is stored; the right-click menu's lines and the wheel's words come in the chosen language. Sandbox only; the
        // language of this run is put back at the end.
        static Installer LanguageChecks(string sandbox, string exe)
        {
            string was = Lang.Current, envWas = Environment.GetEnvironmentVariable(Lang.EnvName);
            List<string> faults = Lang.Check();
            Check("language: the family's tables have no fault (places, spaces, …, capitals, and no English text with two different words in two tools)",
                faults.Count == 0, faults.Count + ": " + string.Join(" | ", faults.Take(12)));
            Check("language: there are words for French, and English stays the key", Lang.All.Contains("fr") && Lang.All[0] == "en" && Lang.Table("fr").Count > 100
                && Lang.NameOf("fr") == "Français" && Lang.NameOf("en") == "English", Lang.Table("fr").Count + " pairs");

            var lng = Installer.ForTest(Path.Combine(sandbox, "language"));
            Func<string[], string> start = args => { App.StartLanguage(args, exe, args.Length > 0 ? args[0] : ""); return Lang.Current; };
            string[] uiStart = { "--uitest", Path.Combine(sandbox, "language"), "x" };
            Environment.SetEnvironmentVariable(Lang.EnvName, null);              // this process only: what a real start decides
            string none = start(uiStart), setupNone = lng.SetupLanguage();
            string i1 = lng.Install(exe, new InstallOptions { Wheel = false, Language = "fr" });
            string afterInstall = Lang.Read(lng.LanguageFile), startFr = start(uiStart), setupFr = lng.SetupLanguage();
            string i2 = lng.Install(exe, new InstallOptions { Wheel = false });     // an update that does not say: what is stored stays
            string keptByUpdate = Lang.Read(lng.LanguageFile);
            string i3 = lng.Install(exe, new InstallOptions { Wheel = false, Language = "en" });
            string afterUpdate = Lang.Read(lng.LanguageFile), startEn = start(uiStart);
            Environment.SetEnvironmentVariable(Lang.EnvName, "fr");
            string envWins = start(uiStart);
            Environment.SetEnvironmentVariable(Lang.EnvName, null);
            File.WriteAllText(lng.LanguageFile, "xx");
            string unknown = start(uiStart);
            Check("language: nothing stored = Windows' own language; INSTALL stores the choice and the next start (and the next setup) uses it; an update stores the new choice, one that says nothing keeps it; a test's UNDERSCORE_LANG comes first; a word that is no language = Windows' own",
                none == Lang.FromWindows() && setupNone == Lang.FromWindows() && i1 == "" && afterInstall == "fr" && startFr == "fr" && setupFr == "fr" && i2 == "" && keptByUpdate == "fr"
                && i3 == "" && afterUpdate == "en" && startEn == "en" && envWins == "fr" && unknown == Lang.FromWindows(),
                string.Join(" ", none, setupNone, afterInstall, startFr, setupFr, keptByUpdate, afterUpdate, startEn, envWins, unknown, "windows=" + Lang.FromWindows(), i1, i2, i3));

            // the right-click menu's lines, written in the language of the moment (the settings switch writes them again)
            Func<string, string> verb = sub => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(lng.ClassesKey + "\\" + sub)) return k == null ? null : k.GetValue("MUIVerb") as string; };
            Lang.Set("fr");
            string mFr = lng.SetMenu(true);
            string[] fr = { verb(@"*\shell\Underscore\shell\1rename"), verb(@"Directory\shell\Underscore\shell\3size"), verb(@"*\shell\Underscore"), verb(@"Directory\Background\shell\Underscore\shell\1find") };
            // the wheel's words in French; a name on the disk stays English
            var pics = Wheel.Dragged.Of(new[] { @"C:\x\a.png", @"C:\x\b.jpg" });
            var one = Wheel.Dragged.Of(new[] { @"C:\x\a.png" });
            string ring = string.Join(",", Wheel.Menu.First(one).Select(s => s.ShownLabel)), ids = string.Join(",", Wheel.Menu.First(one).Select(s => s.Label));
            string second = string.Join(",", Wheel.Menu.Second("hauler", one).Select(s => s.ShownLabel));
            string shown = pics.Shown, disk = pics.Words, title = Wheel.Host.Title(new Wheel.Slice { Id = "pack:zip" });
            Lang.Set("en");
            string mEn = lng.SetMenu(true);
            string en = verb(@"*\shell\Underscore\shell\1rename");
            string ringEn = string.Join(",", Wheel.Menu.First(one).Select(s => s.ShownLabel));
            Check("language: the right-click menu's lines are written in the chosen language (\"Underscore\" stays), and again in the other one",
                mFr == "" && fr[0] == "renommer" && fr[1] == "ce qui prend la place" && fr[2] == "Underscore" && fr[3] == "chercher dans ce dossier" && mEn == "" && en == "rename",
                string.Join(" | ", fr) + " | " + en);
            Check("language: the wheel's slices, its middle and its titles in French; the ids and the name of a folder it makes on the disk stay English",
                ring == "modifier,réduire,convertir,renommer,copier" && ids == "edit,smaller,convert,rename,copy" && second.StartsWith("ouvrir,Documents,Images,Vidéos,Musique,Téléchargements,Bureau")
                && shown == "2 images" && disk == "2 pictures" && title == "archiver en zip" && ringEn == ids,
                ring + " | " + second + " | " + shown + " | " + disk + " | " + title);
            lng.Uninstall(exe);

            Environment.SetEnvironmentVariable(Lang.EnvName, envWas);
            Lang.Set(was);
            return lng;
        }

        static void RunCmd(string command)
        {
            using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c " + command) { CreateNoWindow = true, UseShellExecute = false })) p.WaitForExit(15000);
        }

        static bool RegHas(string key, string value)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k != null && k.GetValue(value) != null;
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}
