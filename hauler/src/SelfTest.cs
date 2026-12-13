using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Hauler
{
    // Hauler.exe --selftest <folderA> <folderB> <resultFile>
    // folderA and folderB should sit on two different drives. Both are wiped and reused: give throwaway folders.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;
        static string A, B;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        public static int Run(string[] args)
        {
            string outFile = args.Length > 3 ? args[3] : "selftest.txt";
            try
            {
                A = Path.GetFullPath(args[1]);
                B = Path.GetFullPath(args[2]);
                // the folders get wiped: only ones this test made itself (marker inside), or new ones
                string why = TestFolder.ClaimBoth(A, B);         // both looked at before either is made
                if (why.Length > 0)
                {
                    Check("test folders", false, why);
                    lines.Add("");
                    lines.Add("SELFTEST FAIL (refused to use the test folders)");
                    Entry.WriteNew(outFile, lines);
                    return 1;
                }
                lines.Add("folder A " + A + "  seek penalty: " + Show(Native.HasSeekPenalty(A)));
                lines.Add("folder B " + B + "  seek penalty: " + Show(Native.HasSeekPenalty(B)));
                lines.Add("same drive: " + Engine.SameVolume(A, B));
                lines.Add("settings and logs folder: " + AppPaths.Data);

                Step("copy a tree", CopyTree);
                Step("copy again: everything skipped", CopyAgainSkips);
                Step("replace, newer, keep both", Policies);
                Step("move to another drive", MoveAcross);
                Step("move on the same drive (instant)", MoveInstant);
                Step("move into an existing folder", MoveMerge);
                Step("move with a file in use", MoveLocked);
                Step("refused requests", Refusals);
                Step("stop in the middle", CancelMidway);
                Step("pause and resume", PauseResume);
                Step("pause inside one big file", PauseInsideFile);
                Step("pause measured: two big files and many small ones", PauseMeasured);
                Step("links are not followed", Junction);
                Step("single files", SingleFiles);
                Step("same file under another name", Aliases);
                Step("a link at the destination", AliasDeep);
                Step("two lines, one name", SameNameTwice);
                Step("temp name clash", TempClash);
                Step("check every byte", FullVerify);
                Step("leave names out", Exclude);
                Step("time left estimate", Eta);
                Step("command line", CommandLine);
                Step("a source that vanished", Vanished);
                Step("names ending in a dot or a space", DotNames);
                Step("a link given as a line", LinkLines);
                Step("a link into the source on the way", LinkIntoSource);
                Step("a failed copy leaves nothing", FailedCopyCleanUp);
                Step("keep both, many at once", KeepBothRace);
                Step("attributes put back", AttributesBack);
                Step("folder look carried over", FolderLook);
                Step("time left learns from real copies only", EtaSkips);
                Step("headless mode", HeadlessMode);
                Step("test switches and test folders", TestArgs);
                Step("round 3: pause before the start, folders ending in a space", RoundThree);
                Step("words in more than one language", Languages);
            }
            catch (Exception ex)
            {
                Check("self-test ran", false, ex.ToString());
            }
            lines.Add("");
            lines.Add(failed == 0 ? "SELFTEST PASS (" + passed + " checks)" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed)");
            Entry.WriteNew(outFile, lines);
            return failed == 0 ? 0 : 1;
        }

        static string Show(bool? v) { return v == null ? "unknown" : v.Value ? "yes (hard drive)" : "no (ssd)"; }

        static void Step(string name, Action body)
        {
            try { Wipe(A); Wipe(B); body(); }
            catch (Exception ex) { Check(name + " (crashed)", false, ex.GetType().Name + ": " + ex.Message); }
        }

        // ------------------------------------------------------------ helpers

        // Empties a test folder by hand: a link is removed as a link, never entered. The marker stays.
        // Long (\\?\) paths throughout: names like "x." must not be taken for "x".
        static void Wipe(string dir)
        {
            if (!TestFolder.Owned(dir)) throw new Exception("not a test folder of ours (no " + TestFolder.Marker + " in it): " + dir);
            Clear(Native.Long(dir), true);
        }

        static void Clear(string dir, bool top)
        {
            foreach (string d in Directory.GetDirectories(dir))
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(d, false); continue; }
                Clear(d, false);
                File.SetAttributes(d, FileAttributes.Normal);
                Directory.Delete(d, false);
            }
            foreach (string f in Directory.GetFiles(dir))
            {
                if (top && Path.GetFileName(f) == TestFolder.Marker) continue;
                // a link is removed as a link; its marks are never touched (that could reach the file it points to)
                if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0) File.SetAttributes(f, FileAttributes.Normal);
                File.Delete(f);
            }
        }

        static void Write(string path, int size, int seed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var data = new byte[size];
            new Random(seed).NextBytes(data);
            File.WriteAllBytes(path, data);
        }

        static string LongDir(string root)
        {
            string d = root;
            for (int i = 0; i < 6; i++) d = Path.Combine(d, "a-rather-long-folder-name-to-pass-the-260-characters-limit-" + i);
            return d;
        }

        // A small tree with the awkward cases: empty folder, empty file, accents, read-only, hidden, long path, sizes on
        // both sides of the "big" and "large" limits (the tests lower those limits to 1 MB and 4 MB).
        static string MakeTree(string root, string name, int many = 120)
        {
            string t = Path.Combine(root, name);
            Write(Path.Combine(t, "a.txt"), 1200, 1);
            Write(Path.Combine(t, "empty.bin"), 0, 2);
            Write(Path.Combine(t, "sub", "b.bin"), 300000, 3);
            Write(Path.Combine(t, "sub", "deep", "big.bin"), 2500000, 4);
            Write(Path.Combine(t, "sub", "deep", "large.bin"), 6500000, 5);
            Write(Path.Combine(t, "dossier été ñ 文件", "ünï cödé.txt"), 5000, 6);
            Write(Path.Combine(t, "ro", "readonly.txt"), 800, 7);
            File.SetAttributes(Path.Combine(t, "ro", "readonly.txt"), FileAttributes.ReadOnly);
            Write(Path.Combine(t, "hidden.txt"), 700, 8);
            File.SetAttributes(Path.Combine(t, "hidden.txt"), FileAttributes.Hidden);
            Directory.CreateDirectory(Path.Combine(t, "emptydir"));
            Write(Path.Combine(LongDir(t), "deep file.txt"), 3000, 9);
            for (int i = 0; i < many; i++) Write(Path.Combine(t, "many", "f" + i.ToString("0000") + ".dat"), 500 + i * 37, 100 + i);
            File.SetLastWriteTimeUtc(Path.Combine(t, "a.txt"), new DateTime(2020, 5, 17, 10, 30, 0, DateTimeKind.Utc));
            return t;
        }

        static Dictionary<string, string> Manifest(string root)
        {
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(Native.Long(root))) return m;
            root = Native.Long(root);
            using (var sha = SHA256.Create())
            {
                foreach (string f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    if (Path.GetFileName(f) == TestFolder.Marker) continue;
                    using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        m[f.Substring(root.Length).TrimStart('\\')] = s.Length + ":" + Convert.ToHexString(sha.ComputeHash(s));
                }
            }
            return m;
        }

        static bool SameSet(Dictionary<string, string> a, Dictionary<string, string> b, out string why)
        {
            foreach (var kv in a)
            {
                string v;
                if (!b.TryGetValue(kv.Key, out v)) { why = "missing " + kv.Key; return false; }
                if (v != kv.Value) { why = "different " + kv.Key; return false; }
            }
            foreach (var kv in b) if (!a.ContainsKey(kv.Key)) { why = "extra " + kv.Key; return false; }
            why = "";
            return true;
        }

        static HaulOptions Opt(ExistsPolicy p = ExistsPolicy.Skip)
        {
            return new HaulOptions { Exists = p, BigFile = 1 << 20, Unbuffered = 4 << 20 };
        }

        static Engine Go(HaulOptions o, params HaulItem[] items)
        {
            var e = new Engine();
            e.Run(items, o);
            return e;
        }

        static HaulItem Item(string src, string destFolder, HaulMode mode)
        {
            return new HaulItem { Source = src, DestFolder = destFolder, Mode = mode };
        }

        static int Parts(string root)
        {
            return Directory.Exists(root) ? Directory.EnumerateFiles(root, "*" + Engine.PartSuffix, SearchOption.AllDirectories).Count() : 0;
        }

        // ------------------------------------------------------------ tests

        static void CopyTree()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            var it = Item(src, Path.Combine(B, "out"), HaulMode.Copy);
            Engine e = Go(Opt(), it);
            string dst = Path.Combine(B, "out", "tree");
            string why;
            Check("copy: every file arrived identical", SameSet(before, Manifest(dst), out why), why);
            Check("copy: source untouched", SameSet(before, Manifest(src), out why), why);
            Check("copy: counters", e.Failed == 0 && e.Skipped == 0 && e.DoneFiles == before.Count && e.TotalFiles == before.Count && e.DoneBytes == e.TotalBytes,
                "done " + e.DoneFiles + "/" + e.TotalFiles + " failed " + e.Failed + " bytes " + e.DoneBytes + "/" + e.TotalBytes);
            Check("copy: item state done", it.State == "done" && it.DoneFiles == before.Count, it.State);
            Check("copy: empty folder created", Directory.Exists(Path.Combine(dst, "emptydir")));
            Check("copy: long path file", File.Exists(Path.Combine(LongDir(dst), "deep file.txt")));
            Check("copy: date kept", File.GetLastWriteTimeUtc(Path.Combine(dst, "a.txt")) == new DateTime(2020, 5, 17, 10, 30, 0, DateTimeKind.Utc));
            Check("copy: read-only and hidden kept", (File.GetAttributes(Path.Combine(dst, "ro", "readonly.txt")) & FileAttributes.ReadOnly) != 0
                                                    && (File.GetAttributes(Path.Combine(dst, "hidden.txt")) & FileAttributes.Hidden) != 0);
            Check("copy: no temp files left", Parts(B) == 0);
            long cls = 0; foreach (long n in e.ClsDoneFiles) cls += n;
            Check("copy: size classes add up", cls == before.Count && e.ClsDoneFiles[3] == 1 && e.ClsTotalFiles[3] == 1, "sum " + cls + " large " + e.ClsDoneFiles[3]);
        }

        static void CopyAgainSkips()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            Go(Opt(), Item(src, B, HaulMode.Copy));
            DateTime stamp = File.GetLastWriteTimeUtc(Path.Combine(B, "tree", "sub", "b.bin"));
            Engine e = Go(Opt(), Item(src, B, HaulMode.Copy));
            string why;
            Check("again: all skipped, none copied", e.Skipped == before.Count && e.DoneFiles == 0 && e.Failed == 0, "skipped " + e.Skipped + " done " + e.DoneFiles);
            Check("again: destination unchanged", SameSet(before, Manifest(Path.Combine(B, "tree")), out why) && File.GetLastWriteTimeUtc(Path.Combine(B, "tree", "sub", "b.bin")) == stamp, why);
            Check("again: progress still reaches the end", e.DoneBytes == e.TotalBytes);
        }

        static void Policies()
        {
            string src = MakeTree(A, "tree");
            Go(Opt(), Item(src, B, HaulMode.Copy));
            string dst = Path.Combine(B, "tree");

            // a different file sits at the destination, read-only, and OLDER than the source
            string dA = Path.Combine(dst, "a.txt"), dBig = Path.Combine(dst, "sub", "deep", "big.bin");
            File.WriteAllText(dA, "something else");
            File.SetLastWriteTimeUtc(dA, new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetAttributes(dA, FileAttributes.ReadOnly);
            File.WriteAllText(dBig, "short");
            File.SetLastWriteTimeUtc(dBig, DateTime.UtcNow.AddDays(2));       // NEWER than the source

            Engine e = Go(Opt(ExistsPolicy.Skip), Item(src, B, HaulMode.Copy));
            Check("skip: different files left alone", File.ReadAllText(dA) == "something else" && File.ReadAllText(dBig) == "short" && e.DoneFiles == 0, "done " + e.DoneFiles);

            e = Go(Opt(ExistsPolicy.Newer), Item(src, B, HaulMode.Copy));
            Check("newer: older one replaced, newer one kept", new FileInfo(dA).Length == 1200 && File.ReadAllText(dBig) == "short" && e.DoneFiles == 1, "done " + e.DoneFiles);

            File.SetAttributes(dA, FileAttributes.Normal);
            File.WriteAllText(dA, "something else again");
            e = Go(Opt(ExistsPolicy.KeepBoth), Item(src, B, HaulMode.Copy));
            Check("keep both: second copy added next to it", File.ReadAllText(dA) == "something else again" && new FileInfo(Path.Combine(dst, "a (2).txt")).Length == 1200
                                                          && new FileInfo(Path.Combine(dst, "sub", "deep", "big (2).bin")).Length == 2500000 && e.DoneFiles == 2, "done " + e.DoneFiles);

            e = Go(Opt(ExistsPolicy.Replace), Item(src, B, HaulMode.Copy));
            string why;
            var want = Manifest(src);
            var got = Manifest(dst);
            got.Remove("a (2).txt"); got.Remove(@"sub\deep\big (2).bin");
            Check("replace: destination equals the source again", SameSet(want, got, out why) && e.DoneFiles == 2 && e.Failed == 0, why + " done " + e.DoneFiles);
            Check("replace: no temp files left", Parts(B) == 0);
        }

        static void MoveAcross()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            var it = Item(src, B, HaulMode.Move);
            Engine e = Go(Opt(), it);
            string why;
            Check("move: every file arrived identical", SameSet(before, Manifest(Path.Combine(B, "tree")), out why), why);
            Check("move: source folder is gone", !Directory.Exists(src));
            Check("move: counters", e.Failed == 0 && (e.DoneFiles == before.Count || it.Note.Contains("instantly")) && it.State == "done", "done " + e.DoneFiles + " failed " + e.Failed + " " + it.State);
            Check("move: nothing else in A was touched", Directory.Exists(A) && !Directory.EnumerateFileSystemEntries(A).Any(x => Path.GetFileName(x) != TestFolder.Marker));
        }

        static void MoveInstant()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            string dest = Path.Combine(A, "elsewhere", "deeper");
            var it = Item(src, dest, HaulMode.Move);
            Engine e = Go(Opt(), it);
            string why;
            Check("instant move: arrived identical", SameSet(before, Manifest(Path.Combine(dest, "tree")), out why), why);
            Check("instant move: source gone, marked instant", !Directory.Exists(src) && it.Note.Contains("instantly") && it.State == "done" && e.Failed == 0, it.State + " / " + it.Note);
        }

        static void MoveMerge()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            string dest = Path.Combine(A, "dest");
            string dst = Path.Combine(dest, "tree");
            // the destination already has: the very same a.txt, and a DIFFERENT sub\b.bin
            Directory.CreateDirectory(Path.Combine(dst, "sub"));
            File.Copy(Path.Combine(src, "a.txt"), Path.Combine(dst, "a.txt"));
            File.WriteAllText(Path.Combine(dst, "sub", "b.bin"), "mine, do not overwrite");
            var it = Item(src, dest, HaulMode.Move);
            Engine e = Go(Opt(ExistsPolicy.Skip), it);
            var got = Manifest(dst);
            bool rest = true;
            foreach (var kv in before) if (kv.Key != @"sub\b.bin" && (!got.ContainsKey(kv.Key) || got[kv.Key] != kv.Value)) rest = false;
            Check("merge: everything else moved over", rest);
            Check("merge: identical file -> original removed", !File.Exists(Path.Combine(src, "a.txt")));
            Check("merge: different file -> original KEPT, destination untouched",
                File.Exists(Path.Combine(src, "sub", "b.bin")) && new FileInfo(Path.Combine(src, "sub", "b.bin")).Length == 300000
                && File.ReadAllText(Path.Combine(dst, "sub", "b.bin")) == "mine, do not overwrite");
            Check("merge: only the kept file is left at the source", Manifest(src).Count == 1 && e.Skipped == 2 && e.Failed == 0, "left " + Manifest(src).Count + " skipped " + e.Skipped);
        }

        static void MoveLocked()
        {
            string src = MakeTree(A, "tree");
            var before = Manifest(src);
            string held = Path.Combine(src, "sub", "b.bin");
            HaulItem it = Item(src, B, HaulMode.Move);
            Engine e;
            using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                e = Go(Opt(), it);
            var got = Manifest(Path.Combine(B, "tree"));
            Check("in use: that file stays at the source, intact", File.Exists(held) && new FileInfo(held).Length == 300000 && !got.ContainsKey(@"sub\b.bin"));
            Check("in use: everything else moved", got.Count == before.Count - 1 && Manifest(src).Count == 1, "moved " + got.Count + " left " + Manifest(src).Count);
            Check("in use: reported as a problem", e.Failed == 1 && it.State == "problems" && e.Problems.Any(p => p.Contains("b.bin")), "failed " + e.Failed + " " + it.State);
            Check("in use: no temp files left", Parts(B) == 0);
        }

        static void Refusals()
        {
            string src = MakeTree(A, "tree", 5);
            var before = Manifest(src);
            var inside = Item(src, Path.Combine(src, "sub"), HaulMode.Move);
            var same = Item(src, A, HaulMode.Move);
            var missing = Item(Path.Combine(A, "nope"), B, HaulMode.Copy);
            var onto = Item(src, Path.Combine(src, "a.txt"), HaulMode.Copy);
            Engine e = Go(Opt(), inside, same, missing, onto);
            string why;
            Check("refused: into itself, same place, missing, onto a file", inside.State == "failed" && same.State == "failed" && missing.State == "failed" && onto.State == "failed",
                inside.State + " " + same.State + " " + missing.State + " " + onto.State);
            Check("refused: nothing changed", SameSet(before, Manifest(src), out why) && e.DoneFiles == 0, why);
        }

        static void CancelMidway()
        {
            string src = Path.Combine(A, "lots");
            for (int i = 0; i < 2500; i++) Write(Path.Combine(src, "d" + (i % 25), "f" + i + ".dat"), 2000 + (i % 7) * 900, i);
            Write(Path.Combine(src, "zz-large-1.bin"), 30 << 20, 7001);
            Write(Path.Combine(src, "zz-large-2.bin"), 30 << 20, 7002);
            var before = Manifest(src);
            var it = Item(src, B, HaulMode.Move);
            var e = new Engine();
            Task run = Task.Run(() => e.Run(new[] { it }, Opt()));
            var sw = Stopwatch.StartNew();
            while (e.DoneFiles < 300 && sw.ElapsedMilliseconds < 20000) Thread.Sleep(1);
            e.Cancel();
            bool ended = run.Wait(30000);
            var left = Manifest(src);
            var arrived = Manifest(Path.Combine(B, "lots"));
            bool none_lost = true, intact = true;
            foreach (var kv in before)
            {
                string l, a;
                bool inSrc = left.TryGetValue(kv.Key, out l), inDst = arrived.TryGetValue(kv.Key, out a);
                if (!inSrc && !inDst) none_lost = false;
                if ((inSrc && l != kv.Value) || (inDst && a != kv.Value)) intact = false;
            }
            Check("stop: the run ended", ended && !e.Running);
            Check("stop: it really stopped early", arrived.Count < before.Count && it.State == "cancelled", arrived.Count + " of " + before.Count + " " + it.State);
            Check("stop: no file lost", none_lost);
            Check("stop: no half-written file anywhere", intact && Parts(B) == 0, "parts " + Parts(B));
        }

        // pause in the middle of ONE big file: it must stop inside the file within about a second, and carry on
        // with that same file (checked as before). The app's own size limits, not the test ones.
        public static string PauseDelay = "";
        static void PauseInsideFile()
        {
            string src = Path.Combine(A, "one-big");
            Directory.CreateDirectory(src);
            string f = Path.Combine(src, "huge.bin");
            var buf = new byte[8 << 20];
            new Random(77).NextBytes(buf);
            using (var fs = new FileStream(f, FileMode.CreateNew)) for (int i = 0; i < 96; i++) { buf[0] = (byte)i; fs.Write(buf, 0, buf.Length); }     // 768 MB
            long size = new FileInfo(f).Length;
            var e = new Engine();
            var it = Item(f, B, HaulMode.Move);
            var o = new HaulOptions { Exists = ExistsPolicy.Skip, FullVerify = true };
            Task run = Task.Run(() => e.Run(new[] { it }, o));
            var sw = Stopwatch.StartNew();
            while (Interlocked.Read(ref e.DoneBytes) < size / 4 && !run.IsCompleted && sw.ElapsedMilliseconds < 60000) Thread.Sleep(1);
            long atPress = Interlocked.Read(ref e.DoneBytes);
            var press = Stopwatch.StartNew();
            e.Pause();
            // the delay: until the bytes stop growing (looked at every 10 ms, "stopped" = no growth for 300 ms)
            long last = atPress; long stillSince = 0; double stoppedAt = -1;
            while (press.ElapsedMilliseconds < 5000)
            {
                Thread.Sleep(10);
                long now = Interlocked.Read(ref e.DoneBytes);
                if (now != last) { last = now; stillSince = press.ElapsedMilliseconds; }
                else if (press.ElapsedMilliseconds - stillSince >= 300) { stoppedAt = stillSince; break; }
            }
            long held = Interlocked.Read(ref e.DoneBytes);
            Thread.Sleep(800);
            bool holds = Interlocked.Read(ref e.DoneBytes) == held && !run.IsCompleted && File.Exists(f) && !File.Exists(Path.Combine(B, "huge.bin"));
            PauseDelay = stoppedAt < 0 ? "did not stop" : stoppedAt.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms, "
                         + ((held - atPress) >> 20) + " MB after the press, at " + (held >> 20) + " of " + (size >> 20) + " MB";
            Check("pause inside a big file: stops within a second, in the middle of it", stoppedAt >= 0 && stoppedAt <= 1000 && held < size && holds, PauseDelay);
            e.Resume();
            run.Wait(120000);
            Check("pause inside a big file: carries on with that same file, checked as before", it.State == "done" && e.Failed == 0 && !File.Exists(f)
                && new FileInfo(Path.Combine(B, "huge.bin")).Length == size && Parts(B) == 0, it.State + " / " + it.Note);
            lines.Add("INFO  pause delay: " + PauseDelay);
        }

        // The round-two tester saw pause late on the invisible desktop. Settled inside the program: from the moment the
        // pause handler runs to the last byte this program writes (Windows' own write counter of the process), on two
        // big files and many small ones, with the app's defaults and with the tester's options (check every copy, easy on
        // the PC, 1 file at once). Limits: 0.3 s and 64 MB.
        public static readonly List<string> PauseInfo = new List<string>();
        static void PauseMeasured()
        {
            string src = Path.Combine(A, "pausemix");
            Directory.CreateDirectory(src);
            var buf = new byte[8 << 20];
            new Random(5).NextBytes(buf);
            foreach (string big in new[] { "big1.bin", "big2.bin" })
                using (var fs = new FileStream(Path.Combine(src, big), FileMode.CreateNew))
                    for (int i = 0; i < 48; i++) { buf[1] = (byte)i; buf[2] = (byte)big[3]; fs.Write(buf, 0, buf.Length); }     // 384 MB each
            var small = new byte[32 << 10];
            for (int i = 0; i < 1500; i++) { string d = Path.Combine(src, "s" + (i % 10)); Directory.CreateDirectory(d); small[0] = (byte)i; small[1] = (byte)(i >> 8); File.WriteAllBytes(Path.Combine(d, "f" + i + ".dat"), small); }
            var before = Manifest(src);
            long total = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

            var setups = new[]
            {
                new { Name = "defaults", Opt = new HaulOptions { Exists = ExistsPolicy.Skip }, At = 45 },
                new { Name = "check every copy + easy on the PC + 1 file at once", Opt = new HaulOptions { Exists = ExistsPolicy.Skip, FullVerify = true, Gentle = true, Threads = 1 }, At = 22 },
            };
            int n = 0;
            foreach (var s in setups)
            {
                string dest = Path.Combine(B, "pm" + (n++));
                var e = new Engine();
                var it = Item(src, dest, HaulMode.Copy);
                Task run = Task.Run(() => e.Run(new[] { it }, s.Opt));
                var sw = Stopwatch.StartNew();
                while (Interlocked.Read(ref e.DoneBytes) < total * s.At / 100 && !run.IsCompleted && sw.ElapsedMilliseconds < 120000) Thread.Sleep(1);
                long w0 = Native.BytesWritten();
                var press = Stopwatch.StartNew();
                e.Pause();                                   // the pause handler runs here
                long last = w0; double lastChange = 0;
                while (press.ElapsedMilliseconds < 6000)
                {
                    Thread.Sleep(2);
                    long now = Native.BytesWritten();
                    if (now != last) { last = now; lastChange = press.Elapsed.TotalMilliseconds; }
                    else if (press.Elapsed.TotalMilliseconds - lastChange >= 600) break;
                }
                long after = last - w0;
                bool mid = !run.IsCompleted;
                string info = s.Name + ": last byte written " + lastChange.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms after the pause, "
                              + (after >> 10) + " KB after it, at " + (Interlocked.Read(ref e.DoneBytes) >> 20) + " of " + (total >> 20) + " MB";
                PauseInfo.Add(info);
                Check("pause, " + s.Name + ": the writing stops within 0.3 s and 64 MB", mid && lastChange <= 300 && after <= (64L << 20), info);
                e.Resume();
                run.Wait(300000);
                string why;
                bool same = SameSet(before, Manifest(Path.Combine(dest, "pausemix")), out why);
                Check("pause, " + s.Name + ": carries on to a complete, identical copy", it.State == "done" && e.Failed == 0 && same, it.State + " " + why);
            }
            foreach (string p in PauseInfo) lines.Add("INFO  " + p);
        }

        static void PauseResume()
        {
            string src = Path.Combine(A, "lots");
            for (int i = 0; i < 3000; i++) Write(Path.Combine(src, "d" + (i % 20), "f" + i + ".dat"), 3000, i);
            Write(Path.Combine(src, "large.bin"), 24 << 20, 9001);
            var before = Manifest(src);
            var e = new Engine();
            Task run = Task.Run(() => e.Run(new[] { Item(src, B, HaulMode.Copy) }, Opt()));
            var sw = Stopwatch.StartNew();
            while (e.DoneFiles < 200 && sw.ElapsedMilliseconds < 20000) Thread.Sleep(1);
            e.Pause();
            Thread.Sleep(700);
            int f1 = e.DoneFiles; long b1 = Interlocked.Read(ref e.DoneBytes); double t1 = e.ActiveSeconds;
            Thread.Sleep(900);
            int f2 = e.DoneFiles; long b2 = Interlocked.Read(ref e.DoneBytes); double t2 = e.ActiveSeconds;
            bool stillRunning = e.Running;
            e.Resume();
            bool ended = run.Wait(60000);
            string why;
            Check("pause: nothing moves while paused", f1 == f2 && b1 == b2 && stillRunning && f1 < before.Count, f1 + " -> " + f2 + " of " + before.Count);
            Check("pause: the work clock stops too", Math.Abs(t2 - t1) < 0.01);
            Check("pause: resume finishes everything", ended && SameSet(before, Manifest(Path.Combine(B, "lots")), out why) && e.Failed == 0);
        }

        static void Junction()
        {
            string src = MakeTree(A, "tree", 5);
            string outside = Path.Combine(A, "outside");
            Write(Path.Combine(outside, "precious.txt"), 4000, 42);
            string link = Path.Combine(src, "link-to-outside");
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { CreateNoWindow = true, UseShellExecute = false });
            p.WaitForExit();
            if (!Directory.Exists(link)) { Check("link: junction could be created", false); return; }
            var it = Item(src, B, HaulMode.Move);
            Engine e = Go(Opt(), it);
            Check("link: not followed, nothing behind it copied", !Directory.Exists(Path.Combine(B, "tree", "link-to-outside")) && e.Links == 1, "links " + e.Links);
            Check("link: what it points to is untouched", File.Exists(Path.Combine(outside, "precious.txt")) && new FileInfo(Path.Combine(outside, "precious.txt")).Length == 4000);
            Check("link: left in place at the source", Directory.Exists(link) && Manifest(src).Count == 0);
            Directory.Delete(link, false);
        }

        static void SingleFiles()
        {
            string f1 = Path.Combine(A, "one.bin"), f2 = Path.Combine(A, "two.bin"), f3 = Path.Combine(A, "three.txt");
            Write(f1, 2200000, 1); Write(f2, 7000000, 2); Write(f3, 900, 3);
            File.SetAttributes(f3, FileAttributes.ReadOnly);
            string h1 = Manifest(A)["one.bin"], h2 = Manifest(A)["two.bin"], h3 = Manifest(A)["three.txt"];
            Engine e = Go(Opt(), Item(f1, Path.Combine(B, "x"), HaulMode.Copy), Item(f2, Path.Combine(B, "y"), HaulMode.Move), Item(f3, Path.Combine(B, "y"), HaulMode.Move));
            var got = Manifest(B);
            Check("files: copied one is at both places", File.Exists(f1) && got.ContainsKey(@"x\one.bin") && got[@"x\one.bin"] == h1);
            Check("files: moved ones arrived and left (read-only too)", !File.Exists(f2) && !File.Exists(f3) && got[@"y\two.bin"] == h2 && got[@"y\three.txt"] == h3 && e.Failed == 0, "failed " + e.Failed);
        }

        static bool MakeJunction(string link, string target)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false });
            p.WaitForExit();
            return Directory.Exists(link);
        }

        // The destination is the source itself, reached by another road. A move must refuse: "moving" a file onto
        // itself and then deleting the "original" would delete the only copy.
        static void Aliases()
        {
            string src = MakeTree(A, "tree", 5);
            var before = Manifest(src);
            string alias = Path.Combine(A, "alias-home");
            if (!MakeJunction(alias, A)) { Check("alias: junction could be created", false); return; }
            var viaLink = Item(src, alias, HaulMode.Move);                                         // alias\tree IS the source
            var viaPrefix = Item(@"\\?\" + src, A, HaulMode.Move);                                 // same folder, odd spelling
            var intoSelf = Item(src, Path.Combine(alias, "tree", "sub", "new"), HaulMode.Move);    // inside the source, through the link
            var oneFile = Item(Path.Combine(src, "a.txt"), Path.Combine(alias, "tree"), HaulMode.Move);
            Engine e = Go(Opt(ExistsPolicy.Replace), viaLink, viaPrefix, intoSelf, oneFile);
            string why;
            Check("alias: all four refused", viaLink.State == "failed" && viaPrefix.State == "failed" && intoSelf.State == "failed" && oneFile.State == "failed",
                viaLink.State + " " + viaPrefix.State + " " + intoSelf.State + " " + oneFile.State);
            Check("alias: nothing lost, nothing created", SameSet(before, Manifest(src), out why) && !Directory.Exists(Path.Combine(src, "sub", "new")), why);
            Directory.Delete(alias, false);
        }

        // Deeper: the destination folder is a real one, but one of its sub-folders is a link back into the source.
        // The request itself looks fine; the files under that sub-folder are their own destination.
        static void AliasDeep()
        {
            string src = MakeTree(A, "tree", 5);
            var before = Manifest(src);
            string dest = Path.Combine(B, "dest");                 // on the other drive: the copy path, with its "already there" check
            Directory.CreateDirectory(Path.Combine(dest, "tree"));
            string link = Path.Combine(dest, "tree", "sub");
            if (!MakeJunction(link, Path.Combine(src, "sub"))) { Check("alias deep: junction could be created", false); return; }
            var it = Item(src, dest, HaulMode.Move);
            Engine e = Go(Opt(ExistsPolicy.Replace), it);
            var left = Manifest(src);
            bool kept = true;
            foreach (var kv in before) if (kv.Key.StartsWith(@"sub\", StringComparison.OrdinalIgnoreCase) && (!left.ContainsKey(kv.Key) || left[kv.Key] != kv.Value)) kept = false;
            Check("alias deep: files that are their own destination are NOT deleted", kept && e.Failed == 0 && (e.Skipped >= 3 || Engine.SameVolume(A, B)), "skipped " + e.Skipped + " failed " + e.Failed);
            Check("alias deep: the other files moved", File.Exists(Path.Combine(dest, "tree", "a.txt")) && !File.Exists(Path.Combine(src, "a.txt")));
            Directory.Delete(link, false);
        }

        // Two lines that put a file (or a folder) with the same name in the same place, with "replace" on: the
        // second must not wipe out the first, which this same run just moved there.
        static void SameNameTwice()
        {
            var stamp = new DateTime(2024, 3, 3, 12, 0, 0, DateTimeKind.Utc);
            string x1 = Path.Combine(A, "one", "x.txt"), x2 = Path.Combine(A, "two", "x.txt");
            Write(x1, 1000, 1); Write(x2, 1000, 2);
            File.SetLastWriteTimeUtc(x1, stamp); File.SetLastWriteTimeUtc(x2, stamp);              // same size, same date, other content
            string p1 = Path.Combine(A, "p1", "Photos"), p2 = Path.Combine(A, "p2", "Photos");
            Write(Path.Combine(p1, "img.dat"), 3000000, 3); Write(Path.Combine(p2, "img.dat"), 3000000, 4);
            Write(Path.Combine(p1, "only1.dat"), 500, 5); Write(Path.Combine(p2, "only2.dat"), 500, 6);
            var all = Manifest(A);
            Engine e = Go(Opt(ExistsPolicy.Replace), Item(x1, B, HaulMode.Move), Item(x2, B, HaulMode.Move), Item(p1, B, HaulMode.Move), Item(p2, B, HaulMode.Move));
            var got = Manifest(B);
            var have = new HashSet<string>(got.Values);
            bool everything = all.Values.All(v => have.Contains(v));
            Check("same name twice: every file survives (kept side by side)", everything && got.Count == all.Count && e.Failed == 0, "have " + got.Count + " of " + all.Count + " failed " + e.Failed);
            Check("same name twice: the second copies got a (2) name", got.ContainsKey("x (2).txt") && got.ContainsKey(@"Photos\img (2).dat") && got.ContainsKey(@"Photos\only1.dat") && got.ContainsKey(@"Photos\only2.dat"));
            Check("same name twice: sources are gone", Manifest(A).Count == 0);
        }

        // A source folder that itself holds a "*.hauler-part" file next to the big file it is named after.
        static void TempClash()
        {
            string src = Path.Combine(A, "t");
            Write(Path.Combine(src, "big.bin"), 2500000, 1);
            Write(Path.Combine(src, "big.bin" + Engine.PartSuffix), 3000, 2);
            var before = Manifest(src);
            Engine e = Go(Opt(), Item(src, B, HaulMode.Move));
            string why;
            Check("temp clash: both files arrive intact", SameSet(before, Manifest(Path.Combine(B, "t")), out why) && e.Failed == 0, why);
        }

        static void FullVerify()
        {
            string src = MakeTree(A, "tree", 30);
            var before = Manifest(src);
            HaulOptions o = Opt(); o.FullVerify = true;
            Engine e = Go(o, Item(src, B, HaulMode.Move));
            string why;
            Check("check every byte: move still complete", SameSet(before, Manifest(Path.Combine(B, "tree")), out why) && !Directory.Exists(src) && e.Failed == 0, why);
        }

        static void Exclude()
        {
            string src = MakeTree(A, "tree", 20);
            var before = Manifest(src);
            HaulOptions o = Opt(); o.Exclude = new[] { "*.bin", "many" };
            Engine e = Go(o, Item(src, B, HaulMode.Move));
            var got = Manifest(Path.Combine(B, "tree"));
            var left = Manifest(src);
            bool ok = true;
            foreach (var kv in before)
            {
                bool excluded = kv.Key.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith(@"many\", StringComparison.OrdinalIgnoreCase);
                if (excluded != left.ContainsKey(kv.Key) || excluded == got.ContainsKey(kv.Key)) ok = false;
            }
            Check("leave out: excluded names stay at the source, the rest moves", ok && e.ExcludedCount > 0 && e.Failed == 0, "excluded " + e.ExcludedCount);
        }

        static void CommandLine()
        {
            HaulMode? mode;
            var jobs = MainWindow.ParseCommandLine(new[] { "--move", "--to", @"G:\x", @"F:\a", @"F:\b b", "--to", @"G:\y", @"F:\c", "--junk", @"F:\d" }, out mode);
            Check("command line: --move, and --to holds for the paths after it", mode == HaulMode.Move && jobs.Count == 4
                && jobs[0][0] == @"F:\a" && jobs[0][1] == @"G:\x" && jobs[1][0] == @"F:\b b" && jobs[1][1] == @"G:\x"
                && jobs[2][1] == @"G:\y" && jobs[3][0] == @"F:\d" && jobs[3][1] == @"G:\y");
            jobs = MainWindow.ParseCommandLine(new[] { @"F:\a", @"F:\b" }, out mode);
            Check("command line: plain paths, no mode, no destination", mode == null && jobs.Count == 2 && jobs[0][1] == null && jobs[1][0] == @"F:\b");
        }

        static void Eta()
        {
            string src = Path.Combine(A, "mix");
            for (int i = 0; i < 1500; i++) Write(Path.Combine(src, "small", "f" + i + ".dat"), 4000, i);
            for (int i = 0; i < 6; i++) Write(Path.Combine(src, "big", "b" + i + ".bin"), 12 << 20, 500 + i);
            var e = new Engine();
            var eta = new EtaModel();
            Task run = Task.Run(() => e.Run(new[] { Item(src, B, HaulMode.Copy) }, Opt()));
            bool sane = true; int samples = 0;
            while (!run.Wait(40))
            {
                if (!e.Running) continue;
                eta.Update(e);
                samples++;
                if (double.IsNaN(eta.Seconds) || double.IsInfinity(eta.Seconds) || eta.Seconds < 0 || eta.Seconds > 3600) sane = false;
            }
            eta.Update(e);
            Check("time left: sane while running, zero at the end", sane && eta.Raw < 0.001 && e.Failed == 0, "samples " + samples + " raw " + eta.Raw);
        }

        // ------------------------------------------------------------ after the review (2026-12-11)

        static void WriteLong(string path, int size, int seed)
        {
            Directory.CreateDirectory(Native.Long(Path.GetDirectoryName(path)));
            var data = new byte[size];
            new Random(seed).NextBytes(data);
            File.WriteAllBytes(Native.Long(path), data);
        }

        // one line moves folder "box" (same drive: a rename), another line holds a file inside it: that file is gone
        // when its turn comes. The run must go on and report it on that line.
        static void Vanished()
        {
            string dir = Path.Combine(A, "box");
            Write(Path.Combine(dir, "f.txt"), 500, 1); Write(Path.Combine(dir, "g.txt"), 600, 2);
            var whole = Item(dir, Path.Combine(A, "moved"), HaulMode.Move);
            var one = Item(Path.Combine(dir, "f.txt"), B, HaulMode.Move);
            Engine e = Go(Opt(), whole, one);
            Check("vanished: the run ends, that line is a problem, the file is safe in the moved folder",
                !e.Running && whole.State == "done" && one.State == "problems" && File.Exists(Path.Combine(A, "moved", "box", "f.txt")) && e.Problems.Any(p => p.Contains("f.txt")),
                whole.State + " / " + one.State);
        }

        // "x." next to "x": Windows trims the dot in plain paths. Neither may be taken for the other.
        static void DotNames()
        {
            string src = Path.Combine(A, "dots");
            WriteLong(Path.Combine(src, "x"), 1000, 1);
            WriteLong(Path.Combine(src, "x."), 2000, 2);
            WriteLong(Path.Combine(src, "y "), 3000, 3);
            WriteLong(Path.Combine(src, "d", "in.txt"), 400, 4);
            WriteLong(Path.Combine(src, "d.", "in.txt"), 500, 5);
            var before = Manifest(src);
            Engine e = Go(Opt(), Item(src, Path.Combine(B, "c"), HaulMode.Copy));
            string why;
            Check("dot names: a copy keeps x and x. apart", SameSet(before, Manifest(Path.Combine(B, "c", "dots")), out why) && e.Failed == 0 && before.Count == 5, why + " failed " + e.Failed);
            e = Go(Opt(), Item(src, Path.Combine(B, "m"), HaulMode.Move));
            Check("dot names: a move takes each one to its own place and empties the source",
                SameSet(before, Manifest(Path.Combine(B, "m", "dots")), out why) && !Directory.Exists(Native.Long(src)) && e.Failed == 0, why + " failed " + e.Failed);
            var odd = Item(Path.Combine(B, "c", "dots", "x."), A, HaulMode.Copy);
            Go(Opt(), odd);
            Check("dot names: such a name given as a line is refused, not mixed up", odd.State == "failed" && odd.Note.Contains("dot") && !File.Exists(Path.Combine(A, "x")), odd.Note);
        }

        static void LinkLines()
        {
            string target = Path.Combine(A, "real");
            Write(Path.Combine(target, "keep.txt"), 900, 3);
            string j = Path.Combine(A, "jlink");
            if (!MakeJunction(j, target)) { Check("link line: junction could be created", false); return; }
            var it = Item(j, B, HaulMode.Move);
            Go(Opt(), it);
            Check("link line: refused as a link, what it points to untouched", it.State == "failed" && it.Note.Contains("link")
                && File.Exists(Path.Combine(target, "keep.txt")) && !Directory.Exists(Path.Combine(B, "jlink")), it.Note);
            Directory.Delete(j, false);

            string tree = Path.Combine(A, "withlink");
            Write(Path.Combine(tree, "a.txt"), 700, 4);
            string fl = Path.Combine(tree, "l.txt");
            try { File.CreateSymbolicLink(fl, Path.Combine(target, "keep.txt")); }
            catch (Exception ex) { lines.Add("SKIP  link: a file symlink cannot be made here (" + ex.Message + ")"); return; }
            Engine e = Go(Opt(), Item(tree, B, HaulMode.Move));
            Check("link file: skipped as a link, left in place, its target untouched", e.Links == 1 && !File.Exists(Path.Combine(B, "withlink", "l.txt"))
                && new FileInfo(fl).LinkTarget != null && new FileInfo(Path.Combine(target, "keep.txt")).Length == 900 && File.Exists(Path.Combine(B, "withlink", "a.txt")), "links " + e.Links);
            File.Delete(fl);
        }

        // the destination is reached through a junction that leads INTO the source: the copy would feed on itself
        static void LinkIntoSource()
        {
            string src = MakeTree(A, "tree", 5);
            var before = Manifest(src);
            string j = Path.Combine(B, "into-sub");
            if (!MakeJunction(j, Path.Combine(src, "sub"))) { Check("link into source: junction could be created", false); return; }
            var a1 = Item(src, j, HaulMode.Copy);
            var a2 = Item(src, Path.Combine(j, "deeper", "new"), HaulMode.Copy);
            Go(Opt(), a1, a2);
            string why;
            Check("link into source: both refused, nothing created", a1.State == "failed" && a2.State == "failed" && a1.Note.Contains("inside") && a2.Note.Contains("inside")
                && SameSet(before, Manifest(src), out why) && !Directory.Exists(Path.Combine(src, "sub", "deeper")), a1.Note + " / " + a2.Note);
            Directory.Delete(j, false);
        }

        // the step after a copy fails: the copy this run made is removed again, a file that was there before is not
        static void FailedCopyCleanUp()
        {
            string src = Path.Combine(A, "fc");
            Write(Path.Combine(src, "a.txt"), 1500, 1);
            Write(Path.Combine(src, "big.bin"), 2500000, 2);
            Write(Path.Combine(src, "ok.txt"), 700, 3);
            var before = Manifest(src);
            string dest = Path.Combine(B, "fcdest");
            Directory.CreateDirectory(Path.Combine(dest, "fc"));
            File.WriteAllText(Path.Combine(dest, "fc", "ok.txt"), "there before");
            var e = new Engine { FailAfterCopy = s => true };
            e.Run(new[] { Item(src, dest, HaulMode.Copy) }, Opt(ExistsPolicy.KeepBoth));
            var left = Directory.GetFiles(Path.Combine(dest, "fc")).Select(Path.GetFileName).ToList();
            string why;
            Check("failed copy: the copies are removed again, the file that was there stays", left.Count == 1 && left[0] == "ok.txt"
                && File.ReadAllText(Path.Combine(dest, "fc", "ok.txt")) == "there before" && e.Failed == 3 && Parts(B) == 0, string.Join(",", left) + " failed " + e.Failed);
            Check("failed copy: the source is untouched", SameSet(before, Manifest(src), out why), why);
        }

        // two lines put files with the same names into one folder that already has them, "keep both", many workers
        static void KeepBothRace()
        {
            string d = Path.Combine(B, "kb", "X");
            Directory.CreateDirectory(d);
            for (int i = 0; i < 150; i++) File.WriteAllText(Path.Combine(d, "f" + i + ".dat"), "old");
            for (int i = 0; i < 150; i++) { Write(Path.Combine(A, "p1", "X", "f" + i + ".dat"), 3000, i); Write(Path.Combine(A, "p2", "X", "f" + i + ".dat"), 3000, 1000 + i); }
            var want = new HashSet<string>(Manifest(Path.Combine(A, "p1", "X")).Values.Concat(Manifest(Path.Combine(A, "p2", "X")).Values));
            HaulOptions o = Opt(ExistsPolicy.KeepBoth); o.Threads = 16;
            Engine e = Go(o, Item(Path.Combine(A, "p1", "X"), Path.Combine(B, "kb"), HaulMode.Copy), Item(Path.Combine(A, "p2", "X"), Path.Combine(B, "kb"), HaulMode.Copy));
            var got = Manifest(d);
            var have = new HashSet<string>(got.Values);
            Check("keep both: every file arrives under a free name, none fails", e.Failed == 0 && got.Count == 450 && want.All(v => have.Contains(v)), "files " + got.Count + " failed " + e.Failed);
        }

        // a read-only original that cannot be removed (held open) keeps its read-only mark
        static void AttributesBack()
        {
            string held = Path.Combine(A, "ro", "held.txt");
            Write(held, 900, 1);
            File.SetAttributes(held, FileAttributes.ReadOnly);
            HaulItem it = Item(Path.Combine(A, "ro"), B, HaulMode.Move);
            Engine e;
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
                e = Go(Opt(), it);
            Check("attributes: not removed, and still read-only", File.Exists(held) && (File.GetAttributes(held) & FileAttributes.ReadOnly) != 0 && e.Failed == 1,
                File.GetAttributes(held) + " failed " + e.Failed);
        }

        static void FolderLook()
        {
            string src = Path.Combine(A, "look"), inner = Path.Combine(src, "inner");
            Write(Path.Combine(inner, "f.txt"), 600, 1);
            var tIn = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            var tTop = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Directory.SetLastWriteTimeUtc(inner, tIn);
            Directory.SetLastWriteTimeUtc(src, tTop);
            File.SetAttributes(inner, FileAttributes.Hidden | FileAttributes.ReadOnly);
            foreach (HaulMode mode in new[] { HaulMode.Copy, HaulMode.Move })
            {
                string to = Path.Combine(B, mode == HaulMode.Copy ? "lk" : "lk2");
                Engine e = Go(Opt(), Item(src, to, mode));
                string d = Path.Combine(to, "look"), di = Path.Combine(d, "inner");
                FileAttributes a = Directory.Exists(di) ? File.GetAttributes(di) : 0;
                Check("folder look (" + mode.ToString().ToLowerInvariant() + "): hidden, read-only and dates carried over",
                    e.Failed == 0 && (a & FileAttributes.Hidden) != 0 && (a & FileAttributes.ReadOnly) != 0
                    && Directory.GetLastWriteTimeUtc(di) == tIn && Directory.GetLastWriteTimeUtc(d) == tTop, a + " " + (Directory.Exists(di) ? Directory.GetLastWriteTimeUtc(di).ToString("o") : "missing"));
            }
        }

        static long Sum(long[] x) { long s = 0; foreach (long v in x) s += v; return s; }

        // a re-run where everything is already there: none of it counts as copied work for the time-left estimate
        static void EtaSkips()
        {
            string src = MakeTree(A, "tree", 40);
            int count = Manifest(src).Count;
            Go(Opt(), Item(src, B, HaulMode.Copy));
            Engine e = Go(Opt(), Item(src, B, HaulMode.Copy));
            Check("time left: skipped files are not counted as copied", Sum(e.ClsXferFiles) == 0 && Sum(e.ClsXferBytes) == 0 && Sum(e.ClsDoneFiles) == count && e.Skipped == count,
                "xfer " + Sum(e.ClsXferFiles) + " / " + Sum(e.ClsXferBytes) + " handled " + Sum(e.ClsDoneFiles));
            long gone = 0; int n = 0;
            foreach (string f in Directory.GetFiles(Path.Combine(B, "tree", "many")).Take(10)) { gone += new FileInfo(f).Length; File.Delete(f); n++; }
            e = Go(Opt(), Item(src, B, HaulMode.Copy));
            Check("time left: only the files really copied are counted", Sum(e.ClsXferFiles) == n && Sum(e.ClsXferBytes) == gone, Sum(e.ClsXferFiles) + " files " + Sum(e.ClsXferBytes) + " bytes");
        }

        // Hauler.exe --run ... (the mode without a window)
        // each headless run gets a fresh result file: a result file that is already there is refused (never written over)
        static int RunH(string[] a)
        {
            if (a.Length > 4) { try { if (Path.GetFullPath(a[4]).StartsWith(A, StringComparison.OrdinalIgnoreCase)) File.Delete(a[4]); } catch { } }
            return Headless.Run(a);
        }

        static void HeadlessMode()
        {
            string res = Path.Combine(A, "res.txt");
            Func<string> text = () => File.Exists(res) ? File.ReadAllText(res) : "";
            string f = Path.Combine(A, "h", "a.txt");
            Write(f, 1000, 1);
            string dest = Path.Combine(B, "hd");
            Directory.CreateDirectory(dest);
            File.WriteAllText(Path.Combine(dest, "a.txt"), "already here");
            File.SetAttributes(Path.Combine(dest, "a.txt"), FileAttributes.ReadOnly);
            int c = RunH(new[] { "--run", "copy", f, dest, res });
            Check("headless: a file already there is never replaced by default (both kept)", c == 0 && File.ReadAllText(Path.Combine(dest, "a.txt")) == "already here"
                && File.Exists(Path.Combine(dest, "a (2).txt")) && new FileInfo(Path.Combine(dest, "a (2).txt")).Length == 1000, "exit " + c);
            c = RunH(new[] { "--run", "mov", f, dest, res });
            Check("headless: an unknown mode does nothing and says how", c == 3 && File.Exists(f) && !File.Exists(Path.Combine(dest, "a (3).txt")) && text().Contains("usage"), "exit " + c);
            c = RunH(new[] { "--run", "copy", f, dest, res, "lots" });
            Check("headless: a wrong threads value is refused before any work", c == 3 && !File.Exists(Path.Combine(dest, "a (3).txt")) && text().Contains("not understood"), "exit " + c);
            c = RunH(new[] { "--run", "copy", f, dest, Path.Combine(A, "no-such-folder", "r.txt") });
            Check("headless: a result file that cannot be written is refused before any work", c == 3 && !File.Exists(Path.Combine(dest, "a (3).txt")), "exit " + c);
            c = RunH(new[] { "--run", "copy", f });
            Check("headless: too few arguments", c == 3, "exit " + c);
            c = RunH(new[] { "--run", "copy", Path.Combine(A, "nope"), dest, res });
            Check("headless: the reason of a failure is in the result file", c == 1 && text().Contains("comes from is not there"), text().Replace("\r\n", " | "));
            string hl = Path.Combine(A, "hl");
            Write(Path.Combine(hl, "x.txt"), 100, 2);
            if (MakeJunction(Path.Combine(hl, "j1"), Path.Combine(A, "h")) && MakeJunction(Path.Combine(hl, "j2"), Path.Combine(A, "h")))
            {
                c = RunH(new[] { "--run", "copy", hl, dest, res });
                Check("headless: links that were not followed are said", c == 0 && text().Contains("links=2  2 links left out: links are not followed"), text().Replace("\r\n", " | "));
            }
            else Check("headless: junctions could be created", false);
            try { Directory.Delete(Path.Combine(hl, "j1"), false); Directory.Delete(Path.Combine(hl, "j2"), false); } catch { }
            File.SetAttributes(Path.Combine(dest, "a.txt"), FileAttributes.Normal);
            c = RunH(new[] { "--run", "copy", f, dest, res, "0", "--replace" });
            Check("headless: --replace still replaces when asked, and says so (replaced=1)", c == 0 && new FileInfo(Path.Combine(dest, "a.txt")).Length == 1000 && text().Contains("replaced=1"), "exit " + c + " | " + text().Replace("\r\n", " | "));
            File.WriteAllText(res, "his own text");
            int refused = Headless.Run(new[] { "--run", "copy", f, dest, res });
            Check("headless: a result file that is already there is refused, never written over", refused == 3 && File.ReadAllText(res) == "his own text", "exit " + refused);
        }

        static void RoundThree()
        {
            // space pressed right after start, before the engine is going: the run must start paused, not ignore it
            string src = Path.Combine(A, "early");
            for (int i = 0; i < 40; i++) Write(Path.Combine(src, "f" + i + ".dat"), 2000, i);
            var e = new Engine();
            e.Pause();
            var it = Item(src, B, HaulMode.Copy);
            Task run = Task.Run(() => e.Run(new[] { it }, Opt()));
            Thread.Sleep(700);
            bool held = e.DoneFiles == 0 && e.Paused && !run.IsCompleted;
            e.Resume();
            run.Wait(30000);
            Check("pause pressed before the run got going: it starts paused, then carries on", held && it.State == "done" && e.DoneFiles == 40,
                "held " + held + ", files " + e.DoneFiles);

            // a folder ending in a dot or a space ANYWHERE on the way is refused (Windows mixes it up with its neighbour)
            Write(Path.Combine(A, "one.txt"), 100, 1);
            var mid = Item(Path.Combine(A, "one.txt"), Path.Combine(B, "mid ", "sub"), HaulMode.Copy);
            var end = Item(Path.Combine(A, "one.txt"), Path.Combine(B, "end."), HaulMode.Copy);
            Go(Opt(), mid, end);
            Check("a folder name ending in a space or a dot on the way is refused, nothing made",
                mid.State == "failed" && end.State == "failed" && !Directory.Exists(Native.Long(Path.Combine(B, "mid "))) && !Directory.Exists(Path.Combine(B, "mid"))
                && !Directory.Exists(Path.Combine(B, "end")), mid.State + " / " + mid.Note);
        }

        // test switches with wrong arguments never fall through to a window or a test run; a link is no test folder
        // the tables are sound, and what is written to disk stays English while the screen speaks French
        static void Languages()
        {
            List<string> bad = Lang.Check();
            Check("words: Lang.Check() is empty", bad.Count == 0, string.Join(" | ", bad.Take(5)));
            string was = Lang.Current;
            try
            {
                Lang.Set("fr");
                Said links = Engine.LinksText(3);
                var item = new HaulItem { Mode = HaulMode.Copy, DoneFiles = 1234, TotalBytes = 1536L << 20, Skipped = 1 };
                Said done = Engine.DoneText(item);
                Check("words: the English (log file, --run) stays English while the screen is French",
                    links.En == "3 links left out: links are not followed" && links.Shown != links.En
                    && done.En == "1,234 copied  ·  1.50 GB  ·  1 already there" && done.Shown.Contains("1 234") && done.Shown.Contains("Go"),
                    links.Shown + " / " + done.Shown);
                Check("words: sizes and times the French way on screen", Fmt.Size(1536L << 20) == "1,50 Go" && Fmt.Span(700) != "11m 40s",
                    Fmt.Size(1536L << 20) + " / " + Fmt.Span(700));
            }
            finally { Lang.Set(was); }
            Check("words: back in English, English numbers", Fmt.Size(1536L << 20) == "1.50 GB" && Fmt.Files(1) == "1 file" && Fmt.Files(0) == "0 files");
        }

        static void TestArgs()
        {
            string x = Path.Combine(A, "x"), y = Path.Combine(B, "y"), r = Path.Combine(A, "r.txt");
            Check("arguments: --selftest with no folder is refused", Entry.TestArgsProblem(new[] { "--selftest" }) != null);
            Check("arguments: --selftest with one folder is refused", Entry.TestArgsProblem(new[] { "--selftest", x }) != null);
            Check("arguments: --selftest without a result file is refused", Entry.TestArgsProblem(new[] { "--selftest", x, y }) != null);
            Check("arguments: --selftest with the same folder twice is refused", Entry.TestArgsProblem(new[] { "--selftest", x, x + "\\", r }) != null);
            Check("arguments: --selftest with B inside A is refused", Entry.TestArgsProblem(new[] { "--selftest", x, Path.Combine(x, "in"), r }) != null);
            Check("arguments: --selftest with two folders and a file is fine", Entry.TestArgsProblem(new[] { "--selftest", x, y, r }) == null);
            Check("arguments: --uitest with too few is refused", Entry.TestArgsProblem(new[] { "--uitest", x, y }) != null);
            Check("arguments: --shot with nothing is refused", Entry.TestArgsProblem(new[] { "--shot" }) != null && Entry.TestArgsProblem(new[] { "--shot", "p.png", "busy" }) != null);
            Check("arguments: plain paths are no test switch", Entry.TestArgsProblem(new[] { x, "--move" }) == null);
            File.WriteAllText(r, "old result");
            string png = Path.Combine(A, "photo.png");
            File.WriteAllText(png, "his photo");
            Check("arguments: a test never writes over a file that is already there", Entry.TestArgsProblem(new[] { "--selftest", x, y, r }) != null
                && Entry.TestArgsProblem(new[] { "--shot", png, "idle" }) != null && Entry.TestArgsProblem(new[] { "--uitest", x, y, r }) != null
                && Entry.TestArgsProblem(new[] { "--starttest", png, Path.Combine(A, "new-shown"), r }) != null);
            File.Delete(r);

            File.WriteAllText(r, "his own file");
            int code = Entry.BadArgs(Entry.SelfTestUsage, r, false);
            Check("arguments: an existing result file is never overwritten", code == 2 && File.ReadAllText(r) == "his own file");
            string fresh = Path.Combine(A, "fresh.txt");
            code = Entry.BadArgs(Entry.SelfTestUsage, fresh, false);
            Check("arguments: a new result file gets the usage line", code == 2 && File.Exists(fresh) && File.ReadAllText(fresh).Contains("usage"));

            string target = Path.Combine(A, "real");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, TestFolder.Marker), "marker");
            string j = Path.Combine(A, "jtest");
            if (!MakeJunction(j, target)) { Check("arguments: junction could be created", false); return; }
            string why = TestFolder.Claim(j);
            Check("test folder: a link is refused, even to a marked folder", why.Contains("is a link") && !TestFolder.Owned(j), why);
            Directory.Delete(j, false);

            // drive words: a drive that cannot be told (missing, network) is never called a hard drive
            Check("plan words: an unknown drive is not called hdd", Engine.KindWord(new List<bool?> { null }).En == "unknown drive"
                && Engine.KindWord(new List<bool?> { false, null }).En == "unknown drive" && Engine.KindWord(new List<bool?> { false }).En == "ssd"
                && Engine.KindWord(new List<bool?> { true, null }).En == "hdd");

            // a folder that is not a test's: refused, and the OTHER folder is not made either
            string notOurs = Path.Combine(A, "not-ours");
            Directory.CreateDirectory(notOurs);
            File.WriteAllText(Path.Combine(notOurs, "his.txt"), "his");
            string b2 = Path.Combine(A, "b2");
            why = TestFolder.ClaimBoth(notOurs, b2);
            string why2 = TestFolder.ClaimBoth(b2, notOurs);
            Check("test folders: both are looked at before anything is made", why.Contains("not made by a test") && why2.Contains("not made by a test")
                && !Directory.Exists(b2) && File.Exists(Path.Combine(notOurs, "his.txt")), why + " / " + why2);
        }
    }

    // A test may wipe its work folder only if the folder is new or holds this marker, written by a test when it made the folder.
    internal static class TestFolder
    {
        public const string Marker = ".underscore-test";

        // "" = this folder may be used (and wiped) by a test; else why not. Looks only, makes nothing.
        public static string Problem(string dir)
        {
            try
            {
                if (!Directory.Exists(dir) && !File.Exists(dir)) return "";
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    return "refused: " + dir + " is a link (a junction or a shortcut folder): give a real new folder";
                if (Owned(dir)) return "";
                return "refused: " + dir + " already exists and was not made by a test (no " + Marker + " file in it). give a new folder";
            }
            catch (Exception ex) { return "refused: cannot look at " + dir + ": " + ex.Message; }
        }

        // "" = this folder may be used; a folder that is not there yet is made and marked.
        public static string Claim(string dir)
        {
            string why = Problem(dir);
            if (why.Length > 0) return why;
            try
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, Marker), "made by a self-test of Hauler: the next test run may wipe this folder\r\n");
                }
                return "";
            }
            catch (Exception ex) { return "refused: cannot prepare " + dir + ": " + ex.Message; }
        }

        // Both folders are looked at first; nothing is made unless both may be used.
        public static string ClaimBoth(string a, string b)
        {
            string why = Problem(a);
            if (why.Length == 0) why = Problem(b);
            if (why.Length == 0) why = Claim(a);
            if (why.Length == 0) why = Claim(b);
            return why;
        }

        public static bool Owned(string dir)
        {
            try { return Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0 && File.Exists(Path.Combine(dir, Marker)); }
            catch { return false; }
        }
    }

    // Hauler.exe --run copy|move <source> <destFolder> <resultFile> [threads] [--replace | --skip]
    // Runs the engine without a window and records how good the time estimate was. Used by tools\bench.ps1.
    // A file already at the destination is never replaced unless "--replace" is given: by default both are kept.
    // Exit code: 0 all done, 1 some files failed, 2 crashed, 3 wrong arguments (nothing was done).
    internal static class Headless
    {
        public const string Usage = "usage: Hauler.exe --run copy|move <source> <destFolder> <resultFile> [threads] [--replace | --skip]";

        static int Refuse(string resultFile, string why)
        {
            string text = "error=" + why + "\r\n" + Usage + "\r\n";
            bool written = false;
            if (resultFile != null) { try { File.WriteAllText(resultFile, text); written = true; } catch { } }
            if (!written) { try { Console.Error.Write(text); } catch { } }
            return 3;
        }

        public static int Run(string[] a)
        {
            // every argument is checked, and the result file written once, BEFORE any file is touched
            if (a.Length < 5) return Refuse(null, "not enough arguments");
            string res = a[4];
            try
            {
                if (string.IsNullOrWhiteSpace(res)) return Refuse(null, "no result file given");
                string full = Path.GetFullPath(res);
                string dir = Path.GetDirectoryName(full);
                if (dir == null || !Directory.Exists(dir)) return Refuse(null, "the folder of the result file does not exist: " + dir);
                // a result file never takes the place of a file that is already there
                if (File.Exists(full) || Directory.Exists(full)) return Refuse(null, "the result file is already there: remove it first (" + full + ")");
                using (var w = new StreamWriter(new FileStream(full, FileMode.CreateNew, FileAccess.Write))) w.Write("starting\r\n");
                res = full;
            }
            catch (Exception ex) { return Refuse(null, "the result file cannot be written (" + ex.Message + "): " + res); }
            string word = a[1].Trim().ToLowerInvariant();
            if (word != "copy" && word != "move") return Refuse(res, "the mode must be copy or move, not '" + a[1] + "'");
            if (string.IsNullOrWhiteSpace(a[2])) return Refuse(res, "no source given");
            if (string.IsNullOrWhiteSpace(a[3])) return Refuse(res, "no destination folder given");
            var opt = new HaulOptions { Exists = ExistsPolicy.KeepBoth };
            for (int i = 5; i < a.Length; i++)
            {
                string x = a[i].Trim();
                int n;
                if (x.Equals("--replace", StringComparison.OrdinalIgnoreCase)) opt.Exists = ExistsPolicy.Replace;
                else if (x.Equals("--skip", StringComparison.OrdinalIgnoreCase)) opt.Exists = ExistsPolicy.Skip;
                else if (int.TryParse(x, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n) && n <= 64) opt.Threads = n;
                else return Refuse(res, "not understood: '" + a[i] + "' (threads is a number from 0 to 64, 0 = automatic)");
            }

            var sb = new StringBuilder();
            try
            {
                var mode = word == "move" ? HaulMode.Move : HaulMode.Copy;
                var item = new HaulItem { Source = a[2], DestFolder = a[3], Mode = mode };
                var e = new Engine();
                var eta = new EtaModel();
                var sw = Stopwatch.StartNew();
                Task run = Task.Run(() => e.Run(new[] { item }, opt));
                var samples = new List<double[]>();      // time, model estimate, plain MB/s estimate
                var recent = new Queue<double[]>();
                while (!run.Wait(500))
                {
                    if (!e.Running || e.Counting) continue;
                    eta.Update(e);
                    double t = sw.Elapsed.TotalSeconds;
                    long done = Interlocked.Read(ref e.DoneBytes), total = Interlocked.Read(ref e.TotalBytes);
                    recent.Enqueue(new[] { t, (double)done });
                    while (recent.Count > 2 && t - recent.Peek()[0] > 5) recent.Dequeue();
                    double[] first = recent.Peek();
                    double speed = t - first[0] > 0.4 ? (done - first[1]) / (t - first[0]) : 0;
                    double plain = speed > 0 ? (total - done) / speed : double.NaN;
                    samples.Add(new[] { t, eta.Seconds, plain });
                }
                double took = sw.Elapsed.TotalSeconds;
                double errModel = 0, errPlain = 0; int n = 0;
                foreach (double[] s in samples)
                {
                    if (s[0] < 2 || double.IsNaN(s[2])) continue;
                    double truth = took - s[0];
                    errModel += Math.Abs(s[1] - truth) / took;
                    errPlain += Math.Abs(s[2] - truth) / took;
                    n++;
                }
                sb.AppendLine("seconds=" + took.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("files=" + e.DoneFiles + " skipped=" + e.Skipped + " failed=" + e.Failed + " replaced=" + e.Replaced + " bytes=" + e.DoneBytes);
                sb.AppendLine("plan=" + e.Plan);
                sb.AppendLine("state=" + item.State + (item.Note.Length > 0 ? " (" + item.Note + ")" : ""));
                if (e.Links > 0) sb.AppendLine("links=" + e.Links + "  " + Engine.LinksText(e.Links).En);
                foreach (string p in e.Problems) sb.AppendLine("problem=" + p.Trim());
                if (n > 0) sb.AppendLine("eta_error_model=" + (100 * errModel / n).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                                         + "% eta_error_plain_mbs=" + (100 * errPlain / n).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% samples=" + n);
                foreach (double[] s in samples)
                    sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "t={0:0.0} model={1:0.0} plain={2:0.0} truth={3:0.0}", s[0], s[1], s[2], took - s[0]));
                File.WriteAllText(res, sb.ToString());
                return e.Failed == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(res, "error=" + ex); } catch { }
                return 2;
            }
        }
    }
}
