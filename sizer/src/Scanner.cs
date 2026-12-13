using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Threading;

namespace Sizer
{
    // What a folder looks like, judged from its name and from what sits next to it. Temp..Bin "can go".
    public enum Kind : byte { None, Temp, Cache, Build, Env, Logs, Backup, Bin, Link, Denied }

    public static class Kinds
    {
        public static bool CanGo(Kind k) { return k >= Kind.Temp && k <= Kind.Bin; }

        // the label shown for a guess (the names on disk it matches are in Rules, and are never translated)
        public static string Tag(Kind k)
        {
            switch (k)
            {
                case Kind.Temp: return Lang.T("temp");
                case Kind.Cache: return Lang.T("cache");
                case Kind.Build: return Lang.T("build");
                case Kind.Env: return Lang.T("python packages");
                case Kind.Logs: return Lang.T("logs");
                case Kind.Backup: return Lang.T("backup");
                case Kind.Bin: return Lang.T("bin");
                case Kind.Link: return Lang.T("link");
                case Kind.Denied: return Lang.T("locked");
                default: return "";
            }
        }

        public static string Note(Kind k)
        {
            switch (k)
            {
                case Kind.Temp: return Lang.T("temporary files");
                case Kind.Cache: return Lang.T("a cache: it rebuilds by itself");
                case Kind.Build: return Lang.T("build output: the next build remakes it");
                case Kind.Env: return Lang.T("reinstall them to get them back");
                case Kind.Logs: return Lang.T("logs and crash dumps");
                case Kind.Backup: return Lang.T("a backup: better kept on another drive");
                case Kind.Bin: return Lang.T("Recycle Bin: empty it from Explorer");
                case Kind.Link: return Lang.T("a link to another place, not followed");
                case Kind.Denied: return Lang.T("Windows does not let this be read");
                default: return "";
            }
        }
    }

    public sealed class Node
    {
        public string Name;
        public Node Parent;
        public Node[] Children;          // sub-folders, biggest first once the scan is done; null when there are none
        public long OwnSize, TotalSize;  // files directly inside / everything below
        public long OwnFiles, TotalFiles, TotalDirs;
        public long GoSize;              // how much of it sits in folders that look like they can go
        public long Newest;              // newest file below, as UTC ticks
        public long Live;                // grows during the scan (only on the root and its direct children)
        public Kind Kind;
        public bool HasRepo;             // git work somewhere inside
        public bool Unsure;              // flagged by its name, but it holds a few huge files: maybe not junk at all
        public int LongestName;          // the longest file name directly inside (for "too long for the Recycle Bin")
        public ulong NameSum;            // a sum over (name, length) of the files directly inside: which files they were
        public long OwnCloud, TotalCloud; // bytes only in the cloud (online-only files): 0 of it is on this PC
        internal Node Top;

        // marked red ("look first"): flagged, but maybe real work. Never counted in what "could go".
        public bool Red { get { return Unsure || (HasRepo && Kind != Kind.Bin); } }

        public string FullPath()
        {
            if (Parent == null) return Name;
            string p = Parent.FullPath();
            return p.EndsWith("\\", StringComparison.Ordinal) ? p + Name : p + "\\" + Name;
        }
    }

    public sealed class BigFile { public string Path; public long Size; public DateTime Time; }
    public sealed class TypeStat { public string Ext; public long Count, Size; }

    public sealed class ScanOptions
    {
        public int Threads;                     // 0 = pick automatically
        public long UnsureBytes = 1L << 30;     // a flagged folder this big...
        public int UnsureFiles = 5;             // ...with fewer files than this is marked unsure
        public long MinFinding = 50L << 20;     // smaller flagged folders are not listed
        public int TopFiles = 300;
    }

    // numbers, sizes and times the way the current language writes them (Lang): 1,234.5 GB / 1 234,5 Go
    public static class Fmt
    {
        // between a number and its unit: in French a no-break space, so "Go" never starts a line on its own
        static string Gap { get { return Lang.IsEnglish ? " " : "\u00A0"; } }

        public static string Size(long bytes)
        {
            string[] unit = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
            if (i == 0) return Lang.Count((long)v) + Gap + Lang.Unit("B");
            return Lang.Num(v, v >= 100 ? 0 : v >= 10 ? 1 : 2) + Gap + Lang.Unit(unit[i]);
        }

        public static string N(long n) { return Lang.Count(n); }

        // "1 file", "2 files" (one or many by the language's own rule)
        public static string Files(long n) { return Lang.N(n, "{0} file", "{0} files", N(n)); }
        public static string Folders(long n) { return Lang.N(n, "{0} folder", "{0} folders", N(n)); }
        public static string Lines(long n) { return Lang.N(n, "{0} line", "{0} lines", N(n)); }

        // a percent with one decimal: 42.0% / 42,0 %
        public static string Pct(double v) { return Lang.Pct(Lang.Num(v, 1)); }

        public static string Span(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) return "--";
            TimeSpan t = TimeSpan.FromSeconds(seconds);
            if (t.TotalMinutes >= 1) return Lang.F("{0}m {1}s", (int)t.TotalMinutes, t.Seconds.ToString("00", CultureInfo.InvariantCulture));
            return Lang.F("{0}s", Lang.Num(t.TotalSeconds, 1));
        }

