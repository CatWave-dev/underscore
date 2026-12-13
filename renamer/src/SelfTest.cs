using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Renamer
{
    // Renamer.exe --selftest <work folder> <result file>
    // The engine against real files and folders that the test makes itself, inside the work folder only.
    public static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int bad;

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) bad++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        static Item It(string full, bool folder = false) { return new Item { Full = full, IsFolder = folder, Changed = new DateTime(2026, 3, 4, 15, 6, 7), Made = new DateTime(2025, 1, 2, 3, 4, 5) }; }

        static string Name1(string name, Rules r, bool folder = false, int index = 0, int count = 1)
        {
            string stem;
            return Namer.Compose(It(@"C:\x\" + name, folder), index, count, r, out stem);
        }

        static List<Item> Read(params string[] paths) { return paths.Select(p => Reader.Read(p)).ToList(); }

        // the planner's clash check as it was before 2026-12-12 (one round per blocked line): the reference the new
        // one-pass check must agree with, message for message
        static void OldClash(List<Item> mine, ICollection<string> others)
        {
            bool again = true;
            while (again)
            {
                again = false;
                var movers = mine.Where(i => i.Changes && i.Problem.Length == 0).ToList();
                var stay = new HashSet<string>(others, StringComparer.OrdinalIgnoreCase);
                foreach (Item it in mine) if (!(it.Changes && it.Problem.Length == 0)) stay.Add(it.Name);
                var wanted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (Item it in movers) { int n; wanted.TryGetValue(it.NewName, out n); wanted[it.NewName] = n + 1; }
                foreach (Item it in movers)
                {
                    if (wanted[it.NewName] > 1) { it.Problem = Planner.Twice; again = true; }
                    else if (stay.Contains(it.NewName)) { it.Problem = Planner.Taken; again = true; }
                }
            }
        }

        // a junction (Windows' own mklink, no admin needed, no window); false when this PC cannot make one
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

        static string Names(string dir) { return string.Join("|", Directory.GetFileSystemEntries(Native.Long(dir)).Select(Paths.Name).Where(n => n != TestFolder.Mark).OrderBy(n => n, StringComparer.Ordinal)); }

        public static int Run(string dir, string resultFile)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                string W = Path.GetFullPath(dir);
                TestFolder.Fresh(W);
                AppPaths.Use(Path.Combine(W, "data"));
                Func<string, string> P = n => Path.Combine(W, n);
                Action<string, string> file = (p, text) => { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, text); };

                // ---------------------------------------------------------------- taking a name apart
                string s, e;
                Namer.Split("holiday.JPG", false, out s, out e);
                bool split = s == "holiday" && e == ".JPG";
                Namer.Split("archive.tar.gz", false, out s, out e);
                split &= s == "archive.tar" && e == ".gz";
                Namer.Split(".gitignore", false, out s, out e);
                split &= s == ".gitignore" && e == "";
                Namer.Split("Mr. Smith's letter", false, out s, out e);
                split &= s == "Mr. Smith's letter" && e == "";
                Namer.Split("folder.v2", true, out s, out e);
                split &= s == "folder.v2" && e == "";
                Namer.Split("no ending", false, out s, out e);
                split &= s == "no ending" && e == "";
                Check("a name is split into the name and its ending; a folder, '.gitignore' and 'Mr. Smith's letter' have no ending", split);

                // ---------------------------------------------------------------- making a name
                Func<string, Rules> N = pattern => new Rules { Pattern = pattern };
                Check("nothing asked: every name stays exactly as it is (an empty line, or only spaces)",
                    new Rules().Nothing && N("   ").Nothing && !N("a").Nothing && !new Rules { Ending = Ending.Lower }.Nothing);
                Check("what is typed around <name> goes around the name, before the ending; a piece can be written in any case",
                    Name1("beach.jpg", N("2026 <name> final")) == "2026 beach final.jpg" && Name1("beach.jpg", N("<NAME>_x")) == "beach_x.jpg" && Name1("beach.jpg", N("<name>")) == "beach.jpg");
                Check("his example: image_building32_<number> gives image_building32_1, _2 ... a different number for each line",
                    Name1("a.jpg", N("image_building32_<number>"), false, 0, 3) == "image_building32_1.jpg" && Name1("b.jpg", N("image_building32_<number>"), false, 2, 3) == "image_building32_3.jpg"
                    && Name1("b.png", N("image_building32_<number>"), false, 11, 40) == "image_building32_12.png", Name1("a.jpg", N("image_building32_<number>"), false, 0, 3));
                Check("a name typed without any piece gets its number by itself, joined the way the name is written (_ , - or a space); one file alone gets none",
                    Name1("a.jpg", N("image_building32"), false, 0, 3) == "image_building32_1.jpg" && Name1("a.jpg", N("image_building32_"), false, 0, 3) == "image_building32_1.jpg"
                    && Name1("a.jpg", N("my-trip"), false, 0, 3) == "my-trip-1.jpg" && Name1("a.jpg", N("my trip_2"), false, 0, 3) == "my trip_2 1.jpg"
                    && Name1("IMG_1.jpg", N("holiday"), false, 0, 12) == "holiday 01.jpg" && Name1("IMG_9.jpg", N("holiday"), false, 11, 12) == "holiday 12.jpg" && Name1("a.jpg", N("holiday"), false, 2, 3) == "holiday 3.jpg"
                    && Name1("a.jpg", N("holiday"), false, 99, 100) == "holiday 100.jpg" && Name1("a.jpg", N("holiday"), false, 0, 100) == "holiday 001.jpg" && Name1("a.jpg", N("holiday"), false, 0, 1) == "holiday.jpg"
                    && N("holiday").AutoNumber(2) && !N("holiday").AutoNumber(1) && !N("<name> x").AutoNumber(5) && !N("x <number>").AutoNumber(5) && !N("<random>").AutoNumber(5) && N("<date>").AutoNumber(5),
                    Name1("a.jpg", N("image_building32"), false, 0, 3) + " | " + Name1("a.jpg", N("my trip_2"), false, 0, 3) + " | " + Name1("IMG_1.jpg", N("holiday"), false, 0, 12));
                Check("the number can start anywhere, have fixed digits, and stand wherever it is typed",
                    Name1("a.jpg", new Rules { Pattern = "<number> <name>", NumberStart = 5, NumberDigits = 3 }, false, 2, 4) == "007 a.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<name>_<number>", NumberStart = 0 }, false, 0, 3) == "a_0.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<name>-<number>", NumberStart = 998 }, false, 3, 4) == "a-1001.jpg"
                    && Name1("a.jpg", N("<number>"), false, 4, 9) == "5.jpg" && Name1("a.jpg", N("p<number>_of_<number>"), false, 1, 3) == "p2_of_2.jpg");
                Check("the date of the file, in five ways",
                    Name1("a.jpg", N("<date> <name>")) == "2026-03-04 a.jpg" && Name1("a.jpg", new Rules { Pattern = "<name>_<date>", DateForm = "yyyyMMdd" }) == "a_20260304.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<date> <name>", DateForm = "dd.MM.yyyy" }) == "04.03.2026 a.jpg" && Name1("a.jpg", new Rules { Pattern = "<date> <name>", DateForm = "yyyy-MM-dd HH.mm" }) == "2026-03-04 15.06 a.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<date> <name>", DateForm = "dd-MM-yyyy", DateOf = "made" }) == "02-01-2025 a.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<date> <name>", DateForm = "something:else" }) == "2026-03-04 a.jpg",
                    Name1("a.jpg", new Rules { Pattern = "<date> <name>", DateForm = "yyyy-MM-dd HH.mm" }));
                Check("replace works on the name the file has: upper and lower case do not matter unless asked; every place it occurs; replacing with nothing removes",
                    Name1("IMG_img_1.jpg", new Rules { Find = "img", With = "pic" }) == "pic_pic_1.jpg" && Name1("IMG_img_1.jpg", new Rules { Find = "img", With = "pic", CaseMatters = true }) == "IMG_pic_1.jpg"
                    && Name1("IMG_0001.jpg", new Rules { Find = "IMG_", With = "" }) == "0001.jpg" && Name1("a.b.jpg", new Rules { Find = ".", With = " " }) == "a b.jpg"
                    && Name1("photo.jpg", new Rules { Find = "jpg", With = "png" }) == "photo.jpg" && Name1("IMG_1.jpg", new Rules { Pattern = "img <name>", Find = "img", With = "pic" }) == "img pic_1.jpg");
                Check("letters taken off the front and the back of the name (an emoji is never cut in half)",
                    Name1("2024-01-01_beach.jpg", new Rules { CutFront = 11 }) == "beach.jpg" && Name1("beach (1).jpg", new Rules { CutBack = 4 }) == "beach.jpg"
                    && Name1("\U0001F600\U0001F601ab.txt", new Rules { CutFront = 1 }) == "\U0001F601ab.txt" && Name1("ab.txt", new Rules { CutFront = 5, Pattern = "<name>x" }) == "x.txt");
                Check("letters: lower, UPPER, Every Word (2nd and don't stay right); what was typed follows too",
                    Name1("My HOLIDAY pics.JPG", new Rules { Letters = Letters.Lower }) == "my holiday pics.JPG" && Name1("My pics.jpg", new Rules { Letters = Letters.Upper }) == "MY PICS.jpg"
                    && Name1("the 2nd day, don't_stop-me.txt", new Rules { Letters = Letters.Title }) == "The 2nd Day, Don't_Stop-Me.txt" && Name1("ÉCOLE d'été.txt", new Rules { Letters = Letters.Lower }) == "école d'été.txt"
                    && Name1("pic.jpg", new Rules { Pattern = "My <name>", Letters = Letters.Upper }) == "MY PIC.jpg",
                    Name1("the 2nd day, don't_stop-me.txt", new Rules { Letters = Letters.Title }));
                Check("spaces: to _, to -, _ to spaces, none",
                    Name1("my big file.txt", new Rules { Spaces = Spaces.ToUnderscore }) == "my_big_file.txt" && Name1("my big file.txt", new Rules { Spaces = Spaces.ToDash }) == "my-big-file.txt"
                    && Name1("my_big_file.txt", new Rules { Spaces = Spaces.FromUnderscore }) == "my big file.txt" && Name1("my big file.txt", new Rules { Spaces = Spaces.None }) == "mybigfile.txt"
                    && Name1("a.txt", new Rules { Pattern = "<name> <number>", Spaces = Spaces.ToUnderscore }, false, 0, 1) == "a_1.txt");
                Check("the ending: as it is, lower, UPPER; a folder has none and is not touched by it",
                    Name1("a.JPG", new Rules { Ending = Ending.Lower }) == "a.jpg" && Name1("a.jpg", new Rules { Ending = Ending.Upper }) == "a.JPG" && Name1("a.JPG", N("x<name>")) == "xa.JPG"
                    && Name1("Trip.V2", new Rules { Ending = Ending.Lower }, true) == "Trip.V2" && Name1("Trip.V2", N("<name> old"), true) == "Trip.V2 old");
                Check("spaces at either end are dropped, and a dot or a space at the very end (Windows would drop them anyway)",
                    Name1("a.txt", N("  x <name> y  ")) == "x a y.txt" && Name1("folder", N("<name>..."), true) == "folder" && Name1("folder", N("<name> v2. "), true) == "folder v2");
                Check("a piece that does not exist is found (so the window can say which pieces there are)",
                    Namer.OddPiece("<nmae>_1") == "<nmae>" && Namer.OddPiece("a<b") == "<" && Namer.OddPiece("a>b") == ">" && Namer.OddPiece("<name> <number> <random> <date>") == "" && Namer.OddPiece("plain") == ""
                    && Namer.AutoJoin("a_b <name>") == " " && Namer.AutoJoin("a_b<number>") == "_" && Namer.AutoJoin("<name>") == " " && Namer.Add("trip", "<number>") == "trip <number>"
                    && Namer.Add("my_trip", "<number>") == "my_trip_<number>" && Namer.Add("trip-", "<number>") == "trip-<number>" && Namer.Add("", "<name>") == "<name>" && Namer.Add("trip (", "<number>") == "trip (<number>" && Namer.Add("<name>", "<number>") == "<name> <number>");

                // ---------------------------------------------------------------- names Windows refuses
                Func<string, Rules, string> why = (name, r) =>
                {
                    Item it = It(@"C:\x\" + name);
                    string stem, whole = Namer.Compose(it, 0, 1, r, out stem);
                    return Namer.Check(whole, stem, it);
                };
                Check("a name that would be empty, or holds \\ / : * ? \" < > |, is refused in plain words",
                    why("a.txt", new Rules { CutFront = 50 }).Contains("empty") && why("a.txt", new Rules { Find = "a", With = "" }).Contains("empty")
                    && why("a.txt", N("what?<name>")).Contains("cannot hold") && why("a.txt", N("<name>a/b")).Contains("cannot hold") && why("a.txt", new Rules { Find = "a", With = "x:y" }).Contains("cannot hold")
                    && why("a.txt", N("<nmae>")).Contains("cannot hold") && why("a.txt", N("ok <name>")) == "" && Namer.BadIn("a*b") == "*" && Namer.BadIn("fine name") == "");
                Check("the names Windows keeps for itself (CON, NUL, COM1...) are refused, with or without an ending",
                    why("a.txt", N("con")).Contains("CON") && why("a.txt", N("NUL")).Contains("NUL") && why("a.txt", N("Com1")).Contains("COM1") && why("a.txt", N("console")) == "" && why("a.txt", N("lpt10")) == "");
                Item deep = It(@"C:\" + new string('d', 200) + @"\a.txt");
                string stem2, wide = Namer.Compose(deep, 0, 1, N("<name>" + new string('x', 60)), out stem2);
                Item already = It(@"C:\" + new string('d', 280) + @"\abcdef.txt");
                string stem3, shorter = Namer.Compose(already, 0, 1, new Rules { CutBack = 3 }, out stem3);
                Check("too long is refused: a name over 255 letters, a path over 259 (unless the rename makes it shorter)",
                    why("a.txt", N("<name>" + new string('x', 255))).Contains("too long") && Namer.Check(wide, stem2, deep).Contains("path would be too long") && Namer.Check(shorter, stem3, already) == "");

                // ---------------------------------------------------------------- the plan: who can go, who stays
                Func<string[], string[], Rules, List<Item>> plan = (listed, alsoThere, r) =>
                {
                    List<Item> items = listed.Select(n => It(@"C:\x\" + n)).ToList();
                    Planner.Plan(items, r, d => listed.Concat(alsoThere).ToList());
                    return items;
                };
                Func<List<Item>, string> show = items => string.Join(" | ", items.Select(i => i.Name + ">" + i.NewName + (i.Problem.Length > 0 ? "!" + i.Problem : i.Changes ? "" : "=")));
                var p1 = plan(new[] { "a1.jpg", "a2.jpg", "c.txt" }, new string[0], new Rules { CutBack = 1 });
                Check("two lines that would get the same name are both stopped, each saying so; a line whose name would be empty too",
                    p1[0].Problem.Contains("same name") && p1[1].Problem.Contains("same name") && p1[2].Problem.Contains("empty"), show(p1));
                var p1b = plan(new[] { "a.jpg", "b.jpg", "c.txt" }, new string[0], N("x"));
                Check("one typed name for three files: each gets its number, nothing clashes", p1b.All(i => i.Problem == "" && i.Changes) && p1b[0].NewName == "x 1.jpg" && p1b[2].NewName == "x 3.txt", show(p1b));
                var p2 = plan(new[] { "a.jpg" }, new[] { "new a.jpg" }, N("new <name>"));
                var p2b = plan(new[] { "a.jpg" }, new[] { "NEW A.JPG" }, N("new <name>"));
                Check("a name that something else in the folder has is never taken (upper or lower case makes no difference)", p2[0].Problem.Contains("already taken") && p2b[0].Problem.Contains("already taken"), show(p2));
                var p3 = plan(new[] { "1.txt", "2.txt", "3.txt" }, new string[0], new Rules { Pattern = "<number>", NumberStart = 2 });
                Check("names passed along are fine: 1 -> 2, 2 -> 3, 3 -> 4", p3.All(i => i.Problem == "" && i.Changes) && p3[2].NewName == "4.txt", show(p3));
                var p4 = plan(new[] { "1.txt", "2.txt", "3.txt" }, new[] { "4.txt" }, new Rules { Pattern = "<number>", NumberStart = 2 });
                Check("... but when the last one cannot go (4 is taken), none of them can: each would land on a name that stays",
                    p4.All(i => i.Problem.Contains("already taken")), show(p4));
                var p5 = plan(new[] { "a.JPG", "b.jpg" }, new string[0], new Rules { Ending = Ending.Lower });
                Check("only upper / lower case changes: fine, and a line whose name does not change is left alone", p5[0].Changes && p5[0].Problem == "" && p5[0].NewName == "a.jpg" && !p5[1].Changes && p5[1].Problem == "", show(p5));
                var p6 = plan(new[] { "a.txt", "b.txt" }, new string[0], new Rules());
                var p6b = plan(new[] { "  odd name .JPG" }, new string[0], new Rules());
                Check("with nothing asked no line changes, not even a name with odd spaces in it", p6.All(i => !i.Changes && i.NewName == i.Name && i.Problem == "") && !p6b[0].Changes && p6b[0].NewName == "  odd name .JPG");
                var two = new List<Item> { It(@"C:\x\a.txt"), It(@"C:\y\a.txt") };
                Planner.Plan(two, N("<name>2"), d => new[] { "a.txt" });
                Check("the same name in two different folders is no clash", two.All(i => i.Problem == "" && i.NewName == "a2.txt"));
                var doneOnes = new List<Item> { It(@"C:\x\a.txt"), It(@"C:\x\b.txt") };
                doneOnes[0].State = State.Done;
                Planner.Plan(doneOnes, new Rules { Find = "b", With = "a" }, d => new[] { "a.txt", "b.txt" });
                Check("a line that was already renamed is not planned again, and its name counts as taken", doneOnes[1].Problem.Contains("already taken") && doneOnes[0].NewName == "", show(doneOnes));

                // ---------------------------------------------------------------- random names
                var rnd = Enumerable.Range(0, 400).Select(i => It(@"C:\x\f" + i + ".png")).ToList();
                var rr = N("<random>");
                Planner.Plan(rnd, rr, d => new string[0]);
                var first = rnd.Select(i => i.NewName).ToList();
                Planner.Plan(rnd, rr, d => new string[0]);
                bool stable = rnd.Select(i => i.NewName).SequenceEqual(first);
                bool shape = first.All(n => n.Length == 12 && n.EndsWith(".png") && n.Substring(0, 8).All(c => "abcdefghijkmnpqrstuvwxyz23456789".IndexOf(c) >= 0));
                rr.RandomLength = 5;
                rr.RandomKind = "numbers";
                Planner.Plan(rnd, rr, d => new string[0]);
                bool rolled = rnd.All(i => i.NewName.Length == 9 && i.NewName.Substring(0, 5).All(char.IsDigit)) && rnd.Select(i => i.NewName).Distinct().Count() == 400;
                rr.RandomKind = "letters";
                rr.Pattern = "pic_<random>";
                Planner.Plan(rnd, rr, d => new string[0]);
                bool letters = rnd.All(i => i.NewName.StartsWith("pic_") && i.NewName.Substring(4, 5).All(c => c >= 'a' && c <= 'z'));
                rr.Pattern = "<random>";
                Check("random names: 8 easy letters and numbers by default, no two alike, the same ones at every look; another length or kind rolls new ones; text can stand around them",
                    first.Distinct().Count() == 400 && stable && shape && rolled && letters && rnd.All(i => i.Problem == ""), first[0] + " " + rnd[0].NewName);
                rr.RandomLength = 1;
                rr.RandomKind = "numbers";
                Planner.Plan(rnd, rr, d => new string[0]);
                Check("when there are not enough different random names of that length, the lines left over say so (and nothing is doubled)",
                    rnd.Count(i => i.Problem == "") == 10 && rnd.Count(i => i.Problem.Contains("make it longer")) == 390 && rnd.Where(i => i.Problem == "").Select(i => i.NewName).Distinct().Count() == 10,
                    rnd.Count(i => i.Problem == "") + " free");

                // ---------------------------------------------------------------- paths that are dropped or typed
                Check("a dropped or typed path: quotes, forward slashes and a slash at the end are fine; a whole drive is not something to rename",
                    Paths.Clean("\"C:\\a b\\c.txt\"") == @"C:\a b\c.txt" && Paths.Clean("C:/a/b/") == @"C:\a\b" && Paths.Clean(@"C:\") == "" && Paths.Clean("") == "" && Paths.Clean(@"\\pc\share") == ""
                    && Paths.Clean(@"\\pc\share\x.txt") == @"\\pc\share\x.txt" && Paths.Clean(@"\\?\C:\a\b.txt") == @"C:\a\b.txt" && Paths.Clean(@"C:\a\..\b.txt") == @"C:\b.txt"
                    && Paths.Dir(@"C:\a.txt") == @"C:\" && Paths.Join(@"C:\", "a.txt") == @"C:\a.txt" && Paths.Name(@"C:\a\b. ") == "b. ");
                Check("what a thing is called on its line", Reader.Tag("a.JPG", false) == "PIC" && Reader.Tag("a.mkv", false) == "VIDEO" && Reader.Tag("a.flac", false) == "SOUND" && Reader.Tag("a", true) == "FOLDER"
                    && Reader.Tag("a.zip", false) == "ARCHIVE" && Reader.Tag("a.pdf", false) == "DOC" && Reader.Tag("a.xyz", false) == "FILE");

                // ================================================================ real files from here on
                // ---- a plain batch
                string A = P("batch");
                for (int i = 1; i <= 12; i++) file(Path.Combine(A, "IMG_" + (2040 + i) + ".JPG"), "picture " + i);
                file(Path.Combine(A, "notes.txt"), "notes");
                List<Item> batch = Reader.FilesIn(A).Select(f => Reader.Read(f)).ToList();
                var holiday = new Rules { Pattern = "holiday", Ending = Ending.Lower };
                Planner.Plan(batch, holiday);
                RunResult run;
                string logFile;
                using (UndoLog log = UndoLog.Start()) { logFile = log.File; run = Runner.Apply(batch, log); }
                bool named = Names(A) == string.Join("|", Enumerable.Range(1, 13).Select(i => "holiday " + i.ToString("00") + (i == 13 ? ".txt" : ".jpg")));
                Check("13 files get 'holiday 01' ... 'holiday 13', endings in lower case, each still holding what it held",
                    run.Done == 13 && run.Failed == 0 && named && File.ReadAllText(Path.Combine(A, "holiday 01.jpg")) == "picture 1" && File.ReadAllText(Path.Combine(A, "holiday 12.jpg")) == "picture 12"
                    && File.ReadAllText(Path.Combine(A, "holiday 13.txt")) == "notes" && batch.All(i => i.State == State.Done && i.Was.Length > 0 && Native.Exists(i.Full)), Names(A));
                DateTime when;
                List<Step> steps = UndoLog.Read(logFile, out when);
                Check("every rename was written down as it happened; the newest record is the one to undo", steps.Count == 13 && steps[0].From.EndsWith("IMG_2041.JPG") && steps[0].To.EndsWith("holiday 01.jpg")
                    && UndoLog.Latest() == logFile && (DateTime.Now - when).TotalMinutes < 5, steps.Count + " steps");
                UndoResult undone = Runner.Undo(steps, batch);
                UndoLog.MarkUndone(logFile);
                Check("undo puts every old name back, the lines are fresh again, and that record is not offered a second time",
                    undone.Back == 13 && undone.NotBack == 0 && Names(A) == string.Join("|", Enumerable.Range(1, 12).Select(i => "IMG_" + (2040 + i) + ".JPG")) + "|notes.txt"
                    && batch.All(i => i.State == State.Fresh) && batch[0].Name == "IMG_2041.JPG" && File.ReadAllText(Path.Combine(A, "IMG_2045.JPG")) == "picture 5" && UndoLog.Latest() == "", Names(A));

                // ---- never replaces
                string B = P("never");
                file(Path.Combine(B, "a.txt"), "the one to rename");
                List<Item> nv = Read(Path.Combine(B, "a.txt"));
                Planner.Plan(nv, new Rules { Pattern = "b" });
                file(Path.Combine(B, "b.txt"), "appeared after the plan");
                RunResult nrun = Runner.Apply(nv);
                Check("a file that appears under the new name after the plan is not replaced: the line fails, both files are untouched",
                    nrun.Done == 0 && nrun.Failed == 1 && nv[0].State == State.Failed && nv[0].Error.Contains("taken") && File.ReadAllText(Path.Combine(B, "a.txt")) == "the one to rename"
                    && File.ReadAllText(Path.Combine(B, "b.txt")) == "appeared after the plan" && nrun.Steps.Count == 0, nv[0].Error);
                using (UndoLog empty = UndoLog.Start()) { logFile = empty.File; }
                Check("a run that renamed nothing leaves no record behind", !File.Exists(logFile));

                // ---- names passed along, and rings
                string C = P("shift");
                for (int i = 1; i <= 6; i++) file(Path.Combine(C, i + ".txt"), "was " + i);
                List<Item> shift = Reader.FilesIn(C).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(shift, new Rules { Pattern = "<number>", NumberStart = 2 });
                RunResult srun;
                List<Step> sSteps;
                using (UndoLog log = UndoLog.Start()) { srun = Runner.Apply(shift, log); sSteps = srun.Steps; }
                Check("1..6 renamed to 2..7: each takes the name the next one just left, nothing is lost",
                    srun.Done == 6 && Names(C) == "2.txt|3.txt|4.txt|5.txt|6.txt|7.txt" && File.ReadAllText(Path.Combine(C, "2.txt")) == "was 1" && File.ReadAllText(Path.Combine(C, "7.txt")) == "was 6", Names(C));
                Runner.Undo(sSteps, shift);
                Check("... and undo walks it back", Names(C) == "1.txt|2.txt|3.txt|4.txt|5.txt|6.txt" && File.ReadAllText(Path.Combine(C, "1.txt")) == "was 1" && File.ReadAllText(Path.Combine(C, "6.txt")) == "was 6", Names(C));

                string D = P("ring");
                file(Path.Combine(D, "a.txt"), "was a");
                file(Path.Combine(D, "b.txt"), "was b");
                file(Path.Combine(D, "c.txt"), "was c");
                List<Item> ring = Read(Path.Combine(D, "a.txt"), Path.Combine(D, "b.txt"), Path.Combine(D, "c.txt"));
                ring[0].NewName = "b.txt"; ring[1].NewName = "c.txt"; ring[2].NewName = "a.txt";
                foreach (Item i in ring) i.Changes = true;
                RunResult rrun = Runner.Apply(ring);
                Check("a ring (a -> b, b -> c, c -> a): one steps aside, the names go round, no spare name is left behind",
                    rrun.Done == 3 && rrun.Failed == 0 && Names(D) == "a.txt|b.txt|c.txt" && File.ReadAllText(Path.Combine(D, "b.txt")) == "was a" && File.ReadAllText(Path.Combine(D, "c.txt")) == "was b"
                    && File.ReadAllText(Path.Combine(D, "a.txt")) == "was c" && rrun.Steps.Count == 4, Names(D) + " " + rrun.Steps.Count);
                UndoResult ru = Runner.Undo(rrun.Steps, ring);
                Check("... and undo of a ring gives everyone their own name back", ru.Back == 3 && ru.NotBack == 0 && File.ReadAllText(Path.Combine(D, "a.txt")) == "was a" && File.ReadAllText(Path.Combine(D, "b.txt")) == "was b"
                    && File.ReadAllText(Path.Combine(D, "c.txt")) == "was c" && Names(D) == "a.txt|b.txt|c.txt", ru.Back + " " + ru.NotBack);

                // a ring with a member that cannot move: everything is put back
                ring = Read(Path.Combine(D, "a.txt"), Path.Combine(D, "b.txt"), Path.Combine(D, "c.txt"));
                ring[0].NewName = "b.txt"; ring[1].NewName = "c.txt"; ring[2].NewName = "a.txt";
                foreach (Item i in ring) i.Changes = true;
                RunResult stuck;
                using (new FileStream(Path.Combine(D, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))      // held open the way a viewer holds a file
                    stuck = Runner.Apply(ring);
                Check("a ring where one file is open in another program: nothing is half-done, every file has its own name and content again",
                    stuck.Done == 0 && stuck.Failed == 3 && Names(D) == "a.txt|b.txt|c.txt" && File.ReadAllText(Path.Combine(D, "a.txt")) == "was a" && File.ReadAllText(Path.Combine(D, "b.txt")) == "was b"
                    && File.ReadAllText(Path.Combine(D, "c.txt")) == "was c" && ring.Any(i => i.Error.Contains("open in another program")) && ring.All(i => i.State == State.Failed && Native.Exists(i.Full)),
                    Names(D) + " | " + string.Join(" / ", ring.Select(i => i.Error)));

                // ---- a file held open: it fails, the others go on
                string E = P("held");
                file(Path.Combine(E, "one.txt"), "1");
                file(Path.Combine(E, "two.txt"), "2");
                file(Path.Combine(E, "three.txt"), "3");
                List<Item> held = Reader.FilesIn(E).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(held, new Rules { Pattern = "x <name>" });
                RunResult hrun;
                using (new FileStream(Path.Combine(E, "two.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    hrun = Runner.Apply(held);
                Check("a file that is open in another program is left alone and says so; the other lines are renamed",
                    hrun.Done == 2 && hrun.Failed == 1 && Names(E) == "two.txt|x one.txt|x three.txt" && held.Single(i => i.State == State.Failed).Error.Contains("open in another program"), Names(E));
                File.Delete(Path.Combine(E, "x one.txt"));
                held = Read(Path.Combine(E, "two.txt"), Path.Combine(E, "x three.txt"));
                Planner.Plan(held, new Rules { Pattern = "<name> ok" });
                File.Delete(Path.Combine(E, "two.txt"));
                hrun = Runner.Apply(held);
                Check("a file that vanished before the run: its line says it is no longer there, the rest is done", hrun.Done == 1 && hrun.Failed == 1 && held[0].Error.Contains("no longer there") && Names(E) == "x three ok.txt", Names(E));

                // ---- upper / lower case only, files and folders
                string F = P("case");
                file(Path.Combine(F, "Photo.JPG"), "p");
                Directory.CreateDirectory(Path.Combine(F, "My Folder"));
                List<Item> cs = Read(Path.Combine(F, "Photo.JPG"), Path.Combine(F, "My Folder"));
                Planner.Plan(cs, new Rules { Letters = Letters.Lower, Ending = Ending.Lower });
                RunResult crun = Runner.Apply(cs);
                Check("changing only upper / lower case works, for a file and for a folder", crun.Done == 2 && Names(F) == "my folder|photo.jpg" && cs[1].IsFolder, Names(F) + " " + string.Join("/", cs.Select(i => i.Error)));

                // ---- a folder and a file inside it, both in the list
                string G = P("nest");
                file(Path.Combine(G, "trip", "a.txt"), "inside");
                file(Path.Combine(G, "trip", "sub", "deep.txt"), "deeper");
                List<Item> nest = Read(Path.Combine(G, "trip"), Path.Combine(G, "trip", "a.txt"), Path.Combine(G, "trip", "sub"));
                Planner.Plan(nest, new Rules { Pattern = "2026 <name>" });
                RunResult grun;
                using (UndoLog log = UndoLog.Start()) { grun = Runner.Apply(nest, log); }
                Check("a folder and things inside it, all in the list: each is renamed, and every line knows where its thing is now",
                    grun.Done == 3 && File.ReadAllText(Path.Combine(G, "2026 trip", "2026 a.txt")) == "inside" && File.ReadAllText(Path.Combine(G, "2026 trip", "2026 sub", "deep.txt")) == "deeper"
                    && nest.All(i => Native.Exists(i.Full)) && nest[1].Full == Path.Combine(G, "2026 trip", "2026 a.txt"), string.Join(" / ", nest.Select(i => i.Full.Substring(G.Length) + " " + i.Error)));
                UndoResult gu = Runner.Undo(grun.Steps, nest);
                Check("... and undo puts the folder and its inside back", gu.Back == 3 && gu.NotBack == 0 && File.ReadAllText(Path.Combine(G, "trip", "a.txt")) == "inside" && File.Exists(Path.Combine(G, "trip", "sub", "deep.txt"))
                    && nest[1].Full == Path.Combine(G, "trip", "a.txt") && nest.All(i => i.State == State.Fresh), string.Join(" / ", gu.Notes));

                // ---- undo when the world has changed
                string H = P("changed");
                file(Path.Combine(H, "a.txt"), "a");
                file(Path.Combine(H, "b.txt"), "b");
                file(Path.Combine(H, "c.txt"), "c");
                List<Item> ch = Reader.FilesIn(H).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(ch, new Rules { Pattern = "new <name>" });
                RunResult chrun = Runner.Apply(ch);
                file(Path.Combine(H, "a.txt"), "somebody made a new a.txt");
                File.Delete(Path.Combine(H, "new c.txt"));
                UndoResult chu = Runner.Undo(chrun.Steps, ch);
                Check("undo never replaces either: an old name taken by now is left, a file that is gone is skipped, both are said; the rest goes back",
                    chu.Back == 1 && chu.NotBack == 2 && Names(H) == "a.txt|b.txt|new a.txt" && File.ReadAllText(Path.Combine(H, "a.txt")) == "somebody made a new a.txt"
                    && File.ReadAllText(Path.Combine(H, "new a.txt")) == "a" && chu.Notes.Count == 2, Names(H) + " | " + string.Join(" / ", chu.Notes));

                // ---- odd names
                string O = P("odd");
                Directory.CreateDirectory(O);
                File.WriteAllText(Path.Combine(O, "-dash first.txt"), "1");
                File.WriteAllText(Path.Combine(O, "smile \U0001F600.txt"), "2");
                File.WriteAllText(Native.Long(Path.Combine(O, "ends with a dot.")), "3");
                File.WriteAllText(Path.Combine(O, "été à la plage.TXT"), "4");
                File.WriteAllText(Path.Combine(O, "100% (really) [yes] #1 & more.txt"), "5");
                List<Item> odd = Directory.GetFiles(Native.Long(O)).Select(f => Reader.Read(Paths.Join(O, Paths.Name(f)))).Where(i => i != null).ToList();
                Planner.Plan(odd, new Rules { Pattern = "ok <name>", Ending = Ending.Lower });
                RunResult orun = Runner.Apply(odd);
                Check("odd names are no trouble: a leading dash, an emoji, accents, % ( ) [ ] # &, and a name ending in a dot",
                    odd.Count == 5 && orun.Done == 5 && File.Exists(Path.Combine(O, "ok -dash first.txt")) && File.Exists(Path.Combine(O, "ok smile \U0001F600.txt")) && File.Exists(Path.Combine(O, "ok ends with a dot"))
                    && File.Exists(Path.Combine(O, "ok été à la plage.txt")) && File.Exists(Path.Combine(O, "ok 100% (really) [yes] #1 & more.txt")), Names(O) + " " + string.Join("/", odd.Select(i => i.Error)));

                string L = P("long");
                string far = L;
                for (int i = 0; i < 6; i++) far = Path.Combine(far, new string((char)('a' + i), 48));
                Directory.CreateDirectory(Native.Long(far));
                File.WriteAllText(Native.Long(Path.Combine(far, "deep file with a long name.txt")), "deep");
                List<Item> lg = Read(Path.Combine(far, "deep file with a long name.txt"));
                Planner.Plan(lg, new Rules { Pattern = "d" });
                RunResult lrun = Runner.Apply(lg);
                Check("a file far down a very long path (over 260 letters) can be renamed to something shorter",
                    far.Length > 260 && lg.Count == 1 && lg[0] != null && lrun.Done == 1 && File.ReadAllText(Native.Long(Path.Combine(far, "d.txt"))) == "deep", far.Length + " " + (lg[0] == null ? "not read" : lg[0].Problem + lg[0].Error));

                // ---- many files, with names passed all along the line
                string M = P("many");
                Directory.CreateDirectory(M);
                const int many = 3000;
                for (int i = 1; i <= many; i++) File.WriteAllText(Path.Combine(M, i.ToString("0000") + ".dat"), i.ToString());
                List<Item> mm = Reader.FilesIn(M).Select(f => Reader.Read(f)).ToList();
                var t = Stopwatch.StartNew();
                Planner.Plan(mm, new Rules { Pattern = "<number>", NumberStart = 2, NumberDigits = 4 });
                double planMs = t.Elapsed.TotalMilliseconds;
                t.Restart();
                RunResult mrun = Runner.Apply(mm);
                double runMs = t.Elapsed.TotalMilliseconds;
                Check("3,000 files that each take the next one's name: planned and renamed quickly, every one right",
                    mrun.Done == many && mrun.Failed == 0 && planMs < 3000 && runMs < 30000 && File.ReadAllText(Path.Combine(M, "0002.dat")) == "1" && File.ReadAllText(Path.Combine(M, (many + 1).ToString("0000") + ".dat")) == many.ToString()
                    && !File.Exists(Path.Combine(M, "0001.dat")) && Directory.GetFiles(M).Length == many, "plan " + planMs.ToString("0") + " ms, run " + runMs.ToString("0") + " ms");

                // ---- the date inside a photo
                string Q = P("photo");
                Directory.CreateDirectory(Q);
                var px = new System.Windows.Media.Imaging.WriteableBitmap(8, 8, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null);
                var meta = new System.Windows.Media.Imaging.BitmapMetadata("jpg") { DateTaken = new DateTime(2024, 7, 14, 9, 30, 0).ToString(System.Globalization.CultureInfo.InvariantCulture) };
                var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(px, null, meta, null));
                using (var fs = File.Create(Path.Combine(Q, "cam.jpg"))) enc.Save(fs);
                var plainEnc = new System.Windows.Media.Imaging.JpegBitmapEncoder();
                plainEnc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(px));
                using (var fs = File.Create(Path.Combine(Q, "plain.jpg"))) plainEnc.Save(fs);
                File.SetLastWriteTime(Path.Combine(Q, "plain.jpg"), new DateTime(2023, 2, 3, 4, 5, 6));
                List<Item> ph = Read(Path.Combine(Q, "cam.jpg"), Path.Combine(Q, "plain.jpg"));
                foreach (Item i in ph) { i.Taken = Reader.Taken(i.Full); i.TakenRead = true; }
                Planner.Plan(ph, new Rules { Pattern = "<date> <name>", DateOf = "taken" });
                Check("the date a photo was taken is read from inside it; a picture without one uses the date it was changed, and says so",
                    ph[0].NewName == "2024-07-14 cam.jpg" && ph[0].Note == "" && ph[1].NewName == "2023-02-03 plain.jpg" && ph[1].Note.Contains("no date inside"), ph[0].NewName + " | " + ph[1].NewName + " | " + ph[1].Note);

                // ---- the files of a folder
                string R = P("inside");
                foreach (string n in new[] { "file 10.txt", "file 2.txt", "file 1.txt", "b.png" }) file(Path.Combine(R, n), n);
                file(Path.Combine(R, "sub", "x.txt"), "x");
                file(Path.Combine(R, "desktop.ini"), "sys");
                File.SetAttributes(Path.Combine(R, "desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
                List<string> inside = Reader.FilesIn(R);
                Check("'the files inside' a folder: its own files (not deeper, not Windows' hidden system files), in the order Explorer shows them",
                    string.Join("|", inside.Select(Paths.Name)) == "b.png|file 1.txt|file 2.txt|file 10.txt", string.Join("|", inside.Select(Paths.Name)));
                Check("something that is not there gives no line; a folder is known as a folder", Reader.Read(Path.Combine(R, "nope.txt")) == null && Reader.Read(Path.Combine(R, "sub")).IsFolder && !Reader.Read(Path.Combine(R, "b.png")).IsFolder && Reader.Read(@"C:\") == null);

                // ================================================================ after the second review (2026-12-12)
                Func<string, string> body = f => File.ReadAllText(Native.Long(f));
                Func<string, bool> noSpare = d => !Directory.GetFileSystemEntries(Native.Long(d)).Any(n => n.Contains(Runner.SpareTag));

                // 8. what counts as an ending
                string s8, e8;
                var ends = new List<string>();
                foreach (string n in new[] { "Scan 2024.07.14", "Report v1.5", "movie.7z.001", "photo.jpg", "song.mp3", "a.12", "x.--" })
                {
                    Namer.Split(n, false, out s8, out e8);
                    ends.Add(e8);
                }
                Check("an ending: a tail of digits only is one only when it is exactly three (.001 of a split archive); a tail with a letter always is",
                    string.Join("|", ends) == "||.001|.jpg|.mp3||" && Name1("movie.7z.001", N("part <name>")) == "part movie.7z.001" && Name1("Scan 2024.07.14", N("<name> x")) == "Scan 2024.07.14 x"
                    && Name1("Report v1.5", N("<name> final")) == "Report v1.5 final", string.Join("|", ends));

                // 7. reserved names
                Check("the other names Windows keeps are refused too: COM0, LPT0, COM\u00B9 COM\u00B2 COM\u00B3, LPT\u00B9 LPT\u00B2 LPT\u00B3, CONIN$, CONOUT$",
                    new[] { "COM0", "lpt0", "COM\u00B9", "com\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "lpt\u00B3", "CONIN$", "conout$" }.All(k => why("a.txt", N(k)).Contains("keeps the name")) && why("a.txt", N("COM10")) == "" && why("a.txt", N("conin")) == "");

                // 9. the one-pass clash check gives exactly what the old loop gave
                var rng = new Random(20261212);
                string[] pool = { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "f.txt", "A.TXT", "g.txt" };
                int cases = 0, differ = 0;
                string firstDiff = "";
                for (int c = 0; c < 600; c++)
                {
                    int count = rng.Next(1, 8);
                    var names = pool.Where(n => n != "A.TXT").OrderBy(n => rng.Next()).Take(count).ToList();
                    var others = pool.Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase) && rng.Next(3) == 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Func<List<Item>> make = () => names.Select(n => It(@"C:\x\" + n)).ToList();
                    List<Item> one = make(), other = make();
                    var seed = new Random(c);
                    for (int i = 0; i < one.Count; i++)
                    {
                        string nn = pool[seed.Next(pool.Length)];
                        string pr = seed.Next(10) == 0 ? "bad" : "";
                        foreach (List<Item> l in new[] { one, other })
                        {
                            l[i].NewName = nn;
                            l[i].Changes = !string.Equals(nn, l[i].Name, StringComparison.Ordinal);
                            l[i].Problem = pr;
                        }
                    }
                    Planner.Clash(one, others);
                    OldClash(other, others);
                    cases++;
                    string a1 = string.Join(",", one.Select(i => i.Problem)), a2 = string.Join(",", other.Select(i => i.Problem));
                    if (a1 != a2) { differ++; if (firstDiff.Length == 0) firstDiff = string.Join(" ", names) + " -> " + string.Join(" ", one.Select(i => i.NewName)) + " : " + a1 + " / " + a2; }
                }
                // and a long chain, blocked at its end
                Func<int, List<Item>> chainOf = n => Enumerable.Range(1, n).Select(i => { var it = It(@"C:\x\" + i.ToString("0000") + ".dat"); it.NewName = (i + 1).ToString("0000") + ".dat"; it.Changes = true; return it; }).ToList();
                List<Item> ch1 = chainOf(300), ch2 = chainOf(300);
                var end = new[] { "0301.dat" };
                Planner.Clash(ch1, end);
                OldClash(ch2, end);
                bool chainSame = ch1.Select(i => i.Problem).SequenceEqual(ch2.Select(i => i.Problem)) && ch1.All(i => i.Problem == Planner.Taken);
                Check("the clash check in one pass says exactly what the old loop said, line for line (600 random small folders, and a blocked chain of 300)",
                    differ == 0 && cases == 600 && chainSame, differ + " differ: " + firstDiff);

                List<Item> blocked = Enumerable.Range(1, 3000).Select(i => It(@"C:\x\" + i.ToString("0000") + ".dat")).ToList();
                var shiftRule = new Rules { Pattern = "<number>", NumberStart = 2, NumberDigits = 4 };
                var blockedNames = blocked.Select(i => i.Name).Concat(new[] { "3001.dat" }).ToList();
                Planner.Plan(blocked.Take(5).ToList(), shiftRule, d => blockedNames);      // warmed up
                var tb = Stopwatch.StartNew();
                Planner.Plan(blocked, shiftRule, d => blockedNames);
                double blockedMs = tb.Elapsed.TotalMilliseconds;
                Check("3,000 lines each waiting for the next, the last one blocked: all 3,000 stay, planned in well under 100 ms",
                    blocked.All(i => i.Problem == Planner.Taken) && blockedMs < 50, blockedMs.ToString("0.0") + " ms");

                // 11. a plain typed name that is taken says what to do; a plain name for many files never clashes with itself
                var hol = plan(new[] { "IMG_5.jpg" }, new[] { "holiday_1.jpg" }, N("holiday_1"));
                bool noTwins = true;
                for (int c = 2; c < 60; c += 7)
                {
                    var lots = Enumerable.Range(0, c).Select(i => It(@"C:\x\f" + i + (i % 3 == 0 ? ".jpg" : i % 3 == 1 ? ".JPG" : ".png"))).ToList();
                    foreach (string typedName in new[] { "holiday_1", "holiday", "trip 2024", "x" })
                    {
                        Planner.Plan(lots, N(typedName), d => lots.Select(i => i.Name).ToList());
                        if (lots.Any(i => i.Problem.Length > 0)) noTwins = false;
                    }
                }
                Check("one typed name (no piece) that is taken says what to do: 'add <number>, or type the name without the 1'; typed for many files it never clashes with itself",
                    hol[0].Problem == Planner.Taken + ": add <number>, or type the name without the 1" && noTwins, hol[0].Problem);

                // 12. the rename itself refuses to replace, even without the check before it
                string RW = P("refuse");
                file(Path.Combine(RW, "a.txt"), "first");
                file(Path.Combine(RW, "b.txt"), "second");
                string rwWhy;
                bool rwTaken;
                bool rwDid = Native.Rename(Path.Combine(RW, "a.txt"), Path.Combine(RW, "b.txt"), out rwWhy, out rwTaken);
                Check("Windows' rename straight onto a file that exists is refused: both files keep their content",
                    !rwDid && rwTaken && body(Path.Combine(RW, "a.txt")) == "first" && body(Path.Combine(RW, "b.txt")) == "second" && rwWhy.Contains("taken"), rwWhy);

                // 12. a swap and a ring with a tail, through the planner
                string SW = P("swap");
                file(Path.Combine(SW, "1.txt"), "one");
                file(Path.Combine(SW, "2.txt"), "two");
                List<Item> sw = Read(Path.Combine(SW, "2.txt"), Path.Combine(SW, "1.txt"));
                Planner.Plan(sw, N("<number>"));
                bool swPlan = sw.All(i => i.Changes && i.Problem == "") && sw[0].NewName == "1.txt" && sw[1].NewName == "2.txt";
                RunResult swRun = Runner.Apply(sw);
                Check("a swap (1 <-> 2) made by the planner is allowed and done: each has the other's name, nothing is left under a spare name",
                    swPlan && swRun.Done == 2 && body(Path.Combine(SW, "1.txt")) == "two" && body(Path.Combine(SW, "2.txt")) == "one" && Names(SW) == "1.txt|2.txt", show(sw));
                Func<string, string, Item> withRandom = (n, rnd2) => { Item it = It(@"C:\x\" + n); it.Random = rnd2; it.RandomFor = "8:mixed"; return it; };
                var tail = new List<Item> { withRandom("pq.txt", "r"), withRandom("pr.txt", "q"), withRandom("z.txt", "pq") };
                Planner.Plan(tail, new Rules { Pattern = "<name><random>", CutBack = 1 }, d => new[] { "pq.txt", "pr.txt", "z.txt" });
                Check("a ring with a tail (pq -> pr, pr -> pq, z -> pq), made by the planner: all three stay, each says why",
                    tail[0].NewName == "pr.txt" && tail[1].NewName == "pq.txt" && tail[2].NewName == "pq.txt" && tail[0].Problem == Planner.Taken && tail[1].Problem == Planner.Twice && tail[2].Problem == Planner.Twice, show(tail));

                // 2. steps that cancel out
                Func<string, string, Step> st2 = (a, b) => new Step { From = a, To = b };
                Check("steps that cancel out are no renames: a ring put back nets to nothing; upper / lower case is not a reverse",
                    UndoLog.Net(new List<Step> { st2("a", "S"), st2("c", "a"), st2("a", "c"), st2("S", "a") }).Count == 0
                    && UndoLog.Net(new List<Step> { st2("a", "b"), st2("b", "a"), st2("c", "d") }).Single().From == "c" && UndoLog.Net(new List<Step> { st2("a", "A"), st2("a", "A") }).Count == 2);

                // 1. a partial undo of a ring: nothing is left under a spare name, and the record offers the rest
                string PU = P("partial");
                file(Path.Combine(PU, "1.txt"), "was 1");
                file(Path.Combine(PU, "2.txt"), "was 2");
                file(Path.Combine(PU, "3.txt"), "was 3");
                List<Item> pu = Read(Path.Combine(PU, "3.txt"), Path.Combine(PU, "1.txt"), Path.Combine(PU, "2.txt"));
                Planner.Plan(pu, N("<number>"));
                string puLog;
                RunResult puRun;
                using (UndoLog log = UndoLog.Start()) { puLog = log.File; puRun = Runner.Apply(pu, log); }
                bool puDone = puRun.Done == 3 && puRun.Steps.Count == 4 && body(Path.Combine(PU, "1.txt")) == "was 3" && body(Path.Combine(PU, "3.txt")) == "was 2";
                DateTime puWhen;
                UndoResult pr1;
                using (new FileStream(Path.Combine(PU, "3.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))         // no FILE_SHARE_DELETE: it cannot be renamed
                    pr1 = Runner.Undo(UndoLog.Read(puLog, out puWhen), pu);
                bool puHeld = pr1.Back == 0 && pr1.NotBack == 3 && pr1.Left.Count == 4 && noSpare(PU) && body(Path.Combine(PU, "1.txt")) == "was 3" && body(Path.Combine(PU, "2.txt")) == "was 1" && body(Path.Combine(PU, "3.txt")) == "was 2"
                    && pu.All(i => i.State == State.Done) && pr1.Notes.Count > 0 && pr1.Notes[0].Contains("open in another program");
                bool settled = UndoLog.Settle(puLog, pr1, puWhen) && UndoLog.Latest() == puLog;
                UndoResult pr2 = Runner.Undo(UndoLog.Read(puLog, out puWhen), pu);
                Check("undo of a ring with one file held open: what went back is put back, nothing stays under a spare name; the record keeps the ring, and the next undo puts it all back",
                    puDone && puHeld && settled && pr2.Back == 3 && pr2.Left.Count == 0 && body(Path.Combine(PU, "1.txt")) == "was 1" && body(Path.Combine(PU, "2.txt")) == "was 2" && body(Path.Combine(PU, "3.txt")) == "was 3"
                    && noSpare(PU) && pu.All(i => i.State == State.Fresh), Names(PU) + " | " + pr1.Back + "/" + pr1.NotBack + "/" + pr1.Left.Count + " | " + string.Join(" / ", pr1.Notes));
                UndoLog.Settle(puLog, pr2, puWhen);

                // 1b. a renamed file that was deleted since can never go back: it must not keep UNDO stuck on this run
                string GF = P("gone for good");
                file(Path.Combine(GF, "a.txt"), "was a");
                file(Path.Combine(GF, "c.txt"), "was c");
                List<Item> gf = Read(Path.Combine(GF, "a.txt"), Path.Combine(GF, "c.txt"));
                Planner.Plan(gf, N("new <name>"));
                string gfLog;
                using (UndoLog log = UndoLog.Start()) { gfLog = log.File; Runner.Apply(gf, log); }
                File.Delete(Path.Combine(GF, "new a.txt"));
                DateTime gfWhen;
                UndoResult g1;
                using (new FileStream(Path.Combine(GF, "new c.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))        // held open: it cannot go back yet
                    g1 = Runner.Undo(UndoLog.Read(gfLog, out gfWhen), gf);
                bool gfWaits = g1.Back == 0 && g1.NotBack == 2 && g1.Left.Count == 2 && UndoLog.Settle(gfLog, g1, gfWhen) && UndoLog.Latest() == gfLog;
                UndoResult g2 = Runner.Undo(UndoLog.Read(gfLog, out gfWhen), gf);
                bool gfEnds = g2.Back == 1 && g2.NotBack == 1 && g2.Left.Count == 0 && body(Path.Combine(GF, "c.txt")) == "was c" && !File.Exists(Path.Combine(GF, "a.txt"));
                UndoLog.Settle(gfLog, g2, gfWhen);
                Check("undo when a renamed file was deleted since: while another file still waits to go back nothing is given up; once the rest is back, the file that is gone no longer keeps this run on offer (UNDO reaches the run before it)",
                    gfWaits && gfEnds && UndoLog.Latest() != gfLog, g1.Back + "/" + g1.NotBack + "/" + g1.Left.Count + " | " + g2.Back + "/" + g2.NotBack + "/" + g2.Left.Count + " | " + string.Join(" / ", g2.Notes));

                // 2. a ring that failed leaves no record: UNDO offers the run before it
                string FR = P("failedring");
                file(Path.Combine(FR, "x.txt"), "x");
                List<Item> fr0 = Read(Path.Combine(FR, "x.txt"));
                Planner.Plan(fr0, N("y"));
                string frFirst;
                using (UndoLog log = UndoLog.Start()) { frFirst = log.File; Runner.Apply(fr0, log); }
                file(Path.Combine(FR, "1.txt"), "1");
                file(Path.Combine(FR, "2.txt"), "2");
                file(Path.Combine(FR, "3.txt"), "3");
                List<Item> fr = Read(Path.Combine(FR, "3.txt"), Path.Combine(FR, "1.txt"), Path.Combine(FR, "2.txt"));
                Planner.Plan(fr, N("<number>"));
                string frLog;
                RunResult frRun;
                using (new FileStream(Path.Combine(FR, "1.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (UndoLog log = UndoLog.Start()) { frLog = log.File; frRun = Runner.Apply(fr, log); }
                Check("a ring that could not be closed was put back: it leaves no record, and UNDO offers the run before it",
                    frRun.Done == 0 && frRun.Steps.Count == 0 && !File.Exists(frLog) && UndoLog.Latest() == frFirst && Names(FR) == "1.txt|2.txt|3.txt|y.txt", Path.GetFileName(UndoLog.Latest()) + " " + Names(FR));

                // 3. the undo record cannot be written in mid-run
                string LB = P("logbreak");
                foreach (string n in new[] { "a", "b", "c", "d", "e" }) file(Path.Combine(LB, n + ".txt"), n);
                List<Item> lb = Reader.FilesIn(LB).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(lb, N("x <name>"));
                string lbLog;
                RunResult lbRun;
                using (UndoLog log = UndoLog.Start()) { lbLog = log.File; log.BreakAfter = 2; lbRun = Runner.Apply(lb, log); }
                DateTime lbWhen;
                List<Step> lbSteps = UndoLog.Read(lbLog, out lbWhen);
                bool lbOk = lbRun.Done == 2 && lbRun.Failed == 3 && lbRun.LogProblem.Length > 0 && lbRun.Steps.Count == 2 && Names(LB) == "c.txt|d.txt|e.txt|x a.txt|x b.txt"
                    && lb.Where(i => i.State == State.Failed).All(i => i.Error.Contains("could not be saved") && i.Error.Contains("stopped here")) && lbSteps.Count == 2;
                UndoResult lbUndo = Runner.Undo(lbSteps, lb);
                Check("the undo record fails in mid-run: the rename it could not write down is taken back, nothing more is renamed, every line says why, and what was renamed can be undone",
                    lbOk && lbUndo.Back == 2 && Names(LB) == "a.txt|b.txt|c.txt|d.txt|e.txt", Names(LB) + " | " + lbRun.LogProblem + " | " + string.Join(" / ", lb.Select(i => i.Error)));
                string LR = P("logbreakring");
                file(Path.Combine(LR, "1.txt"), "1");
                file(Path.Combine(LR, "2.txt"), "2");
                file(Path.Combine(LR, "3.txt"), "3");
                List<Item> lr = Read(Path.Combine(LR, "3.txt"), Path.Combine(LR, "1.txt"), Path.Combine(LR, "2.txt"));
                Planner.Plan(lr, N("<number>"));
                string lrLog;
                RunResult lrRun;
                using (UndoLog log = UndoLog.Start()) { lrLog = log.File; log.BreakAfter = 2; lrRun = Runner.Apply(lr, log); }
                Check("... and in the middle of a ring: the ring is put back whole, nothing under a spare name, no record left",
                    lrRun.Done == 0 && lrRun.Failed == 3 && noSpare(LR) && body(Path.Combine(LR, "1.txt")) == "1" && body(Path.Combine(LR, "2.txt")) == "2" && body(Path.Combine(LR, "3.txt")) == "3" && !File.Exists(lrLog),
                    Names(LR) + " | " + string.Join(" / ", lr.Select(i => i.Error)));

                // 4. the same file, or another one under that name
                string SF = P("samefile");
                file(Path.Combine(SF, "b.txt"), "the one renamed");
                file(Path.Combine(SF, "k.txt"), "k");
                List<Item> sf = Read(Path.Combine(SF, "b.txt"), Path.Combine(SF, "k.txt"));
                Planner.Plan(sf, N("new <name>"));
                string sfLog;
                using (UndoLog log = UndoLog.Start()) { sfLog = log.File; Runner.Apply(sf, log); }
                DateTime sfWhen;
                List<Step> sfSteps = UndoLog.Read(sfLog, out sfWhen);
                File.Delete(Path.Combine(SF, "new b.txt"));
                file(Path.Combine(SF, "new b.txt"), "another file, made later");
                UndoResult sfu = Runner.Undo(sfSteps, sf);
                bool sfFirst = sfSteps.Count == 2 && sfSteps.All(x => x.Id.Length == 24) && sfu.Back == 1 && sfu.NotBack == 1 && sfu.Replaced.SequenceEqual(new[] { "new b.txt" })
                    && sfu.Left.Count == 1 && sfu.Left[0].Id == "" && body(Path.Combine(SF, "new b.txt")) == "another file, made later" && Names(SF) == "k.txt|new b.txt";
                UndoResult sfu2 = Runner.Undo(sfu.Left, sf);
                Check("undo checks it is still the same file: another file under that name is NOT renamed by the first undo, it is said and kept; the second undo (it was said) puts the old name on it",
                    sfFirst && sfu2.Back == 1 && sfu2.Left.Count == 0 && body(Path.Combine(SF, "b.txt")) == "another file, made later" && Names(SF) == "b.txt|k.txt",
                    string.Join(" / ", sfu.Notes) + " | " + string.Join(",", sfSteps.Select(x => x.Id)) + " | " + Names(SF));

                // B. an editor saves a renamed photo through a temporary file (File.Replace): a new id, the same photo
                string ED = P("edited");
                for (int i = 1; i <= 4; i++) file(Path.Combine(ED, "IMG_" + i + ".JPG"), "photo " + i);
                List<Item> ed = Reader.FilesIn(ED).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(ed, N("e_<number>"));
                string edLog;
                using (UndoLog log = UndoLog.Start()) { edLog = log.File; Runner.Apply(ed, log); }
                string e2 = Path.Combine(ED, "e_2.JPG"), idBefore = Native.FileId(e2);
                File.WriteAllText(Path.Combine(ED, "e_2.JPG.tmp"), "photo 2, edited");
                File.Replace(Path.Combine(ED, "e_2.JPG.tmp"), e2, null);
                bool newId = Native.FileId(e2) != idBefore;
                DateTime edWhen;
                UndoResult ed1 = Runner.Undo(UndoLog.Read(edLog, out edWhen), ed);
                bool edKept = UndoLog.Settle(edLog, ed1, edWhen) && UndoLog.Latest() == edLog;
                UndoResult ed2 = Runner.Undo(UndoLog.Read(edLog, out edWhen), ed);
                UndoLog.Settle(edLog, ed2, edWhen);
                Check("a renamed photo saved again by an editor (File.Replace, a new id): the first UNDO puts 3 back and says the fourth, the record stays; the second UNDO puts its name back too",
                    newId && ed1.Back == 3 && ed1.Replaced.SequenceEqual(new[] { "e_2.JPG" }) && ed1.Left.Count == 1 && edKept && ed2.Back == 1 && ed2.Left.Count == 0
                    && Names(ED) == "IMG_1.JPG|IMG_2.JPG|IMG_3.JPG|IMG_4.JPG" && body(Path.Combine(ED, "IMG_2.JPG")) == "photo 2, edited" && UndoLog.Latest() != edLog,
                    newId + " " + ed1.Back + "/" + ed1.Left.Count + " " + string.Join(",", ed1.Replaced) + " | " + Names(ED));

                // B. a renamed file deleted since: said by name, and the record can close
                string DL = P("deleted");
                for (int i = 1; i <= 3; i++) file(Path.Combine(DL, "f" + i + ".txt"), "f" + i);
                List<Item> dl = Reader.FilesIn(DL).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(dl, N("d <name>"));
                string dlLog;
                using (UndoLog log = UndoLog.Start()) { dlLog = log.File; Runner.Apply(dl, log); }
                File.Delete(Path.Combine(DL, "d f2.txt"));
                DateTime dlWhen;
                UndoResult dlu = Runner.Undo(UndoLog.Read(dlLog, out dlWhen), dl);
                Check("a renamed file deleted since is said by name ('d f2.txt' is no longer there); the others go back and the record closes",
                    dlu.Back == 2 && dlu.Gone.SequenceEqual(new[] { "d f2.txt" }) && dlu.Left.Count == 0 && Names(DL) == "f1.txt|f3.txt", string.Join(",", dlu.Gone) + " " + dlu.Left.Count);

                // C. the number that comes by itself only when names would be the same
                Func<int, Item> dated = day => { Item it = It(@"C:\x\IMG_" + day + ".JPG"); it.Changed = new DateTime(2019, 7, day, 10, 0, 0); return it; };
                var differs = new List<Item> { dated(14), dated(15), dated(16) };
                var dateRule = N("<date>");
                Planner.Plan(differs, dateRule, d => differs.Select(i => i.Name).ToList());
                var same = new List<Item> { dated(14), dated(14), dated(16) };
                same[1].Full = @"C:\x\IMG_99.JPG";
                Planner.Plan(same, dateRule, d => same.Select(i => i.Name).ToList());
                Check("<date> alone: no number while every date differs; when two would be the same, every line gets one (the names stay alike)",
                    differs.Select(i => i.NewName).SequenceEqual(new[] { "2019-07-14.JPG", "2019-07-15.JPG", "2019-07-16.JPG" }) && differs.All(i => i.Problem == "")
                    && same.Select(i => i.NewName).SequenceEqual(new[] { "2019-07-14 1.JPG", "2019-07-14 2.JPG", "2019-07-16 3.JPG" }) && same.All(i => i.Problem == ""),
                    show(differs) + " || " + show(same));
                string v1 = Path.Combine(UndoLog.Dir, "19990101-000000-000.txt");
                File.Move(Path.Combine(SF, "k.txt"), Path.Combine(SF, "old k.txt"));
                File.WriteAllText(v1, "renamer undo 1\r\n1999-01-01 00:00:00\r\n" + Path.Combine(SF, "k.txt") + "\r\n" + Path.Combine(SF, "old k.txt") + "\r\n" + Path.Combine(SF, "cut") + "\r\n", new UTF8Encoding(false));
                DateTime v1When;
                List<Step> v1Steps = UndoLog.Read(v1, out v1When);
                UndoResult v1u = Runner.Undo(v1Steps);
                string cut = Path.Combine(UndoLog.Dir, "19990101-000000-001.txt");
                File.WriteAllText(cut, "renamer undo 2\r\n1999-01-01 00:00:00\r\nC:\\a\r\nC:\\b\r\n\r\nC:\\c\r\nC:\\d\r\n00AB", new UTF8Encoding(false));
                DateTime cutWhen;
                List<Step> cutSteps = UndoLog.Read(cut, out cutWhen);
                File.Delete(v1);
                File.Delete(cut);
                Check("a record of the old kind (no ids) is still read and undone; a step cut by a crash is ignored",
                    v1Steps.Count == 1 && v1Steps[0].Id == "" && v1u.Back == 1 && File.Exists(Path.Combine(SF, "k.txt")) && cutSteps.Count == 1 && cutSteps[0].To == "C:\\b", v1Steps.Count + " " + cutSteps.Count);

                // 5. a name with a lone half of a UTF-16 pair
                string LS = P("surrogate");
                Directory.CreateDirectory(LS);
                string lone = Path.Combine(LS, "lone\uD800 x.txt");
                File.WriteAllText(Native.Long(lone), "lone");
                List<Item> ls = Read(lone);
                Planner.Plan(ls, N("ok <name>"));
                string lsLog;
                RunResult lsRun;
                using (UndoLog log = UndoLog.Start()) { lsLog = log.File; lsRun = Runner.Apply(ls, log); }
                DateTime lsWhen;
                List<Step> lsSteps = UndoLog.Read(lsLog, out lsWhen);
                bool lsWritten = File.ReadAllText(lsLog).Contains("#16:");
                UndoResult lsu = Runner.Undo(lsSteps, ls);
                Check("a name holding a lone half of a UTF-16 pair is written down exactly (#16: + hex) and undone",
                    lsRun.Done == 1 && lsWritten && lsSteps.Count == 1 && lsSteps[0].From == lone && lsu.Back == 1 && File.Exists(Native.Long(lone)) && body(lone) == "lone", lsRun.Done + " " + lsSteps.Count + " " + string.Join(" / ", lsu.Notes));
                try { File.Delete(Native.Long(lone)); } catch { }      // tools that do not use \\?\ may not remove it

                // 6. a dropped name that ends in a space; 8.3 short names
                string SP = P("space");
                Directory.CreateDirectory(SP);
                string spaced = Path.Combine(SP, "photo ");
                File.WriteAllText(Native.Long(spaced), "with a space");
                File.WriteAllText(Path.Combine(SP, "photo"), "without");
                Item spItem = Reader.Read(spaced);
                Check("a dropped path whose name ends in a space is that file; only a typed or pasted path loses spaces around it",
                    spItem != null && spItem.Full == spaced && spItem.Name == "photo " && Paths.Clean(spaced) == spaced && Paths.Clean("  " + spaced + " \r", true) == Path.Combine(SP, "photo")
                    && Paths.Clean(" \"" + Path.Combine(SP, "photo") + "\" ", true) == Path.Combine(SP, "photo"), spItem == null ? "not read" : "'" + spItem.Name + "'");
                File.Delete(Native.Long(spaced));        // tools that do not use \\?\ cannot remove it
                string longName = Path.Combine(SP, "a rather long file name.jpeg");
                File.WriteAllText(longName, "long");
                string shortName = Native.ShortName(longName);
                bool has83 = shortName != longName && Paths.Name(shortName).Contains("~");
                if (!has83)
                {
                    // this drive keeps no short names: a short name Windows keeps for one of its own folders (only read, never touched)
                    string sys = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    string sysShort = Native.ShortName(sys);
                    if (sysShort != sys && sysShort.Contains("~")) { longName = sys; shortName = sysShort; has83 = true; }
                }
                Check("a path written with an 8.3 short name (PHOTO~1.JPG) is turned into the real name, so a file cannot be listed twice",
                    (has83 ? Paths.Clean(shortName) == longName && Reader.Read(shortName).Full == longName : true) && Paths.Clean(Path.Combine(SP, "not~there.txt")) == Path.Combine(SP, "not~there.txt"),
                    has83 ? shortName : "this drive keeps no short names: only the ~ that is not one was checked");

                // the test folder guard: a junction is never wiped through
                string victim = P("victim");
                file(Path.Combine(victim, "keep.txt"), "keep me");
                File.WriteAllText(Path.Combine(victim, TestFolder.Mark), "a mark, to show that the link is refused for being a link");
                string jn = P("jn");
                bool madeJn = Junction(jn, victim);
                bool jnRefused = false;
                if (madeJn) { try { TestFolder.Fresh(jn); } catch (InvalidOperationException) { jnRefused = true; } }
                Check("a test refuses a folder that is a link (junction): what it points at is not touched",
                    !madeJn || (jnRefused && File.ReadAllText(Path.Combine(victim, "keep.txt")) == "keep me"), madeJn ? "" : "this PC could not make a junction: not checked");
                if (madeJn) { try { Directory.Delete(jn, false); } catch { } }

                // ================================================================ round 3 (2026-12-12)
                // digits: "no zeros" gives holiday_1 … holiday_30; the exact preview and "nothing replaced" hold for it
                var nz = new Rules { Pattern = "holiday_<number>", NumberDigits = Rules.NoZeros };
                bool nzNames = Name1("a.jpg", nz, false, 0, 30) == "holiday_1.jpg" && Name1("a.jpg", nz, false, 29, 30) == "holiday_30.jpg" && Name1("a.jpg", N("holiday_<number>"), false, 0, 30) == "holiday_01.jpg"
                    && Name1("a.jpg", new Rules { Pattern = "<number>", NumberDigits = Rules.NoZeros, NumberStart = 0 }, false, 0, 11) == "0.jpg";
                string NZ = P("nozeros");
                for (int i = 1; i <= 12; i++) file(Path.Combine(NZ, "p" + i.ToString("00") + ".txt"), "page " + i);
                file(Path.Combine(NZ, "holiday_12.txt"), "already here");
                List<Item> nzl = Reader.FilesIn(NZ).Where(f => Paths.Name(f).StartsWith("p")).Select(f => Reader.Read(f)).ToList();
                Planner.Plan(nzl, nz);
                List<string> nzShown = nzl.Select(i => i.NewName).ToList();
                RunResult nzRun = Runner.Apply(nzl);
                Check("digits 'no zeros': holiday_1 … holiday_30 (not 01); RENAME does exactly what was shown, and a name already there stays untouched",
                    nzNames && nzShown[0] == "holiday_1.txt" && nzShown[10] == "holiday_11.txt" && nzl[11].Problem == Planner.Taken && nzRun.Done == 11 && body(Path.Combine(NZ, "holiday_1.txt")) == "page 1"
                    && body(Path.Combine(NZ, "holiday_12.txt")) == "already here" && nzl.Where(i => i.State == State.Done).All(i => i.Name == nzShown[nzl.IndexOf(i)]), string.Join(",", nzShown.Take(3)) + " | " + nzl[11].Problem);

                // undo lists are never dropped in silence: only the ones that were undone are tidied away
                foreach (string f in Directory.GetFiles(UndoLog.Dir)) File.Move(f, f + ".aside");        // the records of the tests above, out of the count
                for (int i = 0; i < 70; i++)
                {
                    File.WriteAllText(Path.Combine(UndoLog.Dir, "19990101-0000" + i.ToString("00") + "-000.txt"), "renamer undo 2\r\n1999-01-01 00:00:00\r\nC:\\a\r\nC:\\b\r\n\r\n");
                    File.WriteAllText(Path.Combine(UndoLog.Dir, "19990102-0000" + i.ToString("00") + "-000.txt.undone"), "x");
                }
                UndoLog.Prune();
                int liveLeft = Directory.GetFiles(UndoLog.Dir, "*.txt").Length, undoneLeft = Directory.GetFiles(UndoLog.Dir, "*.undone").Length;
                foreach (string f in Directory.GetFiles(UndoLog.Dir).Where(f => Path.GetFileName(f).StartsWith("1999"))) File.Delete(f);
                foreach (string f in Directory.GetFiles(UndoLog.Dir, "*.aside")) File.Move(f, f.Substring(0, f.Length - ".aside".Length));
                Check("tidying the undo lists: 70 that can still be undone are all kept (however old); of 70 undone ones only the newest 60 stay",
                    liveLeft == 70 && undoneLeft == 60, liveLeft + " can be undone, " + undoneLeft + " undone");

                // a photo stored online only (OneDrive …) is never read: reading it would download it
                string OL = P("online");
                Directory.CreateDirectory(OL);
                File.Copy(Path.Combine(Q, "cam.jpg"), Path.Combine(OL, "cam.jpg"));
                bool readBefore = Reader.Taken(Path.Combine(OL, "cam.jpg")).HasValue;
                File.SetAttributes(Path.Combine(OL, "cam.jpg"), FileAttributes.Offline);
                bool online = Reader.OnlineOnly(Path.Combine(OL, "cam.jpg"));
                DateTime? notRead = Reader.Taken(Path.Combine(OL, "cam.jpg"));
                List<Item> olItems = Read(Path.Combine(OL, "cam.jpg"));
                olItems[0].OnlineOnly = online; olItems[0].Taken = notRead; olItems[0].TakenRead = true;
                Planner.Plan(olItems, new Rules { Pattern = "<date> <name>", DateOf = "taken" });
                File.SetAttributes(Path.Combine(OL, "cam.jpg"), FileAttributes.Normal);
                Check("a photo stored online only is never opened for its date (it would download): the date it was changed is used, and the line says why",
                    readBefore && online && !notRead.HasValue && olItems[0].Note.Contains("online only"), olItems[0].Note);

                // words: characters, not letters; a raw Windows text never alone
                Check("words: a length is said in characters; a refusal Windows does not explain still says what to do",
                    why("a.txt", N("<name>" + new string('x', 255))).Contains("characters") && !why("a.txt", N("<name>" + new string('x', 255))).Contains("letters"));

                // ================================================================ French (2026-12-13)
                string langWas = Lang.Current;
                List<string> tableProblems = Lang.Check();
                Check("the language tables are clean (Lang.Check: places, brackets, capitals, clashes)", tableProblems.Count == 0, string.Join(" / ", tableProblems.Take(3)));

                // the names Renamer gives never depend on the language: the same files and the same typed name give the
                // same plan (new name, changes or not, which problem) in English and in French
                string LP = P("language");
                foreach (string n in new[] { "IMG_2041.JPG", "IMG_2042.JPG", "IMG_2043.JPG", "IMG_2044.jpg", "beach 03.jpg", "notes.txt", "Scan 2024.07.14", "été à la plage.png", "Report v1.5", "con.txt" })
                    file(Path.Combine(LP, n), n);
                Directory.CreateDirectory(Path.Combine(LP, "trip"));
                List<string> lpPaths = Directory.GetFileSystemEntries(LP).Where(f => Paths.Name(f) != TestFolder.Mark).ToList();
                lpPaths.Sort((a, b) => Native.StrCmpLogicalW(Paths.Name(a), Paths.Name(b)));
                List<Item> lp = lpPaths.Select(f => Reader.Read(f)).ToList();
                var lpRules = new List<Rules>
                {
                    N(""), N("holiday_<number>"), N("holiday"), N("<date> <name>"), N("<name> final"), N("beach <number>"), N("beach 03"), N("<random>"),
                    N("<number> <name>"), N("what? <name>"), N("<nmae> x"), N("con"), N("x<date>"), N("<name>" + new string('x', 260)),
                    new Rules { Pattern = "<number>_<name>", NumberStart = 7, NumberDigits = 4 }, new Rules { Pattern = "<name>", NumberDigits = Rules.NoZeros },
                    new Rules { Pattern = "<date> <name>", DateForm = "dd.MM.yyyy", DateOf = "made" }, new Rules { Pattern = "<date>", DateForm = "yyyy-MM-dd HH.mm" },
                    new Rules { Pattern = "<date> <name>", DateOf = "taken" }, new Rules { Pattern = "<random>", RandomLength = 3, RandomKind = "numbers" },
                    new Rules { Find = "img_", With = "Photo ", Letters = Letters.Title, Spaces = Spaces.ToUnderscore, Ending = Ending.Upper },
                    new Rules { CutFront = 2, CutBack = 1, Letters = Letters.Upper, Spaces = Spaces.None, Ending = Ending.Lower },
                    new Rules { Find = "a", With = "x:y" }, new Rules { Letters = Letters.Lower, Spaces = Spaces.FromUnderscore },
                };
                Func<List<Item>, string> planOf = items => string.Join("|", items.Select(i => i.NewName + "/" + i.Changes + "/" + i.Why));
                var lpDiff = new List<string>();
                int lpCompared = 0;
                foreach (Rules r in lpRules)
                {
                    foreach (Item i in lp) { i.TakenRead = false; i.Taken = null; }
                    Lang.Set("en");
                    foreach (Item i in lp) if (r.DateOf == "taken") { i.Taken = Reader.Taken(i.Full); i.TakenRead = true; }
                    Planner.Plan(lp, r);
                    string enPlan = planOf(lp);
                    string enSaid = string.Join("|", lp.Select(i => i.Problem));
                    Lang.Set("fr");
                    Planner.Plan(lp, r);            // the random names rolled in English are kept (same length and kind)
                    string frPlan = planOf(lp);
                    string frSaid = string.Join("|", lp.Select(i => i.Problem));
                    lpCompared++;
                    if (enPlan != frPlan) lpDiff.Add(r.Shape + ": " + enPlan + "  ≠  " + frPlan);
                    if (enSaid.Replace("|", "").Length > 0 && enSaid == frSaid) lpDiff.Add(r.Shape + ": the problems are not said in French (" + enSaid + ")");
                }
                Lang.Set(langWas);
                // a real RENAME of each language from the same start gives the same names on the disk
                Func<string, string> renameIn = code =>
                {
                    string D2 = P("language-run-" + code);
                    foreach (string n in new[] { "b 10.txt", "b 2.txt", "IMG_7.JPG", "a.txt" }) file(Path.Combine(D2, n), n);
                    List<string> ps = Directory.GetFiles(D2).Where(f => Paths.Name(f) != TestFolder.Mark).ToList();
                    ps.Sort((a, b) => Native.StrCmpLogicalW(Paths.Name(a), Paths.Name(b)));
                    List<Item> its = ps.Select(f => Reader.Read(f)).ToList();
                    Lang.Set(code);
                    Planner.Plan(its, new Rules { Pattern = "trip_<number>", Ending = Ending.Lower });
                    Runner.Apply(its);
                    Lang.Set(langWas);
                    return Names(D2) + " <- " + string.Join(",", its.Select(i => i.Was));
                };
                string runEn = renameIn("en"), runFr = renameIn("fr");
                Check("the names given never depend on the language: " + lpCompared + " typed names and choices on the same files plan the same in English and in French, and a real rename in each gives the same names (in the same order)",
                    lpDiff.Count == 0 && lpCompared == lpRules.Count && runEn == runFr && runEn.StartsWith("trip_1.txt|trip_2.txt|trip_3.txt|trip_4.jpg <- a.txt,b 2.txt,b 10.txt,IMG_7.JPG"), lpDiff.Count > 0 ? lpDiff[0] : runEn + " / " + runFr);

                // undo across a change of language: renamed in French, undone in English (the undo list read back from
                // the disk, as after closing), and the other way round
                Func<string, string, string> across = (doIn, undoIn) =>
                {
                    string D3 = P("across-" + doIn);
                    foreach (string n in new[] { "one.txt", "two.txt", "three.txt" }) file(Path.Combine(D3, n), "was " + n);
                    List<Item> its = Directory.GetFiles(D3).Where(f => Paths.Name(f) != TestFolder.Mark).Select(f => Reader.Read(f)).ToList();
                    Lang.Set(doIn);
                    Planner.Plan(its, N("<name> " + doIn));
                    string made;
                    RunResult rr;
                    using (UndoLog log = UndoLog.Start()) { made = log.File; rr = Runner.Apply(its, log); }
                    string renamed = Names(D3);
                    Lang.Set(undoIn);
                    string latest = UndoLog.Latest();
                    DateTime when2;
                    List<Step> st = UndoLog.Read(latest, out when2);
                    UndoResult ur = Runner.Undo(st);
                    bool settled = UndoLog.Settle(latest, ur, when2);
                    Lang.Set(langWas);
                    bool ok = rr.Done == 3 && renamed == "one " + doIn + ".txt|three " + doIn + ".txt|two " + doIn + ".txt" && latest == made && st.Count == 3 && ur.Back == 3 && ur.NotBack == 0 && settled
                        && Names(D3) == "one.txt|three.txt|two.txt" && body(Path.Combine(D3, "two.txt")) == "was two.txt" && !File.Exists(made) && UndoLog.Latest() != made;
                    return ok ? "" : doIn + " -> " + undoIn + ": " + renamed + " | " + Names(D3) + " | " + ur.Back + "/" + ur.NotBack;
                };
                string frEn = across("fr", "en"), enFr = across("en", "fr");
                Check("undo works across a change of language: renamed in French and undone in English, renamed in English and undone in French (the undo list holds no words)",
                    frEn == "" && enFr == "", frEn + " " + enFr);

                // the French way of typing a piece is understood, and becomes the stored spelling at once
                Func<string, int, string> spell = (t, c) => { int k = c; string o = Namer.Spell(t, ref k); return o + "@" + k; };
                bool spelled = spell("vacances_<numéro>", 17) == "vacances_<number>@17" && spell("<nom> final", 11) == "<name> final@12" && spell("<NOM>", 0) == "<name>@0"
                    && spell("<aléatoire>-<Numero>", 20) == "<random>-<number>@17" && spell("x <aleatoire>", 2) == "x <random>@2" && spell("<nom", 4) == "<nom@4" && spell("<nomb>", 6) == "<nomb>@6"
                    && spell("<name> <number>", 3) == "<name> <number>@3" && spell("a <no", 5) == "a <no@5" && spell("", 0) == "@0" && spell("<nom>", 3) == "<name>@6";
                Check("a piece typed the French way (<nom>, <numéro>, <aléatoire>, any case, with or without accent) becomes <name> <number> <random>, the cursor staying behind the same letter; anything else is left as typed",
                    spelled, spell("vacances_<numéro>", 17) + " " + spell("<nom> final", 11) + " " + spell("<aléatoire>-<Numero>", 20));

                // ---- the test folder guard
                string stranger = P("not-a-test-folder");
                file(Path.Combine(stranger, "keep.txt"), "keep me");
                bool refused = false;
                try { TestFolder.Fresh(stranger); } catch (InvalidOperationException) { refused = true; }
                Check("a test refuses to wipe a folder that a test did not make", refused && File.ReadAllText(Path.Combine(stranger, "keep.txt")) == "keep me");
            }
            catch (Exception ex)
            {
                bad++;
                lines.Add("FAIL  the test itself stopped: " + ex.GetType().Name + ": " + ex.Message + "   [" + (ex.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("SelfTest")) + "]");
            }
            lines.Add(bad == 0 ? "SELFTEST PASS (" + lines.Count + " checks) in " + watch.Elapsed.TotalSeconds.ToString("0") + "s" : "SELFTEST FAIL (" + bad + " failed, " + (lines.Count - bad) + " passed)");
            try { File.WriteAllLines(Path.GetFullPath(resultFile.Trim('"')), lines, new UTF8Encoding(false)); } catch { }
            return bad == 0 ? 0 : 1;
        }
    }
}
