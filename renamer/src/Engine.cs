using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Renamer
{
    // ------------------------------------------------------------------------------------------------ what is asked

    public enum Letters { AsIs, Lower, Upper, Title }
    public enum Spaces { AsIs, ToUnderscore, ToDash, FromUnderscore, None }
    public enum Ending { AsIs, Lower, Upper }

    // How the new names are made. ONE line says it all: the name as it is typed, with pieces in it.
    //   image_building32_<number>      2026 <name> final      <date> <name>      <random>
    // Pieces: <name> = the name the file has now, <number> = its place in the list, <random>, <date>.
    // ( < and > can never be part of a file name, so a piece cannot be mistaken for text. )
    // An empty line means <name>: the names stay, unless one of the choices below changes them.
    public sealed class Rules
    {
        public string Pattern = "";
        public int NumberStart = 1, NumberDigits;   // digits 0 = as many as the last number needs, NoZeros = none added
        public const int NoZeros = -1;
        public string DateOf = "changed";           // changed | made | taken (the date inside a photo)
        public string DateForm = "yyyy-MM-dd";
        public int RandomLength = 8;
        public string RandomKind = "mixed";         // mixed | letters | numbers
        public string Find = "", With = "";         // these work on <name>
        public bool CaseMatters;
        public int CutFront, CutBack;
        public Letters Letters = Letters.AsIs;      // these work on the whole new name
        public Spaces Spaces = Spaces.AsIs;
        public Ending Ending = Ending.AsIs;

        public const string Name = "<name>", Number = "<number>", Random = "<random>", Date = "<date>";
        public static readonly string[] Pieces = { Name, Number, Random, Date };

        public string Shape { get { return string.IsNullOrWhiteSpace(Pattern) ? Name : Pattern; } }
        public bool Has(string piece) { return Shape.IndexOf(piece, StringComparison.OrdinalIgnoreCase) >= 0; }

        // One name for several files only works with a number. When the name has no piece that differs from line to
        // line, a number goes at the end by itself (as Explorer does), joined the way the typed name is written.
        // ... but only when it is needed: Planner.Plan sets AutoOn when two lines of one folder would otherwise get the
        // same name (<date> alone with every date different needs none). Needed for some = added to all.
        public bool CanAutoNumber(int count) { return count > 1 && !Has(Name) && !Has(Number) && !Has(Random); }
        public bool AutoOn = true;
        public bool AutoNumber(int count) { return AutoOn && CanAutoNumber(count); }
        public bool Numbered(int count) { return Has(Number) || AutoNumber(count); }

        // nothing is asked: every name stays exactly as it is
        public bool Nothing
        {
            get
            {
                return string.IsNullOrWhiteSpace(Pattern) && Find.Length == 0 && CutFront == 0 && CutBack == 0
                    && Letters == Letters.AsIs && Spaces == Spaces.AsIs && Ending == Ending.AsIs;
            }
        }
    }

    public enum State { Fresh, Done, Failed }

    // One line of the list: a file or a folder, the name it would get, and what became of it.
    public sealed class Item
    {
        public string Full = "";            // where it is now
        public bool IsFolder;
        public long Size;
        public DateTime Changed, Made;
        public DateTime? Taken;             // the date inside a photo (read only when it is asked for)
        public bool TakenRead;
        public bool OnlineOnly;             // stored online only: its content is never read (it would download)
        public string Random = "";          // its random name: rolled once, so the list does not jump at every key
        public string RandomFor = "";

        // the plan
        public string NewName = "";         // the whole new name, ending included
        public bool Changes;
        public string Problem = "";         // why it cannot be renamed, in words (the language of the window); it then stays as it is
        public string Why = "";             // which problem it is, for the program: "" | Planner.TakenId | Planner.TwiceId | "other"
        public string Note = "";            // a remark that is not a problem

        // after a run
        public State State = State.Fresh;
        public string Was = "";             // the name it had before
        public string Error = "";

        public string Name { get { return Paths.Name(Full); } }
        public string Folder { get { return Paths.Dir(Full); } }
        public string Target { get { return Paths.Join(Folder, NewName); } }
    }

    // Paths are taken apart by hand: the usual helpers quietly drop a dot or a space at the end of a name.
    public static class Paths
    {
        public static string Name(string full)
        {
            int i = full.LastIndexOf('\\');
            return i < 0 ? full : full.Substring(i + 1);
        }

        public static string Dir(string full)
        {
            int i = full.LastIndexOf('\\');
            if (i < 0) return "";
            string d = full.Substring(0, i);
            return d.EndsWith(":", StringComparison.Ordinal) ? d + "\\" : d;         // C:\file -> C:\
        }

        public static string Join(string dir, string name)
        {
            return dir.EndsWith("\\", StringComparison.Ordinal) ? dir + name : dir + "\\" + name;
        }

        // What a dropped, picked or typed path becomes: whole, with backslashes, nothing at its end. "" = not something
        // to rename. Spaces around it are taken off ONLY when it was typed or pasted as text (typed): a dropped
        // "C:\x\photo " is a file whose name ends in a space, and trimming it would point at another file, or none.
        public static string Clean(string path, bool typed = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string p = (typed ? path.Trim() : path).Trim('"').Replace('/', '\\');
            if (typed) p = p.Trim();
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
            try
            {
                bool plain = Path.IsPathFullyQualified(p) && !p.Contains(@"\.\") && !p.Contains(@"\..\") && !p.EndsWith(@"\.") && !p.EndsWith(@"\..");
                if (!plain) p = Path.GetFullPath(p);
            }
            catch { return ""; }
            while (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal)) p = p.Substring(0, p.Length - 1);
            if (p.Length <= 3 || Dir(p).Length == 0 || Name(p).Length == 0) return "";      // a whole drive cannot be renamed here
            if (p.StartsWith(@"\\", StringComparison.Ordinal) && p.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length < 3) return "";   // \\pc\share
            // PHOTO~1.JPG is another way of writing a real name: use the real one, so one file cannot be listed twice
            if (p.IndexOf('~') >= 0) p = Native.LongName(p);
            return p;
        }

        // every name that is in a folder right now
        public static HashSet<string> NamesIn(string dir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (string e in Directory.EnumerateFileSystemEntries(Native.Long(dir))) set.Add(Name(e)); }
            catch { }
            return set;
        }
    }

    // ------------------------------------------------------------------------------------------------ making a name

    public static class Namer
    {
        // "holiday.jpg" -> "holiday" + ".jpg". A folder has no ending; neither has ".gitignore" or "Mr. Smith's letter".
        public static void Split(string name, bool folder, out string stem, out string ext)
        {
            stem = name;
            ext = "";
            if (folder) return;
            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot == name.Length - 1) return;
            string tail = name.Substring(dot + 1);
            if (tail.Length > 10 || tail.IndexOf(' ') >= 0) return;
            // digits only are an ending only when exactly three (.001 .002: the parts of a split archive keep theirs);
            // "Scan 2024.07.14" and "Report v1.5" have none. Any tail with a letter is an ending.
            bool letter = false, digits = true;
            foreach (char c in tail) { if (char.IsLetter(c)) letter = true; if (c < '0' || c > '9') digits = false; }
            if (!letter && !(digits && tail.Length == 3)) return;
            stem = name.Substring(0, dot);
            ext = name.Substring(dot);
        }

        public static string Compose(Item it, int index, int count, Rules r, out string stemPart)
        {
            string stem, ext;
            Split(it.Name, it.IsFolder, out stem, out ext);
            string old = Cut(stem, r.CutFront, r.CutBack);
            if (r.Find.Length > 0) old = old.Replace(r.Find, r.With, r.CaseMatters ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

            string shape = r.Shape;
            if (r.AutoNumber(count)) shape = Add(shape, Rules.Number);
            string name = Fill(shape, old, Number(index, count, r), it.Random, DateText(it, r));
            name = Case(name, r.Letters);
            name = Space(name, r.Spaces);
            name = name.Trim();
            string end = r.Ending == Ending.Lower ? ext.ToLowerInvariant() : r.Ending == Ending.Upper ? ext.ToUpperInvariant() : ext;
            stemPart = name;
            // Windows drops dots and spaces at the very end of a name: what is shown is what the name will really be
            return (name + end).TrimEnd(' ', '.');
        }

        // every piece replaced by what it stands for; anything else stays as it was typed
        static string Fill(string shape, string name, string number, string random, string date)
        {
            var b = new StringBuilder();
            int i = 0;
            while (i < shape.Length)
            {
                int end = shape[i] == '<' ? shape.IndexOf('>', i + 1) : -1;
                if (end > i)
                {
                    string piece = shape.Substring(i, end - i + 1).ToLowerInvariant();
                    string v = piece == Rules.Name ? name : piece == Rules.Number ? number : piece == Rules.Random ? random : piece == Rules.Date ? date : null;
                    if (v != null) { b.Append(v); i = end + 1; continue; }
                }
                b.Append(shape[i++]);
            }
            return b.ToString();
        }

        // what was typed, without its pieces
        public static string Plain(string shape) { return Fill(shape ?? "", "", "", "", ""); }

        // The French way of writing a piece, understood when somebody types it, in every language: it becomes the
        // stored spelling at once (in the box itself), so a pattern only ever holds <name> <number> <random> <date>.
        // Safe: < and > can never be part of a file name, and these words were never pieces (they were an error).
        static readonly string[] OtherSpellings =
        {
            "<nom>", Rules.Name,
            "<numéro>", Rules.Number,
            "<numero>", Rules.Number,
            "<aléatoire>", Rules.Random,
            "<aleatoire>", Rules.Random,
        };

        // caret: a place in the text; it is moved so that it stays behind the same letter
        public static string Spell(string typed, ref int caret)
        {
            if (string.IsNullOrEmpty(typed) || typed.IndexOf('<') < 0) return typed ?? "";
            var b = new StringBuilder(typed.Length);
            int i = 0, at = caret;
            while (i < typed.Length)
            {
                bool swapped = false;
                if (typed[i] == '<')
                    for (int k = 0; k + 1 < OtherSpellings.Length; k += 2)
                    {
                        string other = OtherSpellings[k], stored = OtherSpellings[k + 1];
                        if (string.Compare(typed, i, other, 0, other.Length, StringComparison.OrdinalIgnoreCase) != 0 || i + other.Length > typed.Length) continue;
                        b.Append(stored);
                        if (caret >= i + other.Length) at += stored.Length - other.Length;
                        else if (caret > i) at = b.Length;
                        i += other.Length;
                        swapped = true;
                        break;
                    }
                if (!swapped) b.Append(typed[i++]);
            }
            caret = Math.Max(0, Math.Min(b.Length, at));
            return b.ToString();
        }

        // a < ... > that is not one of the pieces, or a lone < or > ("" = none)
        public static string OddPiece(string shape)
        {
            string plain = Plain(shape);
            int a = plain.IndexOf('<');
            if (a >= 0)
            {
                int b = plain.IndexOf('>', a);
                return b > a ? plain.Substring(a, b - a + 1) : "<";
            }
            return plain.IndexOf('>') >= 0 ? ">" : "";
        }

        // The joiner that fits a typed name: _ when it uses _ (image_building32 -> image_building32_1), - when it
        // uses -, otherwise a space.
        public static string AutoJoin(string typed)
        {
            string t = Plain(typed);
            if (t.IndexOf(' ') >= 0) return " ";
            if (t.IndexOf('_') >= 0) return "_";
            if (t.IndexOf('-') >= 0) return "-";
            return " ";
        }

        // a letter, a digit or a piece: something a new piece must not be glued to
        public static bool Touches(char c) { return char.IsLetterOrDigit(c) || c == '<' || c == '>'; }

        // a piece put at the end of a typed name, with the joiner that fits (none when the name already ends with
        // a space, _ , - , a bracket ...)
        public static string Add(string shape, string piece)
        {
            if (shape.Length == 0) return piece;
            return Touches(shape[shape.Length - 1]) ? shape + AutoJoin(shape) + piece : shape + piece;
        }

        // letters taken off the front and the back; an emoji or an accent made of two parts is never cut in half
        static string Cut(string s, int front, int back)
        {
            if (front <= 0 && back <= 0) return s;
            var info = new StringInfo(s);
            int n = info.LengthInTextElements;
            int from = Math.Min(n, Math.Max(0, front)), keep = n - from - Math.Max(0, back);
            return keep <= 0 ? "" : info.SubstringByTextElements(from, keep);
        }

        public static string Number(int index, int count, Rules r)
        {
            long n = (long)r.NumberStart + index, last = (long)r.NumberStart + Math.Max(0, count - 1);
            int digits = r.NumberDigits > 0 ? r.NumberDigits : r.NumberDigits == Rules.NoZeros ? 1 : last.ToString(CultureInfo.InvariantCulture).Length;
            return n.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        }

        public static readonly string[] DateForms = { "yyyy-MM-dd", "yyyy-MM-dd HH.mm", "yyyyMMdd", "dd.MM.yyyy", "dd-MM-yyyy" };

        static string DateText(Item it, Rules r)
        {
            DateTime d = r.DateOf == "made" ? it.Made : r.DateOf == "taken" && it.Taken.HasValue ? it.Taken.Value : it.Changed;
            if (d.Year < 1700) return "";
            string form = Array.IndexOf(DateForms, r.DateForm) >= 0 ? r.DateForm : DateForms[0];
            return d.ToString(form, CultureInfo.InvariantCulture);
        }

        static string Case(string s, Letters how)
        {
            if (how == Letters.Lower) return s.ToLowerInvariant();
            if (how == Letters.Upper) return s.ToUpperInvariant();
            if (how != Letters.Title) return s;
            var b = new StringBuilder(s.Length);
            bool start = true;
            foreach (char c in s)
            {
                if (char.IsLetter(c)) { b.Append(start ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)); start = false; }
                else { b.Append(c); start = !(char.IsDigit(c) || c == '\'' || c == '\u2019' || char.IsSurrogate(c)); }       // 2nd, don't
            }
            return b.ToString();
        }

        static string Space(string s, Spaces how)
        {
            switch (how)
            {
                case Spaces.ToUnderscore: return s.Replace(' ', '_');
                case Spaces.ToDash: return s.Replace(' ', '-');
                case Spaces.FromUnderscore: return s.Replace('_', ' ');
                case Spaces.None: return s.Replace(" ", "");
                default: return s;
            }
        }

        static readonly char[] Bad = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        static readonly HashSet<string> Kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            "COM0", "LPT0", "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$"
        };

        // letters a name cannot hold, found in what was typed ("" = fine)
        public static string BadIn(string typed)
        {
            foreach (char c in typed ?? "") if (Array.IndexOf(Bad, c) >= 0 || c < 32) return c < 32 ? Lang.T("a line break") : c.ToString();
            return "";
        }

        // "" = a name Windows accepts (the reason is in words of the window's language; it is never written to a name)
        public static string Check(string whole, string stemPart, Item it)
        {
            if (stemPart.Length == 0 || whole.Length == 0) return Lang.T("the name would be empty");
            if (whole.IndexOfAny(Bad) >= 0) return Lang.T("a name cannot hold  \\ / : * ? \" < > |");
            foreach (char c in whole) if (c < 32) return Lang.T("a name cannot hold a line break or a tab");
            int dot = whole.IndexOf('.');
            string first = (dot >= 0 ? whole.Substring(0, dot) : whole).TrimEnd(' ');
            if (Kept.Contains(first)) return Lang.F("Windows keeps the name {0} for itself", first.ToUpperInvariant());
            if (whole.Length > 255) return Lang.F("the name is too long ({0} characters, 255 at most)", whole.Length);
            int full = Paths.Join(it.Folder, whole).Length;
            if (full > 259 && full > it.Full.Length) return Lang.F("the whole path would be too long for Windows ({0} characters, 259 at most)", full);
            return "";
        }
    }

    // Random names: easy to read (no l, o, 0, 1 in the mixed kind), and no two lines get the same one.
    public static class Dice
    {
        const string Mixed = "abcdefghijkmnpqrstuvwxyz23456789", Alpha = "abcdefghijklmnopqrstuvwxyz", Digits = "0123456789";

        public static string Roll(int length, string kind)
        {
            string from = kind == "letters" ? Alpha : kind == "numbers" ? Digits : Mixed;
            var b = new StringBuilder(length);
            for (int i = 0; i < length; i++) b.Append(from[RandomNumberGenerator.GetInt32(from.Length)]);
            return b.ToString();
        }

        public static void Fill(IList<Item> fresh, Rules r)
        {
            int length = Math.Max(1, Math.Min(64, r.RandomLength));
            string want = length + ":" + r.RandomKind;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item it in fresh)
                if (it.RandomFor != want || it.Random.Length == 0 || !used.Add(it.Random)) it.Random = "";
            foreach (Item it in fresh)
            {
                if (it.Random.Length > 0) continue;
                it.RandomFor = want;
                for (int tries = 0; tries < 80; tries++)
                {
                    string s = Roll(length, r.RandomKind);
                    if (used.Add(s)) { it.Random = s; break; }
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ the plan

    public static class Planner
    {
        // Works out the new name of every fresh line and says which lines cannot be renamed, and why.
        // What it calls a problem stays as it is; what it lets through, Runner.Apply can do.
        // namesIn: every name in a folder right now (the listed things included).
        public static void Plan(IList<Item> all, Rules r, Func<string, ICollection<string>> namesIn = null)
        {
            if (namesIn == null) namesIn = d => Paths.NamesIn(d);
            var fresh = all.Where(i => i.State == State.Fresh).ToList();
            if (r.Has(Rules.Random)) Dice.Fill(fresh, r);
            // The number that comes by itself: only when two lines of one folder would otherwise get the same name;
            // then every line gets one, so the names stay alike. (No line yet: shown as on, for the example.)
            r.AutoOn = true;
            if (fresh.Count > 0 && r.CanAutoNumber(all.Count))
            {
                r.AutoOn = false;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < all.Count && !r.AutoOn; i++)
                {
                    Item it = all[i];
                    if (it.State != State.Fresh) continue;
                    string stem0;
                    if (!seen.Add(it.Folder + "\\" + Namer.Compose(it, i, all.Count, r, out stem0))) r.AutoOn = true;
                }
            }
            // A number is the line's place in the whole list, lines that are done included: after a run, a line that
            // could not go keeps the number it was shown with.
            for (int i = 0; i < all.Count; i++)
            {
                Item it = all[i];
                if (it.State != State.Fresh) continue;
                it.Problem = "";
                it.Why = "";
                it.Note = "";
                if (r.Nothing) { it.NewName = it.Name; it.Changes = false; continue; }
                string stem;
                it.NewName = Namer.Compose(it, i, all.Count, r, out stem);
                it.Changes = !string.Equals(it.NewName, it.Name, StringComparison.Ordinal);
                if (r.Has(Rules.Random) && it.Random.Length == 0) it.Problem = Lang.T("no free random name of this length is left: make it longer");
                else if (it.Changes) it.Problem = Namer.Check(it.NewName, stem, it);
                if (it.Problem.Length > 0) it.Why = "other";
                if (r.Has(Rules.Date) && r.DateOf == "taken" && it.TakenRead && !it.Taken.HasValue)
                    it.Note = it.OnlineOnly ? Lang.T("stored online only, so it was not read: the date it was changed is used") : Lang.T("no date inside it: the date it was changed is used");
            }

            foreach (var group in fresh.GroupBy(i => i.Folder, StringComparer.OrdinalIgnoreCase))
            {
                List<Item> mine = group.ToList();
                var others = new HashSet<string>(namesIn(group.Key) ?? new string[0], StringComparer.OrdinalIgnoreCase);
                foreach (Item it in mine) others.Remove(it.Name);
                Clash(mine, others);
            }

            // one plain typed name (no piece) that is taken: say what to do about it
            if (!string.IsNullOrWhiteSpace(r.Pattern) && !Rules.Pieces.Any(r.Has))
            {
                string typed = r.Pattern.Trim(), tail = "";
                int k = typed.Length;
                while (k > 0 && typed[k - 1] >= '0' && typed[k - 1] <= '9') k--;
                tail = typed.Substring(k);
                string said = tail.Length > 0 && k > 0 ? Lang.F("this name is already taken in its folder: add <number>, or type the name without the {0}", tail)
                                                       : Lang.T("this name is already taken in its folder: add <number>, or type another name");
                foreach (Item it in fresh) if (it.Why == TakenId) it.Problem = said;
            }
        }

        // the two problems the program itself tells apart (Item.Why); what a line SAYS is Lang.T(Taken) / Lang.T(Twice)
        public const string TakenId = "taken", TwiceId = "twice";
        public static readonly string Taken = Lang.K("this name is already taken in its folder"), Twice = Lang.K("another line gets the same name");

        // The lines of ONE folder. A new name is free only if nothing that STAYS in the folder has it and no other line
        // wants it. A line that turns out to have a problem stays too, and so blocks the line that wanted ITS name:
        // that one is looked at next (a queue), so a long blocked chain takes one pass, not one pass per line.
        // others: every name in the folder that is not one of these lines.
        public static void Clash(List<Item> mine, ICollection<string> others)
        {
            var movers = mine.Where(i => i.Changes && i.Problem.Length == 0).ToList();
            var wanted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Item it in movers) { int n; wanted.TryGetValue(it.NewName, out n); wanted[it.NewName] = n + 1; }
            foreach (Item it in movers) if (wanted[it.NewName] > 1) { it.Problem = Lang.T(Twice); it.Why = TwiceId; }

            var stay = new HashSet<string>(others, StringComparer.OrdinalIgnoreCase);
            foreach (Item it in mine) if (!(it.Changes && it.Problem.Length == 0)) stay.Add(it.Name);
            var wants = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);       // new name -> the one line that wants it
            foreach (Item it in movers) if (it.Problem.Length == 0) wants[it.NewName] = it;

            var todo = new Queue<Item>(movers.Where(i => i.Problem.Length == 0 && stay.Contains(i.NewName)));
            while (todo.Count > 0)
            {
                Item it = todo.Dequeue();
                if (it.Problem.Length > 0) continue;
                it.Problem = Lang.T(Taken);
                it.Why = TakenId;
                stay.Add(it.Name);
                Item next;
                if (wants.TryGetValue(it.Name, out next) && next.Problem.Length == 0) todo.Enqueue(next);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ doing it

    // One rename as it is written down. Id: which file it was (volume serial + file index), "" = not known (FAT and
    // exFAT can change the index with a rename; records of format 1 have none). An id is only checked when there is one.
    public sealed class Step { public string From = "", To = "", Id = ""; }

    public sealed class RunResult
    {
        public List<Step> Steps = new List<Step>();     // every rename that really happened and stayed, in order
        public int Asked, Done, Failed;
        public string LogProblem = "";                  // why the undo record could not be written ("" = it was)
    }

    public sealed class UndoResult
    {
        public int Back, NotBack;
        public List<string> Notes = new List<string>();
        public List<string> WaitNotes = new List<string>();  // the notes about steps that wait (taken, open, refused): not "gone", not "saved again"
        public List<Step> Left = new List<Step>();      // the steps that did not go back, as recorded (direction and order)
        public List<string> Replaced = new List<string>();  // names whose file was saved again or replaced since (kept, said)
        public List<string> Gone = new List<string>();      // names that are gone for good (said, then given up)
        public int Waiting;                                 // steps that wait for a name to be free or a file to be closed
    }

    public static class Runner
    {
        public const string SpareTag = " ~renaming ";

        public static bool IsSpare(string path) { return Paths.Name(path).Contains(SpareTag); }

        sealed class Job
        {
            public Item It;
            public string Cur = "";         // where it is right now: its place, or a spare name while a ring is passed round
            public string Name0 = "";       // the name it had
            public bool Visiting, Over;
            public string Dst { get { return Paths.Join(Paths.Dir(Cur), It.NewName); } }
        }

        // One real rename (never replacing), and which file it was: the id is read before and after, and kept only
        // when both agree.
        static bool Rename(string from, string to, out string id, out string why)
        {
            id = "";
            bool taken;
            string before = Native.FileId(from);
            if (!Native.Rename(from, to, out why, out taken)) { if (why.Length == 0) why = Lang.T("Windows refused it, without saying why: try again, or rename it in Explorer"); return false; }
            if (before.Length > 0 && Native.FileId(to) == before) id = before;
            return true;
        }

        // Renames every line the plan let through. Nothing is ever replaced: Windows itself refuses a name that is
        // taken. Names that are passed along (a -> b while b -> c) are done from the free end; a ring (a -> b, b -> a)
        // is opened by one of them stepping aside under a spare name, and put back whole if it cannot be closed.
        // When the undo record cannot be written, the rename that was not written down is taken back at once and
        // nothing more is renamed (an open ring is put back as usual): every rename that stays can be undone.
        public static RunResult Apply(IList<Item> all, UndoLog log = null, Action<int, int> progress = null)
        {
            var res = new RunResult();
            List<Job> jobs = all.Where(i => i.State == State.Fresh && i.Changes && i.Problem.Length == 0)
                                .Select(i => new Job { It = i, Cur = i.Full, Name0 = i.Name }).ToList();
            res.Asked = jobs.Count;
            var byCur = new Dictionary<string, Job>(StringComparer.OrdinalIgnoreCase);
            foreach (Job j in jobs) byCur[j.Cur] = j;
            int finished = 0;
            string stop = "";           // the record could not be written: why every line from here on stays

            // in the result, and in the record; false = the record could not take it
            Func<string, string, string, bool> note = (from, to, id) =>
            {
                res.Steps.Add(new Step { From = from, To = to, Id = id });
                if (log == null || stop.Length > 0) return true;
                try { log.Add(from, to, id); return true; }
                catch (Exception ex)
                {
                    res.LogProblem = ex.Message;
                    stop = Lang.F("the undo list could not be saved ({0}): stopped here, so that every rename can be undone", ex.Message);
                    return false;
                }
            };
            // a folder got a new name: everything known to be inside it is somewhere else now
            Action<string, string> reroot = (oldDir, newDir) =>
            {
                string pre = oldDir + "\\";
                bool any = false;
                foreach (Item i in all) if (i.Full.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) i.Full = newDir + i.Full.Substring(oldDir.Length);
                foreach (Job j in jobs) if (j.Cur.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) { j.Cur = newDir + j.Cur.Substring(oldDir.Length); any = true; }
                if (!any) return;
                byCur.Clear();
                foreach (Job j in jobs) if (!j.Over) byCur[j.Cur] = j;
            };
            // one real rename; "" = done
            Func<Job, string, string> move = (j, to) =>
            {
                string from = j.Cur, why, id;
                if (!Rename(from, to, out id, out why)) return why;
                if (!note(from, to, id))
                {
                    // not written down = could not be undone: taken back at once
                    res.Steps.RemoveAt(res.Steps.Count - 1);
                    string back, id2;
                    if (Rename(to, from, out id2, out back)) return stop;
                    res.Steps.Add(new Step { From = from, To = to, Id = id });
                    byCur.Remove(from);
                    j.Cur = to;
                    if (j.It.IsFolder) reroot(from, to);
                    return stop + "  ·  " + Lang.F("it is now called '{0}'", Paths.Name(to));
                }
                byCur.Remove(from);
                j.Cur = to;
                if (j.It.IsFolder) reroot(from, to);
                return "";
            };
            Func<Job, string> go = j =>
            {
                if (!Native.Exists(j.Cur)) return Lang.T("it is no longer there");
                string dst = j.Dst;
                if (!string.Equals(j.Cur, dst, StringComparison.OrdinalIgnoreCase) && Native.Exists(dst)) return Lang.T(Planner.Taken);
                return move(j, dst);
            };
            Action<Job> finish = j =>
            {
                j.Over = true;
                j.It.Was = j.Name0;
                j.It.Full = j.Cur;
                j.It.State = State.Done;
                j.It.Error = "";
                res.Done++;
                if (progress != null) progress(++finished, jobs.Count);
            };
            Action<Job, string> fail = (j, why) =>
            {
                j.Over = true;
                byCur.Remove(j.Cur);
                j.It.Full = j.Cur;
                j.It.State = State.Failed;
                j.It.Error = why;
                res.Failed++;
                if (progress != null) progress(++finished, jobs.Count);
            };

            foreach (Job first in jobs)
            {
                if (first.Over) continue;
                if (stop.Length > 0) { fail(first, stop); continue; }
                // the line of things waiting for each other: a wants the name b has, b wants the name c has ...
                var chain = new List<Job>();
                Job at = first, aside = null;
                int mark = res.Steps.Count;
                string broke = "";
                while (true)
                {
                    at.Visiting = true;
                    chain.Add(at);
                    Job next;
                    if (!byCur.TryGetValue(at.Dst, out next) || next == at || next.Over) break;     // free, or held by something that is not waiting
                    if (next.Visiting)
                    {
                        string spare = Spare(next.Cur, next.It.IsFolder);
                        string why = move(next, spare);
                        if (why.Length == 0) { byCur[next.Cur] = next; aside = next; }
                        else broke = "'" + next.Name0 + "': " + why;
                        break;
                    }
                    at = next;
                }

                var moved = new List<Job>();
                var failed = new List<KeyValuePair<Job, string>>();
                for (int k = chain.Count - 1; k >= 0; k--)
                {
                    Job j = chain[k];
                    j.Visiting = false;
                    if (stop.Length > 0) { failed.Add(new KeyValuePair<Job, string>(j, stop)); if (broke.Length == 0) broke = stop; continue; }
                    if (broke.Length > 0) { failed.Add(new KeyValuePair<Job, string>(j, Lang.F("its new name was not freed ({0})", broke))); continue; }
                    string why = go(j);
                    if (why.Length == 0) moved.Add(j);
                    else { broke = "'" + j.Name0 + "': " + why; failed.Add(new KeyValuePair<Job, string>(j, why)); }
                }

                if (broke.Length > 0 && aside != null)
                {
                    // a ring that cannot be closed is put back exactly as it was
                    List<Step> back = res.Steps.GetRange(mark, res.Steps.Count - mark);
                    back.Reverse();
                    foreach (Step st in back)
                    {
                        Job j = chain.FirstOrDefault(c => string.Equals(c.Cur, st.To, StringComparison.OrdinalIgnoreCase));
                        if (j == null) break;
                        string why, id;
                        if (!Rename(st.To, st.From, out id, out why)) break;
                        note(st.To, st.From, id);
                        j.Cur = st.From;
                        if (j.It.IsFolder) reroot(st.To, st.From);
                    }
                    foreach (Job j in chain)
                    {
                        string own = failed.Where(f => f.Key == j).Select(f => f.Value).FirstOrDefault();
                        bool home = string.Equals(Paths.Name(j.Cur), j.Name0, StringComparison.OrdinalIgnoreCase);
                        fail(j, (own ?? Lang.F("put back as it was ({0})", broke)) + (home ? "" : "  ·  " + Lang.F("it is now called '{0}'", Paths.Name(j.Cur))));
                    }
                }
                else
                {
                    foreach (Job j in moved) finish(j);
                    foreach (var f in failed) fail(f.Key, f.Value);
                }
            }
            // a ring put back leaves steps that cancel out: they are not renames
            res.Steps = UndoLog.Net(res.Steps);
            if (log != null && res.LogProblem.Length > 0) log.Replace(res.Steps);       // tried once more when the record is closed
            return res;
        }

        // a name nothing has, next to the thing that steps aside (it keeps its ending, so it still opens)
        static string Spare(string cur, bool folder)
        {
            string dir = Paths.Dir(cur), stem, ext;
            Namer.Split(Paths.Name(cur), folder, out stem, out ext);
            for (int n = 0; n < 500; n++)
            {
                string tag = SpareTag + Dice.Roll(5, "mixed");
                int room = Math.Max(1, 255 - tag.Length - ext.Length);
                string p = Paths.Join(dir, (stem.Length > room ? stem.Substring(0, room) : stem) + tag + ext);
                if (!Native.Exists(p)) return p;
            }
            return Paths.Join(dir, Guid.NewGuid().ToString("N") + ext);
        }

        sealed class Move { public string From = "", To = ""; public bool Folder, Hop; }

        // one step put back; "" = done
        // It can never go back: the thing is gone while its folder is still there. (A folder or a drive that is missing
        // altogether may come back: that is not "for good".) A file with another id is NOT gone: an editor that saves
        // through a temporary file gives it a new id. It waits, and the next UNDO puts its name back (see Undo).
        static bool ForGood(Step st)
        {
            string from = st.To;
            return !Native.Exists(from) && Native.Exists(Paths.Dir(from));
        }

        const int Gone = 1, Replaced = 3, Vanished = 4;

        // one step put back; "" = done. kind: Gone, Replaced, Vanished (Windows said it is not there), or 0 (taken, open, refused)
        static string UndoOne(Step st, out Move m, out int kind)
        {
            m = null;
            kind = 0;
            string from = st.To, to = st.From, why;
            if (!Native.Exists(from)) { kind = Gone; return Lang.F("'{0}' is no longer there", Paths.Name(from)); }
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && Native.Exists(to)) return Lang.F("'{0}' keeps its name: '{1}' is taken by now", Paths.Name(from), Paths.Name(to));
            if (st.Id.Length > 0 && Native.FileId(from) != st.Id) { kind = Replaced; return Lang.F("'{0}' was saved again or replaced since", Paths.Name(from)); }
            bool folder = Native.IsFolder(from), taken;
            int code;
            if (!Native.Rename(from, to, out why, out taken, out code)) { if (code == 2 || code == 3) kind = Vanished; return "'" + Paths.Name(from) + "': " + why; }
            m = new Move { From = from, To = to, Folder = folder, Hop = IsSpare(from) };
            return "";
        }

        // the lines follow what went back
        static void Moved(Move m, IList<Item> all)
        {
            if (all == null) return;
            string pre = m.From + "\\";
            foreach (Item i in all)
            {
                if (string.Equals(i.Full, m.From, StringComparison.OrdinalIgnoreCase)) { i.Full = m.To; i.State = State.Fresh; i.Was = ""; i.Error = ""; }
                else if (m.Folder && i.Full.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) i.Full = m.To + i.Full.Substring(m.From.Length);
            }
        }

        // Puts the old names back: the steps of a run, walked backwards. A step whose thing is gone, whose old name is
        // taken by now, or whose thing is not the file that was renamed, is left alone and counted (and kept in Left).
        // A ring is undone whole or not at all: walking backwards, a step back onto a spare name opens it, the step from
        // that spare name closes it. When a step inside fails, what this undo did since the ring opened is put back, the
        // ring's steps count as not back, and the undo goes on after it. So nothing is ever left under a spare name.
        public static UndoResult Undo(List<Step> steps, IList<Item> all = null)
        {
            var res = new UndoResult();
            var left = new SortedSet<int>();
            var never = new SortedSet<int>();       // steps that can never go back (see ForGood)
            var again = new HashSet<int>();          // saved again or replaced since: said now, renamed by the next UNDO
            var ring = new List<Move>();
            string spare = "";
            int ringFirst = -1;
            Action<Move> back = m => { if (!m.Hop) res.Back++; Moved(m, all); };
            for (int s = steps.Count - 1; s >= 0; s--)
            {
                string from = steps[s].To, to = steps[s].From;
                if (spare.Length == 0 && IsSpare(to)) { spare = to; ringFirst = s; ring.Clear(); }
                Move m;
                int kind;
                string why = UndoOne(steps[s], out m, out kind);
                if (kind == Replaced) { again.Add(s); res.Replaced.Add(Paths.Name(from)); }
                if (why.Length == 0)
                {
                    if (spare.Length == 0) { back(m); continue; }
                    ring.Add(m);
                    if (string.Equals(from, spare, StringComparison.OrdinalIgnoreCase)) { foreach (Move d in ring) back(d); ring.Clear(); spare = ""; }
                    continue;
                }
                res.Notes.Add(why);
                if (kind == 0) res.WaitNotes.Add(why);
                if (spare.Length == 0)
                {
                    res.NotBack++;
                    if (kind == Gone && ForGood(steps[s])) { never.Add(s); res.Gone.Add(Paths.Name(from)); }
                    else left.Add(s);
                    continue;
                }

                // the ring cannot be closed: what this undo did inside it is put back, newest first
                for (int k = ring.Count - 1; k >= 0; k--)
                {
                    string w;
                    bool t;
                    if (!Native.Rename(ring[k].To, ring[k].From, out w, out t))
                    {
                        string said = Lang.F("'{0}' could not be put back: it is now called '{1}'", Paths.Name(ring[k].From), Paths.Name(ring[k].To));
                        res.Notes.Add(said);
                        res.WaitNotes.Add(said);
                    }
                }
                int close = s;
                while (close > 0 && !string.Equals(steps[close].To, spare, StringComparison.OrdinalIgnoreCase)) close--;
                for (int k = close; k <= ringFirst; k++) { left.Add(k); if (!IsSpare(steps[k].To)) res.NotBack++; }
                ring.Clear();
                spare = "";
                s = close;
            }
            foreach (Move d in ring) back(d);      // a record that ends before its ring closes: what went back stays back
            // A step that can never go back is given up, so the record can end and UNDO reaches the run before it.
            // But only once everything else is back: while another step is still waiting (a name that is taken, a file
            // that is open), nothing is given up, because that step may be what hides this one (a folder not yet back).
            if (left.Count > 0) foreach (int g in never) left.Add(g);
            res.Waiting = left.Count(i => !again.Contains(i) && !never.Contains(i) && !IsSpare(steps[i].To));
            // a file saved again since keeps its step, without the id: it was said, so the next UNDO renames it
            res.Left = left.Select(i => again.Contains(i) ? new Step { From = steps[i].From, To = steps[i].To, Id = "" } : steps[i]).ToList();
            return res;
        }
    }

    // ------------------------------------------------------------------------------------------------ the undo log

    // Every rename is written down the moment it happens (so even a crash leaves a true record), one file per run,
    // in <data>\undo. Plain text: "renamer undo 2", the time, then three lines per rename (from, to, id). A step is
    // written in one go; a step cut by a crash (fewer lines, or a cut id) is ignored. "renamer undo 1" (two lines per
    // rename, no id) is still read. A path holding a lone half of a UTF-16 pair (NTFS allows it, UTF-8 cannot carry
    // it) is written as "#16:" + the hex of its UTF-16 units.
    public sealed class UndoLog : IDisposable
    {
        const string Header1 = "renamer undo 1", Header = "renamer undo 2", Wide = "#16:", Stamp = "yyyy-MM-dd HH:mm:ss";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        readonly FileStream fs;
        readonly DateTime started;
        List<Step> steps = new List<Step>();            // what is in the record
        bool broken, rewrite;
        int written;
        public readonly string File;
        internal int BreakAfter = -1;                   // tests: the record "fails" after this many steps, as on a full disk

        public static string Dir { get { return Path.Combine(AppPaths.Data, "undo"); } }

        UndoLog(string file)
        {
            File = file;
            started = DateTime.Now;
            fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1);
            Put(Header + "\r\n" + started.ToString(Stamp, CultureInfo.InvariantCulture) + "\r\n");
        }

        public static UndoLog Start()
        {
            Directory.CreateDirectory(Dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string file = Path.Combine(Dir, stamp + ".txt");
            for (int n = 2; System.IO.File.Exists(file) || System.IO.File.Exists(file + ".undone"); n++) file = Path.Combine(Dir, stamp + "-" + n + ".txt");
            return new UndoLog(file);
        }

        void Put(string text)
        {
            byte[] b = Utf8.GetBytes(text);
            fs.Write(b, 0, b.Length);
            fs.Flush();
        }

        static bool Lone(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
                if (char.IsSurrogate(s[i])) return true;
            }
            return false;
        }

        static string Line(string path)
        {
            if (!Lone(path)) return path;
            var b = new StringBuilder(Wide);
            foreach (char c in path) b.Append(((int)c).ToString("X4"));
            return b.ToString();
        }

        // null = a line that cannot be read back
        static string Unline(string line)
        {
            if (!line.StartsWith(Wide, StringComparison.Ordinal)) return line;
            string hex = line.Substring(Wide.Length);
            if (hex.Length % 4 != 0) return null;
            var b = new StringBuilder(hex.Length / 4);
            for (int i = 0; i < hex.Length; i += 4)
            {
                int v;
                if (!int.TryParse(hex.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
                b.Append((char)v);
            }
            return b.ToString();
        }

        static bool IsId(string id) { return id.Length == 24 && id.All(Uri.IsHexDigit); }

        static string Text(List<Step> list, DateTime when)
        {
            var b = new StringBuilder();
            b.Append(Header).Append("\r\n").Append(when.ToString(Stamp, CultureInfo.InvariantCulture)).Append("\r\n");
            foreach (Step st in list) b.Append(Line(st.From)).Append("\r\n").Append(Line(st.To)).Append("\r\n").Append(st.Id ?? "").Append("\r\n");
            return b.ToString();
        }

        // one rename, written down in one go. Throws when it cannot be written; after that the record takes nothing more.
        public void Add(string from, string to, string id = "")
        {
            if (broken) throw new IOException(Lang.T("the undo list stopped earlier"));
            try
            {
                if (BreakAfter >= 0 && written >= BreakAfter) throw new IOException(Lang.T("there is not enough space on the drive"));
                Put(Line(from) + "\r\n" + Line(to) + "\r\n" + (id ?? "") + "\r\n");
                steps.Add(new Step { From = from, To = to, Id = id ?? "" });
                written++;
            }
            catch { broken = true; throw; }
        }

        // the renames that really stayed, after the record stopped: written again when it is closed (if it can be)
        public void Replace(List<Step> stayed)
        {
            steps = new List<Step>(stayed);
            rewrite = true;
        }

        // a run whose renames cancel out (nothing, or a ring put back) leaves no file
        public void Dispose()
        {
            try { fs.Dispose(); } catch { }
            try
            {
                List<Step> net = Net(steps);
                if (rewrite) Write(File, net, started);
                else if (net.Count == 0) System.IO.File.Delete(File);
            }
            catch { }
            if (System.IO.File.Exists(File)) Prune();
        }

        // a record replaced by these steps (no steps: no file). A new file is written beside it, then put in its place.
        public static void Write(string file, List<Step> list, DateTime when)
        {
            if (list.Count == 0) { System.IO.File.Delete(file); return; }
            string tmp = file + ".new";
            System.IO.File.WriteAllText(tmp, Text(list, when), Utf8);
            System.IO.File.Move(tmp, file, true);
        }

        // Steps that cancel out are dropped: a step followed by its exact reverse is no rename at all.
        public static List<Step> Net(List<Step> list)
        {
            var stack = new List<Step>();
            foreach (Step s in list)
            {
                if (stack.Count > 0)
                {
                    Step t = stack[stack.Count - 1];
                    if (string.Equals(t.From, s.To, StringComparison.Ordinal) && string.Equals(t.To, s.From, StringComparison.Ordinal)) { stack.RemoveAt(stack.Count - 1); continue; }
                }
                stack.Add(s);
            }
            return stack;
        }

        public static List<Step> Read(string file, out DateTime when)
        {
            var list = new List<Step>();
            when = DateTime.MinValue;
            string[] lines = System.IO.File.ReadAllLines(file, Encoding.UTF8);
            if (lines.Length < 2) return list;
            int per = lines[0] == Header ? 3 : lines[0] == Header1 ? 2 : 0;
            if (per == 0) return list;
            DateTime.TryParseExact(lines[1], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
            for (int i = 2; i + per - 1 < lines.Length; i += per)
            {
                string from = Unline(lines[i]), to = Unline(lines[i + 1]), id = per == 3 ? lines[i + 2] : "";
                if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) continue;
                if (id.Length > 0 && !IsId(id)) continue;          // cut in mid-write
                list.Add(new Step { From = from, To = to, Id = id });
            }
            return Net(list);
        }

        // the newest run that was not undone and still holds a rename ("" = none)
        public static string Latest()
        {
            try
            {
                if (!Directory.Exists(Dir)) return "";
                foreach (string f in Directory.GetFiles(Dir).Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                                              .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal))
                {
                    try { DateTime w; if (Read(f, out w).Count > 0) return f; }
                    catch { return f; }         // cannot be read: offered, so the window says why
                }
                return "";
            }
            catch { return ""; }
        }

        public static void MarkUndone(string file)
        {
            try { System.IO.File.Move(file, file + ".undone", true); } catch { }
        }

        // after an undo: a record whose every step went back is marked undone; otherwise it keeps only the steps that
        // did not go back, so UNDO offers them again. false = the record could not be changed.
        public static bool Settle(string file, UndoResult res, DateTime when)
        {
            if (res.Left.Count == 0) { MarkUndone(file); return true; }
            try { Write(file, res.Left, when); return true; }
            catch { return false; }
        }

        // Tidying: only undo lists that were UNDONE, and only the oldest beyond 60 of them. A list that can still be
        // undone is never thrown away, however old (rule 4: undo works after closing the window).
        internal static void Prune()
        {
            try
            {
                foreach (string old in Directory.GetFiles(Dir).Where(f => f.EndsWith(".undone", StringComparison.OrdinalIgnoreCase))
                                                 .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(60))
                    System.IO.File.Delete(old);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------------------------------------ reading things

    public static class Reader
    {
        static readonly HashSet<string> Pic = Set("jpg jpeg jpe png gif webp bmp tif tiff heic heif avif ico svg psd raw dng cr2 nef arw"),
            Vid = Set("mp4 mkv mov avi webm wmv m4v flv mpg mpeg ts m2ts 3gp"),
            Snd = Set("mp3 wav flac m4a aac ogg opus wma aiff aif mid midi"),
            Doc = Set("txt pdf doc docx odt rtf md xls xlsx ods csv ppt pptx odp epub json xml html htm srt ass vtt log ini"),
            Arc = Set("zip 7z rar tar gz tgz bz2 xz iso cab");

        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }

        public static string Tag(string name, bool folder)
        {
            if (folder) return "FOLDER";
            string stem, ext;
            Namer.Split(name, false, out stem, out ext);
            ext = ext.TrimStart('.');
            return Pic.Contains(ext) ? "PIC" : Vid.Contains(ext) ? "VIDEO" : Snd.Contains(ext) ? "SOUND" : Doc.Contains(ext) ? "DOC" : Arc.Contains(ext) ? "ARCHIVE" : "FILE";
        }

        // a line for something that is on the disk; null = it is not there (or cannot be renamed: a drive)
        public static Item Read(string path)
        {
            string full = Paths.Clean(path);
            if (full.Length == 0 || !Native.Exists(full)) return null;
            var it = new Item { Full = full, IsFolder = Native.IsFolder(full) };
            try
            {
                FileSystemInfo info = it.IsFolder ? (FileSystemInfo)new DirectoryInfo(Native.Long(full)) : new FileInfo(Native.Long(full));
                it.Changed = info.LastWriteTime;
                it.Made = info.CreationTime;
                if (!it.IsFolder) it.Size = ((FileInfo)info).Length;
            }
            catch { it.Changed = it.Made = DateTime.Now; }
            return it;
        }

        // stored online only (OneDrive and the like: RECALL_ON_DATA_ACCESS 0x400000, or OFFLINE 0x1000): reading its
        // content would download it, so it is never read
        public static bool OnlineOnly(string path)
        {
            try { return ((int)System.IO.File.GetAttributes(Native.Long(path)) & (0x400000 | 0x1000)) != 0; }
            catch { return false; }
        }

        // the files right inside a folder (not deeper), in the order Explorer shows them
        public static List<string> FilesIn(string folder)
        {
            var list = new List<string>();
            try
            {
                foreach (string f in Directory.EnumerateFiles(Native.Long(folder)))
                {
                    try { if ((System.IO.File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) continue; } catch { }
                    list.Add(Paths.Join(folder, Paths.Name(f)));
                }
            }
            catch { }
            list.Sort((a, b) => Native.StrCmpLogicalW(Paths.Name(a), Paths.Name(b)));
            return list;
        }

        // the date a photo was taken, as its camera wrote it (null = none inside)
        public static DateTime? Taken(string path)
        {
            try
            {
                if (Tag(Paths.Name(path), false) != "PIC") return null;
                if (OnlineOnly(path)) return null;
                using (var fs = new FileStream(Native.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(fs, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation | System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile, System.Windows.Media.Imaging.BitmapCacheOption.None);
                    var meta = dec.Frames[0].Metadata as System.Windows.Media.Imaging.BitmapMetadata;
                    if (meta == null) return null;
                    DateTime d;
                    try
                    {
                        // the date as it is stored (no detour through the way this PC writes dates)
                        object q = meta.GetQuery("System.Photo.DateTaken");
                        if (q is System.Runtime.InteropServices.ComTypes.FILETIME)
                        {
                            var ft = (System.Runtime.InteropServices.ComTypes.FILETIME)q;
                            d = DateTime.FromFileTime(((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime);
                            if (d.Year > 1900) return d;
                        }
                    }
                    catch { }
                    string s = meta.DateTaken;
                    if (!string.IsNullOrEmpty(s) && DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out d) && d.Year > 1900) return d;
                    return null;
                }
            }
            catch { return null; }
        }
    }
}
