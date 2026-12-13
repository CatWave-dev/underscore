using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Sizer
{
    // Sizer.exe --selftest <folder> <resultFile>      The folder is wiped and reused: give a throwaway one.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;
        static string T;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        public static int Run(string[] args)
        {
            string outFile = args.Length > 2 ? args[2] : "selftest.txt";
            Lang.Set("en");                 // the checks below read the English words; the French has its own step
            try
            {
                T = Path.GetFullPath(args[1]).TrimEnd('\\');
                // the folder gets wiped: only one this test made itself (marker inside), or a new one
                string why = TestFolder.Claim(T);
                if (why.Length > 0)
                {
                    Check("test folder", false, why);
                    lines.Add("");
                    lines.Add("SELFTEST FAIL (refused to use the test folder)");
                    try { File.WriteAllLines(outFile, lines); } catch { }
                    return 1;
                }
                Step("sizes", Sizes);
                Step("what looks like junk", KindsTest);
                Step("links", Links);
                Step("biggest files and types", TopAndTypes);
                Step("stop", Stop);
                Step("hand-off to Hauler", Handoff);
                Step("odd inputs", Odd);
                Step("delete guard", DeleteGuard);
                Step("after a delete", AfterDelete);
                Step("the real Recycle Bin", RealRecycle);
                Step("delete for good", RealErase);
                Step("delete guard through a link", GuardLinks);
                Step("delete guard: long paths, drives with a bin", GuardBin);
                Step("changed since the scan", Changed);
                Step("wording", Wording);
                Step("for good: something saved deep inside after the scan", ChangedDeep);
                Step("guard: own folders and places for good is too much", GuardInside);
                Step("for good: a folder swapped for a link half-way", EraseSwap);
                Step("names ending in a dot or a space", OddNames);
                Step("can the Recycle Bin take it", BinRoom);
                Step("a test folder that is a link", TestFolderLink);
                Step("real use: a file copied in with its old dates", NotAsScannedTest);
                Step("real use: 'foo ' next to 'foo'", ExactNames);
                Step("real use: a read-only file held open", ReadOnlyHeld);
                Step("real use: a long path inside a short folder", LongInside);
                Step("real use: several folders given", ExtraFolders);
                Step("round 3: a file swapped for another of the same size", SameSizeSwap);
                Step("round 3: a link that is now a real folder", LinkNowFolder);
                Step("round 3: dates read by exact names", ChangedExact);
                Step("round 3: held folder judged by identity", HeldByIdentity);
                Step("round 3: files only in the cloud", CloudFiles);
                Step("round 3: Downloads from Windows", DownloadsKnown);
                Step("round 3: only our own Hauler", OurHauler);
                Step("French", French);
            }
            catch (Exception ex) { Check("self-test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(failed == 0 ? "SELFTEST PASS (" + passed + " checks)" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed)");
            try { File.WriteAllLines(outFile, lines); } catch { }
            return failed == 0 ? 0 : 1;
        }

        // Sizer.exe --scan <folder> <resultFile> : scans without a window and writes a short report (time, totals, top folders, findings)
        public static int ScanReport(string folder, string outFile)
        {
            var o = new List<string>();
            Lang.Set("en");                 // a report for a test: its lines are not translated
            try
            {
                var s = new Scanner();
                s.Run(folder, new ScanOptions());
                if (!s.Done) { o.Add("error: " + s.Error); File.WriteAllLines(outFile, o); return 1; }
                Node r = s.Root;
                o.Add(r.FullPath() + "   " + Fmt.Size(r.TotalSize) + "   " + Fmt.N(r.TotalFiles) + " files   " + Fmt.N(r.TotalDirs) + " folders");
                o.Add("scan time " + Fmt.Span(s.Seconds) + "   " + s.Workers + " threads   " + Fmt.N((long)(r.TotalFiles / Math.Max(0.01, s.Seconds))) + " files/s   unreadable " + s.DeniedCount + "   links " + s.Links);
                o.Add("memory " + Fmt.Size(GC.GetTotalMemory(false)) + " managed, " + Fmt.Size(Process.GetCurrentProcess().PrivateMemorySize64) + " private");
                o.Add("");
                o.Add("top folders:");
                if (r.Children != null) foreach (Node c in r.Children.Take(14)) o.Add(string.Format("  {0,10}  {1,10} files  {2,-8} {3}{4}", Fmt.Size(c.TotalSize), Fmt.N(c.TotalFiles), Kinds.Tag(c.Kind), c.Name, c.GoSize > 0 && !Kinds.CanGo(c.Kind) ? "   (could go inside: " + Fmt.Size(c.GoSize) + ")" : ""));
                o.Add("");
                long sum = 0; foreach (Node f in s.Findings) if (!f.Unsure) sum += f.TotalSize;
                o.Add("what could go: " + s.Findings.Count + " folders, " + Fmt.Size(sum) + " (unsure ones left out)");
                foreach (Node f in s.Findings.Take(25))
                    o.Add(string.Format("  {0,10}  {1,-7}{2} {3}{4}", Fmt.Size(f.TotalSize), Kinds.Tag(f.Kind), f.Unsure ? "?" : " ", f.FullPath(), f.HasRepo ? "   ! git work inside" : ""));
                o.Add("");
                o.Add("biggest files:");
                foreach (BigFile b in s.TopFiles.Take(8)) o.Add(string.Format("  {0,10}  {1}", Fmt.Size(b.Size), b.Path));
                o.Add("");
                o.Add("unreadable: " + string.Join(" | ", s.Unreadable.Take(8)));
                File.WriteAllLines(outFile, o);
                return 0;
            }
            catch (Exception ex) { o.Add(ex.ToString()); try { File.WriteAllLines(outFile, o); } catch { } return 2; }
        }

        static void Step(string name, Action body)
        {
            try { Wipe(T); body(); }
            catch (Exception ex) { Check(name + " (crashed)", false, ex.GetType().Name + ": " + ex.Message); }
        }

        // Empties the test folder by hand (a link is removed as a link, never entered). The marker stays.
        static void Wipe(string dir)
        {
            if (!TestFolder.Owned(dir)) throw new Exception("not a test folder of ours (no " + TestFolder.Marker + " in it): " + dir);
            Clear(dir, true);
        }

        static void Clear(string dir, bool top)
        {
            foreach (string d in Directory.GetDirectories(dir))
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(d, false); continue; }
                Clear(d, false);
                Directory.Delete(d, false);
            }
            foreach (string f in Directory.GetFiles(dir))
            {
                if (top && Path.GetFileName(f) == TestFolder.Marker) continue;
                File.SetAttributes(f, FileAttributes.Normal);
                File.Delete(f);
            }
        }

        static void Write(string relative, int size)
        {
            string path = Path.Combine(T, "root", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[size]);
        }

        static Scanner Scan(string path = null, ScanOptions o = null)
        {
            var s = new Scanner();
            s.Run(path ?? Path.Combine(T, "root"), o ?? new ScanOptions { MinFinding = 1, UnsureBytes = 5000 });
            return s;
        }

        static Node Find(Node root, string relative)
        {
            Node n = root;
            foreach (string part in relative.Split('\\'))
            {
                if (n.Children == null) return null;
                n = n.Children.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
                if (n == null) return null;
            }
            return n;
        }

        static void Sizes()
        {
            Write("a.bin", 1000);
            Write(".hidden", 500);
            File.SetAttributes(Path.Combine(T, "root", ".hidden"), FileAttributes.Hidden);
            Write(@"docs\b.txt", 2000);
            Write(@"docs\deep\c.dat", 3000);
            Write(@"small\s.txt", 10);
            Directory.CreateDirectory(Path.Combine(T, "root", "empty"));
            string longDir = "long";
            for (int i = 0; i < 6; i++) longDir = Path.Combine(longDir, "a-rather-long-folder-name-to-pass-the-260-characters-limit-" + i);
            Write(Path.Combine(longDir, "dossier été 文件.bin"), 7000);
            Scanner s = Scan();
            Node r = s.Root;
            Check("sizes: totals", s.Done && r.TotalSize == 13510 && r.TotalFiles == 6 && r.OwnSize == 1500 && r.OwnFiles == 2, r.TotalSize + " bytes, " + r.TotalFiles + " files, own " + r.OwnSize);
            Check("sizes: folder count", r.TotalDirs == 11, r.TotalDirs + " folders");
            Check("sizes: counters match the tree", s.Bytes == r.TotalSize && s.Files == r.TotalFiles && s.Dirs == r.TotalDirs + 1, s.Bytes + " / " + s.Files + " / " + s.Dirs);
            Node docs = Find(r, "docs");
            Check("sizes: a sub-folder adds up", docs != null && docs.TotalSize == 5000 && docs.OwnSize == 2000 && docs.TotalFiles == 2 && docs.Children.Length == 1);
            Check("sizes: biggest first", r.Children[0].Name == "long" && r.Children[1].Name == "docs" && r.Children[r.Children.Length - 1].Name == "empty");
            Check("sizes: full path of a deep folder", Find(r, @"docs\deep").FullPath() == Path.Combine(T, "root", "docs", "deep"));
            Check("sizes: newest file time is kept", r.Newest > DateTime.UtcNow.AddMinutes(-10).Ticks && r.Newest <= DateTime.UtcNow.AddMinutes(1).Ticks);
        }

        static void KindsTest()
        {
            Write(@"proj\Cargo.toml", 10); Write(@"proj\target\debug\x.bin", 4000); Write(@"proj\src\main.rs", 10);
            Write(@"other\target\y.bin", 4000);                                              // "target" with no Cargo.toml next to it
            Write(@"web\package.json", 10); Write(@"web\node_modules\m\i.js", 3000); Write(@"web\dist\app.js", 2000);
            Write(@"unity\Assets\a.png", 10); Write(@"unity\ProjectSettings\p.asset", 10); Write(@"unity\Library\l.bin", 3000);
            Write(@"notunity\Library\l.bin", 3000);
            Write(@"ue\Game.uproject", 10); Write(@"ue\Intermediate\i.obj", 3000); Write(@"ue\Content\c.uasset", 10);
            Write(@"x\.tmp\wt\repo\.git", 20); Write(@"x\.tmp\wt\repo\work.rs", 3000);          // git work inside a temp folder
            Write(@"y\cache\inner\tmp\f.bin", 3000);                                            // junk inside junk: listed once
            Write(@"vault\cache\store", 6000);                                                  // one huge file in a "cache"
            Write(@"py\.venv\lib\x.py", 3000);
            Write(@"logs\a.log", 3000); Write(@"backup\b.zip", 3000);
            Write(@"plain\build\b.bin", 3000);                                                  // "build" with no project file next to it
            Write(@"words\ksp backup\g.bin", 3000); Write(@"words\old-builds\o.bin", 3000); Write(@"words\test_out\t.bin", 3000);
            Write(@"words\threshold\t.bin", 3000); Write(@"words\backups2\b.bin", 3000); Write(@"words\Bolder\b.bin", 3000);
            Scanner s = Scan();
            Node r = s.Root;
            Func<string, Kind> kind = rel => { Node n = Find(r, rel); return n == null ? Kind.Denied : n.Kind; };
            Check("kinds: rust target is build output", kind(@"proj\target") == Kind.Build);
            Check("kinds: a 'target' with no Cargo.toml is left alone", kind(@"other\target") == Kind.None);
            Check("kinds: node_modules and dist", kind(@"web\node_modules") == Kind.Cache && kind(@"web\dist") == Kind.Build);
            Check("kinds: unity Library only inside a unity project", kind(@"unity\Library") == Kind.Cache && kind(@"notunity\Library") == Kind.None);
            Check("kinds: unreal Intermediate", kind(@"ue\Intermediate") == Kind.Build);
            Check("kinds: temp, python env, logs, backup", kind(@"x\.tmp") == Kind.Temp && kind(@"py\.venv") == Kind.Env && kind("logs") == Kind.Logs && kind("backup") == Kind.Backup);
            Check("kinds: a 'build' with no project next to it is left alone", kind(@"plain\build") == Kind.None);
            Node tmp = Find(r, @"x\.tmp"), vault = Find(r, @"vault\cache"), inner = Find(r, @"y\cache\inner\tmp");
            Check("kinds: git work inside a temp folder is flagged", tmp != null && tmp.HasRepo && !Find(r, @"y\cache").HasRepo);
            Check("kinds: a few huge files in a 'cache' = unsure", vault != null && vault.Unsure && !Find(r, @"y\cache").Unsure);
            Check("kinds: junk inside junk is not listed twice", inner != null && inner.Kind == Kind.None && !s.Findings.Contains(inner) && s.Findings.Contains(Find(r, @"y\cache")));
            Check("kinds: a name with the word backup or old in it, and test output", kind(@"words\ksp backup") == Kind.Backup && kind(@"words\old-builds") == Kind.Backup && kind(@"words\test_out") == Kind.Temp);
            Check("kinds: but not when it is only part of a longer word", kind(@"words\threshold") == Kind.None && kind(@"words\backups2") == Kind.None && kind(@"words\Bolder") == Kind.None);
            var expect = new[] { @"proj\target", @"web\node_modules", @"web\dist", @"unity\Library", @"ue\Intermediate", @"x\.tmp", @"y\cache", @"vault\cache", @"py\.venv", "logs", "backup",
                @"words\ksp backup", @"words\old-builds", @"words\test_out" };
            var got = s.Findings.Select(f => f.FullPath().Substring(r.FullPath().Length + 1)).OrderBy(x => x).ToList();
            Check("kinds: the list of findings is exactly right", got.SequenceEqual(expect.OrderBy(x => x)), string.Join(", ", got));
            Check("kinds: totals leave out the unsure one and the one with git work (both red: look first)", s.KindBytes[(int)Kind.Cache] == 3000 + 3000 + 3000 && s.KindBytes[(int)Kind.Temp] == 3000
                && Find(r, "x").GoSize == 0 && Find(r, @"x\.tmp").Red, "cache " + s.KindBytes[(int)Kind.Cache] + " temp " + s.KindBytes[(int)Kind.Temp] + " x go " + Find(r, "x").GoSize);
            Check("kinds: findings are biggest first", s.Findings[0].TotalSize >= s.Findings[s.Findings.Count - 1].TotalSize && s.Findings[0].FullPath().EndsWith(@"vault\cache"));
        }

        static void Links()
        {
            Write("a.bin", 1000);
            string outside = Path.Combine(T, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllBytes(Path.Combine(outside, "huge.bin"), new byte[50000]);
            string link = Path.Combine(T, "root", "link");
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { CreateNoWindow = true, UseShellExecute = false });
            p.WaitForExit();
            if (!Directory.Exists(link)) { Check("links: junction could be created", false); return; }
            Scanner s = Scan();
            Node n = Find(s.Root, "link");
            Check("links: not followed, shown as a link", s.Root.TotalSize == 1000 && s.Links == 1 && n != null && n.Kind == Kind.Link && n.TotalSize == 0, s.Root.TotalSize + " bytes, links " + s.Links);
            Directory.Delete(link, false);
        }

        static void TopAndTypes()
        {
            Write("big.iso", 90000); Write(@"d\mid.bin", 40000); Write(@"d\e\small.bin", 100); Write("README", 300); Write(@"d\NOTES", 200);
            for (int i = 0; i < 40; i++) Write(@"many\f" + i + ".TXT", 50);
            Scanner s = Scan(null, new ScanOptions { MinFinding = 1, TopFiles = 3 });
            Check("top files: the three biggest, in order", s.TopFiles.Count == 3 && s.TopFiles[0].Size == 90000 && s.TopFiles[0].Path == Path.Combine(T, "root", "big.iso")
                && s.TopFiles[1].Size == 40000 && s.TopFiles[2].Size == 300, string.Join(", ", s.TopFiles.Select(f => f.Size)));
            TypeStat bin = s.Types.FirstOrDefault(t => t.Ext == ".bin"), txt = s.Types.FirstOrDefault(t => t.Ext == ".txt"), none = s.Types.FirstOrDefault(t => t.Ext == "(no ending)");
            Check("types: counted per extension, any case", bin != null && bin.Count == 2 && bin.Size == 40100 && txt != null && txt.Count == 40 && txt.Size == 2000);
            Check("types: files without extension, biggest type first", none != null && none.Count == 2 && none.Size == 500 && s.Types[0].Ext == ".iso");
        }

        static void Stop()
        {
            for (int i = 0; i < 4000; i++) Directory.CreateDirectory(Path.Combine(T, "root", "d" + (i % 40), "e" + i, "f"));
            var s = new Scanner();
            Task run = Task.Run(() => s.Run(Path.Combine(T, "root"), new ScanOptions { Threads = 2 }));
            var sw = Stopwatch.StartNew();
            while (Interlocked.Read(ref s.Dirs) < 200 && sw.ElapsedMilliseconds < 10000) Thread.Sleep(1);
            s.Cancel();
            bool ended = run.Wait(15000);
            Check("stop: ends at once, marked as not done", ended && !s.Running && !s.Done && s.Cancelled, "dirs seen " + s.Dirs);
            Scanner full = Scan();
            Check("stop: a fresh scan of the same folder is complete", full.Done && full.Root.TotalDirs == 40 + 4000 * 2, full.Root.TotalDirs + " folders");
        }

        static void Handoff()
        {
            var paths = new[] { @"F:\testdiscord\target", @"F:\testdiscord\.tmp\e2e", @"F:\testdiscord\.tmp\wt-target", @"F:\ksp backup" };
            var a = Scanner.HaulerArgs(paths, @"G:\moved\", true);
            var want = new[] { "--move", "--to", @"G:\moved\testdiscord", @"F:\testdiscord\target", "--to", @"G:\moved\testdiscord\.tmp", @"F:\testdiscord\.tmp\e2e",
                @"F:\testdiscord\.tmp\wt-target", "--to", @"G:\moved", @"F:\ksp backup" };
            Check("hand-off: same folder layout under the destination", a.SequenceEqual(want), string.Join(" | ", a));
            var b = Scanner.HaulerArgs(paths, @"G:\moved", false);
            Check("hand-off: everything into one folder", b.SequenceEqual(new[] { "--move", "--to", @"G:\moved" }.Concat(paths)), string.Join(" | ", b));
            var pairs = new List<KeyValuePair<string, string>> {
                new KeyValuePair<string, string>(@"F:\one", @"G:\x"), new KeyValuePair<string, string>(@"F:\two", ""),
                new KeyValuePair<string, string>(@"F:\three", @"H:\y"), new KeyValuePair<string, string>(@"F:\four", @"G:\x") };
            var d = Scanner.HaulerArgs(pairs);
            Check("hand-off: a destination per line, the ones without go first", d.SequenceEqual(new[] { "--move", @"F:\two", "--to", @"G:\x", @"F:\one", "--to", @"H:\y", @"F:\three", "--to", @"G:\x", @"F:\four" }), string.Join(" | ", d));
            var c = Scanner.HaulerArgs(paths, "", true);
            Check("hand-off: no destination chosen yet", c.SequenceEqual(new[] { "--move" }.Concat(paths)), string.Join(" | ", c));
        }

        static void DeleteGuard()
        {
            Write(@"ok\a.bin", 10);
            string own = AppContext.BaseDirectory;
            Func<string, bool> refused = p => Scanner.WhyNotDelete(p, own).Length > 0;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check("guard: a whole drive, Windows, anything inside Windows, Program Files", refused(Path.GetPathRoot(win)) && refused(win) && refused(Path.Combine(win, "System32"))
                && refused(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Some App")));
            Check("guard: the profile, the desktop, and the folders above them", refused(profile) && refused(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
                && refused(Path.GetDirectoryName(profile)) && refused(Path.Combine(profile, "Downloads")));
            Check("guard: Sizer's own folder and what holds it", refused(own) && refused(Path.GetDirectoryName(own.TrimEnd('\\'))));
            Check("guard: the bin, a network place, something that is not there", refused(Path.Combine(Path.GetPathRoot(T), "$RECYCLE.BIN")) && refused(@"\\server\share\x") && refused(Path.Combine(T, "root", "nope")));
            Check("guard: an ordinary folder and an ordinary file are fine", !refused(Path.Combine(T, "root", "ok")) && !refused(Path.Combine(T, "root", "ok", "a.bin")),
                Scanner.WhyNotDelete(Path.Combine(T, "root", "ok"), own));
        }

        // "Delete for good" on the test's own folders: everything inside goes (read-only too), a link inside is removed
        // as a link and what it points to stays whole, a file held open stops only what holds it.
        static void RealErase()
        {
            string dir = Path.Combine(T, "erase-me"), outside = Path.Combine(T, "erase-outside"), link = Path.Combine(dir, "sub", "link-out");
            Directory.CreateDirectory(Path.Combine(dir, "sub", "deeper"));
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "precious.txt"), "must survive");
            File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "sub", "deeper", "b.txt"), "b");
            File.WriteAllText(Path.Combine(dir, "sub", "ro.txt"), "read-only");
            File.SetAttributes(Path.Combine(dir, "sub", "ro.txt"), FileAttributes.ReadOnly | FileAttributes.Hidden);
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { CreateNoWindow = true, UseShellExecute = false });
            p.WaitForExit(10000);
            bool linked = Directory.Exists(link) && File.Exists(Path.Combine(link, "precious.txt"));
            string err = Native.Erase(dir);
            if (linked) Check("for good: a folder with everything in it is gone, and a link inside was removed as a link: what it pointed to is untouched",
                err == "" && !Directory.Exists(dir) && File.Exists(Path.Combine(outside, "precious.txt")) && File.ReadAllText(Path.Combine(outside, "precious.txt")) == "must survive", err);
            else
            {
                lines.Add("SKIP  for good: the link case (a junction could not be made here)");
                Check("for good: a folder with everything in it is gone (read-only and hidden files too)", err == "" && !Directory.Exists(dir), err);
            }

            string busy = Path.Combine(T, "erase-busy");
            Directory.CreateDirectory(busy);
            File.WriteAllText(Path.Combine(busy, "free.txt"), "free");
            File.WriteAllText(Path.Combine(busy, "held.txt"), "held");
            string e2;
            using (new FileStream(Path.Combine(busy, "held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read)) e2 = Native.Erase(busy);
            Check("for good: a file that is open in another program stays (with its folder) and is named; the rest is gone",
                e2.Contains("held.txt") && e2.Contains("1 thing is still there") && File.Exists(Path.Combine(busy, "held.txt")) && !File.Exists(Path.Combine(busy, "free.txt")), e2);
            string e3 = Native.Erase(busy);
            string single = Path.Combine(T, "erase-one.bin");
            File.WriteAllText(single, "one");
            string e4 = Native.Erase(single), e5 = Native.Erase(Path.Combine(T, "never-was-there"));
            Check("for good: once it is free it goes; a single file goes; something that is not there is no error", e3 == "" && !Directory.Exists(busy) && e4 == "" && !File.Exists(single) && e5 == "", e3 + e4 + e5);

            string own = AppContext.BaseDirectory, deep = Path.Combine(T, "root", "ok");
            Check("for good: the same things are refused as for the bin (a whole drive, Windows, a link), only the bin's own limits are lifted",
                Scanner.WhyNotDelete(@"C:\", own, true).Contains("whole drive") && Scanner.WhyNotDelete(Environment.GetFolderPath(Environment.SpecialFolder.Windows), own, true).Length > 0
                && Scanner.WhyNotDelete(@"\\server\share\x", own, true).Contains("network") && Scanner.WhyNotDelete(deep, own, true) == Scanner.WhyNotDelete(deep, own, false),
                Scanner.WhyNotDelete(@"C:\", own, true) + " | " + Scanner.WhyNotDelete(@"\\server\share\x", own, true));
        }

        // One real trip to the Recycle Bin, with the test's own tiny folder. It is then taken back out of the bin,
        // so a check run leaves nothing behind.
        static void RealRecycle()
        {
            string dir = Path.Combine(T, "recycle-me-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.txt"), "sizer self-test");
            string err = Native.Recycle(dir, IntPtr.Zero, true);
            bool gone = !Directory.Exists(dir);
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            string bin = Path.Combine(Path.GetPathRoot(dir), "$RECYCLE.BIN", sid);
            string found = null;
            if (Directory.Exists(bin))
                foreach (string info in Directory.GetFiles(bin, "$I*"))
                {
                    try
                    {
                        byte[] b = File.ReadAllBytes(info);
                        if (b.Length <= 28 || BitConverter.ToInt64(b, 0) != 2) continue;
                        int chars = BitConverter.ToInt32(b, 24);
                        string original = Encoding.Unicode.GetString(b, 28, Math.Max(0, Math.Min(b.Length - 28, (chars - 1) * 2)));
                        if (string.Equals(original, dir, StringComparison.OrdinalIgnoreCase)) { found = info; break; }
                    }
                    catch { }
                }
            Check("recycle: Windows took it, and it sits in the Recycle Bin (not destroyed)", err == "" && gone && found != null, "err '" + err + "' gone " + gone + " in bin " + (found != null));
            if (found == null) return;
            string kept = Path.Combine(bin, "$R" + Path.GetFileName(found).Substring(2));
            bool intact = File.Exists(Path.Combine(kept, "a.txt")) && File.ReadAllText(Path.Combine(kept, "a.txt")) == "sizer self-test";
            Check("recycle: what is in the bin is the whole thing", intact);
            try { Directory.Delete(kept, true); File.Delete(found); } catch { }          // the test's own item, out of the bin again
        }

        static void AfterDelete()
        {
            Write("a.bin", 1000); Write(@"docs\b.txt", 2000); Write(@"docs\deep\c.dat", 3000);
            Write(@"web\package.json", 10); Write(@"web\node_modules\m\i.js", 4000); Write(@"web\src\s.js", 500);
            Scanner s = Scan();
            Node r = s.Root, web = Find(r, "web"), mods = Find(r, @"web\node_modules");
            Check("after delete: before, the flagged bytes are counted upward", mods.GoSize == 4000 && web.GoSize == 4000 && r.GoSize == 4000 && r.TotalSize == 10510);
            Scanner.RemoveNode(Find(r, @"docs\deep"));
            Check("after delete: a folder leaves the tree and every total above it", Find(r, @"docs\deep") == null && Find(r, "docs").TotalSize == 2000 && Find(r, "docs").TotalDirs == 0
                && r.TotalSize == 7510 && r.TotalFiles == 5 && Find(r, "docs").Children == null, r.TotalSize + " / " + r.TotalFiles);
            Scanner.RemoveNode(Find(r, @"web\node_modules\m"));
            Check("after delete: inside a flagged folder, the flagged bytes follow", mods.TotalSize == 0 && mods.GoSize == 0 && web.GoSize == 0 && r.GoSize == 0 && r.TotalSize == 3510, mods.GoSize + " / " + r.GoSize);
            Scanner.RemoveFile(web, 10);
            Check("after delete: a single file", web.OwnFiles == 0 && web.OwnSize == 0 && web.TotalSize == 500 && r.TotalSize == 3500 && r.TotalFiles == 3);
        }

        static bool Junction(string link, string target)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false });
            p.WaitForExit();
            return Directory.Exists(link);
        }

        // a junction inside an ordinary folder that leads into Windows: judged by where it really leads
        static void GuardLinks()
        {
            Directory.CreateDirectory(Path.Combine(T, "root"));
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string j = Path.Combine(T, "root", "to-windows");
            if (!Junction(j, win)) { Check("guard links: junction could be created", false); return; }
            string own = AppContext.BaseDirectory;
            string a = Scanner.WhyNotDelete(j, own), b = Scanner.WhyNotDelete(Path.Combine(j, "System32"), own);
            Check("guard links: the link itself is refused", a.Contains("link"), a);
            Check("guard links: a folder reached through it is judged where it really is (inside Windows)", b.Contains("Windows"), b);
            Scanner s = Scan(j);
            Check("guard links: a scan that starts on a link is refused", !s.Done && s.Error.Contains("link"), s.Error);
            Directory.Delete(j, false);
            Check("guard links: what it pointed to is untouched", Directory.Exists(Path.Combine(win, "System32")));
        }

        static void GuardBin()
        {
            string longPath = Path.Combine(T, "root", new string('x', 120), new string('y', 150));
            string why = Scanner.WhyNotDelete(longPath, AppContext.BaseDirectory);
            Check("guard: a path longer than 259 characters is refused (the bin cannot take it)", longPath.Length > 259 && why.Contains("too long"), why);
            Check("guard: the test drive has a Recycle Bin", Native.HasRecycleBin(Path.GetPathRoot(T)));
        }

        static void Changed()
        {
            Write(@"d\f.txt", 100);
            string d = Path.Combine(T, "root", "d"), f = Path.Combine(d, "f.txt");
            DateTime scan = DateTime.UtcNow.AddSeconds(1);
            Check("changed: unchanged folder and file pass", Scanner.WhyChanged(d, true, scan, null) == "" && Scanner.WhyChanged(f, false, scan, null) == "");
            Check("changed: another kind (file seen as a folder) is refused", Scanner.WhyChanged(f, true, scan, null).Contains("changed"));
            File.SetLastWriteTimeUtc(f, scan.AddMinutes(1));
            Check("changed: written after the scan is refused", Scanner.WhyChanged(f, false, scan, null).Contains("changed"));
            Check("changed: unless that date is one Sizer itself caused", Scanner.WhyChanged(f, false, scan, scan.AddMinutes(1)) == "");
            Check("changed: gone is refused", Scanner.WhyChanged(Path.Combine(d, "nope"), false, scan, null).Contains("not there"));
        }

        static void Wording()
        {
            Check("wording: one file, two files", Fmt.Files(1) == "1 file" && Fmt.Files(2) == "2 files" && Fmt.Folders(0) == "0 folders");
            Check("wording: python packages, Recycle Bin", Kinds.Tag(Kind.Env) == "python packages" && Kinds.Note(Kind.Bin).StartsWith("Recycle Bin"));
            long day = TimeSpan.TicksPerDay;
            string a1 = Fmt.Age(DateTime.UtcNow.Ticks - day - day / 2), a3 = Fmt.Age(DateTime.UtcNow.Ticks - 3 * day - 60), m2 = Fmt.Age(DateTime.UtcNow.Ticks - 70 * day), y = Fmt.Age(DateTime.UtcNow.Ticks - 800 * day);
            Check("wording: ages in words (1 day ago, 3 days ago, 2 months ago, 2 years ago)", a1 == "1 day ago" && a3 == "3 days ago" && m2 == "2 months ago" && y == "2 years ago", a1 + " | " + a3 + " | " + m2 + " | " + y);
        }

        // S1: a folder's own date does not move when a file is saved two folders deeper. The walk must find it, and
        // Erase itself must keep anything newer than the scan (the race after the walk).
        static void ChangedDeep()
        {
            string dir = Path.Combine(T, "deep-target");
            Directory.CreateDirectory(Path.Combine(dir, "one", "two"));
            File.WriteAllText(Path.Combine(dir, "old.txt"), "old");
            File.WriteAllText(Path.Combine(dir, "one", "two", "work.txt"), "old work");
            DateTime old = DateTime.UtcNow.AddHours(-2);
            foreach (string p in Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories))
            {
                if (Directory.Exists(p)) { Directory.SetCreationTimeUtc(p, old); Directory.SetLastWriteTimeUtc(p, old); }
                else { File.SetCreationTimeUtc(p, old); File.SetLastWriteTimeUtc(p, old); }
            }
            Directory.SetLastWriteTimeUtc(dir, old); Directory.SetCreationTimeUtc(dir, old);
            DateTime scan = DateTime.UtcNow.AddHours(-1);
            Check("for good: nothing new inside = nothing found", Scanner.ChangedInside(dir, scan) == "", Scanner.ChangedInside(dir, scan));
            string saved = Path.Combine(dir, "one", "two", "new-work.txt");
            File.WriteAllText(saved, "saved after the scan");
            Directory.SetLastWriteTimeUtc(Path.Combine(dir, "one"), old);                  // as on the disk: only the folder holding it moves
            bool topSame = Scanner.WhyChanged(dir, true, scan, null) == "";
            string found = Scanner.ChangedInside(dir, scan);
            Check("for good: a file saved two folders deep after the scan is found (the folder's own date says nothing)", topSame && found.Contains("two"), "top unchanged " + topSame + ", found '" + found + "'");
            string err = Native.Erase(dir, scan);
            Check("for good: and Erase itself keeps it (and the folders around it), the rest goes", File.Exists(saved) && File.ReadAllText(saved) == "saved after the scan"
                && !File.Exists(Path.Combine(dir, "old.txt")) && !File.Exists(Path.Combine(dir, "one", "two", "work.txt")) && err.Contains("changed after the scan"), err);
        }

        // S2
        static void GuardInside()
        {
            string own = AppContext.BaseDirectory;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), users = Path.GetDirectoryName(profile);
            string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Func<string, bool, string> why = (p, good) => Scanner.WhyNotDelete(p, own, good);
            bool ownIn = why(Path.Combine(own, "logs"), false).Contains("Sizer or Underscore") && why(Path.Combine(own, "logs"), true).Contains("Sizer or Underscore")
                && why(Path.Combine(local, "Underscore", "data"), true).Contains("Sizer or Underscore") && why(Path.Combine(local, "Programs", "Underscore", "x"), false).Contains("Sizer or Underscore");
            Check("guard: anything inside Sizer's and Underscore's own program and data folders, both kinds", ownIn, why(Path.Combine(own, "logs"), false));
            string other = Path.Combine(users, "Public", "Documents");
            bool good = why(Path.Combine(roaming, "Microsoft", "Windows"), true).Contains("Windows keeps") && why(Path.Combine(local, "Microsoft", "Edge"), true).Contains("Windows keeps")
                && why(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "x"), true).Contains("Windows keeps")
                && why(other, true).Contains("another user") && why(Path.Combine(sys, "Recovery", "x"), true).Contains("repair")
                && why(Path.Combine(sys, "System Volume Information", "x"), true).Contains("repair") && why(Path.Combine(Path.GetPathRoot(T), "$RECYCLE.BIN", "S-1", "x"), true).Contains("Recycle Bin");
            Check("guard: for good, also everything inside Windows' own settings, other users' folders, Recovery, System Volume Information and the bin", good,
                why(Path.Combine(roaming, "Microsoft", "Windows"), true) + " | " + why(other, true));
            Write(@"ok\a.bin", 10);
            Check("guard: an ordinary folder is still fine for good", why(Path.Combine(T, "root", "ok"), true) == "", why(Path.Combine(T, "root", "ok"), true));
        }

        // S3: between the check of a folder and the listing of its contents, someone renames it away and puts a
        // junction to another place in its spot. The folder is held open, so the swap cannot happen.
        static void EraseSwap()
        {
            string dir = Path.Combine(T, "swap-me"), inner = Path.Combine(dir, "inner"), outside = Path.Combine(T, "swap-outside");
            Directory.CreateDirectory(inner);
            File.WriteAllText(Path.Combine(inner, "x.txt"), "x");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "precious.txt"), "must survive");
            bool tried = false, swapped = false;
            Native.eraseHook = p =>
            {
                if (!p.EndsWith(@"\inner", StringComparison.OrdinalIgnoreCase) || tried) return;
                tried = true;
                try
                {
                    Directory.Move(inner, inner + "-moved");
                    swapped = Junction(inner, outside);
                }
                catch { }
            };
            string err;
            try { err = Native.Erase(dir); }
            finally { Native.eraseHook = null; }
            bool safe = File.Exists(Path.Combine(outside, "precious.txt")) && File.ReadAllText(Path.Combine(outside, "precious.txt")) == "must survive";
            Check("for good: a folder held open cannot be swapped for a link half-way; what lies elsewhere is untouched", tried && !swapped && safe && err == "" && !Directory.Exists(dir),
                "tried " + tried + " swapped " + swapped + " safe " + safe + " err '" + err + "'");
            try { if (Directory.Exists(inner)) Directory.Delete(inner, false); } catch { }
        }

        // S4: "foo " next to "foo": Windows trims the name; both kinds of delete refuse it
        static void OddNames()
        {
            string baseDir = Path.Combine(T, "odd");
            Directory.CreateDirectory(Path.Combine(baseDir, "foo"));
            File.WriteAllText(Path.Combine(baseDir, "foo", "keep.txt"), "the neighbour");
            string odd = Path.Combine(baseDir, "foo "), dotted = Path.Combine(baseDir, "bar.");
            Directory.CreateDirectory(@"\\?\" + odd);
            Directory.CreateDirectory(@"\\?\" + dotted);
            string own = AppContext.BaseDirectory;
            string a = Scanner.WhyNotDelete(odd, own, false), b = Scanner.WhyNotDelete(odd, own, true), c = Scanner.WhyNotDelete(Path.Combine(dotted, "x"), own, true);
            Check("odd names: a name ending in a space or a dot (or inside one) is refused for both kinds", a == Scanner.OddWords && b == Scanner.OddWords && c == Scanner.OddWords, a + " | " + c);
            Check("odd names: its plain neighbour is fine, and '.' / '..' are not odd", Scanner.WhyNotDelete(Path.Combine(baseDir, "foo"), own) == "" && !Scanner.HasOddPart(@"F:\a\..\b") && Scanner.HasOddPart(@"F:\a \b"),
                Scanner.WhyNotDelete(Path.Combine(baseDir, "foo"), own));
            Directory.Delete(@"\\?\" + odd, false);
            Directory.Delete(@"\\?\" + dotted, false);
        }

        // S5
        static void BinRoom()
        {
            Check("bin: switched off is refused, offering 'delete for good' and Hauler", Scanner.BinVerdict("F:", true, 1L << 40, 10).Contains("switched off") && Scanner.BinVerdict("F:", true, 1L << 40, 10).Contains("for good"));
            string big = Scanner.BinVerdict("F:", false, 5L << 30, 6L << 30);
            Check("bin: bigger than the bin can hold is refused, in plain words", big.StartsWith("too big for the Recycle Bin of F:") && big.Contains("5.00 GB") && big.Contains("Hauler"), big);
            Check("bin: what fits is fine", Scanner.BinVerdict("F:", false, 5L << 30, 4L << 30) == "");
            Write(@"ok\a.bin", 10);
            string small = Scanner.WhyBinCannot(Path.Combine(T, "root", "ok"), 10), huge = Scanner.WhyBinCannot(Path.Combine(T, "root", "ok"), long.MaxValue / 4);
            Check("bin: the test drive's real settings are read: a small thing fits, something the size of many drives does not", small == "" && huge.Length > 0, small + " | " + huge);
            Check("bin: its item count can be read", Native.BinItems(Path.GetPathRoot(T)) >= 0);
        }

        // A: a file copied in after the scan by robocopy /COPY:DAT /DCOPY:T keeps its old dates, and the folders get
        // theirs back: dates cannot see it. The comparison with what the scan counted can.
        internal static bool Robocopy(string fromDir, string toDir, string file)
        {
            var p = Process.Start(new ProcessStartInfo("robocopy.exe", "\"" + fromDir + "\" \"" + toDir + "\" \"" + file + "\" /COPY:DAT /DCOPY:T /R:0 /W:0 /NJH /NJS /NP")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            return File.Exists(Path.Combine(toDir, file));
        }

        static void NotAsScannedTest()
        {
            DateTime old = DateTime.UtcNow.AddDays(-30);
            for (int i = 0; i < 3; i++) Write(@"t\f" + i + ".bin", 100 + i);                 // 3 + 1 + 1 = 5 files, as in the testers' case
            Write(@"t\one\two\w.bin", 50);
            Write(@"t\other\o.bin", 10);
            string src = Path.Combine(T, "elsewhere");
            Directory.CreateDirectory(src);
            File.WriteAllBytes(Path.Combine(src, "late.bin"), new byte[77]);
            File.SetLastWriteTimeUtc(Path.Combine(src, "late.bin"), old); File.SetCreationTimeUtc(Path.Combine(src, "late.bin"), old);
            Directory.SetLastWriteTimeUtc(src, old); Directory.SetCreationTimeUtc(src, old);
            Thread.Sleep(50);
            DateTime scanAt = DateTime.UtcNow;
            Scanner s = Scan();
            Node t = Find(s.Root, "t");
            string tp = Path.Combine(T, "root", "t");
            Check("as scanned: the same disk passes", Scanner.NotAsScanned(t, tp) == "", Scanner.NotAsScanned(t, tp));
            string two = Path.Combine(tp, "one", "two");
            DateTime twoW = Directory.GetLastWriteTimeUtc(two), oneW = Directory.GetLastWriteTimeUtc(Path.Combine(tp, "one"));
            if (!Robocopy(src, two, "late.bin")) { Check("as scanned: robocopy could copy", false); return; }
            Directory.SetLastWriteTimeUtc(two, twoW); Directory.SetLastWriteTimeUtc(Path.Combine(tp, "one"), oneW);
            string dates = Scanner.ChangedInside(tp, scanAt);
            string why = Scanner.NotAsScanned(t, tp);
            Check("as scanned: a file robocopied in with its old dates is caught by the count (5 files then, 6 now)",
                why == "this is not what the scan saw (5 files then, 6 now): scan again first", "the dates alone saw: '" + dates + "' | " + why);
            lines.Add("INFO  the dates alone saw: '" + dates + "'");
            File.Delete(Path.Combine(two, "late.bin"));
            File.WriteAllBytes(Path.Combine(tp, "other", "o.bin"), new byte[11]);
            Check("as scanned: the same number of files but another size is refused too", Scanner.NotAsScanned(t, tp).StartsWith("this is not what the scan saw"), Scanner.NotAsScanned(t, tp));
        }

        // B: "foo " is read by its exact name: its own contents, and the parent's total is right
        static void ExactNames()
        {
            Write(@"foo\a.bin", 100);
            string odd = Path.Combine(T, "root", "foo ");
            Directory.CreateDirectory(@"\\?\" + odd);
            File.WriteAllBytes(@"\\?\" + Path.Combine(odd, "b.bin"), new byte[7]);
            Scanner s = Scan();
            Node foo = s.Root.Children.FirstOrDefault(c => c.Name == "foo"), fooSp = s.Root.Children.FirstOrDefault(c => c.Name == "foo ");
            Check("exact names: 'foo ' shows its own file (7 B), 'foo' its own (100 B), the total is 107 B", foo != null && fooSp != null && foo.TotalSize == 100 && fooSp.TotalSize == 7
                && fooSp.Kind != Kind.Denied && s.Root.TotalSize == 107, (foo == null ? "-" : foo.TotalSize.ToString()) + " / " + (fooSp == null ? "-" : fooSp.TotalSize + " " + fooSp.Kind) + " / " + s.Root.TotalSize);
            Directory.Delete(Path.Combine(T, "root", "foo"), true);
            s = Scan();
            fooSp = s.Root.Children.FirstOrDefault(c => c.Name == "foo ");
            Check("exact names: with 'foo' gone, 'foo ' is still read (not 'locked, 0 B')", fooSp != null && fooSp.Kind != Kind.Denied && fooSp.TotalSize == 7, fooSp == null ? "-" : fooSp.Kind + " " + fooSp.TotalSize);
            File.Delete(@"\\?\" + Path.Combine(odd, "b.bin"));
            Directory.Delete(@"\\?\" + odd, false);
        }

        // C: a read-only file held open by another program: nothing goes, the mark stays, the words say so
        static void ReadOnlyHeld()
        {
            string dir = Path.Combine(T, "ro-held"), f = Path.Combine(dir, "ro.txt");
            Directory.CreateDirectory(dir);
            File.WriteAllText(f, "keep me");
            File.SetAttributes(f, FileAttributes.ReadOnly);
            string err;
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) err = Native.Erase(dir);
            bool marked = File.Exists(f) && (File.GetAttributes(f) & FileAttributes.ReadOnly) != 0;
            Check("for good: a read-only file held open stays AND keeps its read-only mark; the words say nothing was deleted",
                marked && Native.NothingWent && err.StartsWith("could not delete it: ") && err.Contains("open in another program"), "marked " + marked + " | " + err);
            File.SetAttributes(f, FileAttributes.Normal);
        }

        // D: the scan knows the longest path inside a folder
        static void LongInside()
        {
            string longDir = "short";
            for (int i = 0; i < 4; i++) longDir = Path.Combine(longDir, "a-rather-long-folder-name-to-pass-the-limit-" + i);
            Write(Path.Combine(longDir, "a-file-with-a-long-name-as-well-to-be-sure.bin"), 10);
            Write(@"plain\x.bin", 10);
            Scanner s = Scan();
            string sp = Path.Combine(T, "root", "short");
            int longest = Scanner.LongestInside(Find(s.Root, "short"), sp.Length), plain = Scanner.LongestInside(Find(s.Root, "plain"), Path.Combine(T, "root", "plain").Length);
            int real = Path.Combine(T, "root", longDir, "a-file-with-a-long-name-as-well-to-be-sure.bin").Length;
            Check("long paths: the longest path inside a short folder is known from the scan", sp.Length < 100 && longest == real && real > 259 && plain == Path.Combine(T, "root", "plain", "x.bin").Length,
                sp.Length + " / " + longest + " / " + real);
        }

        // ---- round 3

        static void Age(string path, DateTime when)
        {
            if (Directory.Exists(path)) { Directory.SetCreationTimeUtc(path, when); Directory.SetLastWriteTimeUtc(path, when); }
            else { File.SetCreationTimeUtc(path, when); File.SetLastWriteTimeUtc(path, when); }
        }

        // the tester's steps (10 of 10 on the old code): in a sub-folder one file is deleted and another of the same size
        // is added under another name, old dates kept on the file and the folder. Count and size are the same.
        static void SameSizeSwap()
        {
            DateTime old = DateTime.UtcNow.AddDays(-20);
            Write(@"t\a.bin", 300); Write(@"t\sub\one.bin", 4033); Write(@"t\sub\two.bin", 10);
            foreach (string p in Directory.GetFileSystemEntries(Path.Combine(T, "root", "t"), "*", SearchOption.AllDirectories)) Age(p, old);
            Thread.Sleep(30);
            DateTime scanAt = DateTime.UtcNow;
            Scanner s = Scan();
            string tp = Path.Combine(T, "root", "t"), sub = Path.Combine(tp, "sub");
            File.Delete(Path.Combine(sub, "one.bin"));
            File.WriteAllBytes(Path.Combine(sub, "never-seen.bin"), new byte[4033]);
            Age(Path.Combine(sub, "never-seen.bin"), old);
            Age(sub, old);
            string dates = Scanner.ChangedInside(tp, scanAt), why = Scanner.NotAsScanned(Find(s.Root, "t"), tp);
            Check("for good: a file swapped for another of the same size (old dates kept) is seen by the (name, length) sum",
                dates == "" && why.StartsWith("this is not what the scan saw") && why.Contains("other sizes or names"), "dates '" + dates + "' | " + why);
        }

        // a junction at scan time, then a real folder (old dates) in its place: changed
        static void LinkNowFolder()
        {
            DateTime old = DateTime.UtcNow.AddDays(-20);
            Write(@"t\a.bin", 10);
            string outside = Path.Combine(T, "outside");
            Directory.CreateDirectory(outside);
            string j = Path.Combine(T, "root", "t", "was-link");
            if (!Junction(j, outside)) { Check("link now folder: junction could be created", false); return; }
            Scanner s = Scan();
            Node t = Find(s.Root, "t");
            bool sameFirst = Scanner.NotAsScanned(t, Path.Combine(T, "root", "t")) == "";
            Directory.Delete(j, false);
            Directory.CreateDirectory(j);
            File.WriteAllBytes(Path.Combine(j, "inside.bin"), new byte[50]);
            Age(Path.Combine(j, "inside.bin"), old); Age(j, old); Age(Path.Combine(T, "root", "t"), old);
            string why = Scanner.NotAsScanned(t, Path.Combine(T, "root", "t"));
            Check("for good: a link at scan time that is now a real folder counts as changed", sameFirst && why.StartsWith("this is not what the scan saw"), sameFirst + " | " + why);
        }

        // ChangedInside reads every level by its exact name: a new file inside "foo " (next to "foo") is found
        static void ChangedExact()
        {
            DateTime old = DateTime.UtcNow.AddDays(-20);
            string top = Path.Combine(T, "root", "x");
            Write(@"x\foo\plain.bin", 10);
            string odd = Path.Combine(top, "foo ");
            Directory.CreateDirectory(@"\\?\" + odd);
            foreach (string p in Directory.GetFileSystemEntries(top, "*", SearchOption.AllDirectories)) Age(p, old);
            Age(@"\\?\" + odd, old);
            DateTime scanAt = DateTime.UtcNow.AddMinutes(-1);
            File.WriteAllBytes(@"\\?\" + Path.Combine(odd, "new.bin"), new byte[5]);
            Age(@"\\?\" + odd, old);
            string found = Scanner.ChangedInside(top, scanAt);
            Check("for good: a file saved inside 'foo ' (next to 'foo') after the scan is found", found == @"foo \new.bin", "'" + found + "'");
            File.Delete(@"\\?\" + Path.Combine(odd, "new.bin"));
            Directory.Delete(@"\\?\" + odd, false);
        }

        // the held-folder check by identity: a folder reached through a link on the way (like a subst drive) can be
        // deleted; the old check compared spellings and refused it with a false reason
        static void HeldByIdentity()
        {
            string real = Path.Combine(T, "real-place"), via = Path.Combine(T, "via-link");
            Directory.CreateDirectory(Path.Combine(real, "victim", "inner"));
            File.WriteAllText(Path.Combine(real, "victim", "inner", "a.txt"), "a");
            if (!Junction(via, real)) { Check("held by identity: junction could be created", false); return; }
            string err = Native.Erase(Path.Combine(via, "victim"));
            Check("for good: a folder spelled through another path (link, subst) is held by its identity and deleted",
                err == "" && !Directory.Exists(Path.Combine(real, "victim")) && Directory.Exists(real), err);
            Directory.Delete(via, false);
        }

        // F9: online-only files are counted as "0 on this PC" and never read. (A real OneDrive placeholder cannot be made
        // here: the "offline" mark, which Windows lets any program set, stands in for it.)
        static void CloudFiles()
        {
            Write(@"c\here.bin", 1000);
            Write(@"c\cloud.bin", 50000);
            string cf = Path.Combine(T, "root", "c", "cloud.bin");
            File.SetAttributes(cf, FileAttributes.Offline);
            Scanner s = Scan();
            Node c = Find(s.Root, "c");
            Check("cloud: an online-only file is 0 on this PC (kept apart as 'in the cloud'), and still counted as a file",
                c != null && c.TotalSize == 1000 && c.TotalCloud == 50000 && c.TotalFiles == 2, c == null ? "-" : c.TotalSize + " / " + c.TotalCloud + " / " + c.TotalFiles);
            Check("cloud: the comparison before 'for good' uses the same rule", Scanner.NotAsScanned(c, Path.Combine(T, "root", "c")) == "", Scanner.NotAsScanned(c, Path.Combine(T, "root", "c")));
            File.SetAttributes(cf, FileAttributes.Normal);
        }

        static void DownloadsKnown()
        {
            string d = Native.Downloads();
            Check("Downloads: Windows' own answer is read, and that folder is kept", d.Length > 3 && Scanner.WhyNotDelete(d, AppContext.BaseDirectory).Length > 0, d);
        }

        // French: the words change, nothing else does (refusals, the guesses from names on disk, the hand-off to Hauler)
        static void French()
        {
            Check("French: the language tables are sound (Lang.Check)", Lang.Check().Count == 0, string.Join(" | ", Lang.Check().Take(5)));
            string own = AppContext.BaseDirectory;
            string dir = Path.Combine(T, "fr-check");
            Directory.CreateDirectory(Path.Combine(dir, "cache"));
            File.WriteAllBytes(Path.Combine(dir, "cache", "x.bin"), new byte[60 << 20]);
            Directory.CreateDirectory(Path.Combine(dir, "photos"));
            File.WriteAllBytes(Path.Combine(dir, "photos", "y.bin"), new byte[10]);
            string[] places = { @"C:\", Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"\\server\share\x", Path.Combine(dir, "cache"), Path.Combine(dir, "gone"),
                                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), own };
            var en = new List<string>();
            foreach (string p in places) { en.Add(Scanner.WhyNotDelete(p, own, false)); en.Add(Scanner.WhyNotDelete(p, own, true)); }
            var args = Scanner.HaulerArgs(new[] { Path.Combine(dir, "cache"), Path.Combine(dir, "photos") }, @"G:\moved", true);
            string enOdd = Scanner.OddWords, enBin = Scanner.BinVerdict("F:", true, 1, 10);
            try
            {
                Lang.Set("fr");
                string nb = ((char)0xA0).ToString();
                Check("French: sizes, percents and counts read the French way", Fmt.Size(1023L << 10) == "1" + nb + "023" + nb + "Ko" && Fmt.Size((long)(12.34 * (1L << 30))) == "12,3" + nb + "Go"
                    && Fmt.Pct(42) == "42,0" + nb + "%" && Fmt.Files(0) == "0 fichier" && Fmt.Files(1) == "1 fichier" && Fmt.Files(2) == "2 fichiers" && Fmt.N(1234567) == "1" + nb + "234" + nb + "567",
                    Fmt.Size(1023L << 10) + " | " + Fmt.Size((long)(12.34 * (1L << 30))) + " | " + Fmt.Pct(42));
                var fr = new List<string>();
                foreach (string p in places) { fr.Add(Scanner.WhyNotDelete(p, own, false)); fr.Add(Scanner.WhyNotDelete(p, own, true)); }
                bool same = true, translated = false;
                for (int i = 0; i < en.Count; i++)
                {
                    if ((en[i].Length > 0) != (fr[i].Length > 0)) same = false;
                    if (en[i].Length > 0 && en[i] != fr[i]) translated = true;
                }
                Check("French: the delete guard refuses exactly what it refuses in English, in French words", same && translated && en.Count(x => x.Length > 0) >= 8, string.Join(" | ", fr));
                Check("French: the other refusals are never empty and are in French", Scanner.OddWords.Length > 0 && Scanner.OddWords != enOdd && Scanner.BinVerdict("F:", true, 1, 10).Length > 0
                    && Scanner.BinVerdict("F:", true, 1, 10) != enBin && Scanner.No("") == "refused" && Scanner.No("  ") == "refused", Scanner.BinVerdict("F:", true, 1, 10));
                Check("French: the hand-off to Hauler is the same command line", args.SequenceEqual(Scanner.HaulerArgs(new[] { Path.Combine(dir, "cache"), Path.Combine(dir, "photos") }, @"G:\moved", true)), string.Join(" ", args));
                var s = new Scanner();
                s.Run(dir, new ScanOptions());
                Node c = s.Root == null || s.Root.Children == null ? null : s.Root.Children.FirstOrDefault(x => x.Name == "cache");
                Check("French: a folder named 'cache' on disk is still found by its name (data, never translated); only its label is French",
                    s.Done && c != null && c.Kind == Kind.Cache && s.Findings.Count == 1 && Kinds.Tag(Kind.Cache) == "cache" && Kinds.Tag(Kind.Temp) != "temp", c == null ? "-" : c.Kind + " " + Kinds.Tag(Kind.Temp));
            }
            finally { Lang.Set("en"); }
        }

        static void OurHauler()
        {
            string ours = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\hauler\app\Hauler.exe"));
            string fake = Path.Combine(T, "fake", "Hauler.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(fake));
            // a program called Hauler.exe that is not ours: a small Windows program (inside the hub there is no
            // Sizer.exe next to us, so the stranger must not be looked for there)
            string stranger = Path.Combine(Environment.SystemDirectory, "where.exe");
            if (!File.Exists(stranger)) stranger = Environment.ProcessPath;
            File.Copy(stranger, fake);
            Check("Hauler: only our own Hauler.exe is started (a stranger with that name is passed over)",
                (!File.Exists(ours) || MainWindow.IsOurHauler(ours)) && !MainWindow.IsOurHauler(fake) && MainWindow.FirstOurHauler(new[] { fake, ours }) == (File.Exists(ours) ? ours : null),
                ours + " " + File.Exists(ours));
        }

        // H
        static void ExtraFolders()
        {
            Check("several folders given: it says so", Entry.ExtraNote(new[] { @"C:\a", @"C:\b", @"C:\c" }).StartsWith("3 folders were given: showing the first") && Entry.ExtraNote(new[] { @"C:\a" }) == "",
                Entry.ExtraNote(new[] { @"C:\a", @"C:\b", @"C:\c" }));
        }

        // A1: a self-test folder that is a link is refused, even when it leads to a folder a test made
        static void TestFolderLink()
        {
            string real = Path.Combine(T, "marked");
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, TestFolder.Marker), "x");
            string link = Path.Combine(T, "link-to-marked");
            if (!Junction(link, real)) { Check("test folder: junction could be created", false); return; }
            string why = TestFolder.Claim(link);
            Check("test folder: a link (junction) is refused, even to a marked folder", why.Contains("link") && File.Exists(Path.Combine(real, TestFolder.Marker)), why);
            Directory.Delete(link, false);
        }

        static void Odd()
        {
            Write("a.bin", 10);
            Scanner s = Scan(Path.Combine(T, "root", "a.bin"));
            Check("odd: a file instead of a folder is refused", !s.Done && s.Error.Length > 0 && s.Root == null, s.Error);
            s = Scan(Path.Combine(T, "root", "nope"));
            Check("odd: a missing folder is refused", !s.Done && s.Error.Length > 0);
            s = Scan(Path.Combine(T, "root") + "\\");
            Check("odd: a trailing backslash is fine", s.Done && s.Root.TotalSize == 10 && s.Root.FullPath() == Path.Combine(T, "root"));
        }
    }

    // A test may wipe its work folder only if the folder is new or holds this marker, written by a test when it made the folder.
    internal static class TestFolder
    {
        public const string Marker = ".underscore-test";

        // "" = this folder may be used (and wiped) by a test; else why not. A folder that is not there yet is made and marked.
        public static string Claim(string dir)
        {
            try
            {
                FileAttributes a = (FileAttributes)(-1);
                try { a = File.GetAttributes(dir); } catch (FileNotFoundException) { } catch (DirectoryNotFoundException) { }
                if ((int)a != -1 && (a & FileAttributes.ReparsePoint) != 0) return "refused: " + dir + " is a link (junction): a test never works through a link. give a new folder";
                if (!Directory.Exists(dir) && !File.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, Marker), "made by a self-test of Sizer: the next test run may wipe this folder\r\n");
                    return "";
                }
                if (Owned(dir)) return "";
                return "refused: " + dir + " already exists and was not made by a test (no " + Marker + " file in it). give a new folder";
            }
            catch (Exception ex) { return "refused: cannot prepare " + dir + ": " + ex.Message; }
        }

        public static bool Owned(string dir)
        {
            try { return Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0 && File.Exists(Path.Combine(dir, Marker)); }
            catch { return false; }
        }
    }
}
