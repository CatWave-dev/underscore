using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Finder
{
    // Finder.exe --selftest <workFolder> <resultFile>
    // Real folders and files are made in the work folder, read, and searched; a big made-up store checks speed and memory.
    // Nothing outside the work folder is read or written.
    internal static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed, passed;
        static string W;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static Store big, real;
        static string realPlace;

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (!string.IsNullOrEmpty(detail) ? "   [" + detail + "]" : ""));
        }

        static void Skip(string name, string why) { lines.Add("SKIP  " + name + "   [" + why + "]"); }

        static string P(string name) { return Path.Combine(W, name); }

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
                Directory.Delete(Store.Long(dir), true);            // .NET removes links inside as links, never following them
            }
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, TestMark), "made by a Finder test: this folder may be wiped by the next test");
        }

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

        static Store Read(string root, bool systemToo, string windowsDir, out Reader r)
        {
            r = new Reader(new[] { root }, systemToo) { WindowsDir = windowsDir };
            r.Run();
            return r.Store;
        }

        static List<string> Find(Store s, string text, int kind = 0, int size = 0, int changed = 0, SortBy by = SortBy.Best, bool down = false)
        {
            Result r = Search.Run(s, Query.Parse(text, kind, size, changed), by, down, CancellationToken.None);
            return r.Ids.Select(id => s.Name(id).ToString()).ToList();
        }

        static string J(IEnumerable<string> names) { return string.Join(" | ", names); }

        static bool Same(IEnumerable<string> got, params string[] want)
        {
            return new HashSet<string>(got).SetEquals(want) && got.Count() == want.Length;
        }

        static void Write(string path, string text) { File.WriteAllText(Store.Long(path), text); }

        public static int Run(string work, string outFile)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                W = Path.GetFullPath(work);
                if (!W.Contains("finder", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'finder' in its path (it gets wiped)");
                FreshTestFolder(W);
                Guard();
                Parsing();
                RealFolders();
                MadeUp();
                Kept();
                PlacesWords();
                Duplicates();
                DupProgress();
                DupLikely();
                DupDeleteRules();
                ReviewEngine();
                RealUseEngine();
                Round3Engine();
                Language();
            }
            catch (Exception ex) { failed++; lines.Add("FAIL  the self-test stopped: " + ex); }
            lines.Add(failed == 0 ? "SELFTEST PASS (" + passed + " checks, " + clock.Elapsed.TotalSeconds.ToString("0.0", Inv) + "s)" : "SELFTEST FAIL (" + failed + " of " + (failed + passed) + ")");
            try { File.WriteAllLines(outFile, lines); } catch { }
            return failed == 0 ? 0 : 1;
        }

        // French (2026-12-13): the tables are sound, and numbers, sizes, ages read the French way; what is kept on disk does
        // not depend on the language. Runs last, alone; the language it started with is put back.
        static void Language()
        {
            var bad = Lang.Check();
            Check("the language tables are sound (places, brackets, capitals, …, no clash)", bad.Count == 0, string.Join(" | ", bad.Take(5)));
            string was = Lang.Current;
            try
            {
                Lang.Set("fr");
                var now = new DateTime(2026, 12, 11, 12, 0, 0);
                string size = Fmt.Size(1_294_336_000), n = Fmt.N(1240), age = Words.Age(now.AddDays(-3), now), one = Words.Age(now.AddDays(-1).Date.AddHours(9), now);
                string found1 = Fmt.Pl(1, Lang.T("{0} found", "one"), Lang.T("{0} found"), Fmt.N(1)), found7 = Fmt.Pl(7, Lang.T("{0} found", "one"), Lang.T("{0} found"), Fmt.N(7));
                Check("French: \"1,21 Go\", \"1 240\", \"lu il y a 3 jours\", \"1 trouvé\" / \"7 trouvés\", a size typed either way",
                    size == "1,21 Go" && n == "1 240" && age == "lu il y a 3 jours" && one == "lu hier 09:00" && found1 == "1 trouvé" && found7 == "7 trouvés"
                    && Lang.ReadUnit("mo") == "MB" && Lang.ReadUnit("MB") == "MB",
                    size + " / " + n + " / " + age + " / " + one + " / " + found1 + " / " + found7);
                // the filters are kept by number: the French menu shows other words for the same numbers
                Check("French: the filters' words are shown by number (settings keep numbers only)", Lang.T(Query.SizeWords[2]) == "plus de 100 Mo" && Query.SizeWords[2] == "over 100 MB"
                    && Lang.T(Kinds.Words[2]) == "images" && Kinds.Words[2] == "pictures", Lang.T(Query.SizeWords[2]));
            }
            finally { Lang.Set(was); }
        }

        static void Guard()
        {
            Directory.CreateDirectory(P(@"guard\precious"));
            File.WriteAllText(P(@"guard\precious\keep.txt"), "not the test's");
            bool refused = false;
            try { FreshTestFolder(P(@"guard\precious")); } catch (Exception ex) { refused = ex.Message.StartsWith("REFUSED"); }
            FreshTestFolder(P(@"guard\fresh"));
            File.WriteAllText(P(@"guard\fresh\old.txt"), "from an earlier test");
            FreshTestFolder(P(@"guard\fresh"));
            Check("test folder guard: an unmarked folder is refused and kept; a marked one is wiped and marked again", refused && File.Exists(P(@"guard\precious\keep.txt"))
                && !File.Exists(P(@"guard\fresh\old.txt")) && File.Exists(Path.Combine(P(@"guard\fresh"), TestMark)));
        }

        static void Parsing()
        {
            Query q = Query.Parse("beach \"two words\" *.png .mp4 photos\\2024 -dash b?ach \"a\\b\"");
            Check("what is typed is taken apart: words, \"pieces\", patterns, endings, path words", J(q.Words) == "beach | two words | -dash" && J(q.Patterns) == "b?ach"
                && J(q.Endings) == ".png | .mp4" && J(q.PathWords) == "photos\\2024 | a\\b", J(q.Words) + " / " + J(q.Patterns) + " / " + J(q.Endings) + " / " + J(q.PathWords));
            Check("nothing typed and no filter = nothing to search; a filter alone is a search", Query.Parse("   ").Nothing && !Query.Parse("", 3).Nothing && !Query.Parse("", 0, 0, 2).Nothing
                && Query.Parse("\"\"").Nothing);
            Check("the order: the name itself, begins with, a word begins with (also a capital inside), anywhere",
                Search.TierAt("beach.mp4", 0, 5) == 0 && Search.TierAt("beach", 0, 5) == 0 && Search.TierAt("Beach party.png", 0, 5) == 1 && Search.TierAt("holiday beach", 8, 5) == 2
                && Search.TierAt("myBeach.txt", 2, 5) == 2 && Search.TierAt("sunbeach", 3, 5) == 3 && Search.TierAt("beach.tar.gz", 0, 5) == 1);
            Check("kinds by ending", Kinds.Of("a.JPG") == Kind.Picture && Kinds.Of("x.tar.gz") == Kind.Archive && Kinds.Of("noext") == Kind.Other && Kinds.Of("trailing dot.") == Kind.Other
                && Kinds.Of("song.Mp3") == Kind.Sound && Kinds.Of("film.mkv") == Kind.Video && Kinds.Of("setup.exe") == Kind.Program && Kinds.Of(".gitignore") == Kind.Other);
            var marks = Search.Marks("holiday beach.jpg", Query.Parse("beach holi"));
            var ending = Search.Marks("clip.MP4", Query.Parse(".mp4"));
            var touching = Search.Marks("clip.MP4", Query.Parse(".mp4 clip"));
            Check("the matched parts of a name (shown brighter); parts that touch become one", marks.Count == 2 && marks[0].Key == 0 && marks[0].Value == 4 && marks[1].Key == 8 && marks[1].Value == 5
                && ending.Count == 1 && ending[0].Key == 4 && ending[0].Value == 4 && touching.Count == 1 && touching[0].Key == 0 && touching[0].Value == 8,
                string.Join(",", marks.Concat(ending).Concat(touching).Select(m => m.Key + "+" + m.Value)));
            string mid = Fmt.Middle(@"C:\Users\someone\Documents\projects\2026\a very long folder name\inside", 30);
            Check("a long folder is shortened in the middle, the drive and the end stay", mid.Length == 30 && mid.StartsWith(@"C:\Users") && mid.EndsWith(@"\inside") && mid.Contains("…"), mid);
            var f = new List<bool> { false };
            var k = new List<Kind> { Kind.Video };
            Check("send-to rules: what each tool accepts", HubLink.Fits("morpher", f, k) && HubLink.Fits("cutter", f, k) && !HubLink.Fits("sizer", f, k) && HubLink.Fits("renamer", f, k)
                && HubLink.Fits("sizer", new List<bool> { true }, new List<Kind> { Kind.Folder }) && !HubLink.Fits("morpher", new List<bool> { true }, new List<Kind> { Kind.Folder })
                && !HubLink.Fits("cutter", new List<bool> { false, false }, new List<Kind> { Kind.Video, Kind.Picture }) && HubLink.Fits("morpher", new List<bool> { false, false }, new List<Kind> { Kind.Video, Kind.Picture })
                && !HubLink.Fits("morpher", f, new List<Kind> { Kind.Document }) && !HubLink.Fits("hauler", new List<bool>(), new List<Kind>()));
        }

        static void RealFolders()
        {
            string place = P("place");
            var dirs = new List<string>();
            Action<string> dir = d => { Directory.CreateDirectory(Store.Long(Path.Combine(place, d))); dirs.Add(Path.Combine(place, d)); };
            foreach (string d in new[] { "photos", "videos", "music", "docs", "archive", "tools", "odd", "$Recycle.Bin", "System Volume Information", "Windows", "deep" }) dir(d);
            string deep = "deep";
            for (int i = 0; i < 8; i++) { deep += "\\segment of a long path, number " + i + " (40 chars)"; dir(deep); }
            Func<string, string> F = n => Path.Combine(place, n);
            Write(F(@"photos\holiday beach.jpg"), "picture");
            Write(F(@"photos\Beach party.png"), "picture 2");
            Write(F(@"photos\party at the beach.jpg"), "picture 3");
            File.WriteAllBytes(F(@"videos\beach.mp4"), new byte[2 * 1024 * 1024 + 10]);
            Write(F(@"videos\clip.MP4"), "small video");
            Write(F(@"music\waves on the beach.mp3"), "sound");
            Write(F(@"docs\notes about beach.txt"), "notes");
            Write(F(@"docs\report 2024.docx"), "report");
            Write(F(@"docs\BeachHouse plans.pdf"), "plans");
            Write(F(@"docs\sunbeach.txt"), "sun");
            Write(F(@"archive\old stuff.zip"), "zip");
            Write(F(@"tools\setup.exe"), "exe");
            Write(F(@"odd\🎉 party.txt"), "emoji");
            Write(F(@"odd\trailing dot."), "a name ending in a dot");
            Write(F(@"odd\trailing space "), "a name ending in a space");
            Write(F(@"odd\-dash start.txt"), "a leading dash");
            Write(F(@"odd\a&b #1 (x) %20.txt"), "signs");
            Write(F(@"$Recycle.Bin\binned.txt"), "left out");
            Write(F(@"System Volume Information\svi.txt"), "left out");
            Write(F(@"Windows\winfile.txt"), "left out");
            string deepFile = F(deep + "\\deep target.txt");
            Write(deepFile, "far down");
            bool linked = Junction(F("link"), F("photos"));

            // changed times: everything old, a few recent ones
            DateTime now = DateTime.Now;
            foreach (string file in Directory.EnumerateFiles(Store.Long(place), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                File.SetLastWriteTime(file, now.AddDays(-800));
            File.SetLastWriteTime(F(@"photos\Beach party.png"), now);
            File.SetLastWriteTime(F(@"videos\beach.mp4"), now.AddDays(-3));
            File.SetLastWriteTime(F(@"music\waves on the beach.mp3"), now.AddDays(-20));
            File.SetLastWriteTime(F(@"photos\holiday beach.jpg"), now.AddDays(-200));
            for (int i = dirs.Count - 1; i >= 0; i--) Directory.SetLastWriteTime(Store.Long(dirs[i]), now.AddDays(-800));

            Reader rd;
            Store s = Read(place, false, F("Windows"), out rd);
            real = s;
            realPlace = place;
            var all = Enumerable.Range(0, s.Count).Select(id => s.Name(id).ToString()).ToList();
            int expected = 1 + 8 + 8 + (linked ? 1 : 0) + 18;       // the place, 8 folders, 8 deep ones, the link, 18 files
            Check("a folder is read: everything listed, nothing unreadable", rd.Done && rd.Error == "" && rd.Denied == 0 && s.Count == expected, s.Count + " of " + expected + " " + rd.Error);
            Check("left out: the Recycle Bin, System Volume Information, the system drive's Windows folder (and what is inside)",
                !all.Contains("$Recycle.Bin") && !all.Contains("System Volume Information") && !all.Contains("Windows") && !all.Contains("binned.txt") && !all.Contains("svi.txt") && !all.Contains("winfile.txt"));
            Reader rs;
            Store sys = Read(place, true, F("Windows"), out rs);
            var allSys = Enumerable.Range(0, sys.Count).Select(id => sys.Name(id).ToString()).ToList();
            Check("…and read with \"system things too\"", allSys.Contains("$Recycle.Bin") && allSys.Contains("binned.txt") && allSys.Contains("svi.txt") && allSys.Contains("winfile.txt") && sys.Count == expected + 6, sys.Count.ToString());

            Check("every word must be in the name, any order, upper/lower case does not matter", J(Find(s, "BEACH holiday")) == "holiday beach.jpg" && J(Find(s, "Holi BEA")) == "holiday beach.jpg", J(Find(s, "BEACH holiday")));
            Check("\"double quotes\" make one piece, the space included", J(Find(s, "\"at the beach\"")) == "party at the beach.jpg" && J(Find(s, "\"beach party\"")) == "Beach party.png", J(Find(s, "\"beach party\"")));
            Check("a word with * or ? is matched against the whole name", J(Find(s, "b*.png")) == "Beach party.png" && Same(Find(s, "?each*"), "beach.mp4", "Beach party.png", "BeachHouse plans.pdf")
                && Find(s, "*.pn").Count == 0, J(Find(s, "?each*")));
            Check("a word starting with a dot is the ending", Same(Find(s, ".mp4"), "beach.mp4", "clip.MP4") && J(Find(s, ".mp4 beach")) == "beach.mp4" && Find(s, ".mp").Count == 0, J(Find(s, ".mp4")));
            Query his = Query.Parse(".*exe,discord"), mix = Query.Parse("beach, .jpg;.png  *.gif \"a,b\" ,, ;");
            Check("several terms at once, told apart by spaces, commas or semicolons: his '.*exe,discord' = ends with exe AND has discord in the name",
                J(his.Words) == "discord" && J(his.Endings) == "exe" && his.Patterns.Length == 0 && J(mix.Words) == "beach | a,b" && J(mix.Endings) == ".jpg | .png | .gif" && mix.Patterns.Length == 0,
                J(his.Words) + " / " + J(his.Endings) + " / " + J(mix.Words) + " / " + J(mix.Endings));
            Check("several endings are either / or, and the words still narrow it down: '.jpg .png beach' = beach pictures of both kinds",
                Same(Find(s, ".jpg, .png, beach"), "holiday beach.jpg", "Beach party.png", "party at the beach.jpg") && Same(Find(s, "*.mp4 .exe"), "beach.mp4", "clip.MP4", "setup.exe")
                && J(Find(s, ".*exe,setup")) == "setup.exe" && J(Find(s, "beach,.mp4")) == "beach.mp4" && Find(s, ".exe, beach").Count == 0,
                J(Find(s, ".jpg, .png, beach")) + " / " + J(Find(s, "*.mp4 .exe")) + " / " + J(Find(s, ".*exe,setup")));
            Check("a word with a \\ is looked for in the whole path", Same(Find(s, "videos\\"), "beach.mp4", "clip.MP4") && J(Find(s, "photos\\holi")) == "holiday beach.jpg"
                && J(Find(s, "\"number 7 (40 chars)\\deep\"")) == "deep target.txt", J(Find(s, "videos\\")));
            string best = "beach.mp4 | Beach party.png | BeachHouse plans.pdf | holiday beach.jpg | notes about beach.txt | party at the beach.jpg | waves on the beach.mp3 | sunbeach.txt";
            Check("best first: the name itself, then begins with, a word begins with, anywhere; shorter names first", J(Find(s, "beach")) == best, J(Find(s, "beach")));
            Check("two words: the better both match, the higher", Find(s, "beach party").FirstOrDefault() == "Beach party.png" && Find(s, "beach party").Count == 2, J(Find(s, "beach party")));

            // each filter alone
            Check("filter alone: pictures", Same(Find(s, "", 2), "holiday beach.jpg", "Beach party.png", "party at the beach.jpg"), J(Find(s, "", 2)));
            Check("filter alone: videos, sounds, archives, programs", Same(Find(s, "", 3), "beach.mp4", "clip.MP4") && Same(Find(s, "", 4), "waves on the beach.mp3")
                && Same(Find(s, "", 6), "old stuff.zip") && Same(Find(s, "", 7), "setup.exe"), J(Find(s, "", 3)));
            Check("filter alone: documents", Same(Find(s, "", 5), "notes about beach.txt", "report 2024.docx", "BeachHouse plans.pdf", "sunbeach.txt", "🎉 party.txt", "-dash start.txt", "a&b #1 (x) %20.txt", "deep target.txt"), J(Find(s, "", 5)));
            var folders = Find(s, "", 1);
            Check("filter alone: folders (the link too, the place itself not)", folders.Count == 16 + (linked ? 1 : 0) && folders.Contains("photos") && folders.Contains("deep") && !folders.Contains(place), folders.Count.ToString());
            Check("filter alone: over 1 MB (biggest first)", J(Find(s, "", 0, 1)) == "beach.mp4", J(Find(s, "", 0, 1)));
            Func<int, List<string>> since = c => Find(s, "", 0, 0, c).Where(n => n != "link").ToList();
            Check("filter alone: changed today / this week / this month / this year (newest first)", J(since(1)) == "Beach party.png" && J(since(2)) == "Beach party.png | beach.mp4"
                && J(since(3)) == "Beach party.png | beach.mp4 | waves on the beach.mp3" && J(since(4)) == "Beach party.png | beach.mp4 | waves on the beach.mp3 | holiday beach.jpg", J(since(4)));
            Check("filters combined: pictures + this year", J(Find(s, "", 2, 0, 4)) == "Beach party.png | holiday beach.jpg", J(Find(s, "", 2, 0, 4)));
            Check("filters combined with words: beach + videos + over 1 MB; documents + today = nothing", J(Find(s, "beach", 3, 1)) == "beach.mp4" && Find(s, "", 5, 0, 1).Count == 0, J(Find(s, "beach", 3, 1)));

            // sorting by a column
            var byName = Find(s, "beach", 0, 0, 0, SortBy.Name);
            var byNameDown = Find(s, "beach", 0, 0, 0, SortBy.Name, true);
            Check("sort by name, and turned round", byName.SequenceEqual(byName.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) && byNameDown.SequenceEqual(Enumerable.Reverse(byName)), J(byName));
            Check("sort by size (biggest first) and by changed (newest first)", Find(s, "beach", 0, 0, 0, SortBy.Size, true).First() == "beach.mp4"
                && Find(s, "beach", 0, 0, 0, SortBy.Changed, true).First() == "Beach party.png" && Find(s, "beach", 0, 0, 0, SortBy.Changed).Last() == "Beach party.png");
            Result rf = Search.Run(s, Query.Parse("beach"), SortBy.Folder, false, CancellationToken.None);
            var fold = rf.Ids.Select(id => s.FullPath(s.Parent(id))).ToList();
            Check("sort by folder", fold.SequenceEqual(fold.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)), J(fold.Distinct().Select(Path.GetFileName)));

            // links
            if (!linked) Skip("a junction is listed but not entered", "this PC could not make a junction");
            else
            {
                int link = Enumerable.Range(0, s.Count).First(id => s.Name(id).ToString() == "link");
                bool inside = Enumerable.Range(0, s.Count).Any(id => s.Parent(id) == link);
                Check("a junction is listed (a folder, marked as a link) but never entered", s.IsLink(link) && s.IsFolder(link) && !inside && Find(s, "holiday").Count == 1 && rd.Links == 1);
            }

            // odd names
            string emoji = Find(s, "🎉").FirstOrDefault();
            Check("odd names are found: emoji, a name ending in a dot or a space, a leading dash, signs", emoji == "🎉 party.txt" && Same(Find(s, "trailing"), "trailing dot.", "trailing space ")
                && J(Find(s, "-dash")) == "-dash start.txt" && J(Find(s, "\"#1 (x) %20\"")) == "a&b #1 (x) %20.txt", J(Find(s, "trailing")));
            Func<string, string> pathOf = n => s.FullPath(Enumerable.Range(0, s.Count).First(id => s.Name(id).ToString() == n));
            Check("their paths are right and lead to the real files", Store.Exists(pathOf("trailing dot.")) && Store.Exists(pathOf("trailing space ")) && Store.Exists(pathOf("🎉 party.txt"))
                && pathOf("trailing space ").EndsWith("odd\\trailing space ") && Store.Exists(pathOf("-dash start.txt")) && !Store.Exists(pathOf("trailing dot.").TrimEnd('.')), pathOf("trailing dot."));
            string far = pathOf("deep target.txt");
            Check("a path over 260 letters is read and found, and leads to the file", J(Find(s, "deep target")) == "deep target.txt" && far.Length > 260 && far == deepFile && Store.Exists(far), far.Length.ToString());

            // a thing deleted after reading: marked, never crashes
            int gone = Enumerable.Range(0, s.Count).First(id => s.Name(id).ToString() == "sunbeach.txt");
            File.Delete(F(@"docs\sunbeach.txt"));
            s.MarkGone(gone);
            Check("a thing deleted after the reading: not there any more, marked, still listed until the next reading", !Store.Exists(s.FullPath(gone)) && (s.Flags(gone) & Store.FGone) != 0 && Find(s, "sunbeach").Count == 1);

            // searching while it is still reading
            var live = new Reader(new[] { place }, false) { WindowsDir = F("Windows") };
            var t = new Thread(live.Run);
            t.Start();
            int searches = 0;
            bool crash = false;
            try { while (!live.Done || searches < 3) { Search.Run(live.Store, Query.Parse("beach"), SortBy.Best, false, CancellationToken.None); searches++; if (searches > 100000) break; } }
            catch { crash = true; }
            t.Join();
            Check("searching while it is still reading works (results grow as it reads)", !crash && live.Done && Find(live.Store, "beach").Count == 7, searches + " searches");

            // a place that is not there / a place that is a link
            Reader none;
            Store empty = Read(P("not-there"), false, "", out none);
            Check("a place that is not there says so", none.Done && empty.Count == 0 && none.Error.Contains("is not there"), none.Error);
            if (linked)
            {
                Reader lr;
                Store ls = Read(F("link"), false, "", out lr);
                Check("a place that is itself a link is refused with a word (links are never entered)", ls.Count == 0 && lr.Error.Contains("is a link"), lr.Error);
            }
        }

        static void MadeUp()
        {
            // made-up big sizes (no big files on the disk)
            var sz = new Store();
            int r0 = sz.Add(@"X:\", -1, 0, 0, Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4));
            sz.Add("fifty.bin", r0, 50L << 20, 1, Store.FlagsFor("fifty.bin", false, false));
            sz.Add("one fifty.bin", r0, 150L << 20, 1, Store.FlagsFor("one fifty.bin", false, false));
            sz.Add("two gigs.bin", r0, 2L << 30, 1, Store.FlagsFor("two gigs.bin", false, false));
            Check("size filters over 100 MB and over 1 GB (made-up sizes)", J(Find(sz, "", 0, 2)) == "two gigs.bin | one fifty.bin" && J(Find(sz, "", 0, 3)) == "two gigs.bin" && Find(sz, "", 0, 1).Count == 3);

            // a million made-up names: 200,000 in one folder, the rest in 800 folders
            string[] words = { "summer", "holiday", "beach", "report", "invoice", "photo", "family", "game", "save", "music", "track", "draft", "final", "copy", "backup", "level",
                "texture", "model", "scene", "shader", "notes", "budget", "letter", "scan", "clip", "trailer", "episode", "season", "mix", "demo", "build", "patch", "mod", "map",
                "skin", "sound", "voice", "intro", "outro", "export" };
            string[] ext = { "jpg", "png", "mp4", "mp3", "txt", "docx", "pdf", "zip" };
            var rnd = new Random(42);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long before = GC.GetTotalMemory(true);
            big = new Store();
            uint t0 = Store.Secs(DateTime.UtcNow.AddYears(-3));
            int root = big.Add(@"X:\", -1, 0, t0, Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4));
            int huge = big.Add("one huge folder", root, 0, t0, Store.FlagsFor("one huge folder", true, false));
            Action<int, int> add = (parent, i) =>
            {
                string n = words[rnd.Next(words.Length)] + " " + words[rnd.Next(words.Length)] + " " + i.ToString(Inv) + "." + ext[rnd.Next(ext.Length)];
                big.Add(n, parent, rnd.Next(1000, 50_000_000), t0 + (uint)rnd.Next(0, 90_000_000), Store.FlagsFor(n, false, false));
            };
            for (int i = 0; i < 200_000; i++) add(huge, i);
            for (int d = 0; d < 800; d++)
            {
                string dn = "folder " + d.ToString(Inv);
                int dirId = big.Add(dn, root, 0, t0, Store.FlagsFor(dn, true, false));
                for (int i = 0; i < 1000; i++) add(dirId, 200_000 + d * 1000 + i);
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long after = GC.GetTotalMemory(true);
            double perThing = (after - before) / (double)big.Count;
            double perThingStore = big.Bytes / (double)big.Count;
            Check("memory: about 100 bytes or less per thing (" + Fmt.N(big.Count) + " made-up names)", perThing <= 100 && perThingStore <= 100,
                perThing.ToString("0.0", Inv) + " bytes measured, " + perThingStore.ToString("0.0", Inv) + " bytes held by the store");

            var times = new List<string>();
            bool fast = true;
            foreach (string text in new[] { "beach 4242", "summer", "zzqx", ".jpg", "hol fam", "summer*.mp3", "\"one huge folder\\\" final", "a" })
            {
                Query q = Query.Parse(text);
                Search.Run(big, q, SortBy.Best, false, CancellationToken.None);         // warm up
                var ms = new List<double>();
                Result last = null;
                for (int i = 0; i < 5; i++) { last = Search.Run(big, q, SortBy.Best, false, CancellationToken.None); ms.Add(last.Ms); }
                ms.Sort();
                double median = ms[2], best = ms[0];
                // The fastest of five runs is what the code can do; the median also carries whatever else the PC was busy with.
                // One letter ("a": more than half of a million names match and are put in order) is the widest search there is.
                if (best >= (text.Length == 1 ? 250 : 100)) fast = false;
                times.Add("\"" + text + "\" " + median.ToString("0", Inv) + " ms (" + Fmt.N(last.Total) + ")");
            }
            Check("a search over " + Fmt.N(big.Count) + " names is well under 100 ms (one single letter, the widest search there is: under 250 ms)", fast, string.Join(", ", times));

            Result many = Search.Run(big, Query.Parse("summer"), SortBy.Best, false, CancellationToken.None);
            Check("at most the first 5,000 are kept, the total is counted", many.Ids.Length == 5000 && many.Total > 5000 && many.Ids.Distinct().Count() == 5000, Fmt.N(many.Total));
            Result inHuge = Search.Run(big, Query.Parse("\"one huge folder\\\""), SortBy.Best, false, CancellationToken.None);
            Check("the 200,000 names of one folder are found by its path", inHuge.Total == 200_000, Fmt.N(inHuge.Total));

            var cts = new CancellationTokenSource();
            cts.Cancel();
            Result stopped = Search.Run(big, Query.Parse("summer"), SortBy.Best, false, cts.Token);
            var cts2 = new CancellationTokenSource();
            Task<Result> slow = Task.Run(() => Search.Run(big, Query.Parse("a"), SortBy.Name, false, cts2.Token));
            cts2.Cancel();
            Result stopped2 = slow.Result;
            Check("a newer search cancels the one still running", stopped.Cancelled && stopped.Ids.Length == 0 && (stopped2.Cancelled || stopped2.Ids.Length == 5000));
        }

        static bool SameStore(Store a, Store b, out string where)
        {
            where = "";
            if (a.Count != b.Count) { where = "count " + a.Count + " / " + b.Count; return false; }
            for (int i = 0; i < a.Count; i++)
                if (!a.Name(i).SequenceEqual(b.Name(i)) || a.Parent(i) != b.Parent(i) || a.Size(i) != b.Size(i) || a.Time(i) != b.Time(i) || a.Flags(i) != b.Flags(i)) { where = "thing " + i; return false; }
            if (a.Bytes != b.Bytes) { where = "bytes " + a.Bytes + " / " + b.Bytes; return false; }
            return true;
        }

        // ---------------------------------------------------------------- the reading kept between runs (2026-12-11)
        static void Kept()
        {
            string dir = P("kept");
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "real.finder");
            var when = new DateTime(2026, 12, 11, 23, 4, 0, DateTimeKind.Utc);
            real.Save(f, realPlace, when, 1234, false);
            DateTime at;
            string why, where = "";
            Store back = Store.Load(f, realPlace, 1234, false, out at, out why);
            Check("a kept reading comes back the same: every name (emoji, a dot or a space at the end, a path over 260), parent, size, changed time, flag, and when it was read",
                back != null && SameStore(real, back, out where) && at == when && !File.Exists(f + ".part"), why + where);
            Check("what comes back searches the same", back != null && J(Find(back, "beach")) == J(Find(real, "beach")) && J(Find(back, "", 5)) == J(Find(real, "", 5))
                && J(Find(back, "\"number 7 (40 chars)\\deep\"")) == "deep target.txt");

            // a million made-up things: how long saving and loading take, how big the file is
            string fb = Path.Combine(dir, "big.finder");
            var sw = Stopwatch.StartNew();
            big.Save(fb, @"X:\", DateTime.UtcNow, 0, false);
            double save = sw.Elapsed.TotalSeconds;
            long size = new FileInfo(fb).Length;
            long bigBytes = big.Bytes;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long before = GC.GetTotalMemory(true);
            sw.Restart();
            Store bigBack = Store.Load(fb, @"X:\", 0, false, out at, out why);
            double load = sw.Elapsed.TotalSeconds;
            long grew = GC.GetTotalMemory(true) - before;
            double perM = 1e6 / big.Count;
            bool same = bigBack != null && bigBack.Count == big.Count;
            for (int i = 0; same && i < big.Count; i += 997)
                same = big.Name(i).SequenceEqual(bigBack.Name(i)) && big.Parent(i) == bigBack.Parent(i) && big.Size(i) == bigBack.Size(i) && big.Time(i) == bigBack.Time(i) && big.Flags(i) == bigBack.Flags(i);
            bool searches = bigBack != null && Search.Run(bigBack, Query.Parse("summer"), SortBy.Best, false, CancellationToken.None).Total == Search.Run(big, Query.Parse("summer"), SortBy.Best, false, CancellationToken.None).Total;
            Check("a million things: kept and loaded again in seconds, read straight into place (no second copy)", same && searches && load < 5 && save < 10 && grew < bigBytes * 1.1,
                "save " + save.ToString("0.00", Inv) + " s, load " + load.ToString("0.00", Inv) + " s, file " + Fmt.Size((long)(size * perM)) + " per million things, memory after loading "
                + Fmt.Size(grew) + " for a store of " + Fmt.Size(bigBytes) + " " + why);
            bigBack = null;
            File.Delete(fb);

            // damaged files are ignored, never trusted
            string good = Path.Combine(dir, "good.finder");
            real.Save(good, realPlace, when, 1234, false);
            byte[] g = File.ReadAllBytes(good);
            long head = Store.HeadLength(realPlace);
            int n = real.Count;
            Func<string, byte[], string> load2 = (name, bytes) =>
            {
                string x = Path.Combine(dir, name + ".finder");
                File.WriteAllBytes(x, bytes);
                DateTime a2;
                string w2;
                return Store.Load(x, realPlace, 1234, false, out a2, out w2) == null ? w2 : "LOADED";
            };
            Func<Action<byte[]>, byte[]> damaged = change => { var c = (byte[])g.Clone(); change(c); return c; };
            var bad = new[]
            {
                load2("cut", g.Take(g.Length - 10).ToArray()),
                load2("longer", g.Concat(new byte[7]).ToArray()),
                load2("empty", new byte[0]),
                load2("format", damaged(c => c[8] = 9)),
                load2("name", damaged(c => BitConverter.GetBytes(int.MaxValue).CopyTo(c, head + 4 * 5))),
                load2("parent", damaged(c => BitConverter.GetBytes(n + 3).CopyTo(c, head + 6L * n + 4 * 5))),
                load2("tail", damaged(c => c[c.Length - 6] ^= 0xFF)),
            };
            Check("a kept reading that is cut short, too long, empty, of another format, or that does not add up is ignored (never trusted)",
                bad.All(w => w != "LOADED" && w.Length > 0) && bad[0].Contains("cut short") && bad[3].Contains("format") && bad[4].Contains("does not add up") && bad[5].Contains("does not add up"),
                string.Join(" / ", bad));
            Store other1 = Store.Load(good, realPlace + "x", 1234, false, out at, out string w3);
            Store other2 = Store.Load(good, realPlace, 999, false, out at, out string w4);
            Store other3 = Store.Load(good, realPlace, 1234, true, out at, out string w5);
            Store unknownSerial = Store.Load(good, realPlace, 0, false, out at, out string w6);
            Store none = Store.Load(Path.Combine(dir, "missing.finder"), realPlace, 0, false, out at, out string w7);
            Check("…and so is one of another place, of another disk that got the letter, or read with the other \"system things\" choice; a missing one = never read",
                other1 == null && other2 == null && other3 == null && unknownSerial != null && none == null && w7 == "never read" && w4.Contains("another drive"), w3 + " / " + w4 + " / " + w5);

            // a reading that was stopped is never complete, so it is never kept
            var stopped = new Reader(new[] { realPlace }, false);
            stopped.Cancel();
            stopped.Run();
            var gone = new Reader(new[] { P("not-there") }, false);
            gone.Run();
            Check("a reading that was stopped, or whose place is not there, is not complete (it is never kept)", !stopped.Complete && !stopped.Done && gone.Done && !gone.Complete);

            string c1 = Store.FileFor(@"C:\"), f1 = Store.FileFor(@"F:\a folder"), f2 = Store.FileFor(@"F:\A Folder"), f3 = Store.FileFor(@"F:\another");
            Check("one file per drive (drive-C.finder) and per chosen folder", Path.GetFileName(c1) == "drive-C.finder" && Path.GetFileName(f1).StartsWith("folder-") && f1 == f2 && f1 != f3
                && Path.GetDirectoryName(c1).EndsWith("index"), Path.GetFileName(f1));
        }

        // ---------------------------------------------------------------- duplicates (2026-12-12): proven by the whole content
        static byte[] Noise(int size, int seed)
        {
            var b = new byte[size];
            new Random(seed).NextBytes(b);
            return b;
        }

        static DupChecker Dups(Store s, string text = "", int size = 0, bool oneAtATime = false, CancellationTokenSource cts = null, Action<DupChecker> after = null)
        {
            var c = new DupChecker(new[] { s }, new[] { oneAtATime }, Query.Parse(text, 0, size, 0)) { AfterSet = after };
            c.Run(cts?.Token ?? CancellationToken.None);
            c.VerifyAll(cts?.Token ?? CancellationToken.None);           // the tests of the proof itself: quick looks, then "verify all"
            return c;
        }

        // "a+b+c | d+e=" : each group, its copies by name ("=" after a second name of the same file)
        static string G(DupChecker c)
        {
            return string.Join(" | ", c.Groups().Select(g => string.Join("+", g.Copies.Select(x => Path.GetFileName(x.Path) + (x.SameFile ? "=" : "")).OrderBy(n => n, StringComparer.Ordinal))));
        }

        static Store ReadDir(string dir) { Reader r; return Read(dir, false, "", out r); }

        static void Duplicates()
        {
            AppPaths.Use(P("data"));
            HashBook.Forget();
            string D = P("dupes");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
            const int Q = DupChecker.Piece;

            // the same content under other names; the same size and name but different inside; empty files
            byte[] photo = Noise(300_000, 1);
            File.WriteAllBytes(F(@"names\a\photo.jpg"), photo);
            File.WriteAllBytes(F(@"names\b\photo (1).jpg"), photo);
            File.WriteAllBytes(F(@"names\c\renamed.bin"), photo);
            File.WriteAllBytes(F(@"names\x\report.pdf"), Noise(200_000, 2));
            File.WriteAllBytes(F(@"names\y\report.pdf"), Noise(200_000, 3));
            File.WriteAllBytes(F(@"names\e\empty1.txt"), new byte[0]);
            File.WriteAllBytes(F(@"names\e\empty2.txt"), new byte[0]);
            Store names = ReadDir(Path.Combine(D, "names"));
            DupChecker c1 = Dups(names);
            var g1 = c1.Groups();
            Check("the same content under other names is one group (the name does not have to match)", G(c1) == "photo (1).jpg+photo.jpg+renamed.bin" && g1.Count == 1 && g1[0].Distinct == 3
                && g1[0].Waste == 600_000, G(c1));
            Check("the same size and the same name but different inside is NOT a duplicate; empty files are never looked at", !G(c1).Contains("report") && c1.FilesTotal == 5 && c1.SetsTotal == 2,
                c1.FilesTotal + " files in " + c1.SetsTotal + " sets");

            // one byte different at the end, in the middle, a quarter in (the quick fingerprint cannot see that one: the whole content does)
            int big = 4 * 1024 * 1024;
            byte[] b1 = Noise(big, 4);
            File.WriteAllBytes(F(@"big\big1.bin"), b1);
            File.WriteAllBytes(F(@"big\big5.bin"), b1);
            Func<int, byte[]> flip = at => { var x = (byte[])b1.Clone(); x[at] ^= 1; return x; };
            File.WriteAllBytes(F(@"big\big2 end.bin"), flip(big - 1));
            File.WriteAllBytes(F(@"big\big3 middle.bin"), flip(big / 2));
            File.WriteAllBytes(F(@"big\big4 quarter.bin"), flip(big / 4));
            Store bigs = ReadDir(Path.Combine(D, "big"));
            DupChecker c2 = Dups(bigs);
            long want = 5L * 3 * Q + 3L * big;          // 5 fingerprints; the whole of big1, big5 and the quarter one (same fingerprint)
            Check("one byte different at the very end, in the middle, or a quarter in: NOT a duplicate (only the exact copy is)", G(c2) == "big1.bin+big5.bin", G(c2));
            Check("the quick fingerprint saves reading: the files it tells apart are never read whole", c2.BytesRead == want,
                Fmt.Size(c2.BytesRead) + " read (" + Fmt.Size(want) + " expected; " + Fmt.Size(5L * big) + " without the fingerprint)");

            var ten = Enumerable.Range(0, 10).ToList();
            foreach (int i in ten) File.WriteAllBytes(F(@"finger\f" + i + ".bin"), Noise(1024 * 1024, 100 + i));
            DupChecker c3 = Dups(ReadDir(Path.Combine(D, "finger")));
            Check("ten files of one size, all different: only their fingerprints are read (3 x 64 KB each), no group", c3.Groups().Count == 0 && c3.BytesRead == 10L * 3 * Q,
                Fmt.Size(c3.BytesRead) + " of " + Fmt.Size(10L * 1024 * 1024));

            // the same physical file under two names (a hard link) is not a duplicate
            byte[] h = Noise(250_000, 5);
            File.WriteAllBytes(F(@"hard\orig.dat"), h);
            File.WriteAllBytes(F(@"hard\copy.dat"), h);
            File.WriteAllBytes(F(@"hard2\only.dat"), Noise(260_000, 6));
            bool linked = Native.HardLink(F(@"hard\link.dat"), F(@"hard\orig.dat")) && Native.HardLink(F(@"hard2\second name.dat"), F(@"hard2\only.dat"));
            if (!linked) Skip("a hard link is not counted as waste", "this PC could not make a hard link in the test folder");
            else
            {
                DupChecker c4 = Dups(ReadDir(Path.Combine(D, "hard")));
                DupChecker c4b = Dups(ReadDir(Path.Combine(D, "hard2")));
                var g4 = c4.Groups();
                Check("a hard link (the same file under two names) is shown as such and frees nothing; a file and its hard link alone are no group",
                    g4.Count == 1 && g4[0].Distinct == 2 && g4[0].Copies.Count == 3 && g4[0].Copies.Count(x => x.SameFile) == 1 && g4[0].Waste == 250_000 && c4b.Groups().Count == 0, G(c4) + " / " + G(c4b));
            }

            // changed, gone or held open after the reading: not part of any group, counted
            byte[] same = Noise(100_000, 7);
            foreach (string n in new[] { "one", "two", "three", "four", "five", "six" }) File.WriteAllBytes(F(@"changed\" + n + ".bin"), same);
            Store ch = ReadDir(Path.Combine(D, "changed"));
            File.AppendAllText(F(@"changed\three.bin"), "longer now");
            File.SetLastWriteTimeUtc(F(@"changed\four.bin"), DateTime.UtcNow.AddMinutes(5));
            File.Delete(F(@"changed\five.bin"));
            DupChecker c5;
            using (new FileStream(F(@"changed\six.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
                c5 = Dups(ch);
            Check("a file changed (size or date), gone or held open since the reading is in no group and is counted", G(c5) == "one.bin+two.bin" && c5.Changed == 2 && c5.Gone == 1 && c5.Refused == 1
                && c5.Unchecked == 4, G(c5) + " / changed " + c5.Changed + ", gone " + c5.Gone + ", refused " + c5.Refused);

            // what was proven is kept: the next look reads nothing, after a restart too, and after a new reading ("update")
            DupChecker again = Dups(bigs);
            HashBook.Save();
            bool kept = File.Exists(HashBook.FilePath);
            HashBook.Forget();
            DupChecker afterRestart = Dups(bigs);
            DupChecker afterUpdate = Dups(ReadDir(Path.Combine(D, "big")));
            Check("what was proven is kept: the second look reads 0 bytes, also after a restart and after the place is read again", kept && again.BytesRead == 0 && afterRestart.BytesRead == 0
                && afterUpdate.BytesRead == 0 && G(again) == G(c2) && G(afterRestart) == G(c2) && G(afterUpdate) == G(c2) && afterRestart.FromBook == 5,
                again.BytesRead + " / " + afterRestart.BytesRead + " / " + afterUpdate.BytesRead + " bytes read");
            Check("the box and the filters narrow what is checked (.jpg: the two photos; over 1 MB: only the big ones)", G(Dups(names, ".jpg")) == "photo (1).jpg+photo.jpg" && G(Dups(names, "renamed")) == ""
                && G(Dups(names, "", 1)) == "" && G(Dups(bigs, "big", 1)) == "big1.bin+big5.bin", G(Dups(names, ".jpg")));
            File.WriteAllBytes(F(@"big\big5.bin"), Noise(big, 9));
            DupChecker changedOne = Dups(ReadDir(Path.Combine(D, "big")));
            Check("a file that changed is proven again (only its fingerprint is read), the others come from what was kept", G(changedOne) == "" && changedOne.BytesRead == 3L * Q,
                G(changedOne) + " / " + Fmt.Size(changedOne.BytesRead));

            // biggest waste first; a stop keeps what is proven; the sums
            for (int i = 0; i < 30; i++)
            {
                byte[] x = Noise(100_000 + i * 1000, 200 + i);
                File.WriteAllBytes(F(@"many\set" + i.ToString("00") + " a.bin"), x);
                File.WriteAllBytes(F(@"many\set" + i.ToString("00") + " b.bin"), x);
            }
            Store many = ReadDir(Path.Combine(D, "many"));
            var stop = new CancellationTokenSource();
            DupChecker part = Dups(many, "", 0, true, stop, cc => { if (cc.SetsDone >= 10) stop.Cancel(); });
            var gp = part.Groups();
            gp = gp.Where(g => g.Proven).ToList();
            Check("a stop in the middle keeps what was proven (biggest waste first: the 10 biggest sets)", part.Stopped && gp.Count == 10 && part.SetsLeft == 20 && part.Groups().Count(g => !g.Proven) == 0
                && gp.All(g => g.Distinct == 2 && g.Copies[0].Path.Replace(" a.bin", "") == g.Copies[1].Path.Replace(" b.bin", "")) && gp.Min(g => g.Size) == 100_000 + 20 * 1000,
                gp.Count + " groups, smallest " + (gp.Count > 0 ? gp.Min(g => g.Size) : 0));
            DupChecker whole = Dups(many);
            var gw = whole.Groups();
            bool ordered = gw.Zip(gw.Skip(1), (a, b) => a.Waste >= b.Waste).All(x => x);
            Check("then the rest: 30 groups, biggest waste first, the sums add up, the 10 proven before are not read again", gw.Count == 30 && ordered
                && gw.Sum(g => g.Waste) == Enumerable.Range(0, 30).Sum(i => 100_000L + i * 1000) && whole.FromBook == 20 && whole.BytesRead == Enumerable.Range(0, 20).Sum(i => 2L * (100_000 + i * 1000)),
                whole.FromBook + " from what was kept, " + Fmt.Size(whole.BytesRead) + " read");

            // how fast it proves on this PC (made-up files, written just before: Windows may still hold them in memory)
            int mb = 24;
            for (int i = 0; i < 4; i++)
            {
                byte[] x = Noise(mb * 1024 * 1024 + i, 300 + i);
                File.WriteAllBytes(F(@"speed\s" + i + " a.bin"), x);
                File.WriteAllBytes(F(@"speed\s" + i + " b.bin"), x);
            }
            Store spStore = ReadDir(Path.Combine(D, "speed"));
            var spClock = Stopwatch.StartNew();
            DupChecker sp = Dups(spStore);
            double spSeconds = spClock.Elapsed.TotalSeconds;
            double mbs = sp.BytesRead / 1048576.0 / Math.Max(0.001, spSeconds);
            Check("speed: 8 files of 24 MB proven (4 groups)", sp.Groups().Count == 4,
                Fmt.Size(sp.BytesRead) + " in " + spSeconds.ToString("0.00", Inv) + " s = " + mbs.ToString("0", Inv) + " MB a second, " + sp.Workers + " at once");
            foreach (string f in Directory.GetFiles(Path.Combine(D, "speed"))) File.Delete(f);
        }

        // ---------------------------------------------------------------- the duplicates line moves, says what it is on, and how big the job is
        static void DupProgress()
        {
            string D = P("dupes2");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
            const int Q = DupChecker.Piece;

            // what the numbers are: candidates + files with a size of their own = the files looked at
            File.WriteAllBytes(F(@"expl\u1.bin"), Noise(10_001, 1));
            File.WriteAllBytes(F(@"expl\u2.bin"), Noise(10_002, 2));
            File.WriteAllBytes(F(@"expl\u3.bin"), Noise(10_003, 3));
            File.WriteAllBytes(F(@"expl\p1 a.bin"), Noise(20_000, 4));
            File.WriteAllBytes(F(@"expl\p1 b.bin"), Noise(20_000, 5));
            File.WriteAllBytes(F(@"expl\p2 a.bin"), Noise(30_000, 6));
            File.WriteAllBytes(F(@"expl\p2 b.bin"), Noise(30_000, 6));
            DupChecker ex = Dups(ReadDir(Path.Combine(D, "expl")));
            string words = DupWords.Explain(ex);
            Check("the numbers explained: files that share their size + files with a size of their own = the files looked at; the most there is to read",
                ex.FilesInPlace == 7 && ex.FilesTotal == 4 && ex.UniqueFiles == 3 && ex.BytesTotal == 2 * 20_000 + 2 * 30_000
                && words == "4 of 7 files share their size with another  ·  at most " + Fmt.Size(100_000) + " to read" && DupWords.ExplainLong(ex).StartsWith("4 files share their exact size with another file: only those can be duplicates (3 have a size of their own; folders are not counted)"), words);

            // the fingerprints run ahead: 20 sets that only share a size are ruled out before any whole file is read
            for (int i = 0; i < 20; i++)
            {
                File.WriteAllBytes(F(@"ahead\s" + i.ToString("00") + " a.bin"), Noise(1_000_000 + i * 1000, 400 + i));
                File.WriteAllBytes(F(@"ahead\s" + i.ToString("00") + " b.bin"), Noise(1_000_000 + i * 1000, 500 + i));
            }
            byte[] same = Noise(300_000, 9);
            File.WriteAllBytes(F(@"ahead\real a.bin"), same);
            File.WriteAllBytes(F(@"ahead\real b.bin"), same);
            DupChecker ah = Dups(ReadDir(Path.Combine(D, "ahead")));
            Check("the quick looks run ahead: every set that only shares a size is ruled out before the first whole-file read", ah.SetsDoneAtFirstFull == 20
                && ah.BytesAtFirstFull == 42L * 3 * Q && G(ah) == "real a.bin+real b.bin" && ah.BytesRead == 42L * 3 * Q + 2 * 300_000,
                "sets settled at the first whole read: " + ah.SetsDoneAtFirstFull + ", read by then " + Fmt.Size(ah.BytesAtFirstFull));

            // a hard disk reads one file at a time, an SSD several (each store its own drive kind)
            for (int i = 0; i < 4; i++)
            {
                byte[] h = Noise(2_000_000 + i, 600 + i), s = Noise(3_000_000 + i, 700 + i);
                File.WriteAllBytes(F(@"hdd\h" + i + " a.bin"), h);
                File.WriteAllBytes(F(@"hdd\h" + i + " b.bin"), h);
                File.WriteAllBytes(F(@"ssd\s" + i + " a.bin"), s);
                File.WriteAllBytes(F(@"ssd\s" + i + " b.bin"), s);
            }
            DupChecker.SlowDownMs = 3;
            var mixed = new DupChecker(new[] { ReadDir(Path.Combine(D, "hdd")), ReadDir(Path.Combine(D, "ssd")) }, new[] { true, false }, Query.Parse(""));
            mixed.Run(CancellationToken.None);
            mixed.VerifyAll(CancellationToken.None);
            DupChecker.SlowDownMs = 0;
            Check("a hard disk is read one file at a time (SSD files meanwhile several at once)", mixed.Groups().Count == 8 && mixed.MaxAtOnceOnHdd == 1 && mixed.Workers == 4,
                "at most " + mixed.MaxAtOnceOnHdd + " at once on the hard disk, " + mixed.MaxAtOnce + " at once in all");

            // one big file: the bytes move while it is read, the line names it, a stop answers within a second
            byte[] big = Noise(48 * 1024 * 1024, 11);
            File.WriteAllBytes(F(@"bigone\film night a.mkv"), big);
            File.WriteAllBytes(F(@"bigone\film night b.mkv"), big);
            big = null;
            Store bs = ReadDir(Path.Combine(D, "bigone"));
            DupChecker.SlowDownMs = 40;
            var cb = new DupChecker(new[] { bs }, new[] { true }, Query.Parse(""));
            var stop = new CancellationTokenSource();
            var run = new Thread(() => { cb.Run(stop.Token); cb.VerifyAll(stop.Token); }) { IsBackground = true };
            run.Start();
            var wait = Stopwatch.StartNew();
            while (!(cb.Now != null && !cb.Now.Quick && Interlocked.Read(ref cb.Now.Read) > 0) && wait.Elapsed.TotalSeconds < 20) Thread.Sleep(10);
            DupNow n0 = cb.Now;
            long r1 = Interlocked.Read(ref cb.BytesRead), f1 = n0 != null ? Interlocked.Read(ref n0.Read) : 0;
            Thread.Sleep(400);
            long r2 = Interlocked.Read(ref cb.BytesRead), f2 = n0 != null ? Interlocked.Read(ref n0.Read) : 0;
            string line = DupWords.Work(cb);
            Check("the bytes move while one big file is read (not only when it is done)", n0 != null && cb.Now == n0 && r2 > r1 && f2 > f1 && cb.FilesDone == 0, Fmt.Size(r1) + " -> " + Fmt.Size(r2));
            string root = Path.GetPathRoot(D);
            Check("the line names what it is on: the file, its copies and size, how far, the drive", line.StartsWith("verifying film night a.mkv  (2 copies, 48.0 MB each)  ·  ") && line.Contains("%  ·  " + root) && !line.Contains(" %")
                && line.Contains(" read  ·  1 to verify"), line);
            var t = Stopwatch.StartNew();
            stop.Cancel();
            run.Join(5000);
            double answered = t.Elapsed.TotalSeconds;
            DupChecker.SlowDownMs = 0;
            DupChecker after = Dups(bs);
            Check("stop in the middle of a big file answers within a second, nothing half-proven is shown, the fingerprints taken are kept", cb.Done && cb.Stopped && answered < 1.0
                && cb.Groups().All(g => !g.Proven) && after.FromBook == 2 && G(after) == "film night a.mkv+film night b.mkv", answered.ToString("0.00", Inv) + " s");
            foreach (string f in Directory.GetFiles(Path.Combine(D, "bigone"))) File.Delete(f);

            // the estimate: nothing before 10 seconds of reading, then "about", rounded
            Check("the time left: nothing before 10 seconds of reading, then rounded words", DupWords.Estimate(10L << 30, 1L << 30, 5) == "" && DupWords.Estimate(10L << 30, 0, 60) == ""
                && DupWords.Estimate(10L << 30, 1L << 30, 20) == "at most about 3 minutes left" && DupWords.Rounded(40) == "a minute" && DupWords.Rounded(27 * 60) == "25 minutes"
                && DupWords.Rounded(3600) == "an hour" && DupWords.Rounded(9.4 * 3600) == "9 hours" && DupWords.Rounded(3 * 86400) == "3 days", DupWords.Estimate(10L << 30, 1L << 30, 20));
            Check("round 3: a time is worked out from the size: 781 KB = a few seconds, half a minute = under a minute, 2 minutes = about 2 minutes",
                DupWords.About(781_000 / 1.6e9) == "a few seconds" && DupWords.About(30) == "under a minute" && DupWords.About(125) == "about 2 minutes",
                DupWords.About(781_000 / 1.6e9) + " / " + DupWords.About(30) + " / " + DupWords.About(125));
            var huge = new DupChecker(new Store[0], new bool[0], Query.Parse("")) { BytesTotal = 250L << 30, FilesTotal = 5000 };
            huge.Listed = true;
            var many = new DupChecker(new Store[0], new bool[0], Query.Parse("")) { BytesTotal = 1L << 30, FilesTotal = 1_200_000 };
            many.Listed = true;
            var small = new DupChecker(new Store[0], new bool[0], Query.Parse("")) { BytesTotal = 1L << 30, FilesTotal = 5000 };
            small.Listed = true;
            Check("the long-job hint: only for a huge job (over 200 GB or a million files) with \"any size\"", DupWords.LongJob(huge, 0) && DupWords.LongJob(many, 0) && !DupWords.LongJob(huge, 1)
                && !DupWords.LongJob(small, 0) && DupWords.LongJobHint.Contains("\"over 100 MB\""));
        }

        // ---------------------------------------------------------------- likely first, proven in the background (2026-12-12)
        static DupChecker Started(Store s, bool hddToo, CancellationTokenSource cts, out Thread t)
        {
            var c = new DupChecker(new[] { s }, new[] { hddToo }, Query.Parse(""));
            t = new Thread(() => c.Run(cts.Token)) { IsBackground = true };
            t.Start();
            return c;
        }

        static bool Wait(Func<bool> what, int seconds = 30)
        {
            var sw = Stopwatch.StartNew();
            while (!what() && sw.Elapsed.TotalSeconds < seconds) Thread.Sleep(10);
            return what();
        }

        static void DupLikely()
        {
            string D = P("dupes4");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
            const int Q = DupChecker.Piece;

            // three real pairs and one pair that only looks alike (one byte differs a quarter in: no quick look sees it)
            foreach (int i in new[] { 0, 1, 2 }) { byte[] x = Noise(400_000 + i * 10_000, 800 + i); File.WriteAllBytes(F(@"likely\p" + i + " a.bin"), x); File.WriteAllBytes(F(@"likely\p" + i + " b.bin"), x); }
            byte[] look = Noise(500_000, 810);
            File.WriteAllBytes(F(@"likely\look a.bin"), look);
            look[125_000] ^= 1;
            File.WriteAllBytes(F(@"likely\look b.bin"), look);
            Store ls = ReadDir(Path.Combine(D, "likely"));
            var c = new DupChecker(new[] { ls }, new[] { false }, Query.Parse(""));
            c.Run(CancellationToken.None);
            var before = c.Groups();
            string sums = DupWords.Sums(before);
            Check("after the quick looks the likely groups are listed and the reading stops: nothing whole is read unless asked", c.Done && before.Count == 4 && before.All(g => !g.Proven)
                && c.BytesRead == 8L * 3 * Q && c.LikelyAtFirstFull == -1 && sums == "nothing proven yet   ·   4 likely  ·  about " + Fmt.Size(400_000 + 410_000 + 420_000 + 500_000), sums);

            DupGroup g410 = before.First(g => g.Size == 410_000);
            long b0 = c.BytesRead;
            c.Verify(new[] { g410 }, CancellationToken.None);
            Check("verify one group: only its files are read whole; it is proven in place (the same group); the others stay likely", g410.Proven && c.Groups().Contains(g410)
                && c.BytesRead == b0 + 2 * 410_000 && c.Groups().Count(g => !g.Proven) == 3, Fmt.Size(c.BytesRead - b0));

            DupGroup lookGroup = before.First(g => g.Size == 500_000);
            c.VerifyAll(CancellationToken.None);
            var after = c.Groups();
            Check("verify all: the rest is proven in place; the one that only looked alike disappears and is counted", after.Count == 3 && after.All(g => g.Proven && g.Hash != null)
                && before.Where(g => g != lookGroup).All(g => after.Contains(g)) && !after.Contains(lookGroup) && c.NotSame == 2
                && DupWords.Sums(after) == "3 groups proven  ·  " + Fmt.Size(400_000 + 410_000 + 420_000) + " could be freed"
                && DupChecker.ToRead(after) == 0, c.NotSame + " not the same");

            // after a restart: the proven groups and the likely list come back at once, nothing read
            for (int i = 0; i < 8; i++) { byte[] x = Noise(1_000_000 + i * 50_000, 900 + i); File.WriteAllBytes(F(@"queue\q" + i + " a.bin"), x); File.WriteAllBytes(F(@"queue\q" + i + " b.bin"), x); }
            Store qs = ReadDir(Path.Combine(D, "queue"));
            var cq = new DupChecker(new[] { qs }, new[] { true }, Query.Parse(""));
            cq.Run(CancellationToken.None);
            DupGroup smallest = cq.Groups().Last();
            cq.Verify(new[] { smallest }, CancellationToken.None);
            HashBook.Save();
            HashBook.Forget();
            var again = new DupChecker(new[] { qs }, new[] { true }, Query.Parse(""));
            again.Run(CancellationToken.None);
            var ag = again.Groups();
            var c2 = new DupChecker(new[] { ls }, new[] { false }, Query.Parse(""));
            c2.Run(CancellationToken.None);
            Check("after a restart the list comes back at once without reading: what was proven is proven, what was likely is likely",
                again.BytesRead == 0 && ag.Count == 8 && ag.Count(g => g.Proven) == 1 && ag.First(g => g.Proven).Size == 1_000_000 && c2.BytesRead == 0 && c2.Groups().Count == 3
                && c2.Groups().All(g => g.Proven), again.BytesRead + " / " + ag.Count(g => g.Proven) + " proven");

            // a delete proves one likely group alone; a look-alike comes out as not the same
            File.WriteAllBytes(F(@"solo\same a.bin"), Noise(600_000, 950));
            File.WriteAllBytes(F(@"solo\same b.bin"), Noise(600_000, 950));
            byte[] alike = Noise(700_000, 951);
            File.WriteAllBytes(F(@"solo\alike a.bin"), alike);
            alike[180_000] ^= 1;
            File.WriteAllBytes(F(@"solo\alike b.bin"), alike);
            var cs = new DupChecker(new[] { ReadDir(Path.Combine(D, "solo")) }, new[] { false }, Query.Parse(""));
            cs.Run(CancellationToken.None);
            DupGroup gs = cs.Groups().First(g => g.Size == 600_000), ga = cs.Groups().First(g => g.Size == 700_000);
            bool stillLikely = !gs.Proven && !ga.Proven;
            bool okSame = cs.ProveSoon(gs).Wait(30000) && gs.Proven;
            cs.ProveSoon(ga).Wait(30000);
            Check("one likely group can be proven alone (what a delete does first); a look-alike is not proven and leaves the list", stillLikely && okSame && !ga.Proven
                && !cs.Groups().Contains(ga) && cs.Groups().Contains(gs), stillLikely + " " + okSame);

            // a better quick look on SSDs for big files: 8 places instead of 3 (here "big" from 1 MB, to keep the test small)
            long keep = DupChecker.BigSampleFrom;
            DupChecker.BigSampleFrom = 1L << 20;
            byte[] b8 = Noise(2 * 1024 * 1024, 960);
            File.WriteAllBytes(F(@"eight\a.bin"), b8);
            long spot = (b8.Length - Q) * 2L / 7 + 10;                  // inside the 3rd of 8 places, outside all 3 of the old ones
            b8[spot] ^= 1;
            File.WriteAllBytes(F(@"eight\b.bin"), b8);
            Store es = ReadDir(Path.Combine(D, "eight"));
            DupChecker ssd = Dups(es);
            var hddRun = new DupChecker(new[] { es }, new[] { true }, Query.Parse(""));
            hddRun.Run(CancellationToken.None);
            bool hddLikely = hddRun.Groups().Count == 1;
            hddRun.VerifyAll(CancellationToken.None);
            // the cost: 10 different files of one size, once with 8 places, once with 3
            for (int i = 0; i < 10; i++) File.WriteAllBytes(F(@"cost8\f" + i + ".bin"), Noise(3 * 1024 * 1024, 970 + i));
            for (int i = 0; i < 10; i++) File.WriteAllBytes(F(@"cost3\f" + i + ".bin"), Noise(3 * 1024 * 1024, 990 + i));
            DupChecker c8 = Dups(ReadDir(Path.Combine(D, "cost8")));
            DupChecker.BigSampleFrom = long.MaxValue;
            DupChecker c3 = Dups(ReadDir(Path.Combine(D, "cost3")));
            DupChecker.BigSampleFrom = keep;
            Check("big files on an SSD: the quick look samples 8 places and rules out a difference 3 places miss (never listed as likely); on a hard disk it stays at 3 (likely, then verify decides)",
                ssd.Groups().Count == 0 && ssd.NotSame == 0 && ssd.BytesRead == 2L * 8 * Q && hddLikely && hddRun.Groups().Count == 0 && hddRun.NotSame == 2
                && c8.BytesRead == 10L * 8 * Q && c3.BytesRead == 10L * 3 * Q,
                "cost per big file: " + Fmt.Size(8L * Q) + " instead of " + Fmt.Size(3L * Q) + "; 10 files: " + (c8.Seconds * 1000).ToString("0", Inv) + " ms with 8, " + (c3.Seconds * 1000).ToString("0", Inv) + " ms with 3 (files Windows still holds in memory)");
        }

        // ---------------------------------------------------------------- after the review (2026-12-12): each fails without its fix
        static void ReviewEngine()
        {
            string D = P("review");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };

            // A2: content rewritten with the "changed" date put back: the proof is not used again, and not trusted at the "yes"
            byte[] x = Noise(300_000, 1201);
            File.WriteAllBytes(F(@"vc\a.bin"), x);
            File.WriteAllBytes(F(@"vc\b.bin"), x);
            Store vs = ReadDir(Path.Combine(D, "vc"));
            DupChecker first = Dups(vs);
            DupGroup g = first.Groups().Single();
            DupCopy b = g.Copies.First(c => c.Path.EndsWith("b.bin"));
            DateTime when = File.GetLastWriteTimeUtc(F(@"vc\b.bin"));
            bool provenBefore = DupDelete.StillProven(b, g.Size) && DupDelete.SameLook(g, b);
            File.WriteAllBytes(F(@"vc\b.bin"), Noise(300_000, 1202));
            File.SetLastWriteTimeUtc(F(@"vc\b.bin"), when);                 // as VeraCrypt or a "keep the date" tag editor does
            DupChecker again = Dups(vs);
            Check("A2: content rewritten with the date put back: the change time tells, the kept proof is not used, the delete check says no",
                provenBefore && !DupDelete.StillProven(b, g.Size) && again.Groups().Count == 0 && again.BytesRead > 0, again.BytesRead + " bytes read again");
            var tampered = new DupGroup { Proven = true, Size = g.Size, Quick = (byte[])g.Quick.Clone(), Samples = g.Samples, Copies = g.Copies };
            tampered.Quick[0] ^= 1;
            bool lookChanged;
            string why = DupDelete.WhyNotNow(tampered, g.Copies[0], new HashSet<DupCopy> { g.Copies[0] }, new HashSet<DupCopy>(), new HashSet<(uint, ulong)>(), true, out lookChanged, out DupCopy keeperIgnored);
            Check("A2: at the \"yes\" the quick look is read again and compared with the proof (a difference = skipped, back to not proven)", lookChanged && why.Contains("not what was proven"), why);

            // A3: the kept proofs: exact path (upper/lower case counts), and the disk (serial + file index)
            byte[] q = new byte[16];
            q[3] = 7;
            HashBook.Put(@"X:\src\Makefile", 9, 1, 100, 200, 300, q, 3, null);
            bool exact = HashBook.Get(@"X:\src\Makefile", 9, 1, 100, 200, 300) != null;
            bool otherCase = HashBook.Get(@"X:\src\makefile", 9, 1, 100, 200, 300) != null;
            bool otherDisk = HashBook.Get(@"X:\src\Makefile", 10, 1, 100, 200, 300) != null;
            bool otherChange = HashBook.Get(@"X:\src\Makefile", 9, 1, 100, 200, 301) != null;
            bool noChange = HashBook.Get(@"X:\src\Makefile", 9, 1, 100, 200, 0) != null;
            Check("A3: a kept proof is used only for the exact path (case counts), the same disk and file, size and both times", exact && !otherCase && !otherDisk && !otherChange && !noChange);

            // A4: the Recycle Bin is refused for a name ending in a space or a dot ("a " would take "a"); for good is offered
            File.WriteAllText(F(@"trail\a"), "plain a");
            string spaced = Path.Combine(D, @"trail\a ");
            File.WriteAllText(Store.Long(spaced), "a with a space");
            string binWhy = DupDelete.WhyNotPlace(spaced, false, 10);
            Check("A4: the bin is refused for a name ending in a space or a dot, with \"delete for good\" offered; the plain name is fine",
                binWhy.Contains("ends in a space or a dot") && binWhy.Contains("only \"delete for good\"") && DupDelete.WhyNotPlace(spaced, true) == ""
                && DupDelete.WhyNotPlace(F(@"trail\a"), false, 10) == "", binWhy);

            // A7: a group made without saying so is not proven
            Check("A7: a group is not proven unless the proof says so", !new DupGroup().Proven);

            // B8: a path word with * or ? is a pattern on the path
            var jpgs = Find(real, "photos\\*.jpg");
            Check("B8: photos\\*.jpg finds the .jpg files in photos (a pattern on the path, not literal text)", Same(jpgs, "holiday beach.jpg", "party at the beach.jpg")
                && Search.Glob(@"C:\x\photos\a.jpg", @"photos\*.jpg") && !Search.Glob(@"C:\x\photos\a.png", @"photos\*.jpg") && Search.Glob(@"C:\x\photos\a.jpg", @"ph?tos\a.jpg"), J(jpgs));

            // B9: a verify stopped in the middle of a set and started again does not add the split groups twice
            byte[] xa = Noise(300_000, 1301), xb = (byte[])xa.Clone();
            xb[90_000] ^= 1;                                         // outside all three places of the quick look
            byte[] z = Noise(300_000, 1302);
            File.WriteAllBytes(F(@"split\a1.bin"), xa); File.WriteAllBytes(F(@"split\a2.bin"), xa);
            File.WriteAllBytes(F(@"split\b1.bin"), xb); File.WriteAllBytes(F(@"split\b2.bin"), xb);
            File.WriteAllBytes(F(@"split\c1.bin"), z); File.WriteAllBytes(F(@"split\c2.bin"), z);
            var cs = new DupChecker(new[] { ReadDir(Path.Combine(D, "split")) }, new[] { true }, Query.Parse(""));
            cs.Run(CancellationToken.None);
            var stop = new CancellationTokenSource();
            DupChecker.SlowDownMs = 20;
            var th = new Thread(() => cs.VerifyAll(stop.Token)) { IsBackground = true };
            th.Start();
            Wait(() => cs.Now != null && !cs.Now.Quick && cs.Now.Name.StartsWith("c"));
            stop.Cancel();
            th.Join(10000);
            DupChecker.SlowDownMs = 0;
            int afterStop = cs.Groups().Count(x2 => x2.Proven);
            cs.VerifyAll(CancellationToken.None);
            var gs = cs.Groups();
            Check("B9: a stopped verify started again: the groups already split are not added a second time", afterStop == 2 && gs.Count == 3 && gs.All(x2 => x2.Proven)
                && gs.Sum(x2 => x2.Waste) == 3 * 300_000, afterStop + " proven at the stop, " + gs.Count + " groups in the end");

            // B10: the counters of a verify are for that verify
            File.WriteAllBytes(F(@"count\p.bin"), Noise(250_000, 1401)); File.WriteAllBytes(F(@"count\p2.bin"), Noise(250_000, 1401));
            File.WriteAllBytes(F(@"count\r.bin"), Noise(260_000, 1402)); File.WriteAllBytes(F(@"count\r2.bin"), Noise(260_000, 1402));
            var cc = new DupChecker(new[] { ReadDir(Path.Combine(D, "count")) }, new[] { false }, Query.Parse(""));
            cc.Run(CancellationToken.None);
            var two = cc.Groups();
            cc.Verify(new[] { two[0] }, CancellationToken.None);
            int t1 = cc.VerifyTotal, d1 = cc.VerifyDone;
            cc.Verify(new[] { two[1] }, CancellationToken.None);
            Check("B10: each verify counts its own sets (the counters start again)", t1 == 1 && d1 == 1 && cc.VerifyTotal == 1 && cc.VerifyDone == 1, cc.VerifyTotal + "/" + cc.VerifyDone);

            // C11: the kept proofs: much smaller in memory, an append-only file
            GC.Collect(); GC.WaitForPendingFinalizers();
            long m0 = GC.GetTotalMemory(true);
            var old = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 1_000_000; i++)
                old[@"F:\Games\Some Game\mods\a mod with a name " + i + @"\textures\texture_" + i + ".dds"] = new object[] { (long)i, (long)i, new byte[16], (byte)3, null };
            GC.Collect(); GC.WaitForPendingFinalizers();
            long m1 = GC.GetTotalMemory(true);
            GC.KeepAlive(old);
            double before = (m1 - m0) / 1e6;
            old = null;
            GC.Collect(); GC.WaitForPendingFinalizers();
            long n0 = GC.GetTotalMemory(true);
            object fresh = HashBook.MadeUp(1_000_000);
            GC.Collect(); GC.WaitForPendingFinalizers();
            long n1 = GC.GetTotalMemory(true);
            double after = (n1 - n0) / 1e6;
            GC.KeepAlive(fresh);
            fresh = null;
            HashBook.Save(true);
            long size1 = new FileInfo(HashBook.FilePath).Length;
            HashBook.Put(@"X:\one more", 9, 2, 1, 2, 3, q, 3, null);
            HashBook.Save(true);
            long size2 = new FileInfo(HashBook.FilePath).Length;
            HashBook.Forget();
            bool back = HashBook.Get(@"X:\one more", 9, 2, 1, 2, 3) != null && HashBook.Get(@"X:\src\Makefile", 9, 1, 100, 200, 300) != null;
            Check("C11: kept proofs per million files in memory, before and after; the file only grows by one record per new proof (no rewrite), and reads back",
                after < before / 2 && size2 - size1 == 104 && back, (before * 1).ToString("0", Inv) + " bytes per file before, " + after.ToString("0", Inv) + " after (a million made-up entries)");
        }

        // ---------------------------------------------------------------- round 3 (2026-12-12)
        static void Round3Engine()
        {
            string D = P("round3");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };

            // the volume's own id is part of a file's identity: same serial and file number on another volume = another file
            File.WriteAllText(F(@"id\a.txt"), "identity");
            uint va, vb;
            ulong ia, ib;
            long len, ch;
            DateTime w;
            bool okA, okB, okNone;
            var realId = Native.VolumeIdOf;
            try
            {
                using (var fs = new FileStream(Path.Combine(D, @"id\a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Native.VolumeIdOf = h => @"\\?\volume{aaaaaaaa-0000-0000-0000-000000000001}";
                    okA = Native.FileIdentity(fs.SafeFileHandle, out va, out ia, out len, out w, out ch);
                    Native.VolumeIdOf = h => @"\\?\volume{aaaaaaaa-0000-0000-0000-000000000002}";
                    okB = Native.FileIdentity(fs.SafeFileHandle, out vb, out ib, out len, out w, out ch);
                    Native.VolumeIdOf = h => null;
                    uint vn; ulong inn;
                    okNone = Native.FileIdentity(fs.SafeFileHandle, out vn, out inn, out len, out w, out ch);
                }
            }
            finally { Native.VolumeIdOf = realId; }
            Check("a file's identity holds the volume's own id: a cloned drive (same serial, same file number) is another file; no id = not known",
                okA && okB && ia == ib && va != vb && !okNone, va + " / " + vb);
            bool realOk;
            using (var fs = new FileStream(Path.Combine(D, @"id\a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                realOk = Native.FileIdentity(fs.SafeFileHandle, out va, out ia, out len, out w, out ch);
            Check("the volume id is read on this PC's drive", realOk && va != 0, va.ToString());

            // kept proofs of an older kind are dropped (not trusted), and the file starts afresh so new proofs are kept
            string oldData = AppPaths.Data;
            HashBook.Forget();
            AppPaths.Use(F(@"data\x").Replace(@"\x", ""));
            try
            {
                var q16 = new byte[16]; q16[0] = 9;
                HashBook.Put(@"C:\made\up.bin", 77, 5, 1000, 111, 222, q16, 3, new byte[32]);
                HashBook.Save(true);
                byte[] file = File.ReadAllBytes(HashBook.FilePath);
                BitConverter.TryWriteBytes(file.AsSpan(8, 4), 3);                   // as written before round 3
                File.WriteAllBytes(HashBook.FilePath, file);
                HashBook.Forget();
                bool dropped = HashBook.Get(@"C:\made\up.bin", 77, 5, 1000, 111, 222) == null;
                HashBook.Put(@"C:\made\up.bin", 77, 5, 1000, 111, 222, q16, 3, new byte[32]);
                HashBook.Save(true);
                HashBook.Forget();
                bool keptAgain = HashBook.Get(@"C:\made\up.bin", 77, 5, 1000, 111, 222) != null;
                Check("kept proofs of the older kind are not used; the file starts afresh and new proofs are kept after a restart", dropped && keptAgain,
                    "dropped " + dropped + ", kept again " + keptAgain);
            }
            finally { HashBook.Forget(); AppPaths.Use(oldData); }

            // F9: a file only in the cloud is never read: left out of the check (counted) and never deleted
            byte[] x = Noise(300_000, 1601);
            foreach (string n in new[] { "c1.bin", "c2.bin", "c3.bin" }) File.WriteAllBytes(F(@"cloud\" + n), x);
            string cloudOne = Path.Combine(D, @"cloud\c3.bin");
            var realAttr = Native.AttributesOf;
            try
            {
                Native.AttributesOf = p => string.Equals(p, cloudOne, StringComparison.OrdinalIgnoreCase) ? 0x400000 | 0x20 : realAttr(p);
                var c = new DupChecker(new[] { ReadDir(Path.Combine(D, "cloud")) }, new[] { true }, Query.Parse(""));
                c.Run(CancellationToken.None);
                c.VerifyAll(CancellationToken.None);
                var g = c.Groups();
                Check("a file only in the cloud is never read: left out of the duplicates (counted), the others are proven", c.Cloud == 1 && g.Count == 1 && g[0].Proven
                    && g[0].Copies.Count == 2 && !g[0].Copies.Any(k => k.Path == cloudOne) && c.BytesRead <= 2L * 2 * 300_000,
                    c.Cloud + " in the cloud, " + g.Count + " groups, " + Fmt.Size(c.BytesRead) + " read");
                Check("a file only in the cloud is never deleted here", DupDelete.WhyNotPlace(cloudOne, true).Contains("only in the cloud")
                    && DupDelete.WhyNotPlace(cloudOne, false).Contains("only in the cloud"), DupDelete.WhyNotPlace(cloudOne, true));
            }
            finally { Native.AttributesOf = realAttr; }
        }

        // ---------------------------------------------------------------- the real-use test (2026-12-12)
        static void RealUseEngine()
        {
            string D = P("realuse");
            Func<string, string> F = n => { string f = Path.Combine(D, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };

            // E: an accented letter written as one letter or as letter + accent (names from a Mac): found either way
            string composed = "café", decomposed = "café";
            File.WriteAllText(F(@"accents\" + decomposed + " menu.txt"), "decomposed");
            File.WriteAllText(F(@"accents\" + composed + " notes.txt"), "composed");
            Store acc = ReadDir(Path.Combine(D, "accents"));
            var a1 = Find(acc, composed);
            var a2 = Find(acc, decomposed);
            Check("E: typing the accent either way finds both names (one stored composed, one as letter + accent)", a1.Count == 2 && a2.Count == 2, J(a1) + " / " + J(a2));

            // H: a verify stopped part-way goes on where it stopped (this run), nothing is read twice
            byte[] x = Noise(8 * 1024 * 1024, 1501);
            File.WriteAllBytes(F(@"resume\a.bin"), x);
            File.WriteAllBytes(F(@"resume\b.bin"), x);
            var c = new DupChecker(new[] { ReadDir(Path.Combine(D, "resume")) }, new[] { true }, Query.Parse(""));
            c.Run(CancellationToken.None);
            long afterLooks = c.BytesRead;
            var stop = new CancellationTokenSource();
            DupChecker.SlowDownMs = 30;
            var th = new Thread(() => c.VerifyAll(stop.Token)) { IsBackground = true };
            th.Start();
            Wait(() => c.Now != null && !c.Now.Quick && Interlocked.Read(ref c.Now.Read) >= 3 * 1024 * 1024);
            stop.Cancel();
            th.Join(10000);
            DupChecker.SlowDownMs = 0;
            long atStop = c.BytesRead - afterLooks;
            // round 3: while it goes on, the line says what was already checked apart from what is read now
            DupChecker.SlowDownMs = 20;
            var th2 = new Thread(() => c.VerifyAll(CancellationToken.None)) { IsBackground = true };
            th2.Start();
            Wait(() => c.Verifying && c.Now != null && !c.Now.Quick && Interlocked.Read(ref c.Now.Read) > Interlocked.Read(ref c.VerifyResumed) / 2 + 1);
            string goingOn = DupWords.Work(c);
            DupChecker.SlowDownMs = 0;
            th2.Join(20000);
            Check("round 3: a verify that goes on says what was already checked apart from what it reads now, and no speed before 2 seconds of it",
                goingOn.Contains(" already checked") && !goingOn.Contains("a second") && c.VerifyResumed >= 3L * 1024 * 1024, goingOn);
            long whole = c.BytesRead - afterLooks;
            Check("H: a verify stopped part-way goes on where it stopped: in all, each file is read whole exactly once", atStop >= 3 * 1024 * 1024 && atStop < 16L * 1024 * 1024
                && whole == 16L * 1024 * 1024 && c.Groups().Count == 1 && c.Groups()[0].Proven, Fmt.Size(atStop) + " at the stop, " + Fmt.Size(whole) + " in all");
        }

        // ---------------------------------------------------------------- deleting copies: the rules (2026-12-12)
        static void DupDeleteRules()
        {
            string D = P("dupes3");
            Directory.CreateDirectory(D);
            string win = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "x", "y.dll");
            Check("refused places: Windows, Program Files, the Recycle Bin and System Volume Information, network places", DupDelete.WhyNotPlace(win, true).Contains("Windows or to installed programs")
                && DupDelete.WhyNotPlace(pf, true).Contains("installed programs") && DupDelete.WhyNotPlace(@"F:\$RECYCLE.BIN\x.txt", true) == "Windows needs it"
                && DupDelete.WhyNotPlace(@"D:\System Volume Information\x", true) == "Windows needs it" && DupDelete.WhyNotPlace(@"\\server\share\x.txt", true).Contains("network"),
                DupDelete.WhyNotPlace(win, true));
            Directory.CreateDirectory(Path.Combine(D, "real"));
            File.WriteAllText(Path.Combine(D, @"real\file.txt"), "x");
            bool j = Junction(Path.Combine(D, "link"), Path.Combine(D, "real"));
            if (!j) Skip("a file reached through a link is refused", "this PC could not make a junction");
            else Check("a file reached through a link is refused; a folder is refused (only files)", DupDelete.WhyNotPlace(Path.Combine(D, @"link\file.txt"), true).Contains("through a link")
                && DupDelete.WhyNotPlace(Path.Combine(D, "real"), true).Contains("folder") && DupDelete.WhyNotPlace(Path.Combine(D, @"real\file.txt"), false) == "", DupDelete.WhyNotPlace(Path.Combine(D, @"link\file.txt"), true));
            string longDir = D;
            while (longDir.Length < 250) longDir = Path.Combine(longDir, "a long folder name for the test");
            Directory.CreateDirectory(Store.Long(longDir));
            string longFile = Path.Combine(longDir, "long file.txt");
            File.WriteAllText(Store.Long(longFile), "far");
            Check("the Recycle Bin cannot take a path over 259 letters: refused for the bin, with the hint; \"for good\" works there", DupDelete.WhyNotPlace(longFile, false).Contains("only \"delete for good\"")
                && DupDelete.WhyNotPlace(longFile, true) == "", DupDelete.WhyNotPlace(longFile, false));

            string ro = Path.Combine(D, "read only.txt");
            File.WriteAllText(ro, "x");
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            string held = Path.Combine(D, "held.txt");
            File.WriteAllText(held, "x");
            string heldWhy;
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read)) heldWhy = DupDelete.EraseFile(held);
            Check("for good: a read-only file goes (the mark off first); a file held open by another program stays and says so", DupDelete.EraseFile(ro) == "" && !File.Exists(ro)
                && heldWhy == "in use by another program" && File.Exists(held), heldWhy);

            var g = new DupGroup { Size = 1, Distinct = 2, Copies = { new DupCopy { Path = @"X:\a.txt", Index = 1 }, new DupCopy { Path = @"X:\b.txt", Index = 2 } } };
            var all = g.Copies.Select(c => new KeyValuePair<DupGroup, DupCopy>(g, c)).ToList();
            Check("every copy of a file selected: refused as a whole, in plain words", DupDelete.WhyNotSelection(all) == "that would delete every copy of \"a.txt\": unselect the one to keep"
                && DupDelete.WhyNotSelection(all.Take(1).ToList()) == "", DupDelete.WhyNotSelection(all));

            // ONE real trip to the Recycle Bin with the test's own tiny file, then taken out of the bin again
            string tiny = Path.Combine(D, "recycle-me-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            File.WriteAllText(tiny, "finder self-test");
            // the very call a delete makes (DupDelete.Recycler, not a test hook), with the flags it always uses
            bool flagsPinned = Native.RecycleFlags == (Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI | Native.FOF_WANTNUKEWARNING);
            string err = flagsPinned ? DupDelete.Recycler(tiny, IntPtr.Zero) : "the flags changed";
            bool gone = !File.Exists(tiny);
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            string bin = Path.Combine(Path.GetPathRoot(tiny), "$RECYCLE.BIN", sid);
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
                        if (string.Equals(original, tiny, StringComparison.OrdinalIgnoreCase)) { found = info; break; }
                    }
                    catch { }
                }
            string kept = found != null ? Path.Combine(bin, "$R" + Path.GetFileName(found).Substring(2)) : null;
            bool intact = kept != null && File.Exists(kept) && File.ReadAllText(kept) == "finder self-test";
            Check("one real trip to the Recycle Bin: Windows took the file and it sits whole in the bin (then taken out again)", err == "" && gone && found != null && intact,
                "err '" + err + "' gone " + gone + " in bin " + (found != null));
            try { if (kept != null) File.Delete(kept); if (found != null) File.Delete(found); } catch { }        // the test's own file, out of the bin again
        }

        static void PlacesWords()
        {
            var now = new DateTime(2026, 12, 11, 23, 30, 0);
            Check("how old a reading is, in plain words", Words.Age(new DateTime(2026, 12, 11, 23, 4, 0), now) == "read today 23:04" && Words.Age(new DateTime(2026, 12, 10, 9, 10, 0), now) == "read yesterday 09:10"
                && Words.Age(now.AddDays(-3), now) == "read 3 days ago" && Words.Age(new DateTime(2026, 5, 3), now) == "read on 3 May 2026" && Words.Age(DateTime.MinValue, now) == "never read"
                && Words.Elapsed(TimeSpan.FromMinutes(41.5)) == "41 min" && Words.Elapsed(TimeSpan.FromSeconds(35)) == "35 s" && Words.Elapsed(TimeSpan.FromMinutes(72)) == "1 h 12 min");
            var hdd = new List<Part> { new Part { Place = @"D:\", Hdd = true, ReadAt = now.AddDays(-2) } };
            var folder = new List<Part> { new Part { Place = @"F:\games", ReadAt = new DateTime(2026, 12, 11, 23, 4, 0) } };
            var many = new List<Part>
            {
                new Part { Place = @"C:\", ReadAt = new DateTime(2026, 12, 11, 23, 4, 0) },
                new Part { Place = @"D:\", Hdd = true, ReadAt = now.AddDays(-2) },
                new Part { Place = @"E:\", ReadAt = new DateTime(2026, 12, 11, 23, 4, 0) },
                new Part { Place = @"G:\", Hdd = true, ReadAt = now.AddDays(-2) },
                new Part { Place = @"H:\", Offline = true, ReadAt = now.AddDays(-5) },
            };
            string s1 = Words.Status(hdd, now), s2 = Words.Status(folder, now), s3 = Words.Status(many, now);
            Check("the status line: how old, a hard disk, not plugged in, and that update renews it", s1 == "read 2 days ago"
                && s2 == "read today 23:04"
                && s3 == "C:\\ E:\\ read today 23:04  ·  D:\\ G:\\ read 2 days ago  ·  H:\\ is not plugged in (read 5 days ago)", s1 + " | " + s2 + " | " + s3);
            var work = new List<Part>
            {
                new Part { Place = @"C:\", Fresh = true, ReadAt = now }, new Part { Place = @"E:\", Fresh = true, ReadAt = now }, new Part { Place = @"F:\", Fresh = true, ReadAt = now },
                new Part { Place = @"D:\", Hdd = true, Reader = new Reader(new string[0], false) }, new Part { Place = @"G:\", Hdd = true, Waiting = true },
            };
            string w = Words.Work(work, 16_204_113, TimeSpan.FromMinutes(41));
            Check("the working line: which drive is read now, which are done, how many are left, the time so far",
                w == "reading D:\\ (a slow drive)  ·  C:\\ E:\\ F:\\ done  ·  1 left  ·  16,204,113 things  ·  41 min" && Words.Work(hdd, 5, TimeSpan.Zero) == "", w);

            // drives searched together
            Func<string, Store> drive = root => { var st = new Store(); st.Add(root, -1, 0, 0, Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4)); return st; };
            Store a = drive(@"A:\"), b = drive(@"B:\");
            a.Add("beach.txt", 0, 1, 1, Store.FlagsFor("beach.txt", false, false));
            a.Add("my beach house.txt", 0, 1, 1, Store.FlagsFor("my beach house.txt", false, false));
            b.Add("beach party.txt", 0, 1, 1, Store.FlagsFor("beach party.txt", false, false));
            b.Add("Beach", 0, 0, 1, Store.FlagsFor("Beach", true, false));
            Result r = Search.Run(new[] { a, b }, Query.Parse("beach"), SortBy.Best, false, CancellationToken.None);
            var stores = new[] { a, b };
            string got = string.Join(" | ", r.Ids.Select((id, i) => stores[r.Parts[i]].Name(id).ToString() + "@" + r.Parts[i]));
            Check("several drives are searched as one, best first across them", got == "Beach@1 | beach.txt@0 | beach party.txt@1 | my beach house.txt@0" && r.Total == 4, got);

            Func<string, bool?> keep = Drives.Seeks;
            Drives.Seeks = p => null;
            bool unknown = Drives.IsHdd(@"Q:\");
            Drives.Seeks = p => false;
            bool ssd = !Drives.IsHdd(@"Q:\");
            Drives.Seeks = keep;
            Check("a drive Windows cannot tell about counts as a hard disk (2 workers); an SSD gets more", unknown && ssd && Drives.HddWorkers == 2 && Drives.SsdWorkers >= 4);
        }
    }
}
