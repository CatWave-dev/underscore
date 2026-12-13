using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Hauler
{
    public enum HaulMode { Copy, Move }

    // What to do when a file with the same name is already at the destination.
    public enum ExistsPolicy { Skip, Newer, Replace, KeepBoth }

    public sealed class HaulOptions
    {
        public ExistsPolicy Exists = ExistsPolicy.Skip;
        public bool FullVerify;                     // compare every byte after copying
        public bool Gentle;                         // few threads, low priority: the PC stays snappy
        public int Threads;                         // 0 = pick automatically
        public long BigFile = 1L << 20;             // from this size: copy under a temp name, with live progress
        public long Unbuffered = 128L << 20;        // from this size: "large" file, unbuffered copy on its own threads
        public string[] Exclude = new string[0];    // names to leave out, wildcards allowed (*.tmp)
    }

    // One line of the queue: a file or a folder, and the folder it goes INTO.
    public sealed class HaulItem
    {
        public string Source;
        public string DestFolder;
        public HaulMode Mode;

        public long TotalBytes, DoneBytes;
        public int TotalFiles, DoneFiles, Failed, Skipped;
        public volatile string State = "waiting";   // waiting | working | done | problems | failed | cancelled
        public volatile string Note = "";           // English: the log file, the result file of --run
        public volatile string NoteShown = "";      // the same in the language on screen
        public Said NoteSaid { get { return Said.Pair(Note, NoteShown); } }
        public volatile bool Produced;             // every file of this item has been listed

        internal string SrcFull, DestFull, Target;
        internal bool IsDir, Instant, InstantDone;
        internal bool NoReplace;                    // another line puts things in the same place: never replace, keep both
        internal int Pending, Finished;
        internal List<DirMeta> Dirs;                // folders this run created, with the look of their source (set at the end)
    }

    internal struct DirMeta { public string Dst; public FileAttributes Attr; public DateTime Mtime; }

    public struct HaulEvent
    {
        public DateTime Time;
        public int Level;       // 0 info, 1 good, 2 warning, 3 error
        public string Text;     // in the language on screen (events are only shown, never written)
    }

    // Numbers, sizes and times. Without `en`: the way the language on screen writes them ("1,234.5 MB" / "1 234,5 Mo");
    // with en = true: always English (the log file, the result file of --run).
    public static class Fmt
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Num(double v, int decimals, bool en) { return en ? v.ToString("n" + decimals, Inv) : Lang.Num(v, decimals); }
        static string Unit(string unit, bool en) { return en ? unit : Lang.Unit(unit); }

        public static string Size(long bytes) { return Size(bytes, false); }
        public static string Size(long bytes, bool en)
        {
            string[] unit = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
            if (i == 0) return Num((long)v, 0, en) + " " + Unit("B", en);
            return Num(v, v >= 100 ? 0 : v >= 10 ? 1 : 2, en) + " " + Unit(unit[i], en);
        }

        // a speed: "412 MB/s"
        public static string Speed(double bytesPerSecond) { return Lang.F("{0}/s", Size((long)bytesPerSecond)); }

        public static string Span(double seconds) { return Span(seconds, false); }
        public static string Span(double seconds, bool en)
        {
            if (double.IsNaN(seconds) || seconds < 0 || seconds > 8640000) return "--";
            TimeSpan t = TimeSpan.FromSeconds(seconds);
            if (t.TotalHours >= 1) return Say(en, Lang.K("{0}h {1:00}m {2:00}s"), (int)t.TotalHours, t.Minutes, t.Seconds);
            if (t.TotalMinutes >= 1) return Say(en, Lang.K("{0}m {1:00}s"), t.Minutes, t.Seconds);
            return Say(en, Lang.K("{0}s"), Math.Max(0, (int)Math.Ceiling(t.TotalSeconds)));
        }

        static string Say(bool en, string english, params object[] values) { return en ? string.Format(Inv, english, values) : Lang.F(english, values); }

        public static string N(long n) { return N(n, false); }
        public static string N(long n, bool en) { return en ? n.ToString("n0", Inv) : Lang.Count(n); }
        public static string Files(long n) { return Files(n, false); }
        public static string Files(long n, bool en)
        {
            return en ? N(n, true) + (n == 1 ? " file" : " files") : Lang.N(n, "{0} file", "{0} files", Lang.Count(n));
        }

        // a round size limit: "64 KB", "1 MB"
        public static string Limit(long bytes)
        {
            if (bytes >= 1L << 30 && bytes % (1L << 30) == 0) return (bytes >> 30) + " " + Lang.Unit("GB");
            if (bytes >= 1L << 20 && bytes % (1L << 20) == 0) return (bytes >> 20) + " " + Lang.Unit("MB");
            if (bytes >= 1L << 10 && bytes % (1L << 10) == 0) return (bytes >> 10) + " " + Lang.Unit("KB");
            return Size(bytes);
        }
    }

    // A value for Said: a number, a size or a time, written the English way or the way of the language on screen.
    public sealed class Val
    {
        readonly Func<bool, string> text;
        Val(Func<bool, string> text) { this.text = text; }
        public string Get(bool en) { return text(en); }
        public static Val Count(long n) { return new Val(en => Fmt.N(n, en)); }
        public static Val Size(long bytes) { return new Val(en => Fmt.Size(bytes, en)); }
        public static Val Span(double seconds) { return new Val(en => Fmt.Span(seconds, en)); }
        public static Val Pct(string number) { return new Val(en => en ? number + "%" : Lang.Pct(number)); }
    }

    // One message in two forms: English (the log file, the result file of --run, the self-test) and the words on screen
    // (docs\FRENCH.md). The English of the code is the key; values are put in the same way in both (paths stay as they are).
    public sealed class Said
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public readonly string En, Shown;
        Said(string en, string shown) { En = en; Shown = shown; }

        public static readonly Said Empty = new Said("", "");

        // a text that is the same in every language (Windows' own words, a test's words)
        public static Said As(string same) { return new Said(same ?? "", same ?? ""); }

        // the two forms kept apart before (a line's note)
        public static Said Pair(string en, string shown) { return new Said(en ?? "", shown ?? ""); }

        public static Said Of(string english, params object[] values)
        {
            return new Said(Fill(english, Render(values, true)), Lang.F(english, Render(values, false)));
        }

        public static Said N(long n, string one, string many, params object[] values)
        {
            return new Said(Fill(n == 1 || n == -1 ? one : many, Render(values, true)), Lang.N(n, one, many, Render(values, false)));
        }

        public static Said operator +(Said a, Said b) { return new Said(a.En + b.En, a.Shown + b.Shown); }

        static string Fill(string english, object[] values)
        {
            try { return string.Format(Inv, english, values); } catch { return english; }
        }

        static object[] Render(object[] values, bool en)
        {
            var r = new object[values == null ? 0 : values.Length];
            for (int i = 0; i < r.Length; i++)
            {
                object v = values[i];
                if (v is Said s) r[i] = en ? s.En : s.Shown;
                else if (v is Val x) r[i] = x.Get(en);
                else r[i] = v;
            }
            return r;
        }
    }

    public sealed class Engine
    {
        public const string PartSuffix = ".hauler-part";
        public const int Classes = 4;
        public static readonly string[] ClassName = { Lang.K("tiny"), Lang.K("small"), Lang.K("medium"), Lang.K("large") };     // shown with Lang.T

        // totals grow while the files are being listed; "done" means handled (copied, skipped or failed)
        public long TotalBytes, DoneBytes;
        public int TotalFiles, DoneFiles, Failed, Skipped, Links, ExcludedCount, Replaced;   // Replaced: files that took the place of another one (that one is gone for good)
        public readonly long[] ClsTotalFiles = new long[Classes], ClsTotalBytes = new long[Classes];
        public readonly long[] ClsDoneFiles = new long[Classes], ClsDoneBytes = new long[Classes];
        public readonly long[] ClsTicks = new long[Classes];       // worker time spent per class
        // only the files really copied or moved (not skipped, not failed): what the time-left estimate learns from
        public readonly long[] ClsXferFiles = new long[Classes], ClsXferBytes = new long[Classes], ClsXferTicks = new long[Classes];
        public long[] ClassLimit = new long[Classes];
        internal Func<string, bool> FailAfterCopy;                 // self-test only: make the step after a copy fail for this source

        public volatile bool Counting, Running, Cancelled, Paused;
        public volatile string Fatal = "";
        public int Workers, BigWorkers;
        public string Plan = "";                    // English (log file, --run)
        public string PlanShown = "";               // the same on screen
        public DateTime Started, Ended;
        public readonly ConcurrentQueue<HaulEvent> Events = new ConcurrentQueue<HaulEvent>();
        public readonly ConcurrentQueue<string> Problems = new ConcurrentQueue<string>();
        public volatile string[] Current = new string[0];

        readonly ManualResetEventSlim gate = new ManualResetEventSlim(true);
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly Stopwatch active = new Stopwatch();               // runs only while not paused
        HaulOptions opt = new HaulOptions();
        BlockingCollection<FileTask> queue, bigQueue;

        public double ActiveSeconds { get { return active.Elapsed.TotalSeconds; } }

        sealed class DirPair { public string Src, Dst; public bool NoReplace; }

        sealed class FileTask
        {
            public HaulItem Item;
            public DirPair Dir;
            public string Name;
            public long Size;
            public DateTime Mtime;
            public bool Rename;      // same drive move: a rename is enough
            public bool NoReplace;   // its name clashes with another file of this run: keep both, never replace
        }

        sealed class Meter { public HaulItem Item; public int Cls; public long Counted, Mark; }

        struct Entry { public string Name; public long Size; public DateTime Mtime; public bool Dir, Link; }

        static string L(string path) { return Native.Long(path); }

        enum Outcome { Done, Skipped }

        sealed class StopRun : Exception { public readonly Said W; public StopRun(Said w) : base(w.En) { W = w; } }

        // an error in Hauler's own words (an IOException, so everything that handles one still does)
        sealed class OwnError : IOException { public readonly Said W; public OwnError(Said w) : base(w.En) { W = w; } }

        // ---------------------------------------------------------------- control

        // Also before the run got going (space pressed right after start): the run then starts paused.
        public void Pause()
        {
            if (Paused || runEnded) return;
            Paused = true;
            gate.Reset();
            active.Stop();
            Say(0, Said.Of(Lang.K("paused")));
        }

        volatile bool runEnded;

        public void Resume()
        {
            if (!Paused) return;
            Paused = false;
            if (Running) active.Start();
            gate.Set();
            Say(0, Said.Of(Lang.K("carrying on")));
        }

        public void Cancel()
        {
            if (Cancelled) return;
            Cancelled = true;
            cts.Cancel();
            Say(2, Said.Of(Lang.K("stopping…")));
        }

        void Say(int level, Said text)
        {
            Events.Enqueue(new HaulEvent { Time = DateTime.Now, Level = level, Text = text.Shown });
        }

        void Problem(HaulItem it, Said text)
        {
            Interlocked.Increment(ref Failed);
            if (it != null) Interlocked.Increment(ref it.Failed);
            if (Problems.Count < 100000) Problems.Enqueue("FAILED  " + text.En);
            if (Failed <= 200) Say(3, text);
            else if (Failed == 201) Say(3, Said.Of(Lang.K("more failures: see the log file")));
        }

        void Remark(string text)
        {
            if (Problems.Count < 100000) Problems.Enqueue("NOTE    " + text);
        }

        // ---------------------------------------------------------------- run

        public void Run(IList<HaulItem> items, HaulOptions options)
        {
            opt = options ?? new HaulOptions();
            ClassLimit = new[] { 64L << 10, 1L << 20, opt.Unbuffered, long.MaxValue };
            if (ClassLimit[1] > ClassLimit[2]) ClassLimit[1] = ClassLimit[2];
            if (ClassLimit[0] > ClassLimit[1]) ClassLimit[0] = ClassLimit[1];
            Started = DateTime.Now;
            Running = true;
            if (!Paused) active.Start();             // paused before it got going: the clock starts at "carry on"
            Native.KeepAwake(true);
            var threads = new List<Thread>();
            try
            {
                var live = new List<HaulItem>();
                foreach (HaulItem it in items) { Prepare(it); if (it.State != "failed") live.Add(it); }
                for (int i = 0; i < live.Count && live.Count <= 3000; i++)
                    for (int j = 0; j < i; j++)
                    {
                        string a = live[i].Target, b = live[j].Target;
                        if (!Same(a, b) && !Inside(a, b) && !Inside(b, a)) continue;
                        if (!live[i].NoReplace) Say(2, Said.Of(Lang.K("two lines put things in the same place ({0}): files with the same name are kept side by side, never replaced"), a));
                        live[i].NoReplace = true;
                        live[j].NoReplace = true;
                    }
                PickThreads(live);
                Say(0, Said.N(live.Count, Lang.K("{0} line  ·  {1}"), Lang.K("{0} lines  ·  {1}"), live.Count, planSaid));

                Current = new string[Workers + BigWorkers];
                queue = new BlockingCollection<FileTask>(1000000);
                bigQueue = new BlockingCollection<FileTask>(100000);
                for (int i = 0; i < Workers + BigWorkers; i++)
                {
                    int slot = i;
                    bool big = i >= Workers;
                    var th = new Thread(() => Worker(slot, big ? bigQueue : queue)) { IsBackground = true, Name = "hauler-" + i };
                    if (opt.Gentle) th.Priority = ThreadPriority.BelowNormal;
                    threads.Add(th);
                    th.Start();
                }

                Counting = true;
                try
                {
                    foreach (HaulItem it in live)
                    {
                        if (cts.IsCancellationRequested) break;
                        // one line that cannot be listed (its source vanished, for example because another line moved it)
                        // is a problem on that line only: the run goes on with the others
                        try { Produce(it); }
                        catch (OperationCanceledException) { break; }
                        catch (Exception ex) { Problem(it, Said.Of(Lang.K("could not list {0}: {1}"), it.SrcFull, Plain(ex))); }
                    }
                }
                finally
                {
                    Counting = false;
                    queue.CompleteAdding();
                    bigQueue.CompleteAdding();
                }
                foreach (Thread th in threads) th.Join();
                foreach (HaulItem it in live) TryFinish(it, true);

                if (Fatal.Length > 0) Say(3, Said.Of(Lang.K("stopped: {0}"), fatalSaid ?? Said.As(Fatal)));
                else if (Cancelled) Say(2, Said.Of(Lang.K("stopped by you. nothing is lost: every file is either where it came from or where it went.")));
                if (Links > 0) Say(2, LinksText(Links));
            }
            finally
            {
                // whatever happened above: the workers are finished before the run says it is over
                try { if (queue != null) queue.CompleteAdding(); } catch { }
                try { if (bigQueue != null) bigQueue.CompleteAdding(); } catch { }
                foreach (Thread th in threads) { try { th.Join(); } catch { } }
                Native.KeepAwake(false);
                active.Stop();
                Ended = DateTime.Now;
                runEnded = true;
                Running = false;
            }
        }

        void Prepare(HaulItem it)
        {
            it.DoneBytes = 0; it.TotalBytes = 0;
            it.DoneFiles = it.TotalFiles = it.Failed = it.Skipped = 0;
            it.Note = ""; it.NoteShown = ""; it.Produced = false; it.Pending = 0; it.Finished = 0; it.InstantDone = false; it.NoReplace = false; it.Dirs = null;
            try
            {
                if (string.IsNullOrWhiteSpace(it.Source)) { Reject(it, Said.Of(Lang.K("no file or folder given"))); return; }
                if (string.IsNullOrWhiteSpace(it.DestFolder)) { Reject(it, Said.Of(Lang.K("no folder to go to: type one, browse, or drop one on the line"))); return; }
                // "x." and "x " are trimmed to "x" by most Windows calls: one name could be taken for another
                if (OddName(Path.GetFileName(it.Source.TrimStart().Trim('"').TrimEnd('\\', '/'))))
                { Reject(it, Said.Of(Lang.K("its name ends with a dot or a space: Windows mixes such names up with others, rename it first"))); return; }
                // the folder it goes to: ANY folder on the way ("D:\foo \bar", "D:\foo "), never trimmed into its neighbour
                string oddPart = OddPart(it.DestFolder.TrimStart().Trim('"'));
                if (oddPart != null)
                { Reject(it, Said.Of(Lang.K("the folder it goes to has a name ending in a dot or a space (\"{0}\"): Windows mixes it up with its neighbour. type it without, or pick another folder"), oddPart)); return; }
                it.SrcFull = Norm(it.Source);
                it.DestFull = Norm(it.DestFolder);
                it.IsDir = Directory.Exists(L(it.SrcFull));
                if (!it.IsDir && !File.Exists(L(it.SrcFull))) { Reject(it, Said.Of(Lang.K("the file or folder it comes from is not there (any more)"))); return; }
                FileSystemInfo self = it.IsDir ? new DirectoryInfo(L(it.SrcFull)) : (FileSystemInfo)new FileInfo(L(it.SrcFull));
                if (self.LinkTarget != null) { Reject(it, Said.Of(Lang.K("this is a link: Hauler does not follow links"))); return; }
                string name = Path.GetFileName(it.SrcFull);
                if (string.IsNullOrEmpty(name)) name = it.SrcFull.Substring(0, 1);        // a whole drive
                it.Target = Path.Combine(it.DestFull, name);
                if (Same(it.Target, it.SrcFull)) { Reject(it, AlreadyThere); return; }
                if (it.IsDir && (Same(it.DestFull, it.SrcFull) || Inside(it.DestFull, it.SrcFull))) { Reject(it, InsideItself); return; }
                if (File.Exists(L(it.DestFull))) { Reject(it, Said.Of(Lang.K("where it goes is a file, not a folder: pick a folder"))); return; }
                // the same checks again on what is really on disk: a link, a subst drive or another spelling can hide it
                if ((File.Exists(L(it.Target)) || Directory.Exists(L(it.Target))) && Native.SameFile(it.Target, it.SrcFull) == true) { Reject(it, AlreadyThere); return; }
                if (it.IsDir)
                    for (string p = it.DestFull; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                        if (Directory.Exists(L(p)) && Native.SameFile(p, it.SrcFull) == true) { Reject(it, InsideItself); return; }
                // and on the real final paths: a link on the way to the destination may lead INTO the source
                string realSrc = Native.FinalPath(it.SrcFull), realDest = RealPath(it.DestFull);
                if (realSrc != null && realDest != null)
                {
                    if (Same(Path.Combine(realDest, name), realSrc)) { Reject(it, AlreadyThere); return; }
                    if (it.IsDir && (Same(realDest, realSrc) || Inside(realDest, realSrc))) { Reject(it, Said.Of(Lang.K("the folder it goes to is inside the folder it comes from: pick another one (through a link)"))); return; }
                }
                it.Instant = it.Mode == HaulMode.Move && SameVolume(it.SrcFull, it.DestFull)
                             && !Directory.Exists(L(it.Target)) && !File.Exists(L(it.Target)) && opt.Exclude.Length == 0;
                it.State = "waiting";
            }
            catch (Exception ex) { Reject(it, Said.Of(Lang.K("could not check this line: {0}"), Plain(ex))); }
        }

        static Said AlreadyThere { get { return Said.Of(Lang.K("it is already in that folder: pick another one")); } }
        static Said InsideItself { get { return Said.Of(Lang.K("the folder it goes to is inside the folder it comes from: pick another one")); } }

        // The first folder or name on this path that ends in a dot or a space ("foo " in "D:\foo \bar"), or null.
        public static string OddPart(string path)
        {
            foreach (string part in (path ?? "").Split('\\', '/'))
                if (OddName(part)) return part;
            return null;
        }

        // A Windows error in plain words, with what to do; Windows' own words only after them.
        // (.En: English for the log file; .Shown: on screen)
        public static Said Plain(Exception ex)
        {
            if (ex is OwnError own) return own.W;
            if (ex is StopRun stop) return stop.W;
            if (ex.GetType() == typeof(IOException) && ex.HResult == unchecked((int)0x80131620)) return Said.As(ex.Message);     // words given as they are (a test's)
            int code = ex is Win32Exception w ? w.NativeErrorCode : ex.HResult & 0xFFFF;
            if (ex is UnauthorizedAccessException || code == 5) return Said.Of(Lang.K("Windows refused it (no permission, or the file is read-only or held by a program): check it, then press start again"));
            if (code == 112 || code == 39) return Said.Of(Lang.K("the drive is full: free some space, then press start again"));
            if (code == 32 || code == 33) return Said.Of(Lang.K("a program is using that file: close it, then press start again"));
            if (ex is PathTooLongException || code == 206) return Said.Of(Lang.K("the name is too long for Windows: pick a folder with a shorter path"));
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException || code == 2 || code == 3) return Said.Of(Lang.K("it is not there any more"));
            if (ex is DriveNotFoundException || code == 15 || code == 21) return Said.Of(Lang.K("the drive is not there: plug it in, then press start again"));
            if (code == 23 || code == 1117 || code == 483) return Said.Of(Lang.K("the drive could not read or write it: check the drive (a damaged spot or a loose cable)"));
            if (code == 53 || code == 64 || code == 67 || code == 59) return Said.Of(Lang.K("the network folder could not be reached: check the network, then press start again"));
            if (code == 123 || code == 267 || ex is ArgumentException || ex is NotSupportedException) return Said.Of(Lang.K("that name or folder is not valid for Windows"));
            return Said.Of(Lang.K("Windows said: {0}. press start to try again"), ex.Message.TrimEnd('.', ' '));
        }

        void Reject(HaulItem it, Said why)
        {
            it.State = "failed";
            it.Note = why.En;
            it.NoteShown = why.Shown;
            Interlocked.Increment(ref Failed);
            Problems.Enqueue("NOT DONE  " + it.Source + ": " + why.En);
            Say(3, Said.Of(Lang.K("not done: {0} ({1})"), it.Source, why));
        }

        void PickThreads(List<HaulItem> items)
        {
            bool srcSlow = false, dstSlow = false;
            var seen = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
            var srcKinds = new List<bool?>(); var dstKinds = new List<bool?>();
            foreach (HaulItem it in items)
            {
                if (it.State == "failed") continue;                 // refused before any work: its drives do not count
                bool? s = Kind(it.SrcFull, seen), d = Kind(it.DestFull, seen);
                srcKinds.Add(s); dstKinds.Add(d);
                if (s != false) srcSlow = true;                     // unknown counts as slow (threads), but is not called "hdd"
                if (d != false) dstSlow = true;
            }
            int n = srcSlow ? 2 : dstSlow ? 6 : 8;
            int big = (srcSlow || dstSlow) ? 1 : 2;
            if (opt.Threads > 0) n = opt.Threads;
            if (opt.Gentle) { n = Math.Min(n, 2); big = 1; }
            Workers = Math.Max(1, Math.Min(n, 64));
            BigWorkers = big;
            Said plan = Said.Of(Lang.K("{0}+{1} at once"), Workers, BigWorkers);
            if (srcKinds.Count > 0) plan += Said.Of(Lang.K("  ·  {0} -> {1}"), KindWord(srcKinds), KindWord(dstKinds));
            if (opt.Gentle) plan += Said.Of(Lang.K("  ·  easy on the PC"));
            planSaid = plan;
            Plan = plan.En;
            PlanShown = plan.Shown;
        }

        Said planSaid = Said.Empty, fatalSaid;

        // "hdd" only for a drive known to be a hard drive, "ssd" when every one is known to be one, else "unknown drive"
        internal static Said KindWord(List<bool?> kinds)
        {
            if (kinds.Any(k => k == true)) return Said.As("hdd");
            if (kinds.All(k => k == false)) return Said.As("ssd");
            return Said.Of(Lang.K("unknown drive"));
        }

        static bool? Kind(string path, Dictionary<string, bool?> seen)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string root = Path.GetPathRoot(path) ?? "";
            bool? kind;
            if (!seen.TryGetValue(root, out kind))
            {
                kind = Native.HasSeekPenalty(path);                 // null: a missing drive, a network share, some USB boxes
                seen[root] = kind;
            }
            return kind;
        }

        // ---------------------------------------------------------------- listing

        static IEnumerable<Entry> List(string dir)
        {
            return new FileSystemEnumerable<Entry>(dir,
                (ref FileSystemEntry e) => new Entry
                {
                    Name = e.FileName.ToString(),
                    Size = e.Length,
                    Mtime = e.LastWriteTimeUtc.UtcDateTime,
                    Dir = e.IsDirectory,
                    Link = (e.Attributes & FileAttributes.ReparsePoint) != 0
                },
                new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false });
        }

        // Size of a file or folder, for the queue display. Links are not followed.
        public static bool Measure(string path, CancellationToken token, out long bytes, out int files)
        {
            bytes = 0; files = 0;
            try
            {
                string full = Norm(path);
                if (File.Exists(L(full))) { bytes = new FileInfo(L(full)).Length; files = 1; return true; }
                var stack = new Stack<string>();
                stack.Push(full);
                while (stack.Count > 0)
                {
                    if (token.IsCancellationRequested) return false;
                    string d = stack.Pop();
                    try
                    {
                        foreach (Entry e in List(L(d)))
                        {
                            if (e.Dir) { if (!e.Link) stack.Push(Path.Combine(d, e.Name)); }
                            else if (!e.Link || !IsLinkFile(Path.Combine(d, e.Name))) { bytes += e.Size; files++; }
                        }
                    }
                    catch { }
                }
                return true;
            }
            catch { return false; }
        }

        bool IsExcluded(string name)
        {
            string[] ex = opt.Exclude;
            for (int i = 0; i < ex.Length; i++)
                if (ex[i].Length > 0 && FileSystemName.MatchesSimpleExpression(ex[i], name, true)) return true;
            return false;
        }

        int ClassOf(long size)
        {
            if (size < ClassLimit[0]) return 0;
            if (size < ClassLimit[1]) return 1;
            if (size < ClassLimit[2]) return 2;
            return 3;
        }

        FileTask Enqueue(HaulItem it, DirPair dir, string name, long size, DateTime mtime, bool rename)
        {
            int c = ClassOf(size);
            Interlocked.Add(ref TotalBytes, size);
            Interlocked.Increment(ref TotalFiles);
            Interlocked.Add(ref it.TotalBytes, size);
            Interlocked.Increment(ref it.TotalFiles);
            Interlocked.Add(ref ClsTotalBytes[c], size);
            Interlocked.Increment(ref ClsTotalFiles[c]);
            Interlocked.Increment(ref it.Pending);
            var task = new FileTask { Item = it, Dir = dir, Name = name, Size = size, Mtime = mtime, Rename = rename, NoReplace = dir.NoReplace };
            (c == 3 && !rename ? bigQueue : queue).Add(task, cts.Token);
            return task;
        }

        void Produce(HaulItem it)
        {
            it.State = "working";
            bool move = it.Mode == HaulMode.Move;
            Say(0, move ? Said.Of(Lang.K("move  {0}  ->  {1}"), it.SrcFull, it.DestFull) : Said.Of(Lang.K("copy  {0}  ->  {1}"), it.SrcFull, it.DestFull));
            try
            {
                if (it.Instant)
                {
                    try
                    {
                        Directory.CreateDirectory(L(it.DestFull));
                        if (it.IsDir) Directory.Move(L(it.SrcFull), L(it.Target)); else File.Move(L(it.SrcFull), L(it.Target));
                        it.InstantDone = true;
                        Said instant = Said.Of(Lang.K("moved instantly (same drive)"));
                        it.Note = instant.En;
                        it.NoteShown = instant.Shown;
                        return;
                    }
                    catch (Exception) { it.Instant = false; }      // go file by file instead
                }

                bool rename = move && SameVolume(it.SrcFull, it.DestFull);
                if (!it.IsDir)
                {
                    var fi = new FileInfo(L(it.SrcFull));
                    long len = fi.Length;          // throws when the file is gone: a problem on this line (caught below)
                    try { Directory.CreateDirectory(L(it.DestFull)); }
                    catch (Exception ex) { Problem(it, Said.Of(Lang.K("could not make the folder {0}: {1}"), it.DestFull, Plain(ex))); return; }
                    Enqueue(it, new DirPair { Src = Path.GetDirectoryName(it.SrcFull), Dst = it.DestFull, NoReplace = it.NoReplace }, Path.GetFileName(it.SrcFull), len, fi.LastWriteTimeUtc, rename);
                    return;
                }

                if (!Directory.Exists(L(it.SrcFull))) throw new DirectoryNotFoundException("the folder is not there any more");
                it.Dirs = new List<DirMeta>();
                var stack = new Stack<DirPair>();
                stack.Push(new DirPair { Src = it.SrcFull, Dst = it.Target, NoReplace = it.NoReplace });
                while (stack.Count > 0)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    DirPair d = stack.Pop();
                    try
                    {
                        bool existed = Directory.Exists(L(d.Dst));
                        Directory.CreateDirectory(L(d.Dst));
                        if (!existed)
                        {
                            var si = new DirectoryInfo(L(d.Src));
                            it.Dirs.Add(new DirMeta { Dst = d.Dst, Attr = si.Attributes, Mtime = si.LastWriteTimeUtc });
                        }
                    }
                    catch (Exception ex) { Problem(it, Said.Of(Lang.K("could not make the folder {0}: {1}"), d.Dst, Plain(ex))); continue; }
                    try
                    {
                        // Two names that differ only by upper/lower case (possible in case-sensitive folders) land on ONE
                        // name at the destination. Windows lists them next to each other: flag both, so neither replaces the other.
                        string prevName = null;
                        FileTask prevTask = null;
                        DirPair prevDir = null;
                        foreach (Entry e in List(L(d.Src)))
                        {
                            if (IsExcluded(e.Name)) { Interlocked.Increment(ref ExcludedCount); continue; }
                            bool clash = prevName != null && string.Equals(prevName, e.Name, StringComparison.OrdinalIgnoreCase);
                            if (clash)
                            {
                                if (prevTask != null) prevTask.NoReplace = true;
                                if (prevDir != null) prevDir.NoReplace = true;
                            }
                            else { prevTask = null; prevDir = null; }
                            prevName = e.Name;
                            if (e.Dir)
                            {
                                if (e.Link)
                                {
                                    Interlocked.Increment(ref Links);
                                    Remark("link left in place, not followed: " + Path.Combine(d.Src, e.Name));
                                }
                                else
                                {
                                    var sub = new DirPair { Src = Path.Combine(d.Src, e.Name), Dst = Path.Combine(d.Dst, e.Name), NoReplace = d.NoReplace || clash };
                                    stack.Push(sub);
                                    prevDir = sub;
                                }
                            }
                            else if (e.Link && IsLinkFile(Path.Combine(d.Src, e.Name)))
                            {
                                Interlocked.Increment(ref Links);
                                Remark("link left in place, not followed: " + Path.Combine(d.Src, e.Name));
                            }
                            else
                            {
                                FileTask task = Enqueue(it, d, e.Name, e.Size, e.Mtime, rename);
                                if (clash) task.NoReplace = true;
                                prevTask = task;
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Problem(it, Said.Of(Lang.K("could not read the folder {0}: {1}"), d.Src, Plain(ex))); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Problem(it, Said.Of(Lang.K("could not list {0}: {1}"), it.SrcFull, Plain(ex))); }
            finally
            {
                it.Produced = true;
                if (Volatile.Read(ref it.Pending) == 0) TryFinish(it, false);
            }
        }

        // ---------------------------------------------------------------- workers

        void Worker(int slot, BlockingCollection<FileTask> q)
        {
            var meter = new Meter();
            try
            {
                foreach (FileTask t in q.GetConsumingEnumerable(cts.Token))
                {
                    gate.Wait(cts.Token);
                    Process(t, slot, meter);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Say(3, Said.Of(Lang.K("copying stopped on part of a line: {0}. see the log"), Plain(ex))); }
            finally { SetCurrent(slot, null); }
        }

        void SetCurrent(int slot, string value)
        {
            string[] cur = Current;
            if (slot < cur.Length) cur[slot] = value;
        }

        // xfer: these bytes (and this time) were really copied, the time-left estimate may learn from them
        void Account(Meter m, long deltaBytes, bool xfer)
        {
            long now = Stopwatch.GetTimestamp();
            Interlocked.Add(ref ClsTicks[m.Cls], now - m.Mark);
            if (xfer) Interlocked.Add(ref ClsXferTicks[m.Cls], now - m.Mark);
            m.Mark = now;
            if (deltaBytes != 0)
            {
                m.Counted += deltaBytes;
                Interlocked.Add(ref DoneBytes, deltaBytes);
                Interlocked.Add(ref m.Item.DoneBytes, deltaBytes);
                Interlocked.Add(ref ClsDoneBytes[m.Cls], deltaBytes);
                if (xfer) Interlocked.Add(ref ClsXferBytes[m.Cls], deltaBytes);
            }
        }

        static bool IsBusy(Exception ex)
        {
            var w = ex as Win32Exception;
            int code = w != null ? w.NativeErrorCode : (ex is IOException ? ex.HResult & 0xFFFF : 0);
            return code == 32 || code == 33;
        }

        void Process(FileTask t, int slot, Meter m)
        {
            HaulItem it = t.Item;
            string src = Path.Combine(t.Dir.Src, t.Name);
            string dst = Path.Combine(t.Dir.Dst, t.Name);
            SetCurrent(slot, src);
            m.Item = it; m.Cls = ClassOf(t.Size); m.Counted = 0; m.Mark = Stopwatch.GetTimestamp();
            bool cancelled = false, transferred = false;
            try
            {
                Outcome o;
                for (int attempt = 0; ; attempt++)
                {
                    try { o = Transfer(t, src, dst, m); break; }
                    catch (Exception ex) when (IsBusy(ex) && attempt < 3 && !cts.IsCancellationRequested)
                    {
                        Account(m, -m.Counted, true);      // the file is in use: wait a little and try again
                        Thread.Sleep(350);
                        m.Mark = Stopwatch.GetTimestamp();
                    }
                }
                if (o == Outcome.Done) { Interlocked.Increment(ref DoneFiles); Interlocked.Increment(ref it.DoneFiles); transferred = true; }
                else { Interlocked.Increment(ref Skipped); Interlocked.Increment(ref it.Skipped); }
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (StopRun ex)
            {
                Problem(it, CouldNot(it, src, ex.W));
                fatalSaid = ex.W;
                Fatal = ex.W.En;
                cts.Cancel();
            }
            catch (Exception ex) { Problem(it, CouldNot(it, src, Plain(ex))); }
            finally
            {
                if (!cancelled)
                {
                    Account(m, t.Size - m.Counted, transferred);      // skipped or failed: done for the progress bar, not for the estimate
                    Interlocked.Increment(ref ClsDoneFiles[m.Cls]);
                    if (transferred) Interlocked.Increment(ref ClsXferFiles[m.Cls]);
                }
                SetCurrent(slot, null);
                if (Interlocked.Decrement(ref it.Pending) == 0 && it.Produced) TryFinish(it, false);
            }
        }

        static Said CouldNot(HaulItem it, string src, Said why)
        {
            return it.Mode == HaulMode.Move ? Said.Of(Lang.K("could not move {0}: {1}"), src, why) : Said.Of(Lang.K("could not copy {0}: {1}"), src, why);
        }

        Exception Win(int err)
        {
            if (err == Native.ERROR_DISK_FULL || err == Native.ERROR_HANDLE_DISK_FULL) return new StopRun(Said.Of(Lang.K("the drive it goes to is full: free some space, then press start")));
            return new Win32Exception(err);
        }

        Outcome Transfer(FileTask t, string src, string dst, Meter m)
        {
            bool move = t.Item.Mode == HaulMode.Move;

            if (t.Rename)
            {
                if (Native.MoveFileExW(Native.Long(src), Native.Long(dst), 0)) return Outcome.Done;
                int err = Marshal.GetLastWin32Error();
                if (err == Native.ERROR_ALREADY_EXISTS || err == Native.ERROR_FILE_EXISTS) return Conflict(t, src, dst, m);
                if (err != Native.ERROR_NOT_SAME_DEVICE) throw Win(err);
                t.Rename = false;                       // a mounted folder: not the same drive after all, copy instead
            }

            bool big = t.Size >= opt.BigFile;
            if (big && (File.Exists(L(dst)) || Directory.Exists(L(dst)))) return Conflict(t, src, dst, m);
            string made;
            int e = CopyRaw(t, src, ref dst, big, false, false, m, out made);
            if (IsExists(e)) return Conflict(t, src, dst, m);
            if (e != 0) throw Win(e);
            AfterCopy(t, src, dst, move, made);
            return Outcome.Done;
        }

        static bool IsExists(int err) { return err == Native.ERROR_FILE_EXISTS || err == Native.ERROR_ALREADY_EXISTS; }

        // Returns 0 or the Windows error code. viaTemp: write "<name>.<random>.hauler-part" first, rename when complete.
        // keepBoth: when the final name was taken in the meantime (another worker), the next free name is used; dst says which.
        // made: the identity of the file this call created at dst (null when it replaced one, or did not create one).
        int CopyRaw(FileTask t, string src, ref string dst, bool viaTemp, bool replace, bool keepBoth, Meter m, out string made)
        {
            made = null;
            int cancel = 0;
            string createdId = null;
            if (!viaTemp)
            {
                // the progress routine is only used to learn which file was created, for the clean-up after a failure
                Native.CopyProgressRoutine note = (total, done, streamSize, streamDone, streamNo, reason, hSrc, hDst, data) =>
                {
                    if (createdId == null && reason == 1) createdId = Native.IdOfHandle(hDst);
                    return Native.PROGRESS_CONTINUE;
                };
                bool done1 = Native.CopyFileExW(L(src), L(dst), note, IntPtr.Zero, ref cancel, Native.COPY_FILE_FAIL_IF_EXISTS);
                int err1 = done1 ? 0 : Marshal.GetLastWin32Error();
                GC.KeepAlive(note);
                if (err1 == 0) { made = createdId; return 0; }
                if (!IsExists(err1) && createdId != null) RemoveOwn(dst, createdId);    // a short file of ours must not stay
                return err1;
            }

            // a name nobody else has: "<name>.<random>.hauler-part" (short form when the name is already very long)
            string id = Guid.NewGuid().ToString("N").Substring(0, 10);
            string tmp = Path.GetFileName(dst).Length <= 200 ? dst + "." + id + PartSuffix : Path.Combine(Path.GetDirectoryName(dst), "~" + id + PartSuffix);
            uint flags = Native.COPY_FILE_FAIL_IF_EXISTS | (t.Size >= opt.Unbuffered ? Native.COPY_FILE_NO_BUFFERING : 0);
            Native.CopyProgressRoutine cb = null;
            bool live = t.Size >= opt.BigFile;
            {
                long last = 0;
                cb = (total, done, streamSize, streamDone, streamNo, reason, hSrc, hDst, data) =>
                {
                    if (createdId == null && reason == 1) createdId = Native.IdOfHandle(hDst);
                    if (!live) return Native.PROGRESS_CONTINUE;
                    try
                    {
                        long delta = done - last;
                        last = done;
                        Account(m, delta, true);
                        if (cts.IsCancellationRequested) return Native.PROGRESS_CANCEL;
                        if (!gate.IsSet)
                        {
                            gate.Wait(cts.Token);
                            m.Mark = Stopwatch.GetTimestamp();       // the pause does not count as work
                        }
                    }
                    catch (OperationCanceledException) { return Native.PROGRESS_CANCEL; }
                    catch { }
                    return Native.PROGRESS_CONTINUE;
                };
            }

            bool ok = Native.CopyFileExW(L(src), L(tmp), cb, IntPtr.Zero, ref cancel, flags);
            int err = ok ? 0 : Marshal.GetLastWin32Error();
            GC.KeepAlive(cb);
            if (!ok)
            {
                if (!IsExists(err)) TryDelete(tmp);     // only ever delete OUR temp file
                else err = 82;                          // not a name clash of the real file
                cts.Token.ThrowIfCancellationRequested();
                return err;
            }
            string wanted = dst;
            err = Rename(tmp, dst, replace);
            for (int n = 0; keepBoth && IsExists(err) && n < 50; n++)
            {
                dst = FreeName(wanted);                 // another worker took that name a moment ago: the next free one
                err = Rename(tmp, dst, false);
            }
            if (err != 0) TryDelete(tmp);
            else if (!replace) made = createdId;
            return err;
        }

        static int Rename(string from, string to, bool replace)
        {
            uint flags = replace ? Native.MOVEFILE_REPLACE_EXISTING : 0;
            if (Native.MoveFileExW(L(from), L(to), flags)) return 0;
            int err = Marshal.GetLastWin32Error();
            if (replace && err == Native.ERROR_ACCESS_DENIED)
            {
                FileAttributes? before = null;
                try { before = File.GetAttributes(L(to)); File.SetAttributes(L(to), FileAttributes.Normal); } catch { }      // a read-only file in the way
                bool ok = Native.MoveFileExW(L(from), L(to), flags);
                err = ok ? 0 : Marshal.GetLastWin32Error();
                if (!ok && before != null) { try { File.SetAttributes(L(to), before.Value); } catch { } }      // not replaced: as it was
            }
            return err;
        }

        // Called after a copy reported success. In move mode this is the gate before the original is removed.
        // made: the identity of the copy when this run created it; if a check fails, that copy is removed again
        // (only that file, and only while the original is still there), so a later run cannot take it as complete.
        void AfterCopy(FileTask t, string src, string dst, bool move, string made)
        {
            try
            {
                if (FailAfterCopy != null && FailAfterCopy(src)) throw new IOException("test: the step after the copy failed");
                if (opt.FullVerify)
                {
                    FlushDest(dst);       // on the disk for real, then compared byte by byte
                    if (!SameContent(src, dst)) throw new OwnError(Said.Of(Lang.K("the copy does not match the original (original kept)")));
                }
                if (move)
                {
                    var now = new FileInfo(L(src));
                    if (now.Length != t.Size || now.LastWriteTimeUtc != t.Mtime)
                        throw new OwnError(Said.Of(Lang.K("it changed while it was being moved (original kept; use 'newer wins' and start again)")));
                    if (new FileInfo(L(dst)).Length != now.Length) throw new OwnError(Said.Of(Lang.K("the copy has a different size (original kept)")));
                }
            }
            catch
            {
                if (made != null && File.Exists(L(src))) RemoveOwn(dst, made);
                throw;
            }
            if (move) DeleteSource(src);
        }

        // Deletes a file this run created, and only if it is still that very file.
        void RemoveOwn(string path, string id)
        {
            try
            {
                if (id == null || Native.IdOfPath(path) != id) return;
                TryDelete(path);
                if (!File.Exists(L(path))) Remark("an unfinished copy was removed again: " + path);
            }
            catch { }
        }

        static void FlushDest(string dst)
        {
            try { Native.Flush(dst); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == Native.ERROR_ACCESS_DENIED)
            {
                FileAttributes a = File.GetAttributes(L(dst));
                if ((a & FileAttributes.ReadOnly) == 0) throw;
                File.SetAttributes(L(dst), a & ~FileAttributes.ReadOnly);       // a read-only copy: open it for a moment
                try { Native.Flush(dst); }
                finally { File.SetAttributes(L(dst), a); }
            }
        }

        Outcome Conflict(FileTask t, string src, string dst, Meter m)
        {
            bool move = t.Item.Mode == HaulMode.Move;
            var di = new FileInfo(L(dst));
            if (!di.Exists) throw new OwnError(Said.Of(Lang.K("a folder with the same name is in the way")));

            // Is the file "already there" in fact the SAME file, reached by another road (a link, a subst drive)?
            // Then there is nothing to copy, and deleting the "original" would delete the only copy.
            bool? identical = Native.SameFile(src, dst);
            if (identical == true) { Remark("where it comes from and where it goes are the same file, left alone: " + src); return Outcome.Skipped; }
            if (identical == null && move) { Remark("could not tell if the file where it goes is this very file, original kept: " + src); return Outcome.Skipped; }

            bool sameLook = di.Length == t.Size && Math.Abs((di.LastWriteTimeUtc - t.Mtime).TotalSeconds) <= 2;
            if (sameLook && (!move || SameContent(src, dst)))
            {
                if (move) DeleteSource(src);        // the very same file is already there
                return Outcome.Skipped;
            }

            ExistsPolicy p = opt.Exists;
            if (p == ExistsPolicy.Newer) p = t.Mtime > di.LastWriteTimeUtc.AddSeconds(2) ? ExistsPolicy.Replace : ExistsPolicy.Skip;
            if (p == ExistsPolicy.Replace && t.NoReplace) p = ExistsPolicy.KeepBoth;      // never replace a file this same run put there
            if (p == ExistsPolicy.Skip)
            {
                if (move) Remark("original kept, a different file is already there: " + src);
                return Outcome.Skipped;
            }

            bool replace = p == ExistsPolicy.Replace;
            // "keep both": FreeName and the copy are two steps, another worker may take the same "(2)" name in between.
            // Windows then answers "file exists": try again with the next free name.
            for (int attempt = 0; ; attempt++)
            {
                string target = replace ? dst : FreeName(dst);
                if (t.Rename)
                {
                    int err = Rename(src, target, replace);
                    if (err == 0) { if (replace) Interlocked.Increment(ref Replaced); return Outcome.Done; }
                    if (!replace && IsExists(err) && attempt < 50) continue;
                    if (err != Native.ERROR_NOT_SAME_DEVICE) throw Win(err);
                    t.Rename = false;
                }
                string made;
                int e = CopyRaw(t, src, ref target, replace || t.Size >= opt.BigFile, replace, !replace, m, out made);
                if (!replace && IsExists(e) && attempt < 50) continue;
                if (e != 0) throw Win(e);
                if (replace) Interlocked.Increment(ref Replaced);      // the old file is gone from here on, whatever comes next
                AfterCopy(t, src, target, move, made);
                return Outcome.Done;
            }
        }

        static string FreeName(string path)
        {
            string dir = Path.GetDirectoryName(path), stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int n = 2; n < 100000; n++)
            {
                string candidate = Path.Combine(dir, stem + " (" + n + ")" + ext);
                if (!File.Exists(L(candidate)) && !Directory.Exists(L(candidate))) return candidate;
            }
            throw new OwnError(Said.Of(Lang.K("no free name left")));
        }

        // "x." or "x ": most Windows calls trim the end of such a name and reach "x" instead
        public static bool OddName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Trim('.').Length == 0) return false;      // "." and ".." are not names
            char last = name[name.Length - 1];
            return last == '.' || last == ' ';
        }

        static bool IsLinkFile(string path)
        {
            try { return new FileInfo(L(path)).LinkTarget != null; }
            catch { return false; }
        }

        public static Said LinksText(int n)
        {
            return Said.N(n, Lang.K("{0} link left out: links are not followed"), Lang.K("{0} links left out: links are not followed"), Val.Count(n));
        }

        // The real final path of a folder that may not exist yet: the deepest part that exists, resolved, plus the rest.
        static string RealPath(string path)
        {
            string tail = "";
            for (string p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            {
                if (Directory.Exists(L(p)))
                {
                    string f = Native.FinalPath(p);
                    if (f == null) return null;
                    return tail.Length == 0 ? f : Path.Combine(f, tail);
                }
                string leaf = Path.GetFileName(p);
                if (string.IsNullOrEmpty(leaf)) return null;
                tail = tail.Length == 0 ? leaf : Path.Combine(leaf, tail);
            }
            return null;
        }

        bool SameContent(string a, string b)
        {
            byte[] x = ArrayPool<byte>.Shared.Rent(1 << 20), y = ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                using (var fa = new FileStream(L(a), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                using (var fb = new FileStream(L(b), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                {
                    if (fa.Length != fb.Length) return false;
                    while (true)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        if (!gate.IsSet) gate.Wait(cts.Token);      // pause holds the comparing too (the drive goes quiet)
                        int n = Fill(fa, x), k = Fill(fb, y);
                        if (n != k) return false;
                        if (n == 0) return true;
                        if (!x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(x);
                ArrayPool<byte>.Shared.Return(y);
            }
        }

        static int Fill(FileStream f, byte[] buffer)
        {
            int total = 0;
            while (total < (1 << 20))
            {
                int n = f.Read(buffer, total, (1 << 20) - total);
                if (n == 0) break;
                total += n;
            }
            return total;
        }

        // The only place a source FILE is removed. Called only after its copy is confirmed.
        static void DeleteSource(string src)
        {
            string l = L(src);
            try { File.Delete(l); }
            catch (UnauthorizedAccessException)
            {
                FileAttributes before = File.GetAttributes(l);
                File.SetAttributes(l, FileAttributes.Normal);     // read-only file
                try { File.Delete(l); }
                catch
                {
                    try { File.SetAttributes(l, before); } catch { }      // still there: put its attributes back
                    throw;
                }
            }
        }

        static void TryDelete(string path)
        {
            string l = L(path);
            try
            {
                if (!File.Exists(l)) return;
                File.SetAttributes(l, FileAttributes.Normal);
                File.Delete(l);
            }
            catch { }
        }

        // ---------------------------------------------------------------- finishing

        void TryFinish(HaulItem it, bool final)
        {
            if (it.State == "failed") return;
            if (cts.IsCancellationRequested)
            {
                if (final && Interlocked.Exchange(ref it.Finished, 1) == 0) it.State = "cancelled";
                return;
            }
            if (!final && !(it.Produced && Volatile.Read(ref it.Pending) == 0)) return;
            if (Interlocked.Exchange(ref it.Finished, 1) != 0) return;

            bool move = it.Mode == HaulMode.Move;
            if (it.Dirs != null) CopyFolderLook(it.Dirs);
            if (move && it.IsDir && !it.InstantDone) RemoveEmptyDirs(it.SrcFull);
            it.State = it.Failed > 0 ? "problems" : "done";
            Say(it.Failed > 0 ? 3 : 1, it.Failed > 0 ? Said.Of(Lang.K("done with problems  {0}  ({1})"), it.SrcFull, DoneText(it))
                                                      : Said.Of(Lang.K("done  {0}  ({1})"), it.SrcFull, DoneText(it)));
        }

        // what a finished line did: "3,201 copied  ·  12.4 GB  ·  2 already there"
        public static Said DoneText(HaulItem it)
        {
            if (it.InstantDone) return Said.Of(Lang.K("moved instantly (same drive)"));
            Said s = (it.Mode == HaulMode.Move ? Said.Of(Lang.K("{0} moved"), Val.Count(it.DoneFiles)) : Said.Of(Lang.K("{0} copied"), Val.Count(it.DoneFiles)))
                     + Said.Of(Lang.K("  ·  {0}"), Val.Size(it.TotalBytes));
            if (it.Skipped > 0) s += Said.Of(Lang.K("  ·  {0} already there"), Val.Count(it.Skipped));
            if (it.Failed > 0) s += Said.Of(Lang.K("  ·  {0} failed"), Val.Count(it.Failed));
            return s;
        }

        // The folders this run created get the attributes (hidden, read-only, system) and the date of their source,
        // deepest first, once everything inside them is done (writing into a folder changes its date).
        static void CopyFolderLook(List<DirMeta> dirs)
        {
            const FileAttributes Mask = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;
            for (int i = dirs.Count - 1; i >= 0; i--)
            {
                DirMeta d = dirs[i];
                string l = L(d.Dst);
                try { Directory.SetLastWriteTimeUtc(l, d.Mtime); } catch { }
                try
                {
                    FileAttributes want = d.Attr & Mask;
                    if ((File.GetAttributes(l) & Mask) != want) File.SetAttributes(l, want == 0 ? FileAttributes.Normal : want);
                }
                catch { }
            }
        }

        // Removes folders that are EMPTY, deepest first. Never recursive, never follows links.
        static void RemoveEmptyDirs(string dir)
        {
            string l = L(dir);
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(l))
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                    RemoveEmptyDirs(sub);
                }
            }
            catch { }
            try { Directory.Delete(l, false); }
            catch (UnauthorizedAccessException)
            {
                try
                {
                    var info = new DirectoryInfo(l);
                    if ((info.Attributes & FileAttributes.ReadOnly) != 0 && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        info.Attributes &= ~FileAttributes.ReadOnly;
                        try { Directory.Delete(l, false); }
                        catch { try { info.Attributes |= FileAttributes.ReadOnly; } catch { } }      // not empty after all: as it was
                    }
                }
                catch { }
            }
            catch { }
        }

        // ---------------------------------------------------------------- paths

        public static string Norm(string p)
        {
            string raw = p.Trim().Trim('"');
            if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) raw = @"\\" + raw.Substring(8);
            else if (raw.StartsWith(@"\\?\", StringComparison.Ordinal)) raw = raw.Substring(4);
            string full = Path.GetFullPath(raw);
            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static bool Inside(string child, string parent)
        {
            return child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool SameVolume(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);
        }
    }

    // Time left, worked out per size class: tiny and small files cost time per FILE (opening, creating, closing),
    // medium and large files cost time per BYTE. Each cost is measured on the work just done, and applied to what
    // is left of that class. Large files run on their own threads, so they are a separate line.
    public sealed class EtaModel
    {
        public double Seconds = -1;                                        // smoothed; -1 = not known yet
        public double Raw = -1;                                            // the unsmoothed value
        public readonly double[] ClassSeconds = new double[Engine.Classes];
        public readonly double[] ClassRate = new double[Engine.Classes];   // files/s (tiny, small) or bytes/s (medium, large)
        public readonly long[] ClassLeftFiles = new long[Engine.Classes];
        public readonly long[] ClassLeftBytes = new long[Engine.Classes];
        public double Parallel;                                            // files really worked on at once

        // Files, Bytes, Ticks: only what was really copied or moved (a skipped file costs almost nothing and would make
        // the rest look far too quick). Handled: every file dealt with, for what is left.
        struct Snap { public double T; public long[] Files, Bytes, Ticks, AllTicks, Handled, HandledBytes; }
        readonly Queue<Snap> window = new Queue<Snap>();
        const double Span = 20;
        double finishAt = -1;

        public void Update(Engine e)
        {
            double now = e.ActiveSeconds;
            var s = new Snap
            {
                T = now, Files = (long[])e.ClsXferFiles.Clone(), Bytes = (long[])e.ClsXferBytes.Clone(), Ticks = (long[])e.ClsXferTicks.Clone(),
                AllTicks = (long[])e.ClsTicks.Clone(), Handled = (long[])e.ClsDoneFiles.Clone(), HandledBytes = (long[])e.ClsDoneBytes.Clone()
            };
            window.Enqueue(s);
            while (window.Count > 2 && now - window.Peek().T > Span) window.Dequeue();
            Snap old = window.Peek();
            double wall = now - old.T;
            double tps = Stopwatch.Frequency;

            var cost = new double[Engine.Classes];      // worker seconds per file (0,1) or per byte (2,3)
            var known = new bool[Engine.Classes];
            for (int c = 0; c < Engine.Classes; c++)
            {
                double wTicks = s.Ticks[c] - old.Ticks[c], wFiles = s.Files[c] - old.Files[c], wBytes = s.Bytes[c] - old.Bytes[c];
                if (c < 2)
                {
                    if (wFiles >= 8 && wTicks > 0) { cost[c] = wTicks / tps / wFiles; known[c] = true; }
                    else if (s.Files[c] >= 1 && s.Ticks[c] > 0) { cost[c] = s.Ticks[c] / tps / s.Files[c]; known[c] = true; }
                }
                else
                {
                    if (wBytes >= (4L << 20) && wTicks > 0) { cost[c] = wTicks / tps / wBytes; known[c] = true; }
                    else if (s.Bytes[c] >= (1L << 20) && s.Ticks[c] > 0) { cost[c] = s.Ticks[c] / tps / s.Bytes[c]; known[c] = true; }
                }
            }

            // classes not seen yet borrow from the nearest one that was
            double allBytes = 0, allTicks = 0;
            for (int c = 0; c < Engine.Classes; c++) { allBytes += s.Bytes[c]; allTicks += s.Ticks[c]; }
            double perByte = known[2] ? cost[2] : known[3] ? cost[3] : (allBytes > 0 && allTicks > 0 ? allTicks / tps / allBytes : 1.0 / (150L << 20));
            if (!known[2]) cost[2] = perByte;
            if (!known[3]) cost[3] = known[2] ? cost[2] : perByte;
            if (!known[0]) cost[0] = known[1] ? cost[1] * 0.6 : 0.004;
            if (!known[1]) cost[1] = known[0] ? cost[0] * 1.6 : 0.006;

            double normTicks = 0, bigTicks = s.AllTicks[3] - old.AllTicks[3];          // how many workers are busy: all their work counts
            for (int c = 0; c < 3; c++) normTicks += s.AllTicks[c] - old.AllTicks[c];
            double par = wall > 0.5 && normTicks > 0 ? normTicks / tps / wall : e.Workers * 0.85;
            par = Math.Max(0.5, Math.Min(par, Math.Max(1, e.Workers)));
            double bigPar = wall > 0.5 && bigTicks > 0 ? bigTicks / tps / wall : e.BigWorkers;
            bigPar = Math.Max(0.5, Math.Min(bigPar, Math.Max(1, e.BigWorkers)));
            Parallel = par;

            double normal = 0, large = 0;
            for (int c = 0; c < Engine.Classes; c++)
            {
                long leftFiles = Math.Max(0, Volatile.Read(ref e.ClsTotalFiles[c]) - s.Handled[c]);
                long leftBytes = Math.Max(0, Volatile.Read(ref e.ClsTotalBytes[c]) - s.HandledBytes[c]);
                ClassLeftFiles[c] = leftFiles;
                ClassLeftBytes[c] = leftBytes;
                double work = c < 2 ? leftFiles * cost[c] : leftBytes * cost[c];
                double p = c == 3 ? bigPar : par;
                ClassSeconds[c] = work / p;
                ClassRate[c] = cost[c] > 0 ? p / cost[c] : 0;
                if (c == 3) large += work / p; else normal += work / p;
            }

            Raw = Math.Max(normal, large);        // the two groups run side by side
            // smooth the FINISH time, not the time left: the time left shrinks by itself every second
            double finish = now + Raw;
            if (finishAt < 0) finishAt = finish;
            else
            {
                double shown = Math.Max(1, finishAt - now);
                double k = Math.Abs(finish - finishAt) > 0.35 * shown ? 0.45 : 0.2;
                finishAt += (finish - finishAt) * k;
            }
            Seconds = Math.Max(0, finishAt - now);
        }
    }
}
