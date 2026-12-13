using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Finder
{
    public enum SortBy { Best, Name, Folder, Size, Changed }

    // What was typed, taken apart, plus the three filters.
    //   words            every one must be in the name, any order, upper/lower case does not matter.
    //                    They are told apart by spaces, commas or semicolons:  discord, .exe  =  discord .exe
    //   "two words"      one piece, the space (or comma) included
    //   b*ch?.png        a word with * or ? is matched against the whole name
    //   .mp4  *.mp4      the ending. ".*exe" (how some write "ends with exe") is read as "*exe".
    //                    Several endings are either / or:  .jpg .png beach  =  beach pictures of both kinds
    //   photos\2024      a word with a \ is looked for in the whole path
    public sealed class Query
    {
        public string[] Words = new string[0], Patterns = new string[0], Endings = new string[0], PathWords = new string[0];
        // the other written form of each word and ending (an accented letter as one letter, or as e + accent, as names from a Mac often
        // are), null when there is none: a name matches either form; the names are not stored twice
        public string[] WordsAlt = new string[0], EndingsAlt = new string[0];
        public bool KindOn;
        public Kind Kind;
        public int SizeFilter, ChangedFilter;
        public long MinSize;
        public uint Since;

        // the menus' words, by number: the number is what settings.json keeps and the code compares; shown through Lang.T
        public static readonly string[] SizeWords = { Lang.K("any size"), Lang.K("over 1 MB"), Lang.K("over 100 MB"), Lang.K("over 1 GB") };
        public static readonly string[] ChangedWords = { Lang.K("any time"), Lang.K("today"), Lang.K("this week"), Lang.K("this month"), Lang.K("this year") };

        public bool HasText { get { return Words.Length + Patterns.Length + Endings.Length + PathWords.Length > 0; } }
        public bool HasFilter { get { return KindOn || SizeFilter > 0 || ChangedFilter > 0; } }
        public bool Nothing { get { return !HasText && !HasFilter; } }

        // the other Unicode form (composed <-> decomposed) of a word, or null when both are the same
        static string OtherForm(string w)
        {
            try
            {
                string c = w.Normalize(System.Text.NormalizationForm.FormC), d = w.Normalize(System.Text.NormalizationForm.FormD);
                string other = string.Equals(w, c, StringComparison.Ordinal) ? d : c;
                return string.Equals(other, w, StringComparison.Ordinal) ? null : other;
            }
            catch { return null; }
        }

        public static Query Parse(string text, int kind = 0, int size = 0, int changed = 0, DateTime? now = null)
        {
            var q = new Query();
            var words = new List<string>();
            var patterns = new List<string>();
            var endings = new List<string>();
            var paths = new List<string>();
            Action<string, bool> add = (w, quoted) =>
            {
                if (w.Length == 0) return;
                if (!quoted && w.IndexOf('\\') < 0 && w.IndexOf('/') < 0)
                {
                    if (w.Length > 2 && w.StartsWith(".*", StringComparison.Ordinal)) w = w.Substring(1);        // .*exe -> *exe
                    // "*.exe", "*exe": nothing but "ends with": an ending like ".exe"
                    if (w.Length > 1 && w[0] == '*' && w.IndexOf('*', 1) < 0 && w.IndexOf('?') < 0) { endings.Add(w.Substring(1)); return; }
                }
                if (w.IndexOf('\\') >= 0 || w.IndexOf('/') >= 0) paths.Add(w.Replace('/', '\\'));
                else if (!quoted && (w.IndexOf('*') >= 0 || w.IndexOf('?') >= 0)) patterns.Add(w);
                else if (!quoted && w.Length > 1 && w[0] == '.') endings.Add(w);
                else words.Add(w);
            };
            text = text ?? "";
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || c == ',' || c == ';') { i++; continue; }
                if (c == '"')
                {
                    int end = text.IndexOf('"', i + 1);
                    string piece = end < 0 ? text.Substring(i + 1) : text.Substring(i + 1, end - i - 1);
                    i = end < 0 ? text.Length : end + 1;
                    add(piece, true);
                    continue;
                }
                int s = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '"' && text[i] != ',' && text[i] != ';') i++;
                add(text.Substring(s, i - s), false);
            }
            q.Words = words.ToArray();
            q.Patterns = patterns.ToArray();
            q.Endings = endings.ToArray();
            q.WordsAlt = q.Words.Select(OtherForm).ToArray();
            q.EndingsAlt = q.Endings.Select(OtherForm).ToArray();
            q.PathWords = paths.ToArray();

            q.KindOn = kind > 0 && kind <= 7;
            q.Kind = q.KindOn ? (Kind)kind : Kind.Other;
            q.SizeFilter = size >= 0 && size <= 3 ? size : 0;
            q.MinSize = q.SizeFilter == 1 ? 1L << 20 : q.SizeFilter == 2 ? 100L << 20 : q.SizeFilter == 3 ? 1L << 30 : 0;
            q.ChangedFilter = changed >= 0 && changed <= 4 ? changed : 0;
            DateTime n = now ?? DateTime.Now;
            DateTime since = q.ChangedFilter == 1 ? n.Date : q.ChangedFilter == 2 ? n.AddDays(-7) : q.ChangedFilter == 3 ? n.AddDays(-31) : q.ChangedFilter == 4 ? n.AddDays(-365) : DateTime.MinValue;
            q.Since = q.ChangedFilter > 0 ? Math.Max(1u, Store.Secs(since.ToUniversalTime())) : 0;
            return q;
        }
    }

    public sealed class Result
    {
        public int[] Ids = new int[0];
        public int[] Parts = new int[0];   // which store each one is in (the place may be several drives)
        public int Total;               // how many match (only the first Max are kept)
        public int WithoutFilters = -1; // with filters on and little found: how many the same words find without them
        public int Looked;              // how many things were looked at
        public double Ms;
        public bool Cancelled;
        public SortBy By;
        public bool Down;
    }

    public static class Search
    {
        public const int Max = 5000;

        struct Match { public ulong Key; public int Id; public int Part; }

        // 0 the name is the word (with or without its ending), 1 the name begins with it, 2 a word of the name begins
        // with it, 3 anywhere
        public static int TierAt(ReadOnlySpan<char> name, int at, int len)
        {
            if (at == 0)
            {
                if (len == name.Length) return 0;
                if (name[len] == '.' && name.Slice(len + 1).IndexOf('.') < 0) return 0;
                return 1;
            }
            char before = name[at - 1];
            if (!char.IsLetterOrDigit(before)) return 2;
            if (char.IsLower(before) && char.IsUpper(name[at])) return 2;         // "myBeach": a new word starts at the capital
            return 3;
        }

        sealed class Cmp : IComparer<Match>
        {
            public IList<Store> S;
            public SortBy By;
            public bool Down;
            public ConcurrentDictionary<long, string> Folders;

            public int Compare(Match a, Match b)
            {
                int c = Raw(a, b);
                return Down ? -c : c;
            }

            int Raw(Match a, Match b)
            {
                if (By == SortBy.Folder)
                {
                    int pa = S[a.Part].Parent(a.Id), pb = S[b.Part].Parent(b.Id);
                    if (pa != pb || a.Part != b.Part)
                    {
                        int f = string.Compare(FolderOf(a.Part, pa), FolderOf(b.Part, pb), StringComparison.OrdinalIgnoreCase);
                        if (f != 0) return f;
                    }
                }
                else if (a.Key != b.Key) return a.Key < b.Key ? -1 : 1;
                int n = S[a.Part].Name(a.Id).CompareTo(S[b.Part].Name(b.Id), StringComparison.OrdinalIgnoreCase);
                if (n != 0) return n;
                if (a.Part != b.Part) return a.Part.CompareTo(b.Part);
                return a.Id.CompareTo(b.Id);
            }

            string FolderOf(int part, int parent)
            {
                if (parent < 0) return "";
                Store s = S[part];
                return Folders.GetOrAdd(((long)part << 32) | (uint)parent, k => s.FullPath((int)(k & 0xFFFFFFFF)));
            }
        }

        static ulong NameKey(ReadOnlySpan<char> name)
        {
            ulong k = 0;
            for (int i = 0; i < 4; i++) k = (k << 16) | (i < name.Length ? char.ToUpperInvariant(name[i]) : 0u);
            return k;
        }

        // Every thing of the store that matches, the first `max` in order. A newer search cancels this one through ct.
        public static Result Run(Store s, Query q, SortBy by, bool down, CancellationToken ct, int max = Max)
        {
            return Run(new[] { s }, q, by, down, ct, max);
        }

        // several stores (one per drive) searched together as one
        public static Result Run(IList<Store> stores, Query q, SortBy by, bool down, CancellationToken ct, int max = Max)
        {
            var clock = Stopwatch.StartNew();
            var res = new Result { By = by, Down = down };
            int[] counts = stores.Select(x => x.Count).ToArray();
            long all = counts.Sum(c => (long)c);
            res.Looked = (int)Math.Min(int.MaxValue, all);
            if (q.Nothing || all == 0) { res.Ms = clock.Elapsed.TotalMilliseconds; return res; }
            // nothing typed but a filter (or only an ending / a pattern): the biggest first with a size filter, else the newest
            if (by == SortBy.Best && q.Words.Length == 0) { if (q.SizeFilter > 0) { by = SortBy.Size; down = true; } else { by = SortBy.Changed; down = true; } }

            // pieces of about the same size over all the stores
            long piece = Math.Max(8192, all / (Environment.ProcessorCount * 4));
            var segs = new List<int[]>();               // part, from, to
            for (int p = 0; p < counts.Length; p++)
                for (long f = 0; f < counts[p]; f += piece) segs.Add(new[] { p, (int)f, (int)Math.Min(counts[p], f + piece) });
            int ranges = segs.Count;
            var lists = new List<Match>[ranges];
            int[] totals = new int[ranges];
            var cmp = new Cmp { S = stores, By = by, Down = down, Folders = new ConcurrentDictionary<long, string>() };
            try
            {
                Parallel.For(0, ranges, new ParallelOptions { CancellationToken = ct }, r =>
                {
                    int[] seg = segs[r];
                    var list = new List<Match>();
                    totals[r] = Scan(stores[seg[0]], seg[0], q, by, seg[1], seg[2], list, ct);
                    if (ct.IsCancellationRequested) return;
                    list.Sort(cmp);
                    if (list.Count > max) list.RemoveRange(max, list.Count - max);
                    lists[r] = list;
                });
            }
            catch (OperationCanceledException) { res.Cancelled = true; }
            catch (AggregateException ex) when (ex.InnerException is OperationCanceledException) { res.Cancelled = true; }
            if (res.Cancelled || ct.IsCancellationRequested) { res.Cancelled = true; res.Ms = clock.Elapsed.TotalMilliseconds; return res; }

            // the ranges are each in order: take the first `max` of all of them together
            var pq = new PriorityQueue<int, Match>(cmp);
            int[] head = new int[ranges];
            for (int r = 0; r < ranges; r++) { res.Total += totals[r]; if (lists[r] != null && lists[r].Count > 0) pq.Enqueue(r, lists[r][0]); }
            var ids = new List<int>(Math.Min(max, res.Total));
            var parts = new List<int>(Math.Min(max, res.Total));
            while (ids.Count < max && pq.Count > 0)
            {
                int r;
                Match m;
                pq.TryDequeue(out r, out m);
                ids.Add(m.Id);
                parts.Add(m.Part);
                if (++head[r] < lists[r].Count) pq.Enqueue(r, lists[r][head[r]]);
            }
            res.Ids = ids.ToArray();
            res.Parts = parts.ToArray();
            res.By = by;
            res.Down = down;
            res.Ms = clock.Elapsed.TotalMilliseconds;
            return res;
        }

        [ThreadStatic] static char[] pathBuf;

        // does one thing fit what was typed and the filters (the root of a store never does); tier = how well the words match
        static bool Fits(Store s, Store.Chunk ch, int j, int id, Query q, out int tier)
        {
            const StringComparison IC = StringComparison.OrdinalIgnoreCase;
            tier = 0;
            byte f = ch.Flags[j];
            if ((f & (Store.FRoot | Store.FDeleted)) != 0) return false;
            if (q.KindOn && (Kind)((f >> 4) & 7) != q.Kind) return false;
            if (q.MinSize > 0 && ch.Size[j] < q.MinSize) return false;
            if (q.Since > 0 && ch.Time[j] < q.Since) return false;
            string[] words = q.Words, patterns = q.Patterns, endings = q.Endings, paths = q.PathWords;
            ReadOnlySpan<char> name = s.Name(ch, j);
            bool ok = true;
            if (endings.Length > 0)
            {
                ok = false;                                 // several endings: any one of them
                for (int k = 0; k < endings.Length && !ok; k++) ok = name.EndsWith(endings[k], IC) || q.EndingsAlt[k] != null && name.EndsWith(q.EndingsAlt[k], IC);
            }
            for (int k = 0; k < words.Length && ok; k++)
            {
                int at = name.IndexOf(words[k], IC), len = words[k].Length;
                if (at < 0 && q.WordsAlt[k] != null) { at = name.IndexOf(q.WordsAlt[k], IC); len = q.WordsAlt[k].Length; }
                if (at < 0) ok = false;
                else tier += TierAt(name, at, len);
            }
            for (int k = 0; k < patterns.Length && ok; k++) ok = FileSystemName.MatchesSimpleExpression(patterns[k], name, true);
            if (ok && paths.Length > 0)
            {
                int len = s.WritePath(id, ref pathBuf);
                ReadOnlySpan<char> full = new ReadOnlySpan<char>(pathBuf, 0, len);
                for (int k = 0; k < paths.Length && ok; k++)
                    ok = paths[k].IndexOfAny(Wild) >= 0 ? Glob(full, paths[k]) : full.IndexOf(paths[k], IC) >= 0;
            }
            return ok;
        }

        static readonly char[] Wild = { '*', '?' };

        // a path word with * or ? ("photos\*.jpg") is a pattern for the END of the whole path (anything may come before):
        // * = any letters, ? = one letter, upper/lower case does not matter, the \ is a plain letter (not an escape)
        public static bool Glob(ReadOnlySpan<char> text, string pattern)
        {
            int t = 0, p = 0, starP = -1, starT = 0;
            // anything may come before the pattern: as if it began with a *
            starP = 0; starT = 0;
            p = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { t++; p++; }
                else if (p < pattern.Length && pattern[p] == '*') { starP = ++p; starT = t; }
                else if (starP >= 0) { p = starP; t = ++starT; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        // every FILE of a store that fits (no cap, any order): what the duplicates view starts from. Folders, links and
        // empty files never count.
        public static void EachFile(Store s, Query q, CancellationToken ct, Action<int> found)
        {
            int count = s.Count;
            for (int id = 0; id < count; id++)
            {
                if ((id & 4095) == 0 && ct.IsCancellationRequested) return;
                Store.Chunk ch = s.Chunks[id >> Store.ChunkBits];
                int j = id & Store.ChunkMask;
                if ((ch.Flags[j] & (Store.FFolder | Store.FLink | Store.FRoot)) != 0 || ch.Size[j] <= 0) continue;
                int tier;
                if (Fits(s, ch, j, id, q, out tier)) found(id);
            }
        }

        static int Scan(Store s, int part, Query q, SortBy by, int from, int to, List<Match> list, CancellationToken ct)
        {
            int found = 0;
            for (int id = from; id < to; id++)
            {
                if ((id & 4095) == 0 && ct.IsCancellationRequested) return found;
                Store.Chunk ch = s.Chunks[id >> Store.ChunkBits];
                int j = id & Store.ChunkMask;
                int tier;
                if (!Fits(s, ch, j, id, q, out tier)) continue;
                ReadOnlySpan<char> name = s.Name(ch, j);
                found++;
                ulong key;
                switch (by)
                {
                    case SortBy.Name: key = NameKey(name); break;
                    case SortBy.Size: key = (ulong)Math.Max(0, ch.Size[j]); break;
                    case SortBy.Changed: key = ch.Time[j]; break;
                    case SortBy.Folder: key = 0; break;
                    default: key = ((ulong)Math.Min(tier, 1000) << 20) | (uint)Math.Min(name.Length, 0xFFFFF); break;
                }
                list.Add(new Match { Key = key, Id = id, Part = part });
            }
            return found;
        }

        // The parts of a name that matched what was typed, as (start, length), in order, not overlapping: shown brighter.
        public static List<KeyValuePair<int, int>> Marks(string name, Query q)
        {
            var spans = new List<KeyValuePair<int, int>>();
            if (q == null || string.IsNullOrEmpty(name)) return spans;
            foreach (string w in q.Words)
            {
                int at = name.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) spans.Add(new KeyValuePair<int, int>(at, w.Length));
            }
            foreach (string e in q.Endings)
                if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) spans.Add(new KeyValuePair<int, int>(name.Length - e.Length, e.Length));
            spans.Sort((a, b) => a.Key.CompareTo(b.Key));
            var merged = new List<KeyValuePair<int, int>>();
            foreach (var sp in spans)
            {
                if (merged.Count > 0)
                {
                    var last = merged[merged.Count - 1];
                    int lastEnd = last.Key + last.Value;
                    if (sp.Key <= lastEnd)
                    {
                        merged[merged.Count - 1] = new KeyValuePair<int, int>(last.Key, Math.Max(lastEnd, sp.Key + sp.Value) - last.Key);
                        continue;
                    }
                }
                merged.Add(sp);
            }
            return merged;
        }
    }
}
