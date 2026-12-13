using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Morpher;

namespace Squeezer
{
    // Squeezer.exe --selftest <workFolder> <resultFile>
    // Real folders are packed, the archives are opened again and compared file by file with what went in.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;
        static string W;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (!string.IsNullOrEmpty(detail) ? "   [" + detail + "]" : ""));
        }

        static string P(string name) { return Path.Combine(W, name); }

        static string Hash(string file)
        {
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return Convert.ToHexString(SHA256.HashData(s));
        }

        // everything under a folder: each file with its hash, each folder as a line of its own
        static string Tree(string dir)
        {
            if (!Directory.Exists(dir)) return "(no such folder)";
            var all = new List<string>();
            foreach (string d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)) all.Add(Path.GetRelativePath(dir, d) + "\\");
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) all.Add(Path.GetRelativePath(dir, f) + " " + Hash(f));
            all.Sort(StringComparer.Ordinal);
            return string.Join("\n", all);
        }

        static List<Work> Go(IEnumerable<Work> works, Action<Runner> during = null)
        {
            var r = new Runner(works);
            using (var done = new ManualResetEventSlim(false))
            {
                r.Finished += () => done.Set();
                r.Start();
                during?.Invoke(r);
                if (!done.Wait(300000)) { r.Cancel(); done.Wait(20000); }
            }
            last = r.Look();
            return r.Works;
        }

        static Snapshot last;

        static Work Pack(string path, string format, string outDir, int level = 0, string group = "", bool check = true)
        {
            bool folder = Directory.Exists(path);
            long bytes = 0;
            int files = 0;
            if (folder) Runner.Measure(path, out bytes, out files); else bytes = new FileInfo(path).Length;
            return new Work { Path = path, IsFolder = folder, Size = bytes, What = What.Pack, Format = format, Level = level, OutDir = outDir, Group = group, Check = check };
        }

        static Work Unpack(string path, string outDir) { return new Work { Path = path, Size = File.Exists(path) ? new FileInfo(path).Length : 0, What = What.Unpack, OutDir = outDir }; }

        static string Why(Work w) { return w.State + (w.Error.Length > 0 ? ": " + w.Error : "") + (w.Note.Length > 0 ? " (" + w.Note + ")" : "") + (w.OutPath.Length > 0 ? " -> " + Path.GetFileName(w.OutPath) : ""); }

        static bool NoParts(string dir)
        {
            return !Directory.Exists(dir) || Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).All(f => !f.Contains(Runner.PartMark));
        }

        public const string TestMark = ".underscore-test";

        // A test wipes its work folder, so it may only wipe one IT made: a folder that does not exist yet (it is made
        // here and marked at once), or one holding the mark a test wrote. Anything else is refused, untouched.
        internal static void FreshTestFolder(string dir)
        {
            if (File.Exists(dir)) throw new Exception("REFUSED: the test folder " + dir + " is a file");
            if (Directory.Exists(dir))
            {
                if (!File.Exists(Path.Combine(dir, TestMark)))
                    throw new Exception("REFUSED: " + dir + " already exists and was not made by a test (it has no " + TestMark + " file): it is not wiped. Give a new folder.");
                if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0) throw new Exception("REFUSED: the test folder " + dir + " is a link");
                Directory.Delete(dir, true);            // .NET removes links inside as links, never following them
            }
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, TestMark), "made by a Morpher / Squeezer test: this folder may be wiped by the next test");
        }

        static bool IsReadOnly(string f) { return (File.GetAttributes(f) & FileAttributes.ReadOnly) != 0; }

        // a junction (made with Windows' own mklink, no admin needed); false when this PC cannot make one
        static bool Junction(string link, string target)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", link, target }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(15000);
                return Directory.Exists(link) && (new DirectoryInfo(link).Attributes & FileAttributes.ReparsePoint) != 0;
            }
            catch { return false; }
        }

        static void Skip(string name, string why) { lines.Add("SKIP  " + name + "   [" + why + "]"); }

        static void Zip(string file, params string[] names)
        {
            using (var fs = File.Create(file))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (string n in names)
                    using (var s = new StreamWriter(z.CreateEntry(n).Open())) s.Write("entry " + n);
        }

        static bool Empty(string dir) { return !Directory.Exists(dir) || Directory.GetFileSystemEntries(dir).Length == 0; }

        // ---------------------------------------------------------------- the fixes after the review (2026-12-11)
        static void AfterReview(long stuffSize)
        {
            // the test-folder guard
            Directory.CreateDirectory(P(@"guard\precious"));
            File.WriteAllText(P(@"guard\precious\keep.txt"), "not the test's");
            bool refused = false;
            try { FreshTestFolder(P(@"guard\precious")); } catch (Exception ex) { refused = ex.Message.StartsWith("REFUSED"); }
            FreshTestFolder(P(@"guard\fresh"));
            File.WriteAllText(P(@"guard\fresh\old.txt"), "from an earlier test");
            FreshTestFolder(P(@"guard\fresh"));
            Check("test folder guard: an unmarked folder is refused and kept; a marked one is wiped and marked again", refused && File.Exists(P(@"guard\precious\keep.txt"))
                && !File.Exists(P(@"guard\fresh\old.txt")) && File.Exists(Path.Combine(P(@"guard\fresh"), TestMark)));

            // 7-Zip's own sentences only
            Check("'protected by a password' only on 7-Zip's own words (not for a file named passwords.txt)",
                !Runner.Reason("ERROR: C:\\x\\passwords.txt : The process cannot access the file\nencrypted-notes.txt").Contains("password")
                && Runner.Reason("ERROR: x.7z\nCan not open encrypted archive. Wrong password?").Contains("password")
                && Runner.Reason("ERROR: Data Error in encrypted file. Wrong password? : a.txt").Contains("password"));

            // zip entries with names that must not land outside, or that Windows reads differently
            Zip(P("abs.zip"), "ok.txt", @"C:\x.txt");
            Zip(P("unc.zip"), "ok.txt", @"\\srv\sh\x.txt");
            Zip(P("up.zip"), "ok.txt", @"a\..\..\x.txt");
            Zip(P("dot.zip"), "y.txt", "x.");
            Zip(P("case.zip"), "A.txt", "a.txt");
            var names = Go(new[] { Unpack(P("abs.zip"), P(@"names\abs")), Unpack(P("unc.zip"), P(@"names\unc")), Unpack(P("up.zip"), P(@"names\up")), Unpack(P("dot.zip"), P(@"names\dot")),
                                   Unpack(P("case.zip"), P(@"names\case")) });
            Check("zip entries 'C:\\x', '\\\\srv\\sh\\x', 'a\\..\\..\\x': refused as writing outside, nothing kept anywhere", names.Take(3).All(x => x.State == WorkState.Failed && x.Error.Contains("outside"))
                && Empty(P(@"names\abs")) && Empty(P(@"names\unc")) && Empty(P(@"names\up")) && !File.Exists(@"C:\x.txt") && !File.Exists(P("x.txt")) && !File.Exists(P(@"names\x.txt")),
                string.Join(" | ", names.Take(3).Select(Why)));
            Check("zip entry 'x.' becomes 'x' (Windows drops the dot); two entries differing only by case: refused in plain words, nothing kept",
                names[3].State == WorkState.Done && File.Exists(Path.Combine(names[3].OutPath, "x")) && names[4].State == WorkState.Failed && names[4].Error.Contains("same name") && Empty(P(@"names\case")),
                Why(names[3]) + " | " + Why(names[4]));

            // links inside a folder that is packed: never packed (7z and zip the same), and the line says how many
            Directory.CreateDirectory(P(@"linked\pack\sub"));
            Directory.CreateDirectory(P(@"linked\elsewhere"));
            File.WriteAllText(P(@"linked\pack\a.txt"), "inside");
            File.WriteAllText(P(@"linked\pack\sub\b.txt"), "inside too");
            File.WriteAllText(P(@"linked\elsewhere\secret.txt"), "outside the packed folder");
            if (Junction(P(@"linked\pack\jn"), P(@"linked\elsewhere")))
            {
                long lb; int lf;
                Runner.Measure(P(@"linked\pack"), out lb, out lf);
                foreach (string fmt in new[] { "7z", "zip" })
                {
                    Work lw = Go(new[] { Pack(P(@"linked\pack"), fmt, P(@"linked\out-" + fmt)) })[0];
                    Work lu = lw.State == WorkState.Done ? Go(new[] { Unpack(lw.OutPath, P(@"linked\back-" + fmt)) })[0] : lw;
                    Check("a folder holding a junction -> " + fmt + ": the junction is left out (not followed), the line says '1 link'", lw.State == WorkState.Done && lw.Note.Contains("1 link")
                        && lu.State == WorkState.Done && File.Exists(Path.Combine(lu.OutPath, @"sub\b.txt")) && !Directory.EnumerateFiles(lu.OutPath, "*", SearchOption.AllDirectories).Any(f => f.EndsWith("secret.txt"))
                        && !Directory.Exists(Path.Combine(lu.OutPath, "jn")), Why(lw) + " | " + Why(lu));
                }
                Check("measuring a folder does not follow its junction", lf == 2, lf + " files");

                // our own unfinished folder holding a junction: removed as a link, what it points at is not touched
                string part = P(@"linked\x" + Runner.PartMark + "test");
                Directory.CreateDirectory(P(@"linked\victim"));
                File.WriteAllText(P(@"linked\victim\keep.txt"), "must survive");
                File.SetAttributes(P(@"linked\victim\keep.txt"), FileAttributes.ReadOnly);
                Directory.CreateDirectory(part);
                File.WriteAllText(Path.Combine(part, "half.bin"), "unfinished");
                bool madeJn = Junction(Path.Combine(part, "jn"), P(@"linked\victim"));
                bool removed = Runner.RemoveOurFolder(part);
                Check("removing our unfinished folder never goes through a junction inside it (the target keeps its files and their read-only mark)", madeJn && removed && !Directory.Exists(part)
                    && File.Exists(P(@"linked\victim\keep.txt")) && IsReadOnly(P(@"linked\victim\keep.txt")), madeJn + " " + removed);
                File.SetAttributes(P(@"linked\victim\keep.txt"), FileAttributes.Normal);
                Check("Links() lists a junction without entering it", Runner.Links(P(@"linked\pack")).Count == 1);
                try { Directory.Delete(P(@"linked\pack\jn"), false); } catch { }
            }
            else Skip("links inside a packed folder", "this PC could not make a junction");

            // an archive holding a link: refused, nothing left
            using (var fs = File.Create(P("link.tar")))
            using (var tw = new TarWriter(fs))
            {
                var f = new PaxTarEntry(TarEntryType.RegularFile, "pack/target.txt") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("target")) };
                tw.WriteEntry(f);
                tw.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "pack/link.txt") { LinkName = "target.txt" });
            }
            bool canLink = true;
            try { File.CreateSymbolicLink(P("probe-link"), P("link.tar")); File.Delete(P("probe-link")); } catch { canLink = false; }
            Work lt = Go(new[] { Unpack(P("link.tar"), P("linkout")) })[0];
            Check("an archive holding a link is not unpacked, says so in plain words" + (canLink ? "" : " (this PC cannot even make links)") + ", nothing left", lt.State == WorkState.Failed
                && lt.Error.Contains("holds links") && Empty(P("linkout")), Why(lt));

            // the result folder inside the folder being packed: our own unfinished archive is not a source
            Directory.CreateDirectory(P(@"self\data"));
            File.WriteAllText(P(@"self\data\d.txt"), string.Join("\n", Enumerable.Range(0, 500).Select(i => "data " + i)));
            foreach (string fmt in new[] { "zip", "7z" })
            {
                Work sw = Go(new[] { Pack(P("self"), fmt, P(@"self\out-" + fmt)) })[0];
                Work su = sw.State == WorkState.Done ? Go(new[] { Unpack(sw.OutPath, P("selfback-" + fmt)) })[0] : sw;
                Check("packed into a folder INSIDE what is packed (" + fmt + "): no warning, the unfinished archive is not in it", sw.State == WorkState.Done && !sw.Note.Contains("WARNING")
                    && su.State == WorkState.Done && !Directory.EnumerateFiles(su.OutPath, "*", SearchOption.AllDirectories).Any(f => f.Contains(Runner.PartMark)), Why(sw) + " | " + Why(su));
            }

            // what an archive says it holds (checked against the free space before unpacking)
            long z7 = Runner.DeclaredSize(P(@"out\stuff.7z"), "7z"), zz = Runner.DeclaredSize(P(@"out\stuff.zip"), "zip"), gz = Runner.DeclaredSize(P("notes.txt.gz"), "gz");
            Check("the unpacked size an archive declares: 7z, zip, gz", z7 == stuffSize && zz == stuffSize && gz == new FileInfo(P(@"in\notes.txt")).Length, z7 + " " + zz + " " + gz + " vs " + stuffSize);

            // freezing twice, thawing once: 7-Zip runs on
            Process p = null;
            bool frozeIt = false, runsAgain = false;
            try
            {
                var psi = new ProcessStartInfo(Ffmpeg.Find()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (string a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-t", "120", "-f", "null", "-" }) psi.ArgumentList.Add(a);
                p = Process.Start(psi);
                Native.TieToUs(p);
                p.BeginErrorReadLine(); p.BeginOutputReadLine();
                Thread.Sleep(400);
                var r = new Runner(new Work[0]);
                r.FreezeProc(p);
                r.FreezeProc(p);
                Thread.Sleep(300);
                p.Refresh();
                TimeSpan t1 = p.TotalProcessorTime;
                Thread.Sleep(600);
                p.Refresh();
                frozeIt = p.TotalProcessorTime == t1;
                r.ThawProc(p);
                Thread.Sleep(200);
                p.Refresh();
                TimeSpan t2 = p.TotalProcessorTime;
                Thread.Sleep(600);
                p.Refresh();
                runsAgain = p.TotalProcessorTime > t2;
            }
            catch { }
            finally { try { p?.Kill(true); } catch { } }
            Check("pause: frozen twice, one thaw is enough (freeze and thaw match)", frozeIt && runsAgain, "froze " + frozeIt + ", runs again " + runsAgain);
        }

        static void Info(string text) { lines.Add("INFO  " + text); }

        static List<Work> GoTogether(params Work[][] runs)
        {
            var rs = runs.Select(x => new Runner(x)).ToList();
            var dones = rs.Select(r => { var d = new ManualResetEventSlim(false); r.Finished += () => d.Set(); return d; }).ToList();
            foreach (Runner r in rs) r.Start();
            foreach (var d in dones) { if (!d.Wait(300000)) foreach (Runner r in rs) r.Cancel(); d.Dispose(); }
            return rs.SelectMany(r => r.Works).ToList();
        }

        static int FilesIn(string path) { return File.Exists(path) ? 1 : Directory.Exists(path) ? Directory.GetFiles(path, "*", SearchOption.AllDirectories).Length : 0; }

        static string Words(Random rnd, int length)
        {
            var words = new[] { "alpha", "bravo", "charlie", "delta", "echo", "fox", "golf", "hotel", "india", "juliet", "kilo", "lima" };
            var sb = new StringBuilder();
            while (sb.Length < length) sb.Append(words[rnd.Next(words.Length)]).Append(rnd.Next(1000)).Append(rnd.Next(5) == 0 ? "\n" : " ");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- the real-use test (2026-12-12)
        static void RealUse()
        {
            var rnd = new Random(11);

            // B. a folder that changes while it is packed: the archive is compared with what was to be packed
            foreach (string fmt in new[] { "7z", "zip" })
            {
                string src = P(@"shaky-" + fmt + @"\src");
                Directory.CreateDirectory(src);
                for (int i = 0; i < 400; i++)
                {
                    if (fmt == "7z") { byte[] b = new byte[150000]; rnd.NextBytes(b); File.WriteAllBytes(Path.Combine(src, "f" + i.ToString("000") + ".bin"), b); }
                    else File.WriteAllText(Path.Combine(src, "f" + i.ToString("000") + ".txt"), Words(rnd, 300000));
                }
                Work sw = Pack(src, fmt, P(@"shaky-" + fmt + @"\out"), 2);
                int deleted = 0;
                Go(new[] { sw }, r =>
                {
                    var t = Stopwatch.StartNew();
                    while (sw.Progress <= 0.05f && sw.State != WorkState.Done && t.Elapsed.TotalSeconds < 60) Thread.Sleep(10);
                    for (int i = 399; i >= 100; i--) { try { File.Delete(Path.Combine(src, "f" + i.ToString("000") + (fmt == "7z" ? ".bin" : ".txt"))); deleted++; } catch { } }
                });
                Work su = sw.State == WorkState.Done ? Go(new[] { Unpack(sw.OutPath, P(@"shaky-" + fmt + @"\back")) })[0] : sw;
                int got = su.State == WorkState.Done ? FilesIn(su.OutPath) : -1;
                string want = "the folder changed while it was packed: " + (400 - got).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " of 400 files are not in the archive. pack it again when nothing changes it";
                Check("B. the folder changes while it is packed (" + fmt + "): the line counts what really is in the archive and does not say plain done", sw.State == WorkState.Done && deleted > 0 && got > 0 && got < 400
                    && sw.Warn == want, Why(sw) + " | warn: " + sw.Warn + " | in the archive " + got + ", deleted " + deleted);
            }

            // C. two windows, one name: a name taken at the very last moment makes the result take the next one
            string squat = null;
            Runner.BeforeMove = p => { if (squat == null) { squat = p; File.WriteAllText(p, "another window was faster"); } };
            Work rp = Go(new[] { Pack(P(@"in\more"), "7z", P("race-pack")) })[0];
            Runner.BeforeMove = null;
            string squatDir = null;
            Runner.BeforeMove = p => { if (squatDir == null) { squatDir = p; Directory.CreateDirectory(p); } };
            Work ru = Go(new[] { Unpack(P(@"out\stuff.7z"), P("race-open")) })[0];
            Runner.BeforeMove = null;
            string squatPic = null;
            Runner.BeforeMove = p => { if (squatPic == null) { squatPic = p; File.WriteAllText(p, "taken"); } };
            MediaInfo photo = Prober.Read(P(@"media\photo.jpg"));
            Work rs = Go(new[] { new Work { Path = photo.Path, Size = photo.Size, What = What.Shrink, Media = photo, MaxBytes = photo.Size / 2, OutDir = P("race-small") } })[0];
            Runner.BeforeMove = null;
            Check("C. a name taken at the last moment (another window): the next free name is taken, for an archive, an opened folder and a smaller picture; the other one is untouched",
                rp.State == WorkState.Done && rp.OutPath == P(@"race-pack\more (2).7z") && File.ReadAllText(squat) == "another window was faster"
                && ru.State == WorkState.Done && ru.OutPath == P(@"race-open\stuff (2)") && Tree(ru.OutPath) == Tree(P(@"in\stuff")) && Directory.GetFileSystemEntries(squatDir).Length == 0
                && rs.State == WorkState.Done && rs.OutPath == P(@"race-small\photo (smaller) (2).jpg") && File.ReadAllText(squatPic) == "taken" && NoParts(P("race-small")),
                Why(rp) + " | " + Why(ru) + " | " + Why(rs));
            var three = GoTogether(new[] { Pack(P(@"in\stuff"), "7z", P("race3")) }, new[] { Pack(P(@"in\stuff"), "7z", P("race3")) }, new[] { Pack(P(@"in\stuff"), "7z", P("race3")) });
            var two = GoTogether(new[] { Unpack(P(@"out\stuff.7z"), P("race2")) }, new[] { Unpack(P(@"out\stuff.7z"), P("race2")) });
            Check("C. three runs pack one folder into one place at once, two open one archive at once: all done, each its own name",
                three.All(x => x.State == WorkState.Done) && three.Select(x => x.OutPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3
                && two.All(x => x.State == WorkState.Done && Tree(x.OutPath) == Tree(P(@"in\stuff"))) && two[0].OutPath != two[1].OutPath && NoParts(P("race3")) && NoParts(P("race2")),
                string.Join(" | ", three.Concat(two).Select(Why)));

            // D. zip effort: fast is a real (light) packing, never bigger than the folder; smallest <= normal <= fast
            Directory.CreateDirectory(P(@"effort\mix"));
            File.WriteAllText(P(@"effort\mix\words.txt"), Words(rnd, 300000));
            byte[] noise = new byte[3000000];
            rnd.NextBytes(noise);
            File.WriteAllBytes(P(@"effort\mix\noise.bin"), noise);
            long folderBytes; int mixFiles;
            Runner.Measure(P(@"effort\mix"), out folderBytes, out mixFiles);
            var eff = Enumerable.Range(0, 3).Select(l => Go(new[] { Pack(P(@"effort\mix"), "zip", P(@"effort\out" + l), l) })[0]).ToList();
            Work effBack = eff[0].State == WorkState.Done ? Go(new[] { Unpack(eff[0].OutPath, P(@"effort\back")) })[0] : eff[0];
            Check("D. zip effort on text + binary: smallest <= normal <= fast < the folder, and fast opens back to the same files",
                eff.All(x => x.State == WorkState.Done) && eff[2].OutBytes <= eff[1].OutBytes && eff[1].OutBytes <= eff[0].OutBytes && eff[0].OutBytes < folderBytes
                && eff[0].OutBytes < folderBytes - 100000 && effBack.State == WorkState.Done && Tree(effBack.OutPath) == Tree(P(@"effort\mix")),
                "fast " + eff[0].OutBytes + ", normal " + eff[1].OutBytes + ", smallest " + eff[2].OutBytes + ", folder " + folderBytes);

            // E. a size limit: the result comes out close under it (at least 80 %), keeping as much picture as possible
            bool made = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=3000x2000", "-vf", "noise=alls=22:allf=u",
                                               "-frames:v", "1", "-q:v", "3", P(@"media\big.jpg") }, 120000).ExitCode == 0;
            // fine detail everywhere: Morpher's own search alone gave 9 %, 5 % and 5 % of the limit with this one
            made &= Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "cellauto=size=3000x2000:rule=110:seed=5",
                                               "-frames:v", "1", "-q:v", "2", P(@"media\cells.jpg") }, 120000).ExitCode == 0;
            made &= Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "cellauto=size=320x240:rule=110:rate=10:seed=5", "-t", "3",
                                               P(@"media\cells.gif") }, 120000).ExitCode == 0;
            MediaInfo big = Prober.Read(P(@"media\big.jpg")), cells = Prober.Read(P(@"media\cells.jpg"));
            var limits = new long[] { 100 * 1024, 30 * 1024, 10 * 1024 };
            var fits = Go(new[] { big, cells }.SelectMany(m => limits.Select(l => new Work { Path = m.Path, Size = m.Size, What = What.Shrink, Media = m, MaxBytes = l, OutDir = P("fit-" + l) })));
            foreach (Work x in fits) Info("E. " + Path.GetFileName(x.Path) + " (" + x.Size + ") under " + x.MaxBytes + ": " + x.OutBytes + " = " + (100.0 * x.OutBytes / x.MaxBytes).ToString("0") + " %  " + x.Note);
            Check("E. two 3000 x 2000 jpgs under 100 KB, 30 KB, 10 KB: each between 80 % and 100 % of its limit, said in Explorer's way",
                made && fits.All(x => x.State == WorkState.Done && x.OutBytes <= x.MaxBytes && x.OutBytes >= x.MaxBytes * 0.8 && x.Note.Contains("under " + Fmt.Size(x.MaxBytes))) && NoParts(W),
                string.Join(" | ", fits.Select(x => x.OutBytes + "/" + x.MaxBytes + " " + Why(x))));
            var gfs = Go(new[] { "loop.gif", "cells.gif" }.Select(n => Prober.Read(P(@"media\" + n))).Select(g => new Work { Path = g.Path, Size = g.Size, What = What.Shrink, Media = g, MaxBytes = g.Size / 3, OutDir = P("fit-gif") }));
            foreach (Work x in gfs) Info("E. " + Path.GetFileName(x.Path) + " (" + x.Size + ") under " + x.MaxBytes + ": " + x.OutBytes + " = " + (100.0 * x.OutBytes / Math.Max(1, x.MaxBytes)).ToString("0") + " %  " + x.Note);
            Check("E. gifs under a third of their size: between 80 % and 100 % of the limit", gfs.All(gf => gf.State == WorkState.Done && gf.OutBytes <= gf.MaxBytes && gf.OutBytes >= gf.MaxBytes * 0.8),
                string.Join(" | ", gfs.Select(gf => gf.OutBytes + "/" + gf.MaxBytes + " " + Why(gf))));
            foreach (string n in new[] { "clip.mp4" })
            {
                MediaInfo m = Prober.Read(P(@"media\" + n));
                Work x = Go(new[] { new Work { Path = m.Path, Size = m.Size, What = What.Shrink, Media = m, MaxBytes = m.Size / 3, OutDir = P("fit-other") } })[0];
                Info("E. (not changed: Morpher's own search) " + n + " under a third: " + x.OutBytes + " of " + x.MaxBytes + " = " + (x.MaxBytes > 0 ? (100.0 * x.OutBytes / x.MaxBytes).ToString("0") : "?") + " %  " + Why(x));
            }

            // F. names Windows cannot keep: said in plain words, the rest opened, never our unfinished name
            Zip(P("same.zip"), "x", "x/y.txt", "ok.txt");
            Zip(P("space.zip"), "a b /c.txt", "fine.txt");
            Zip(P("only.zip"), "q /c.txt");
            var fz = Go(new[] { Unpack(P("same.zip"), P(@"names2\same")), Unpack(P("space.zip"), P(@"names2\space")), Unpack(P("only.zip"), P(@"names2\only")) });
            Check("F. a zip holding \"x\" and \"x/y.txt\", or a folder name ending in a space: the rest is opened and the line says what was left out, in plain words",
                fz[0].State == WorkState.Done && fz[0].Warn.StartsWith("this archive holds names Windows cannot keep: \"x\"") && fz[0].Warn.Contains("1 file was left out")
                && File.Exists(Path.Combine(fz[0].OutPath, @"x\y.txt")) && File.Exists(Path.Combine(fz[0].OutPath, "ok.txt"))
                && fz[1].State == WorkState.Done && fz[1].Warn.Contains("\"a b /c.txt\" (a folder name that ends in a space)") && fz[1].OutPath == P(@"names2\space\fine.txt") && File.ReadAllText(fz[1].OutPath) == "entry fine.txt"
                && fz[2].State == WorkState.Failed && fz[2].Error.StartsWith("this archive holds only names Windows cannot keep") && Empty(P(@"names2\only"))
                && fz.All(x => !(x.Error + x.Warn + x.Note).Contains(Runner.PartMark)) && NoParts(P("names2")),
                string.Join(" | ", fz.Select(x => Why(x) + " / " + x.Warn)));
            Check("F. an engine's sentence never shows our unfinished name", Runner.Scrub(@"Could not find a part of the path 'D:\x\a.squeezer-part-ab12cd\a b \c.txt'.") == @"Could not find a part of the path 'a b \c.txt'."
                && Runner.Scrub(@"ERROR: D:\x\stuff.squeezer-part-ab12cd.7z : Cannot create") == "ERROR:  : Cannot create"
                && Runner.Reason(@"ERROR: Cannot create folder : D:\x\many.squeezer-part-ab12cd\x" + "\n", "open") == "this archive holds a name Windows cannot keep: \"x\": it was not unpacked",
                Runner.Scrub(@"ERROR: D:\x\stuff.squeezer-part-ab12cd.7z : Cannot create") + " / " + Runner.Reason(@"ERROR: Cannot create folder : D:\x\many.squeezer-part-ab12cd\x" + "\n", "open"));

            // G. a folder of empty folders is packed (folders kept); an archive with one folder is named after the ARCHIVE
            Directory.CreateDirectory(P(@"hollow\a\b"));
            Directory.CreateDirectory(P(@"hollow\c"));
            int hf, hd; long hb;
            Runner.Measure(P("hollow"), out hb, out hf, out hd);
            var hol = new[] { "7z", "zip" }.Select(f => Go(new[] { Pack(P("hollow"), f, P("hollow-" + f)) })[0]).ToList();
            var holBack = hol.Select((x, i) => x.State == WorkState.Done ? Go(new[] { Unpack(x.OutPath, P("hollow-back" + i)) })[0] : x).ToList();
            Check("G. a folder holding only empty folders is packed and opens back the same (7z and zip)", hf == 0 && hd == 3 && hol.All(x => x.State == WorkState.Done)
                && holBack.All(x => x.State == WorkState.Done && Tree(x.OutPath) == Tree(P("hollow"))), string.Join(" | ", hol.Concat(holBack).Select(Why)));
            Directory.CreateDirectory(P(@"g3"));
            Zip(P(@"g3\many.zip"), "m/one.txt", "m/two.txt");
            var g3 = Go(new[] { Unpack(P(@"g3\many.zip"), ""), Unpack(P(@"out\notes.7z"), P("g3b")) });
            Zip(P(@"g3\box.zip"), "report final.pdf");
            Zip(P(@"g3\lot.zip"), "a.txt", "b/c.txt");
            File.WriteAllText(P(@"g3\report final.pdf"), "already there");
            var g3c = Go(new[] { Unpack(P(@"g3\box.zip"), ""), Unpack(P(@"g3\box.zip"), P("g3c")), Unpack(P(@"g3\lot.zip"), "") });
            Check("G. one folder inside -> the archive's name (many.zip with \"m\" -> many); several things -> the archive's name; exactly ONE FILE -> its own name and ending, \"(2)\" if taken",
                g3[0].State == WorkState.Done && g3[0].OutPath == P(@"g3\many") && File.Exists(P(@"g3\many\one.txt")) && g3[1].OutPath == P(@"g3b\notes.txt")
                && g3c[0].OutPath == P(@"g3\report final (2).pdf") && File.ReadAllText(P(@"g3\report final.pdf")) == "already there" && g3c[1].OutPath == P(@"g3c\report final.pdf")
                && g3c[2].OutPath == P(@"g3\lot") && File.Exists(P(@"g3\lot\b\c.txt")), string.Join(" | ", g3.Concat(g3c).Select(Why)));

            // G. results never land inside what is packed in the same run
            Directory.CreateDirectory(P(@"nest\sub"));
            File.WriteAllText(P(@"nest\inner.txt"), Words(rnd, 20000));
            File.WriteAllText(P(@"nest\sub\deep.txt"), "deep");
            var nest = Go(new[] { Pack(P("nest"), "7z", ""), Pack(P(@"nest\inner.txt"), "zip", ""), Pack(P(@"nest\sub"), "zip", P(@"nest\results")) });
            Work nestBack = nest[0].State == WorkState.Done ? Go(new[] { Unpack(nest[0].OutPath, P("nest-back")) })[0] : nest[0];
            Check("G. a folder and a file inside it (and a result folder inside it): the results go beside the folder, the line says so, the archive holds none of them",
                nest.All(x => x.State == WorkState.Done) && nest[1].OutPath == P("inner.zip") && nest[2].OutPath == P("sub.zip") && nest[1].Placed.Contains("beside \"nest\"") && nest[0].Placed == ""
                && nestBack.State == WorkState.Done && FilesIn(nestBack.OutPath) == 2 && !Directory.Exists(P(@"nest\results")), string.Join(" | ", nest.Select(x => Why(x) + " " + x.Placed)) + " | " + Why(nestBack));

            // G. a pause: the line's time and the run's time are counted the same way (pauses left out)
            Work timed = Pack(P("big"), "7z", P("timed"), 0);
            var wallClock = Stopwatch.StartNew();
            bool pausedIt = false;
            Go(new[] { timed }, r =>
            {
                var t = Stopwatch.StartNew();
                while (timed.Progress <= 0.02f && timed.State != WorkState.Done && t.Elapsed.TotalSeconds < 60) Thread.Sleep(10);
                if (timed.State == WorkState.Done) return;
                r.Pause(); pausedIt = true;
                Thread.Sleep(2500);
                r.Resume();
            });
            wallClock.Stop();
            Check("G. after a pause the line's time is the time it worked, the same as the run's", pausedIt && timed.State == WorkState.Done && timed.Seconds <= last.Elapsed + 0.3
                && timed.Seconds < wallClock.Elapsed.TotalSeconds - 2, "line " + timed.Seconds.ToString("0.0") + "s, run " + last.Elapsed.ToString("0.0") + "s, wall " + wallClock.Elapsed.TotalSeconds.ToString("0.0") + "s");

            // sizes: Morpher's words said again the way Explorer counts
            Check("G. one way of counting sizes: Morpher's '20.97 MB' becomes Explorer's '20.0 MB'", Runner.MorpherGoal(20 * 1048576) == "20.97 MB"
                && Fmt.Size(20 * 1048576) == "20.0 MB", Runner.MorpherGoal(20 * 1048576));
        }

        // a stream of zeros of a given length (big test archives without big test files)
        sealed class Zeros : Stream
        {
            readonly long length;
            long at;
            public Zeros(long length) { this.length = length; }
            public override int Read(byte[] b, int o, int c) { int n = (int)Math.Min(c, length - at); Array.Clear(b, o, n); at += n; return n; }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return length; } }
            public override long Position { get { return at; } set { at = value; } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { at = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? at + offset : length + offset; return at; }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
        }

        static int Icacls(params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo("icacls.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string a in args) psi.ArgumentList.Add(a);
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(20000); return p.ExitCode; }
            }
            catch { return -1; }
        }

        static long Biggest(string dir) { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => { try { return new FileInfo(f).Length; } catch { return 0L; } }).DefaultIfEmpty(0).Max() : 0; }

        // ---------------------------------------------------------------- round 3 (2026-12-12): ten reviewers and the second tester
        static void Round3()
        {
            var rnd = new Random(23);
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            // 1. zip efforts on the tester's kind of data: 2,000 small files of random letters from a 40-sign alphabet
            //    (zlib-ng's level 1 does not pack such data at all; the old sample test then stored every file as it is)
            Directory.CreateDirectory(P(@"zip3\letters"));
            for (int d = 0; d < 40; d++)
            {
                Directory.CreateDirectory(P(@"zip3\letters\dir" + d));
                for (int f = 0; f < 50; f++)
                {
                    byte[] b = new byte[rnd.Next(10, 3000)];
                    rnd.NextBytes(b);
                    for (int i = 0; i < b.Length; i++) b[i] = (byte)(60 + b[i] % 40);
                    File.WriteAllBytes(P(@"zip3\letters\dir" + d + @"\f" + f + ".txt"), b);
                }
            }
            Directory.CreateDirectory(P(@"zip3\noise"));
            for (int f = 0; f < 30; f++) { byte[] b = new byte[rnd.Next(1000, 200000)]; rnd.NextBytes(b); File.WriteAllBytes(P(@"zip3\noise\n" + f + ".bin"), b); }
            foreach (string kind in new[] { "letters", "noise" })
            {
                long folder; int nf;
                Runner.Measure(P(@"zip3\" + kind), out folder, out nf);
                var z = Enumerable.Range(0, 3).Select(l => Go(new[] { Pack(P(@"zip3\" + kind), "zip", P(@"zip3\out-" + kind + l), l) })[0]).ToList();
                var s7 = Enumerable.Range(0, 3).Select(l => Go(new[] { Pack(P(@"zip3\" + kind), "7z", P(@"zip3\out7-" + kind + l), l) })[0]).ToList();
                Work back = z[0].State == WorkState.Done ? Go(new[] { Unpack(z[0].OutPath, P(@"zip3\back-" + kind)) })[0] : z[0];
                Info("zip " + kind + ": fast " + z[0].OutBytes + ", normal " + z[1].OutBytes + ", smallest " + z[2].OutBytes + "  ·  7z " + s7[0].OutBytes + " / " + s7[1].OutBytes + " / " + s7[2].OutBytes + "  ·  folder " + folder);
                bool order = z.All(x => x.State == WorkState.Done) && back.State == WorkState.Done && Tree(back.OutPath) == Tree(P(@"zip3\" + kind));
                if (kind == "letters")
                    Check("round 3, zip on data that packs (the tester's kind): smallest <= normal <= fast, every one smaller than the folder (fast < 80 %)", order && z[2].OutBytes <= z[1].OutBytes
                        && z[1].OutBytes <= z[0].OutBytes && z[0].OutBytes < folder * 0.8, string.Join(" / ", z.Select(x => x.OutBytes)) + " of " + folder);
                else
                    Check("round 3, zip on data that cannot be packed: at most a few % bigger than the folder at every effort", order && z.All(x => x.OutBytes <= folder * 1.03),
                        string.Join(" / ", z.Select(x => x.OutBytes)) + " of " + folder);
            }

            // 2. opening: a cut-off gz and tgz, a zip with a damaged entry, a 7z with A.txt and a.txt: refused, never "done"
            Directory.CreateDirectory(P("open3"));
            byte[] text = Encoding.UTF8.GetBytes(Words(rnd, 2000000));
            using (var o = File.Create(P(@"open3\whole.txt.gz"))) using (var g = new GZipStream(o, CompressionLevel.Optimal)) g.Write(text, 0, text.Length);
            byte[] gzAll = File.ReadAllBytes(P(@"open3\whole.txt.gz"));
            File.WriteAllBytes(P(@"open3\cut.txt.gz"), gzAll.Take(gzAll.Length / 2).ToArray());
            Directory.CreateDirectory(P(@"open3\t\tree"));
            File.WriteAllBytes(P(@"open3\t\tree\big.txt"), text);
            File.WriteAllText(P(@"open3\t\tree\small.txt"), "small");
            using (var o = File.Create(P(@"open3\whole.tgz"))) using (var g = new GZipStream(o, CompressionLevel.Optimal)) TarFile.CreateFromDirectory(P(@"open3\t\tree"), g, true);
            byte[] tgzAll = File.ReadAllBytes(P(@"open3\whole.tgz"));
            File.WriteAllBytes(P(@"open3\cut.tgz"), tgzAll.Take(tgzAll.Length / 2).ToArray());
            using (var fs = File.Create(P(@"open3\damaged.zip")))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("ok.txt").Open())) w.Write("fine");
                using (var st = z.CreateEntry("hurt.txt", CompressionLevel.NoCompression).Open()) st.Write(Encoding.ASCII.GetBytes(new string('k', 5000)));
            }
            byte[] zb = File.ReadAllBytes(P(@"open3\damaged.zip"));
            int kAt = Encoding.ASCII.GetString(zb).IndexOf(new string('k', 100), StringComparison.Ordinal);
            zb[kAt + 2000] = (byte)'X';
            File.WriteAllBytes(P(@"open3\damaged.zip"), zb);
            File.WriteAllText(P(@"open3\A.txt"), "the first one");
            File.WriteAllText(P(@"open3\b.txt"), "the second one");
            SevenZip.Run(new[] { "a", "-bso0", "-bsp0", P(@"open3\case.7z"), P(@"open3\A.txt"), P(@"open3\b.txt") });
            SevenZip.Run(new[] { "rn", "-bso0", "-bsp0", P(@"open3\case.7z"), "b.txt", "a.txt" });
            var op = Go(new[] { Unpack(P(@"open3\whole.txt.gz"), P(@"open3\o1")), Unpack(P(@"open3\cut.txt.gz"), P(@"open3\o2")), Unpack(P(@"open3\whole.tgz"), P(@"open3\o3")),
                                Unpack(P(@"open3\cut.tgz"), P(@"open3\o4")), Unpack(P(@"open3\damaged.zip"), P(@"open3\o5")), Unpack(P(@"open3\case.7z"), P(@"open3\o6")) });
            Check("round 3, a whole gz and tgz open; a cut-off gz and tgz are refused (never 'done'), nothing left", op[0].State == WorkState.Done && Hash(op[0].OutPath) == Convert.ToHexString(SHA256.HashData(text))
                && op[2].State == WorkState.Done && op[1].State == WorkState.Failed && op[1].Error.Contains("cut off") && op[3].State == WorkState.Failed && Empty(P(@"open3\o2")) && Empty(P(@"open3\o4")),
                string.Join(" | ", op.Take(4).Select(Why)));
            Check("round 3, a zip with a damaged entry (one byte changed) is refused, nothing left", op[4].State == WorkState.Failed && op[4].Error.Contains("damaged") && Empty(P(@"open3\o5")), Why(op[4]));
            Check("round 3, a .7z holding A.txt and a.txt (one name on Windows) is refused in plain words, nothing left", op[5].State == WorkState.Failed && op[5].Error.Contains("same name on Windows")
                && Empty(P(@"open3\o6")), Why(op[5]));
            Zip(P(@"open3\dotted.zip"), "file.", "other.txt");
            Work dz = Go(new[] { Unpack(P(@"open3\dotted.zip"), P(@"open3\o7")) })[0];
            Check("round 3, a zip entry \"file.\" comes out as \"file\" and the line says that Windows changed 1 name", dz.State == WorkState.Done && File.Exists(Path.Combine(dz.OutPath, "file"))
                && dz.Warn.StartsWith("1 name was changed by Windows"), Why(dz) + " / " + dz.Warn);

            // 3. packing: a folder that cannot be opened is counted; a file only in the cloud is never read; a real link is
            //    told from an ordinary file; many long paths go to 7-Zip through a list file
            Directory.CreateDirectory(P(@"pack3\src\locked"));
            Directory.CreateDirectory(P(@"pack3\src\open"));
            File.WriteAllText(P(@"pack3\src\open\a.txt"), "readable");
            File.WriteAllText(P(@"pack3\src\locked\secret.txt"), "cannot be listed");
            File.WriteAllText(P(@"pack3\src\cloud.txt"), "only in the cloud (pretend)");
            File.SetAttributes(P(@"pack3\src\cloud.txt"), FileAttributes.Offline);
            string me = Environment.UserDomainName + "\\" + Environment.UserName;
            bool denied = Icacls(P(@"pack3\src\locked"), "/deny", me + ":(RD)") == 0;
            List<Work> p3;
            try
            {
                p3 = new[] { "zip", "7z" }.Select(f => Go(new[] { Pack(P(@"pack3\src"), f, P(@"pack3\out-" + f)) })[0]).ToList();
            }
            finally
            {
                Icacls(P(@"pack3\src\locked"), "/remove:d", me);
                File.SetAttributes(P(@"pack3\src\cloud.txt"), FileAttributes.Normal);
            }
            var p3back = p3.Select((x, i) => x.State == WorkState.Done ? Go(new[] { Unpack(x.OutPath, P(@"pack3\back" + i)) })[0] : x).ToList();
            Check("round 3, a folder that cannot be opened is said as not in the archive, and a file only in the cloud is left out unread (zip and 7z)", denied && p3.All(x => x.State == WorkState.Done
                && x.Warn.Contains("1 folder could not be opened (no permission), so what is in it is not in the archive") && x.Warn.Contains("1 file is only in the cloud (OneDrive)"))
                && p3back.All(x => x.State == WorkState.Done && File.Exists(Path.Combine(x.OutPath, @"open\a.txt")) && !File.Exists(Path.Combine(x.OutPath, "cloud.txt"))),
                "denied " + denied + " | " + string.Join(" | ", p3.Concat(p3back).Select(x => Why(x) + " / " + x.Warn)));
            bool linkTold = true;
            if (Junction(P(@"pack3\jn"), P(@"pack3\src")))
                linkTold = Runner.IsLink(new DirectoryInfo(P(@"pack3\jn"))) && !Runner.IsLink(new DirectoryInfo(P(@"pack3\src"))) && !Runner.IsLink(new FileInfo(P(@"pack3\src\open\a.txt")))
                           && Runner.CloudOnly((FileAttributes)0x400000) && Runner.CloudOnly(FileAttributes.Offline) && !Runner.CloudOnly(FileAttributes.ReparsePoint | FileAttributes.Archive);
            try { Directory.Delete(P(@"pack3\jn"), false); } catch { }
            Check("round 3, only a real link is a link (a junction yes; a folder or file no); a reparse mark alone is not 'cloud'", linkTold);
            string longDir = P(@"pack3\" + new string('d', 90));
            Directory.CreateDirectory(longDir);
            var longWorks = new List<Work>();
            for (int i = 0; i < 400; i++)
            {
                string f = Path.Combine(longDir, i.ToString("000") + new string('n', 90) + ".txt");
                File.WriteAllText(f, "long " + i);
                longWorks.Add(Pack(f, "7z", P(@"pack3\long-out"), 0, "long"));
            }
            var lw = Go(longWorks);
            Work lb = lw[0].State == WorkState.Done ? Go(new[] { Unpack(lw[0].OutPath, P(@"pack3\long-back")) })[0] : lw[0];
            Check("round 3, 400 long paths (about 80,000 characters) into ONE .7z: done through a list file, all 400 inside", lw.All(x => x.State == WorkState.Done) && lb.State == WorkState.Done
                && FilesIn(lb.OutPath) == 400, Why(lw[0]) + " | " + Why(lb));

            // 4. stops: a stop during the size search keeps the best finished result; a pause holds inside one huge
            //    zip entry and inside a big tar.gz, and a stop there leaves nothing
            MediaInfo cells = Prober.Read(P(@"media\cells.jpg"));
            Work sf = new Work { Path = cells.Path, Size = cells.Size, What = What.Shrink, Media = cells, MaxBytes = 10 * 1024, OutDir = P("stopfit") };
            bool searching = false;
            Go(new[] { sf }, r =>
            {
                var t = Stopwatch.StartNew();
                while (t.Elapsed.TotalSeconds < 60 && sf.State != WorkState.Done && sf.State != WorkState.Failed)
                {
                    if (Directory.Exists(P("stopfit")) && Directory.GetFiles(P("stopfit"), "closer-*", SearchOption.AllDirectories).Length > 0) { searching = true; break; }
                    Thread.Sleep(5);
                }
                r.Cancel();
            });
            Check("round 3, a stop during the size search keeps the finished result that fits (it is not thrown away)", searching && sf.State == WorkState.Done && File.Exists(sf.OutPath)
                && sf.OutBytes > 0 && sf.OutBytes <= sf.MaxBytes && NoParts(P("stopfit")), "searching " + searching + " | " + Why(sf) + " " + sf.OutBytes);

            const long huge = 700L * 1024 * 1024;
            using (var fs = File.Create(P(@"open3\huge.zip")))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            using (var st = z.CreateEntry("huge.bin", CompressionLevel.Fastest).Open()) new Zeros(huge).CopyTo(st);
            using (var fs = File.Create(P(@"open3\huge.tgz")))
            using (var g = new GZipStream(fs, CompressionLevel.Fastest))
            using (var tw = new TarWriter(g))
                tw.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "huge/huge.bin") { DataStream = new Zeros(huge) });
            foreach (string a in new[] { "huge.zip", "huge.tgz" })
            {
                string outDir = P(@"open3\h-" + a.Replace('.', '-'));
                Work hw = Unpack(P(@"open3\" + a), outDir);
                long l1 = -1, l2 = -2;
                bool paused = false;
                Go(new[] { hw }, r =>
                {
                    var t = Stopwatch.StartNew();
                    while ((hw.State == WorkState.Running && Biggest(outDir) < 60L * 1024 * 1024) || hw.State == WorkState.Waiting) { if (t.Elapsed.TotalSeconds > 60) break; Thread.Sleep(5); }
                    if (hw.State != WorkState.Running) return;
                    r.Pause(); paused = true;
                    Thread.Sleep(400);
                    l1 = Biggest(outDir);
                    Thread.Sleep(900);
                    l2 = Biggest(outDir);
                    r.Cancel();
                });
                Check("round 3, " + a + " with one 700 MB file: a pause holds inside it, a stop there leaves nothing", paused && l1 == l2 && l1 < huge && hw.State == WorkState.Stopped && Empty(outDir),
                    "paused " + paused + ", " + l1 + " then " + l2 + " | " + Why(hw));
            }
            try { File.Delete(P(@"open3\huge.zip")); File.Delete(P(@"open3\huge.tgz")); } catch { }
        }

        public static int Run(string work, string outFile)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                W = Path.GetFullPath(work);
                if (!W.Contains("squeezer", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'squeezer' in its path (it gets wiped)");
                FreshTestFolder(W);
                Directory.CreateDirectory(P(@"in\stuff\sub"));
                Directory.CreateDirectory(P(@"in\stuff\empty"));
                Directory.CreateDirectory(P(@"in\stuff\deep\deeper"));
                Directory.CreateDirectory(P(@"in\more"));
                var rnd = new Random(7);
                File.WriteAllText(P(@"in\stuff\a.txt"), string.Join("\r\n", Enumerable.Range(0, 9000).Select(i => "line " + i + " of a text that packs very well")));
                byte[] noise = new byte[300000];
                rnd.NextBytes(noise);
                File.WriteAllBytes(P(@"in\stuff\b.bin"), noise);
                File.WriteAllText(P(@"in\stuff\sub\été 夏 (x).txt"), "names with accents and other alphabets");
                File.WriteAllText(P(@"in\stuff\deep\deeper\c.txt"), "deep inside");
                File.WriteAllText(P(@"in\more\m.txt"), string.Join("\n", Enumerable.Range(0, 2000).Select(i => "more " + i)));
                File.WriteAllText(P(@"in\notes.txt"), string.Join("\n", Enumerable.Range(0, 3000).Select(i => "a note, number " + i)));
                string before = Tree(P("in"));
                long stuffSize;
                int stuffFiles;
                Runner.Measure(P(@"in\stuff"), out stuffSize, out stuffFiles);

                // ---------------------------------------------------------------- the engine
                // the language tables themselves: places, brackets, capitals, …, no clash between Squeezer's and Morpher's
                List<string> words = Lang.Check();
                Check("the French table is sound (Lang.Check is empty)", words.Count == 0, string.Join(" | ", words.Take(5)));

                string z7 = SevenZip.Find();
                Check("engine: 7-Zip is unpacked and is the checked file", File.Exists(z7) && Hash(z7) == SevenZip.Sha256 && new FileInfo(z7).Length == SevenZip.Size, z7);
                Check("a folder is measured: 4 files, links not followed", stuffFiles == 4 && stuffSize > 600000, stuffFiles + " files, " + stuffSize);
                Check("archives are told apart by their name", Archives.KindOf("a.7z") == "7z" && Archives.KindOf("A.ZIP") == "zip" && Archives.KindOf("x.tar.gz") == "tgz" && Archives.KindOf("x.tgz") == "tgz"
                    && Archives.KindOf("x.tar") == "tar" && Archives.KindOf("n.txt.gz") == "gz" && Archives.KindOf("x.rar") == "rar" && Archives.KindOf("x.txt") == "" && !Archives.CanOpen("x.rar")
                    && Archives.BaseName(@"C:\a\photos.tar.gz") == "photos" && Archives.BaseName("n.txt.gz") == "n.txt" && Archives.BaseName("my.files.7z") == "my.files");

                // ---------------------------------------------------------------- pack and open again: 7z
                Work p7 = Go(new[] { Pack(P(@"in\stuff"), "7z", P("out"), 2) })[0];
                Check("folder -> 7z: smaller, checked, named after the folder", p7.State == WorkState.Done && Path.GetFileName(p7.OutPath) == "stuff.7z" && p7.OutBytes > 0 && p7.OutBytes < stuffSize * 0.6
                    && p7.Note.Contains("checked") && last.Percent == 100, Why(p7) + " " + p7.OutBytes + " of " + stuffSize);
                Work u7 = Go(new[] { Unpack(p7.OutPath, P("back7")) })[0];
                Check("7z -> folder: the same files, names, empty folder and all; one folder inside = that folder (no stuff\\stuff)", u7.State == WorkState.Done && u7.OutPath == P(@"back7\stuff")
                    && Tree(u7.OutPath) == Tree(P(@"in\stuff")) && u7.Note == "4 files", Why(u7));

                // ---------------------------------------------------------------- zip
                Work pz = Go(new[] { Pack(P(@"in\stuff"), "zip", P("out"), 2) })[0];
                Check("folder -> zip: smaller, checked", pz.State == WorkState.Done && Path.GetFileName(pz.OutPath) == "stuff.zip" && pz.OutBytes < stuffSize * 0.7 && pz.Note.Contains("checked"), Why(pz) + " " + pz.OutBytes);
                Work uz = Go(new[] { Unpack(pz.OutPath, P("backzip")) })[0];
                Check("zip -> folder: the same files, names, empty folder and all", uz.State == WorkState.Done && uz.OutPath == P(@"backzip\stuff") && Tree(uz.OutPath) == Tree(P(@"in\stuff")), Why(uz));
                Check("7z is the smaller of the two", p7.OutBytes < pz.OutBytes, p7.OutBytes + " vs " + pz.OutBytes);

                // ---------------------------------------------------------------- one file; several things in one archive
                Work pf = Go(new[] { Pack(P(@"in\notes.txt"), "7z", P("out")) })[0];
                Work uf = pf.State == WorkState.Done ? Go(new[] { Unpack(pf.OutPath, P("backfile")) })[0] : pf;
                Check("one file -> notes.7z -> notes.txt again (one file inside = that file)", pf.State == WorkState.Done && Path.GetFileName(pf.OutPath) == "notes.7z" && uf.State == WorkState.Done
                    && uf.OutPath == P(@"backfile\notes.txt") && Hash(uf.OutPath) == Hash(P(@"in\notes.txt")), Why(pf) + " | " + Why(uf));
                foreach (string fmt in new[] { "7z", "zip" })
                {
                    var g = Go(new[] { Pack(P(@"in\stuff"), fmt, P("group"), 0, "g"), Pack(P(@"in\more"), fmt, P("group"), 0, "g"), Pack(P(@"in\notes.txt"), fmt, P("group"), 0, "g") });
                    Work ug = g[0].State == WorkState.Done ? Go(new[] { Unpack(g[0].OutPath, P("backgroup-" + fmt)) })[0] : g[0];
                    Check("3 things -> ONE " + fmt + ", named after the folder they sit in; opened again it holds all three", g.All(x => x.State == WorkState.Done) && g.Select(x => x.OutPath).Distinct().Count() == 1
                        && Path.GetFileName(g[0].OutPath) == "in." + fmt && ug.State == WorkState.Done && ug.OutPath == P(@"backgroup-" + fmt + @"\in") && Tree(ug.OutPath) == before, string.Join(" | ", g.Select(Why)) + " | " + Why(ug));
                }
                Directory.CreateDirectory(P(@"elsewhere\stuff"));
                File.WriteAllText(P(@"elsewhere\stuff\x.txt"), "another folder with the same name");
                var clash = Go(new[] { Pack(P(@"in\stuff"), "7z", P("clash"), 0, "g"), Pack(P(@"elsewhere\stuff"), "7z", P("clash"), 0, "g") });
                Check("two things with the same name cannot share an archive: refused with the reason, nothing made", clash.All(x => x.State == WorkState.Failed && x.Error.Contains("same") == false && x.Error.Contains("called"))
                    && (!Directory.Exists(P("clash")) || Directory.GetFileSystemEntries(P("clash")).Length == 0), Why(clash[0]));

                // ---------------------------------------------------------------- never overwrites
                Work again = Go(new[] { Pack(P(@"in\stuff"), "7z", P("out")) })[0];
                Work again2 = Go(new[] { Unpack(p7.OutPath, P("back7")) })[0];
                Check("never overwrites: a second archive is stuff (2).7z, a second opening is stuff (2)", again.State == WorkState.Done && Path.GetFileName(again.OutPath) == "stuff (2).7z"
                    && again2.State == WorkState.Done && again2.OutPath == P(@"back7\stuff (2)") && Tree(P(@"back7\stuff")) == Tree(P(@"in\stuff")), Why(again) + " | " + Why(again2));
                Work beside = Go(new[] { Pack(P(@"in\more"), "zip", "") })[0];
                Check("no folder chosen: the archive lands next to the original", beside.State == WorkState.Done && beside.OutPath == P(@"in\more.zip"), Why(beside));
                File.Delete(P(@"in\more.zip"));

                // ---------------------------------------------------------------- tar, tar.gz, gz
                TarFile.CreateFromDirectory(P(@"in\stuff"), P("stuff.tar"), true);
                using (var i = File.OpenRead(P("stuff.tar")))
                using (var o = File.Create(P("stuff.tar.gz")))
                using (var gz = new GZipStream(o, CompressionLevel.Fastest)) i.CopyTo(gz);
                using (var i = File.OpenRead(P(@"in\notes.txt")))
                using (var o = File.Create(P("notes.txt.gz")))
                using (var gz = new GZipStream(o, CompressionLevel.Fastest)) i.CopyTo(gz);
                var others = Go(new[] { Unpack(P("stuff.tar"), P("backtar")), Unpack(P("stuff.tar.gz"), P("backtgz")), Unpack(P("notes.txt.gz"), P("backgz")) });
                Check("tar, tar.gz and gz are opened too", others.All(x => x.State == WorkState.Done) && Tree(P(@"backtar\stuff")) == Tree(P(@"in\stuff")) && Tree(P(@"backtgz\stuff")) == Tree(P(@"in\stuff"))
                    && others[2].OutPath == P(@"backgz\notes.txt") && Hash(others[2].OutPath) == Hash(P(@"in\notes.txt")), string.Join(" | ", others.Select(Why)));

                // ---------------------------------------------------------------- archives that are not what they should be
                using (var fs = File.Create(P("trap.zip")))
                using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    using (var s = new StreamWriter(z.CreateEntry("ok.txt").Open())) s.Write("fine");
                    using (var s = new StreamWriter(z.CreateEntry("../../escaped.txt").Open())) s.Write("should never land outside");
                }
                Work trap = Go(new[] { Unpack(P("trap.zip"), P(@"trapout\inner")) })[0];
                Check("an archive that tries to write outside its folder: refused, nothing kept, nothing outside", trap.State == WorkState.Failed && trap.Error.Contains("outside") && !File.Exists(P("escaped.txt"))
                    && !File.Exists(P(@"trapout\escaped.txt")) && Directory.GetFileSystemEntries(P(@"trapout\inner")).Length == 0, Why(trap));
                SevenZip.Run(new[] { "a", "-pSecret", "-mhe=on", "-bso0", "-bsp0", P("locked.7z"), P(@"in\notes.txt") });
                File.WriteAllText(P("fake.rar"), "Rar!");
                File.WriteAllText(P("broken.7z"), "this is not an archive at all, whatever the name says");
                File.WriteAllText(P("broken.zip"), "neither is this");
                var bad = Go(new[] { Unpack(P("locked.7z"), P("bad")), Unpack(P("fake.rar"), P("bad")), Unpack(P("broken.7z"), P("bad")), Unpack(P("broken.zip"), P("bad")) });
                Check("a password-protected archive: says so", File.Exists(P("locked.7z")) && bad[0].State == WorkState.Failed && bad[0].Error.Contains("password"), Why(bad[0]));
                Check("rar: says it cannot; damaged archives: say so; nothing is left behind", bad[1].State == WorkState.Failed && bad[1].Error.Contains("rar") && bad[2].State == WorkState.Failed && bad[2].Error.Contains("damaged")
                    && bad[3].State == WorkState.Failed && bad[3].Error.Contains("damaged") && Directory.GetFileSystemEntries(P("bad")).Length == 0, string.Join(" | ", bad.Select(Why)));

                // ---------------------------------------------------------------- a file that is in use
                foreach (string fmt in new[] { "zip", "7z" })
                {
                    Work lw;
                    using (new FileStream(P(@"in\stuff\a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        lw = Go(new[] { Pack(P(@"in\stuff"), fmt, P("inuse")) })[0];
                    Work lu = lw.State == WorkState.Done ? Go(new[] { Unpack(lw.OutPath, P("inuse-back-" + fmt)) })[0] : lw;
                    Check("a file in use while packing (" + fmt + "): the archive is made, and it says loudly which part is missing", lw.State == WorkState.Done && lw.Warn == "1 file could not be read, so it is not in the archive. close what uses it and pack again" && lu.State == WorkState.Done && !File.Exists(Path.Combine(lu.OutPath, "a.txt")) && File.Exists(Path.Combine(lu.OutPath, "b.bin")), Why(lw) + " | " + Why(lu));
                }

                // ---------------------------------------------------------------- pause and stop
                Directory.CreateDirectory(P("big"));
                byte[] chunk = new byte[24 * 1024 * 1024];
                for (int i = 0; i < 5; i++) { rnd.NextBytes(chunk); File.WriteAllBytes(P(@"big\part" + i + ".bin"), chunk); }
                foreach (string fmt in new[] { "7z", "zip" })
                {
                    Work big = Pack(P("big"), fmt, P("stop-" + fmt), 2);
                    bool froze = false, moved = false, part = false;
                    Go(new[] { big }, r =>
                    {
                        var t = Stopwatch.StartNew();
                        while (big.Progress <= 0.02f && t.Elapsed.TotalSeconds < 60) Thread.Sleep(30);
                        part = Directory.Exists(P("stop-" + fmt)) && Directory.GetFiles(P("stop-" + fmt)).Any(f => f.Contains(Runner.PartMark));
                        r.Pause();
                        Thread.Sleep(600);
                        float at = big.Progress;
                        Thread.Sleep(1200);
                        froze = big.Progress == at && r.Paused;
                        r.Resume();
                        t.Restart();
                        while (big.Progress <= at && t.Elapsed.TotalSeconds < 30) Thread.Sleep(30);
                        moved = big.Progress > at;
                        r.Cancel();
                    });
                    Check("pause freezes the packing (" + fmt + "), resume carries on, stop leaves nothing unfinished behind", froze && moved && part && big.State == WorkState.Stopped
                        && Directory.GetFileSystemEntries(P("stop-" + fmt)).Length == 0, "froze " + froze + ", moved " + moved + ", part seen " + part + ", " + big.State);
                }
                Check("no engine left running after a stop", Process.GetProcessesByName("7zr").All(p => { try { return !string.Equals(p.MainModule.FileName, z7, StringComparison.OrdinalIgnoreCase); } catch { return true; } }));

                // ---------------------------------------------------------------- pictures, video, sound made smaller (Morpher's engine)
                var make = new Func<string[], bool>(args =>
                {
                    var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                    full.AddRange(args);
                    return Ffmpeg.Capture(full, 120000).ExitCode == 0;
                });
                Directory.CreateDirectory(P("media"));
                bool ok = make(new[] { "-f", "lavfi", "-i", "testsrc2=size=1280x720", "-frames:v", "1", "-q:v", "2", P(@"media\photo.jpg") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=6", "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P(@"media\clip.mp4") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc=size=320x240:rate=12:duration=2", P(@"media\loop.gif") });
                ok &= make(new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=2", P(@"media\tone.wav") });
                var media = new[] { "photo.jpg", "clip.mp4", "loop.gif", "tone.wav" }.Select(n => Prober.Read(P(@"media\" + n))).ToArray();
                Check("media samples made and read", ok && media[0].Kind == Kind.Picture && media[1].Kind == Kind.Video && media[2].Kind == Kind.Animation && media[3].Kind == Kind.Audio
                    && Formats.Same(media[0]).Id == "jpg" && Formats.Same(media[1]).Id == "mp4" && Formats.Same(media[2]).Id == "gif" && Formats.Same(media[3]) == null);
                var small = Go(media.Select(m => new Work { Path = m.Path, Size = m.Size, What = What.Shrink, Media = m, MaxBytes = m.Size / 2, OutDir = P("small") }));
                Check("a picture, a video and a gif are made half their size, in their own format, as name (smaller)", small.Take(3).All(x => x.State == WorkState.Done && x.OutBytes > 0 && x.OutBytes <= x.Size / 2)
                    && Path.GetFileName(small[0].OutPath) == "photo (smaller).jpg" && Path.GetFileName(small[1].OutPath) == "clip (smaller).mp4" && Path.GetFileName(small[2].OutPath) == "loop (smaller).gif"
                    && Prober.Read(small[1].OutPath).VideoCodec == "h264" && small[1].Note.Contains("made to fit"), string.Join(" | ", small.Select(x => Why(x) + " " + x.OutBytes + "/" + x.Size)));
                Check("a wav keeps every bit: it says it cannot be made smaller as it is", small[3].State == WorkState.Failed && small[3].Error.Contains("cannot be made smaller"), Why(small[3]));
                Check("the run ends at 100 % with everything counted", last.Percent == 100 && last.Done == 3 && last.Failed == 1 && last.Left == 0 && last.BytesOut > 0, last.Percent + " " + last.Done + " " + last.Failed);

                AfterReview(stuffSize);
                RealUse();
                Round3();

                Check("the originals were only ever read", Tree(P("in")) == before);
                Check("nothing unfinished anywhere", NoParts(W));
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { Check("self-test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add((failed == 0 ? "SELFTEST PASS (" + passed + " checks" : "SELFTEST FAIL (" + failed + " failed, " + passed + " passed") + ") in " + Fmt.Time(clock.Elapsed.TotalSeconds));
            try { File.WriteAllLines(outFile, lines); } catch { }
            return failed == 0 ? 0 : 1;
        }
    }
}