        public static string Age(long utcTicks)
        {
            if (utcTicks <= 0) return "";
            double days = (DateTime.UtcNow - new DateTime(utcTicks, DateTimeKind.Utc)).TotalDays;
            if (days < 1) return Lang.T("today");
            if (days < 60) { long d = (int)days; return Lang.N(d, "{0} day ago", "{0} days ago", N(d)); }
            if (days < 730) { long m = (int)(days / 30.4); return Lang.N(m, "{0} month ago", "{0} months ago", N(m)); }
            long y = (int)(days / 365.25);
            return Lang.N(y, "{0} year ago", "{0} years ago", N(y));
        }
    }

    public sealed class Scanner
    {
        public Node Root;
        public long Files, Dirs, Bytes, Links, DeniedCount;
        public volatile bool Running, Cancelled, Done;
        public volatile string Current = "";
        public int Workers;
        public double Seconds;
        public string Error = "";
        public List<Node> Findings = new List<Node>();
        public List<BigFile> TopFiles = new List<BigFile>();
        public List<TypeStat> Types = new List<TypeStat>();
        public readonly ConcurrentQueue<string> Unreadable = new ConcurrentQueue<string>();
        public readonly long[] KindBytes = new long[10];

        readonly CancellationTokenSource cts = new CancellationTokenSource();
        ScanOptions opt = new ScanOptions();
        BlockingCollection<Work> work;
        int pending;

        struct Work { public Node N; public string Path; public bool Flagged; }
        struct SubDir { public string Name; public bool Link; }

        [Flags]
        enum Marks
        {
            None = 0, Rust = 1, Node = 2, Project = 4, DotNet = 8, Unreal = 16, Unity = 32, Godot = 64,
            UnityA = 128, UnityB = 256, UeA = 512, UeB = 1024
        }

        struct Rule { public Kind K; public Marks Need; }

        static readonly Dictionary<string, Rule> Rules = MakeRules();

        static Dictionary<string, Rule> MakeRules()
        {
            var r = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
            Action<Kind, Marks, string[]> add = (k, need, names) => { foreach (string n in names) r[n] = new Rule { K = k, Need = need }; };
            add(Kind.Bin, Marks.None, new[] { "$RECYCLE.BIN" });
            add(Kind.Temp, Marks.None, new[] { "temp", "tmp", ".tmp", "_tmp", ".temp", "_temp",
                "test_out", "test-out", "test_output", "test-output", "testresults", "test-results", "test_results" });
            add(Kind.Cache, Marks.None, new[] { "cache", ".cache", "caches", "_cache", "shadercache", "shader_cache", "gpucache", "code cache",
                "pip-cache", ".uv-cache", "deriveddatacache", "node_modules", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache",
                ".godot", ".import", ".vs", ".gradle" });
            add(Kind.Cache, Marks.Unity, new[] { "library" });
            add(Kind.Env, Marks.None, new[] { ".venv", "venv" });
            add(Kind.Build, Marks.None, new[] { ".pio" });
            add(Kind.Build, Marks.Rust, new[] { "target" });
            add(Kind.Build, Marks.Unreal, new[] { "intermediate" });
            add(Kind.Build, Marks.DotNet | Marks.Unity, new[] { "obj" });
            add(Kind.Build, Marks.Project, new[] { "build", "dist", "out" });
            add(Kind.Logs, Marks.None, new[] { "logs", "log", "crashes", "crashdumps", "crashreportclient" });
            add(Kind.Backup, Marks.None, new[] { "backup", "backups", "_backup", "old", "_old", "bak" });
            return r;
        }

        sealed class WorkerState
        {
            public long Own, Newest, Cloud;
            public long FileCount;
            public int Longest;
            public ulong Sum;
            public Marks M;
            public bool Repo;
            public string DirPath;
            public readonly List<SubDir> Subs = new List<SubDir>();
            public readonly Dictionary<string, long[]> Types = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, long[]>.AlternateLookup<ReadOnlySpan<char>> Lookup;
            public readonly PriorityQueue<BigFile, long> Top = new PriorityQueue<BigFile, long>();
            public long TopMin;
            public int TopMax;
            public FileSystemEnumerable<SubDir>.FindPredicate Include;
            public FileSystemEnumerable<SubDir>.FindTransform Transform;
        }

        public void Cancel()
        {
            Cancelled = true;
            cts.Cancel();
        }

        public static string NormRoot(string p)
        {
            string full = Path.GetFullPath(p.Trim().Trim('"'));
            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        public void Run(string rootPath, ScanOptions options)
        {
            opt = options ?? new ScanOptions();
            var sw = Stopwatch.StartNew();
            Running = true;
            try
            {
                string full = NormRoot(rootPath);
                if (!Directory.Exists(full)) { Error = Lang.F("not a folder: {0}", full); return; }
                if (new DirectoryInfo(full).LinkTarget != null) { Error = Lang.T("this folder is a link: Sizer does not follow links (scan the folder it points to)"); return; }
                Root = new Node { Name = full };
                bool slow = Native.HasSeekPenalty(full) != false;
                Workers = opt.Threads > 0 ? opt.Threads : slow ? 2 : Math.Min(12, Math.Max(4, Environment.ProcessorCount / 2));
                work = new BlockingCollection<Work>(new ConcurrentStack<Work>());
                pending = 1;
                work.Add(new Work { N = Root, Path = full });

                var states = new WorkerState[Workers];
                var threads = new Thread[Workers];
                for (int i = 0; i < Workers; i++)
                {
                    WorkerState ws = states[i] = MakeState();
                    threads[i] = new Thread(() => Worker(ws)) { IsBackground = true, Name = "sizer-" + i, Priority = ThreadPriority.BelowNormal };
                    threads[i].Start();
                }
                foreach (Thread t in threads) t.Join();
                if (cts.IsCancellationRequested) return;

                Aggregate(Root);
                Collect(Root);
                Findings.Sort((a, b) => b.TotalSize.CompareTo(a.TotalSize));
                foreach (Node f in Findings) if (!f.Red) KindBytes[(int)f.Kind] += f.TotalSize;
                Merge(states);
                Done = true;
            }
            catch (Exception ex) { Error = ex.Message; }
            finally
            {
                Seconds = sw.Elapsed.TotalSeconds;
                Running = false;
            }
        }

        WorkerState MakeState()
        {
            var ws = new WorkerState { TopMax = opt.TopFiles };
            ws.Lookup = ws.Types.GetAlternateLookup<ReadOnlySpan<char>>();
            // files are counted right here and never returned: no object is made for them
            ws.Include = (ref FileSystemEntry e) =>
            {
                if (e.IsDirectory) return true;
                long len = e.Length;
                ws.Sum += NameHash(e.FileName, len);              // which files, by name and length (for "for good": is it still what the scan saw?)
                ws.FileCount++;
                if (IsCloud(e.Attributes))
                {
                    // only in the cloud (OneDrive and the like): 0 on this PC. Never read: reading would download it.
                    ws.Cloud += len;
                    return false;
                }
                ws.Own += len;
                long when = e.LastWriteTimeUtc.UtcTicks;
                if (when > ws.Newest) ws.Newest = when;
                ReadOnlySpan<char> name = e.FileName;
                if (name.Length > ws.Longest) ws.Longest = name.Length;
                int dot = name.LastIndexOf('.');
                ReadOnlySpan<char> ext = dot > 0 && name.Length - dot <= 11 ? name.Slice(dot) : ReadOnlySpan<char>.Empty;
                long[] st;
                if (!ws.Lookup.TryGetValue(ext, out st)) { st = new long[2]; ws.Lookup[ext] = st; }
                st[0]++;
                st[1] += len;
                ws.M |= FileMarks(name, ref ws.Repo);
                if (len > ws.TopMin || ws.Top.Count < ws.TopMax)
                {
                    ws.Top.Enqueue(new BigFile { Path = ws.DirPath + "\\" + name.ToString(), Size = len, Time = new DateTime(Math.Max(0, when), DateTimeKind.Utc) }, len);
                    if (ws.Top.Count > ws.TopMax) ws.Top.Dequeue();
                    if (ws.Top.Count >= ws.TopMax) { BigFile least; long prio; ws.Top.TryPeek(out least, out prio); ws.TopMin = prio; }
                }
                return false;
            };
            ws.Transform = (ref FileSystemEntry e) =>
            {
                ReadOnlySpan<char> name = e.FileName;
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) ws.Repo = true;
                else if (name.Equals("Assets", StringComparison.OrdinalIgnoreCase)) ws.M |= Marks.UnityA;
                else if (name.Equals("ProjectSettings", StringComparison.OrdinalIgnoreCase)) ws.M |= Marks.UnityB;
                else if (name.Equals("Binaries", StringComparison.OrdinalIgnoreCase)) ws.M |= Marks.UeA;
                else if (name.Equals("Content", StringComparison.OrdinalIgnoreCase) || name.Equals("Source", StringComparison.OrdinalIgnoreCase)) ws.M |= Marks.UeB;
                return new SubDir { Name = name.ToString(), Link = (e.Attributes & FileAttributes.ReparsePoint) != 0 };
            };
            return ws;
        }

        // What kind of project lives here, from the file names next to its sub-folders.
        static Marks FileMarks(ReadOnlySpan<char> name, ref bool repo)
        {
            const StringComparison IC = StringComparison.OrdinalIgnoreCase;
            switch (name.Length)
            {
                case 4: if (name.Equals(".git", IC)) repo = true; break;                     // a git worktree marks itself with a FILE
                case 7: if (name.Equals("pom.xml", IC)) return Marks.Project; break;
                case 8: if (name.Equals("Makefile", IC) || name.Equals("setup.py", IC)) return Marks.Project; break;
                case 10: if (name.Equals("Cargo.toml", IC)) return Marks.Rust | Marks.Project; break;
                case 11: if (name.Equals("meson.build", IC)) return Marks.Project; break;
                case 12:
                    if (name.Equals("package.json", IC)) return Marks.Node | Marks.Project;
                    if (name.Equals("build.gradle", IC)) return Marks.Project;
                    break;
                case 13: if (name.Equals("project.godot", IC)) return Marks.Godot | Marks.Project; break;
                case 14: if (name.Equals("CMakeLists.txt", IC) || name.Equals("pyproject.toml", IC) || name.Equals("platformio.ini", IC)) return Marks.Project; break;
            }
            if (name.Length < 5) return Marks.None;
            char last = char.ToLowerInvariant(name[name.Length - 1]);
            if (last != 't' && last != 'j' && last != 'n') return Marks.None;       // quick way out for almost every file
            if (name.EndsWith(".uproject", IC) || name.EndsWith(".uplugin", IC)) return Marks.Unreal;
            if (name.EndsWith(".csproj", IC) || name.EndsWith(".vcxproj", IC) || name.EndsWith(".fsproj", IC) || name.EndsWith(".sln", IC)) return Marks.DotNet | Marks.Project;
            return Marks.None;
        }

        static Kind Classify(string name, Marks m)
        {
            Rule rule;
            if (Rules.TryGetValue(name, out rule)) return rule.Need == Marks.None || (m & rule.Need) != 0 ? rule.K : Kind.None;
            // "ksp backup", "saves-backup-2024", "old builds": the word says it
            if (HasWord(name, "backup") || HasWord(name, "backups") || HasWord(name, "bak") || HasWord(name, "old")) return Kind.Backup;
            return Kind.None;
        }

        // true when the name holds this word on its own (not inside a longer word)
        public static bool HasWord(string name, string word)
        {
            int i = 0;
            while ((i = name.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = i + word.Length;
                bool left = i == 0 || !char.IsLetterOrDigit(name[i - 1]);
                bool right = end == name.Length || !char.IsLetterOrDigit(name[end]);
                if (left && right) return true;
                i = end;
            }
            return false;
        }

        void Worker(WorkerState ws)
        {
            try
            {
                foreach (Work w in work.GetConsumingEnumerable(cts.Token))
                {
                    try { Process(w, ws); }
                    finally { if (Interlocked.Decrement(ref pending) == 0) work.CompleteAdding(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
        }

        static readonly EnumerationOptions ListAll = new EnumerationOptions
        {
            RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false
        };

        void Process(Work w, WorkerState ws)
        {
            Node n = w.N;
            ws.Own = 0; ws.FileCount = 0; ws.Newest = 0; ws.Longest = 0; ws.Sum = 0; ws.Cloud = 0; ws.M = Marks.None; ws.Repo = false; ws.DirPath = w.Path;
            ws.Subs.Clear();
            Current = w.Path;
            try
            {
                // by its exact name (\\?\ form): "foo " is read as itself, not as its neighbour "foo"
                var list = new FileSystemEnumerable<SubDir>(Exact(w.Path), ws.Transform, ListAll) { ShouldIncludePredicate = ws.Include };
                foreach (SubDir d in list) ws.Subs.Add(d);
            }
            catch (Exception)
            {
                n.Kind = Kind.Denied;
                Interlocked.Increment(ref DeniedCount);
                if (Unreadable.Count < 2000) Unreadable.Enqueue(w.Path);
            }

            n.OwnSize = ws.Own; n.OwnFiles = ws.FileCount; n.Newest = ws.Newest; n.HasRepo = ws.Repo; n.LongestName = ws.Longest; n.NameSum = ws.Sum; n.OwnCloud = ws.Cloud;
            Interlocked.Add(ref Bytes, ws.Own);
            Interlocked.Add(ref Files, ws.FileCount);
            Interlocked.Increment(ref Dirs);
            Interlocked.Add(ref (n.Top ?? Root).Live, ws.Own);

            if (ws.Subs.Count == 0) return;
            Marks m = ws.M;
            if ((m & Marks.UnityA) != 0 && (m & Marks.UnityB) != 0) m |= Marks.Unity;
            if ((m & Marks.UeA) != 0 && (m & Marks.UeB) != 0) m |= Marks.Unreal;

            var kids = new Node[ws.Subs.Count];
            for (int i = 0; i < kids.Length; i++)
            {
                SubDir s = ws.Subs[i];
                var c = new Node { Name = s.Name, Parent = n };
                c.Top = n == Root ? c : n.Top;
                kids[i] = c;
                if (s.Link) { c.Kind = Kind.Link; Interlocked.Increment(ref Links); continue; }
                Kind k = w.Flagged ? Kind.None : Classify(s.Name, m);
                c.Kind = k;
                Interlocked.Increment(ref pending);
                string path = w.Path.EndsWith("\\", StringComparison.Ordinal) ? w.Path + s.Name : w.Path + "\\" + s.Name;
                work.Add(new Work { N = c, Path = path, Flagged = w.Flagged || Kinds.CanGo(k) });
            }
            n.Children = kids;
        }

        void Aggregate(Node n)
        {
            long size = n.OwnSize, files = n.OwnFiles, dirs = 0, newest = n.Newest, go = 0, cloud = n.OwnCloud;
            bool repo = n.HasRepo;
            if (n.Children != null)
            {
                foreach (Node c in n.Children)
                {
                    Aggregate(c);
                    size += c.TotalSize; files += c.TotalFiles; dirs += 1 + c.TotalDirs; go += c.GoSize; cloud += c.TotalCloud;
                    if (c.Newest > newest) newest = c.Newest;
                    repo |= c.HasRepo;
                }
                Array.Sort(n.Children, (a, b) => b.TotalSize.CompareTo(a.TotalSize));
            }
            n.TotalSize = size; n.TotalFiles = files; n.TotalDirs = dirs; n.Newest = newest; n.HasRepo = repo; n.TotalCloud = cloud;
            // "cache" with a couple of enormous files in it is more likely a disk image or a container than junk
            if (Kinds.CanGo(n.Kind) && n.Kind != Kind.Bin && files < opt.UnsureFiles && size >= opt.UnsureBytes) n.Unsure = true;
            n.GoSize = Kinds.CanGo(n.Kind) ? (n.Red ? 0 : size) : go;
        }

        // the flagged folders, outermost only
        void Collect(Node n)
        {
            if (n.Children == null) return;
            foreach (Node c in n.Children)
            {
                if (Kinds.CanGo(c.Kind)) { if (c.TotalSize >= opt.MinFinding) Findings.Add(c); continue; }
                Collect(c);
            }
        }

        void Merge(WorkerState[] states)
        {
            var all = new List<BigFile>();
            var types = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            foreach (WorkerState ws in states)
            {
                while (ws.Top.Count > 0) all.Add(ws.Top.Dequeue());
                foreach (var kv in ws.Types)
                {
                    long[] sum;
                    if (!types.TryGetValue(kv.Key, out sum)) { sum = new long[2]; types[kv.Key] = sum; }
                    sum[0] += kv.Value[0]; sum[1] += kv.Value[1];
                }
            }
            all.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (all.Count > opt.TopFiles) all.RemoveRange(opt.TopFiles, all.Count - opt.TopFiles);
            TopFiles = all;
            var list = new List<TypeStat>();
            foreach (var kv in types) list.Add(new TypeStat { Ext = kv.Key.Length == 0 ? "(no ending)" : kv.Key.ToLowerInvariant(), Count = kv.Value[0], Size = kv.Value[1] });
            list.Sort((a, b) => b.Size.CompareTo(a.Size));
            Types = list;
        }

        // Where one item goes when everything is sent under destRoot. keepLayout = same folders as on its drive
        // (F:\a\b\cache -> <destRoot>\a\b), so everything can be put back where it was. "" = no destination yet.
        public static string DestFor(string path, string destRoot, bool keepLayout)
        {
            if (string.IsNullOrWhiteSpace(destRoot)) return "";
            string to;
            try { to = NormRoot(destRoot); } catch { return ""; }
            if (!keepLayout) return to;
            string parent = Path.GetDirectoryName(path) ?? "";
            string root = Path.GetPathRoot(path) ?? "";
            string rel = parent.Length > root.Length ? parent.Substring(root.Length).Trim('\\') : "";
            return rel.Length > 0 ? Path.Combine(to, rel) : to;
        }

        // The command line for Hauler. Each pair: a path, and the folder it goes into ("" = choose in Hauler).
        public static List<string> HaulerArgs(IEnumerable<KeyValuePair<string, string>> items)
        {
            var args = new List<string> { "--move" };
            var withDest = new List<KeyValuePair<string, string>>();
            foreach (var it in items) { if (string.IsNullOrWhiteSpace(it.Value)) args.Add(it.Key); else withDest.Add(it); }      // "--to" cannot be undone: these go first
            string last = null;
            foreach (var it in withDest)
            {
                if (!string.Equals(it.Value, last, StringComparison.OrdinalIgnoreCase)) { args.Add("--to"); args.Add(it.Value); last = it.Value; }
                args.Add(it.Key);
            }
            return args;
        }

        public static List<string> HaulerArgs(IEnumerable<string> paths, string destRoot, bool keepLayout)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string p in paths) pairs.Add(new KeyValuePair<string, string>(p, DestFor(p, destRoot, keepLayout)));
            return HaulerArgs(pairs);
        }

        static bool Inside(string child, string parent)
        {
            return child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static string Folder(Environment.SpecialFolder f)
        {
            try { return Environment.GetFolderPath(f).TrimEnd('\\'); } catch { return ""; }
        }

        // Sizer refuses to delete these. "" = fine, else the reason.
        // The path is judged twice: as written, and where it really leads (a junction on the way may point into Windows).
        // forGood: the delete does not go through the Recycle Bin, so the bin's own limits (a path too long for it,
        // a drive without one) are no reason to refuse. Everything else is refused all the same.
        public static string WhyNotDelete(string path, string ownFolder, bool forGood = false)
        {
            const StringComparison IC = StringComparison.OrdinalIgnoreCase;
            // "foo " next to "foo": Windows trims the name, and the bin would take the neighbour (as in Hauler)
            if (HasOddPart(path)) return OddWords;
            string p;
            try { p = NormRoot(path); } catch { return No(Lang.T("not a valid path")); }
            string why = WhereNot(p, ownFolder, forGood);
            if (why.Length > 0) return why;
            bool dir = Directory.Exists(p);
            if (!dir && !File.Exists(p)) return No(Lang.T("it is not there any more"));
            try
            {
                FileSystemInfo fi = dir ? new DirectoryInfo(p) : (FileSystemInfo)new FileInfo(p);
                if (fi.LinkTarget != null) return No(Lang.T("it is a link: Sizer does not delete links"));
            }
            catch { return No(Lang.T("could not read it: scan again")); }
            string real = Native.FinalPath(p);
            if (real == null) return No(Lang.T("could not tell where it really is: scan again"));
            if (!string.Equals(real, p, IC))
            {
                why = WhereNot(real, ownFolder, forGood);
                if (why.Length > 0) return No(Lang.F("{0} (it is reached through a link: {1})", why, real));
            }
            return "";
        }

        // A refusal is decided by the code, never by its words: whatever the words of a language are (even none),
        // a refusal is never "" (which would mean "fine").
        public static string No(string words) { return string.IsNullOrWhiteSpace(words) ? "refused" : words; }

        // Is it still what the scan saw? Asked when the delete is asked for, and again at the "yes".
        // "" = yes; else why not. knownTime: a date Sizer itself caused (by deleting something inside that folder).
        public static string WhyChanged(string path, bool isDir, DateTime scanUtc, DateTime? knownTime)
        {
            string Changed = No(Lang.T("this changed since the scan: scan again"));
            try
            {
                bool d = Directory.Exists(path), f = !d && File.Exists(path);
                if (!d && !f) return No(Lang.T("it is not there any more: scan again"));
                if (d != isDir) return Changed;
                FileSystemInfo fi = d ? new DirectoryInfo(path) : (FileSystemInfo)new FileInfo(path);
                if (fi.LinkTarget != null) return Changed;
                DateTime w = fi.LastWriteTimeUtc;
                if (w > scanUtc && !(knownTime.HasValue && knownTime.Value == w)) return Changed;
                if (fi.CreationTimeUtc > scanUtc) return Changed;
                return "";
            }
            catch { return No(Lang.T("could not read it: scan again")); }
        }

        // A file's mark in the per-folder sum: its exact name and its length, mixed so that a swap of one file for
        // another of the same size under another name changes the sum (64 bits: an accidental match is not a worry).
        public static ulong NameHash(ReadOnlySpan<char> name, long length)
        {
            ulong h = 14695981039346656037UL;
            foreach (char ch in name) { h ^= ch; h *= 1099511628211UL; }
            h ^= (ulong)length + 0x9E3779B97F4A7C15UL + (h << 6) + (h >> 2);
            h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 27; h *= 0x94D049BB133111EBUL; h ^= h >> 31;
            return h;
        }

        // only in the cloud (OneDrive and the like): "recall on data access", "recall on open" or "offline".
        // Such a file is never read unasked: reading it downloads it.
        public static bool IsCloud(FileAttributes a)
        {
            const int RecallOnData = 0x400000, RecallOnOpen = 0x40000, Offline = 0x1000;
            return ((int)a & (RecallOnData | RecallOnOpen | Offline)) != 0;
        }

        // the exact-name form of a path (\\?\F:\a\foo ): Windows takes the name as written, a trailing dot or space included
        public static string Exact(string p)
        {
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        // Before a folder is deleted for good: is the disk still what the scan saw, level by level? For every folder
        // the scan has a line for: the number of files directly in it, their total size, and its sub-folders by name.
        // Dates cannot see a file copied in with its old dates kept (robocopy /COPY:DAT /DCOPY:T): this can.
        // "" = the same; else the plain sentence ("this is not what the scan saw (5 files then, 6 now): scan again first").
        public static string NotAsScanned(Node n, string path)
        {
            long filesNow = 0, dirsNow = 0;
            bool differs = false;
            Compare(n, path, ref filesNow, ref dirsNow, ref differs);
            if (!differs) return "";
            string what;
            if (filesNow != n.TotalFiles) what = Lang.F("{0} then, {1} now", Fmt.Files(n.TotalFiles), Fmt.N(filesNow));
            else if (dirsNow != n.TotalDirs) what = Lang.F("{0} then, {1} now", Fmt.Folders(n.TotalDirs), Fmt.N(dirsNow));
            else what = Lang.T("the same number of files, but other sizes or names");
            return No(Lang.F("this is not what the scan saw ({0}): scan again first", what));
        }

        static void Compare(Node n, string path, ref long files, ref long dirs, ref bool differs)
        {
            if (n.Kind == Kind.Denied) { differs = true; return; }           // the scan could not read it: nothing to compare with
            long own = 0, count = 0;
            ulong sum = 0;
            var subs = new List<(string Name, bool Link)>();
            var list = new FileSystemEnumerable<(string Name, bool Dir, bool Link, long Len, FileAttributes A)>(Exact(path),
                (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0, e.IsDirectory ? 0 : e.Length, e.Attributes), ListAll);
            foreach (var e in list)
            {
                if (e.Dir) { subs.Add((e.Name, e.Link)); continue; }
                count++;
                sum += NameHash(e.Name.AsSpan(), e.Len);
                if (!IsCloud(e.A)) own += e.Len;
            }
            files += count;
            dirs += subs.Count;
            // the same number and size can hide a file swapped for another one: the (name, length) sum sees that
            if (count != n.OwnFiles || own != n.OwnSize || sum != n.NameSum) differs = true;
            var kids = new Dictionary<string, Node>(StringComparer.Ordinal);
            if (n.Children != null) foreach (Node c in n.Children) kids[c.Name] = c;
            if (kids.Count != subs.Count) differs = true;
            foreach (var s in subs)
            {
                Node c;
                string p = path.EndsWith("\\", StringComparison.Ordinal) ? path + s.Name : path + "\\" + s.Name;
                if (!kids.TryGetValue(s.Name, out c)) { differs = true; if (!s.Link) CountOnly(p, ref files, ref dirs); continue; }
                bool wasLink = c.Kind == Kind.Link;
                if (wasLink != s.Link) { differs = true; if (!s.Link) CountOnly(p, ref files, ref dirs); continue; }    // a link that is now a real folder (or the other way): changed
                if (s.Link) continue;                                           // a link, then and now: not entered
                Compare(c, p, ref files, ref dirs, ref differs);
            }
        }

        // a folder the scan never saw: only counted, for the sentence
        static void CountOnly(string path, ref long files, ref long dirs)
        {
            try
            {
                foreach (var e in new FileSystemEnumerable<(string Name, bool Dir, bool Link)>(Exact(path),
                    (ref FileSystemEntry x) => (x.FileName.ToString(), x.IsDirectory, (x.Attributes & FileAttributes.ReparsePoint) != 0), ListAll))
                {
                    if (!e.Dir) { files++; continue; }
                    dirs++;
                    if (!e.Link) CountOnly(path + "\\" + e.Name, ref files, ref dirs);
                }
            }
            catch { }
        }

        // the longest path inside a folder, from what the scan saw (folder names, and each folder's longest file name)
        public static int LongestInside(Node n, int pathLength)
        {
            int best = pathLength + (n.LongestName > 0 ? 1 + n.LongestName : 0);
            if (n.Children != null)
                foreach (Node c in n.Children)
                {
                    int len = pathLength + 1 + c.Name.Length;
                    best = Math.Max(best, c.Kind == Kind.Link ? len : LongestInside(c, len));
                }
            return best;
        }

        public static string OddWords { get { return No(Lang.T("Windows mixes this name up with its neighbour (it ends with a dot or a space): rename it first")); } }

        // a part of the path ends with a dot or a space ("foo " next to "foo"): Windows trims such names
        public static bool HasOddPart(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
            foreach (string part in p.TrimEnd('\\').Split('\\'))
            {
                if (part.Length == 0 || part.Trim('.').Length == 0) continue;      // "." and ".." are not names
                char last = part[part.Length - 1];
                if (last == '.' || last == ' ') return true;
            }
            return false;
        }

        // Before a folder is deleted for good: is anything inside newer than the scan? A folder's own date does not
        // change when something is saved deeper down, so every level is looked at. Links are not entered.
        // ours: a folder date Sizer itself caused (by deleting inside it). Returns "" or the first new thing (relative).
        public static string ChangedInside(string dir, DateTime scanUtc, Func<string, DateTime, bool> ours = null)
        {
            var todo = new Stack<string>();
            todo.Push(dir);
            var opt = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };
            string top = dir.TrimEnd('\\');
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                // every level by its exact name: "foo " is read as itself, not as its neighbour "foo"
                var list = new FileSystemEnumerable<(string Name, bool Dir, bool Link, DateTime W, DateTime C)>(Exact(d),
                    (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0, e.LastWriteTimeUtc.UtcDateTime, e.CreationTimeUtc.UtcDateTime), opt);
                foreach (var e in list)
                {
                    string path = d.TrimEnd('\\') + "\\" + e.Name;
                    bool newer = e.C > scanUtc || (e.W > scanUtc && !(ours != null && ours(path, e.W)));
                    if (newer) return path.Length > top.Length + 1 ? path.Substring(top.Length + 1) : path;
                    if (e.Dir && !e.Link) todo.Push(path);
                }
            }
            return "";
        }

        // Can this drive's Recycle Bin take something of this size? "" = yes; else the plain reason.
        public static string BinVerdict(string drive, bool off, long capacity, long size)
        {
            if (off) return No(Lang.F("the Recycle Bin of {0} is switched off: use 'delete for good…' or move it away with Hauler", drive));
            if (capacity >= 0 && size > capacity) return No(Lang.F("too big for the Recycle Bin of {0} (it takes up to {1}): use 'delete for good…' or move it away with Hauler", drive, Fmt.Size(capacity)));
            return "";
        }

        public static string WhyBinCannot(string path, long size)
        {
            string root;
            try { root = Path.GetPathRoot(NormRoot(path)) ?? ""; } catch { return ""; }
            if (root.Length == 0) return "";
            bool off; long cap;
            Native.BinSettings(root, out off, out cap);
            return BinVerdict(root.TrimEnd('\\'), off, cap, size);
        }

        // each folder as written, and where it really is (when that differs)
        static IEnumerable<string> Both(IEnumerable<string> folders)
        {
            foreach (string f in folders)
            {
                yield return f;
                if (f.Length == 0 || !Directory.Exists(f)) continue;
                string real = Native.FinalPath(f);
                if (real != null && !string.Equals(real, f, StringComparison.OrdinalIgnoreCase)) yield return real;
            }
        }

        static string WhereNot(string p, string ownFolder, bool forGood = false)
        {
            const StringComparison IC = StringComparison.OrdinalIgnoreCase;
            // Windows cannot put such a long path in the bin: it would offer to delete it for good
            if (!forGood && p.Length > 259) return No(Lang.T("the path is too long for the Recycle Bin: only 'delete for good' works there (right-click, or shift+del)"));
            string root = Path.GetPathRoot(p) ?? "";
            if (root.Length == 0 || root.StartsWith(@"\\", StringComparison.Ordinal)) return No(Lang.T("Sizer does not delete in network places"));
            if (string.Equals(p, root, IC) || string.Equals(p + "\\", root, IC)) return No(Lang.T("that is a whole drive"));
            if (!forGood)
            {
                try { if (new DriveInfo(root).DriveType != DriveType.Fixed) return No(Lang.T("that drive has no Recycle Bin: only 'delete for good' works there (right-click, or shift+del)")); }
                catch { return No(Lang.T("could not read that drive: is it still there?")); }
                if (!Native.HasRecycleBin(root)) return No(Lang.T("that drive has no Recycle Bin: only 'delete for good' works there (right-click, or shift+del)"));
            }
            string name = Path.GetFileName(p);
            if (name.Equals("System Volume Information", IC) || name.Equals("$RECYCLE.BIN", IC)) return No(Lang.T("Windows needs it"));
            var trees = new[] { Folder(Environment.SpecialFolder.Windows), Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86) };
            foreach (string t in Both(trees))
                if (t.Length > 0 && (string.Equals(p, t, IC) || Inside(p, t))) return No(Lang.T("it belongs to Windows or to installed programs"));
            string local = Folder(Environment.SpecialFolder.LocalApplicationData);
            // Sizer's and Underscore's own program and data folders: nothing in them, with either kind of delete
            var own = new List<string> { (ownFolder ?? "").TrimEnd('\\'), (AppContext.BaseDirectory ?? "").TrimEnd('\\') };
            if (local.Length > 0) { own.Add(Path.Combine(local, "Underscore")); own.Add(Path.Combine(local, "Programs", "Underscore")); own.Add(Path.Combine(local, "Sizer")); }
            foreach (string o in Both(own))
                if (o.Length > 0 && (string.Equals(p, o, IC) || Inside(p, o))) return No(Lang.T("it belongs to Sizer or Underscore themselves"));
            if (forGood)
            {
                // places where "for good" is too much: the Recycle Bin (plain "delete") is still there for them
                string roaming = Folder(Environment.SpecialFolder.ApplicationData), common = Folder(Environment.SpecialFolder.CommonApplicationData);
                var ms = new List<string>();
                if (roaming.Length > 0) ms.Add(Path.Combine(roaming, "Microsoft"));
                if (local.Length > 0) ms.Add(Path.Combine(local, "Microsoft"));
                if (common.Length > 0) ms.Add(Path.Combine(common, "Microsoft"));
                foreach (string m in Both(ms))
                    if (string.Equals(p, m, IC) || Inside(p, m)) return No(Lang.T("Windows keeps its own settings there: use plain 'delete' (to the Recycle Bin) there"));
                string me = Folder(Environment.SpecialFolder.UserProfile);
                string users = me.Length > 0 ? (Path.GetDirectoryName(me) ?? "") : "";
                if (users.Length > 0 && Inside(p, users) && !string.Equals(p, me, IC) && !Inside(p, me)) return No(Lang.T("it belongs to another user of this PC: use plain 'delete' (to the Recycle Bin) there"));
                if (Inside(p, Path.Combine(root, "Recovery")) || Inside(p, Path.Combine(root, "System Volume Information"))) return No(Lang.T("Windows needs it to repair itself"));
                if (Inside(p, Path.Combine(root, "$RECYCLE.BIN"))) return No(Lang.T("it is in the Recycle Bin: empty the bin from Explorer"));
            }
            string profile = Folder(Environment.SpecialFolder.UserProfile);
            var keep = new List<string>(trees)
            {
                profile, Folder(Environment.SpecialFolder.DesktopDirectory), Folder(Environment.SpecialFolder.MyDocuments), Folder(Environment.SpecialFolder.MyPictures),
                Folder(Environment.SpecialFolder.MyMusic), Folder(Environment.SpecialFolder.MyVideos), Folder(Environment.SpecialFolder.ApplicationData),
                Folder(Environment.SpecialFolder.LocalApplicationData), Folder(Environment.SpecialFolder.CommonApplicationData),
                Native.Downloads(),                                          // where Windows says it is (it may have been moved)
                profile.Length > 0 ? Path.Combine(profile, "Downloads") : "", (ownFolder ?? "").TrimEnd('\\')
            };
            foreach (string k in Both(keep))
            {
                if (k.Length == 0) continue;
                if (string.Equals(p, k, IC)) return No(Lang.T("that folder itself has to stay (what is inside it can be deleted)"));
                if (Inside(k, p)) return No(Lang.F("it holds {0}", k));
            }
            return "";
        }

        // After a folder was removed from the disk: take it out of the tree and fix every total above it.
        public static void RemoveNode(Node n)
        {
            Node p = n.Parent;
            if (p == null || p.Children == null) return;
            var kids = new List<Node>(p.Children);
            if (!kids.Remove(n)) return;
            p.Children = kids.Count > 0 ? kids.ToArray() : null;
            Subtract(p, n.TotalSize, n.TotalFiles, 1 + n.TotalDirs, n.GoSize);
            n.Parent = null;
        }

        // After one file directly inside this folder was removed from the disk.
        public static void RemoveFile(Node folder, long size, long cloud = 0, string name = null)
        {
            if (folder == null) return;
            if (name != null) folder.NameSum -= NameHash(name.AsSpan(), cloud > 0 ? cloud : size);     // it is gone: the folder's (name, length) sum follows
            if (cloud > 0)
            {
                // a file only in the cloud: it was never in the sizes on this PC
                folder.OwnCloud = Math.Max(0, folder.OwnCloud - cloud);
                for (Node a = folder; a != null; a = a.Parent) a.TotalCloud = Math.Max(0, a.TotalCloud - cloud);
                size = 0;
            }
            folder.OwnSize = Math.Max(0, folder.OwnSize - size);
            folder.OwnFiles = Math.Max(0, folder.OwnFiles - 1);
            Subtract(folder, size, 1, 0, 0);
        }

        static void Subtract(Node from, long size, long files, long dirs, long go)
        {
            for (Node a = from; a != null; a = a.Parent)
            {
                a.TotalSize = Math.Max(0, a.TotalSize - size);
                a.TotalFiles = Math.Max(0, a.TotalFiles - files);
                a.TotalDirs = Math.Max(0, a.TotalDirs - dirs);
                if (Kinds.CanGo(a.Kind))
                {
                    long before = a.GoSize;
                    a.GoSize = a.Red ? 0 : a.TotalSize;           // a flagged folder counts whole (a red one not at all)
                    go = before - a.GoSize;
                }
                else a.GoSize = Math.Max(0, a.GoSize - go);
            }
        }
    }
}
