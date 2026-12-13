using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Finder
{
    // One copy in a group of duplicates.
    public sealed class DupCopy
    {
        public int Part, Id;
        public string Path = "";
        public uint Time;
        public Kind Kind;
        public bool SameFile;           // the same physical file as a copy above, under another name (a hard link): frees nothing
        public uint Volume;             // who it is, and its exact changed time, when it was looked at (checked again before a delete)
        public ulong Index;
        public long Ticks;
        public long ChangeTicks;        // the NTFS change time when it was looked at (moves with every write)
        public Store From;              // the reading it came from (a later reading has other numbers)
    }

    // A group of files of the same size. LIKELY (Proven = false): their quick looks (start, middle, end and more)
    // match, the whole content is not read yet: shown at once, marked "not proven yet", never deleted from.
    // PROVEN: the SHA-256 of their whole content is the same.
    public sealed class DupGroup
    {
        public long Size;
        public byte[] Hash;             // the whole content (proven only)
        public byte[] Quick;            // the quick look they share: the group keeps its place and open state by it
        public volatile bool Proven;    // false until the whole content proved it (a group made without it can never be deleted from)
        public int Samples = 3;         // how many places its quick look sampled
        public List<DupCopy> Copies = new List<DupCopy>();
        public int Distinct;            // how many really different files (the same file under two names counts once)
        public long Waste { get { return Size * Math.Max(0, Distinct - 1); } }
        internal object SetRef;         // the set it came from (to prove it now)
    }

    // What was looked at and proven, kept between runs in <data>\dupes.hashes (after the review, 2026-12-12):
    //   - keyed by the file's identity (volume id and serial + file index), and only used again when the exact path (ordinal, a
    //     64-bit hash of it), the size, the "changed" time AND the NTFS change time are all still the same (a program can
    //     put the "changed" date back after writing; the change time moves with every write). No change time = not kept.
    //   - one fixed-size record per file in memory (no string, no object): about 90 bytes instead of about 300.
    //   - the file is append-only: new records are added at its end in the background (never on the window's thread,
    //     never the whole file under the lock); it is compacted (rewritten) when it holds twice what is live.
    //   - older files are not used: their files are proven again (1 and 2: no change time; 3: keyed by the volume serial
    //     alone, which a cloned drive shares; from round 3 the key holds the volume's own id too).
    public static class HashBook
    {
        public sealed class Entry
        {
            public byte[] Quick;        // 16 bytes
            public byte QuickN = 3;     // how many places the quick look sampled (3, or 8 for big files on an SSD)
            public byte[] Full;         // 32 bytes, or null
        }

        struct Rec
        {
            public ulong PathHash, Q0, Q1;
            public long Size, Write, Change;
            public int Full;            // index into fulls, -1 = no whole-content hash
            public byte QuickN;
        }

        struct Full32 { public ulong A, B, C, D; }

        const int Format = 4, RecBytes = 104;         // 4 (round 3): the volume key holds the volume's own id
        static readonly byte[] Head = Encoding.ASCII.GetBytes("FINDHASH");
        static Dictionary<(uint, ulong), Rec> book;
        static bool oldFile;                // the file on disk is of an older format (or damaged): the next write starts it afresh
        static List<Full32> fulls;
        static readonly object gate = new object(), fileGate = new object();
        static List<byte[]> pending = new List<byte[]>();
        static long onDisk;             // records in the file (live or not): for the compaction
        static Task writer = Task.CompletedTask;
        public static string LastError = "";

        public static string FilePath { get { return Path.Combine(AppPaths.Data, "dupes.hashes"); } }

        public static ulong PathHash(string path)
        {
            ulong h = 14695981039346656037UL;
            foreach (char ch in path) { h ^= ch; h *= 1099511628211UL; }
            return h;
        }

        static void Ensure() { if (book == null) Load(); }

        public static int Count { get { lock (gate) { Ensure(); return book.Count; } } }

        public static Entry Get(string path, uint volume, ulong index, long size, long write, long change)
        {
            if (change == 0) return null;
            lock (gate)
            {
                Ensure();
                Rec r;
                if (!book.TryGetValue((volume, index), out r)) return null;
                if (r.PathHash != PathHash(path) || r.Size != size || r.Write != write || r.Change != change) return null;
                var e = new Entry { Quick = new byte[16], QuickN = r.QuickN };
                BitConverter.TryWriteBytes(e.Quick.AsSpan(0, 8), r.Q0);
                BitConverter.TryWriteBytes(e.Quick.AsSpan(8, 8), r.Q1);
                if (r.Full >= 0)
                {
                    Full32 f = fulls[r.Full];
                    e.Full = new byte[32];
                    BitConverter.TryWriteBytes(e.Full.AsSpan(0, 8), f.A);
                    BitConverter.TryWriteBytes(e.Full.AsSpan(8, 8), f.B);
                    BitConverter.TryWriteBytes(e.Full.AsSpan(16, 8), f.C);
                    BitConverter.TryWriteBytes(e.Full.AsSpan(24, 8), f.D);
                }
                return e;
            }
        }

        public static void Put(string path, uint volume, ulong index, long size, long write, long change, byte[] quick, byte quickN, byte[] full)
        {
            if (change == 0 || quick == null || quick.Length < 16) return;            // without the change time nothing is kept
            lock (gate)
            {
                Ensure();
                ulong ph = PathHash(path);
                Rec old;
                bool same = book.TryGetValue((volume, index), out old) && old.PathHash == ph && old.Size == size && old.Write == write && old.Change == change;
                var r = new Rec { PathHash = ph, Size = size, Write = write, Change = change, QuickN = quickN, Q0 = BitConverter.ToUInt64(quick, 0), Q1 = BitConverter.ToUInt64(quick, 8), Full = -1 };
                if (full != null && full.Length >= 32)
                {
                    var f = new Full32 { A = BitConverter.ToUInt64(full, 0), B = BitConverter.ToUInt64(full, 8), C = BitConverter.ToUInt64(full, 16), D = BitConverter.ToUInt64(full, 24) };
                    if (same && old.Full >= 0) { fulls[old.Full] = f; r.Full = old.Full; }
                    else { fulls.Add(f); r.Full = fulls.Count - 1; }
                }
                else if (same) r.Full = old.Full;
                book[(volume, index)] = r;
                pending.Add(Bytes(1, volume, index, r));
            }
        }

        // a file deleted from the duplicates view: its proof goes too
        public static void Remove(uint volume, ulong index)
        {
            lock (gate)
            {
                Ensure();
                if (book.Remove((volume, index))) pending.Add(Bytes(2, volume, index, new Rec { Full = -1 }));
            }
        }

        static byte[] Bytes(byte kind, uint volume, ulong index, Rec r)
        {
            var b = new byte[RecBytes];
            var s = b.AsSpan();
            s[0] = kind;
            BitConverter.TryWriteBytes(s.Slice(1, 4), volume);
            BitConverter.TryWriteBytes(s.Slice(5, 8), index);
            BitConverter.TryWriteBytes(s.Slice(13, 8), r.PathHash);
            BitConverter.TryWriteBytes(s.Slice(21, 8), r.Size);
            BitConverter.TryWriteBytes(s.Slice(29, 8), r.Write);
            BitConverter.TryWriteBytes(s.Slice(37, 8), r.Change);
            s[45] = r.QuickN;
            BitConverter.TryWriteBytes(s.Slice(46, 8), r.Q0);
            BitConverter.TryWriteBytes(s.Slice(54, 8), r.Q1);
            if (r.Full >= 0 && fulls != null)
            {
                Full32 f = fulls[r.Full];
                s[62] = 1;
                BitConverter.TryWriteBytes(s.Slice(63, 8), f.A);
                BitConverter.TryWriteBytes(s.Slice(71, 8), f.B);
                BitConverter.TryWriteBytes(s.Slice(79, 8), f.C);
                BitConverter.TryWriteBytes(s.Slice(87, 8), f.D);
            }
            return b;
        }

        // the new records go to the end of the file, in the background (wait = only at close and in the tests)
        public static void Save(bool wait = false)
        {
            Task t;
            lock (gate)
            {
                writer = writer.ContinueWith(_ => Flush(), TaskScheduler.Default);
                t = writer;
            }
            if (wait) { try { t.Wait(30000); } catch { } }
        }

        static void Flush()
        {
            List<byte[]> mine;
            lock (gate)
            {
                if (pending.Count == 0 || book == null) return;
                mine = pending;
                pending = new List<byte[]>();
            }
            lock (fileGate)
            {
                try
                {
                    string file = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    // an older or damaged file is started afresh (before round 3 the new records were added to the end of an
                    // older file, whose head then hid them at every start)
                    bool fresh = oldFile || !File.Exists(file) || new FileInfo(file).Length < Head.Length + 4;
                    oldFile = false;
                    using (var fs = new FileStream(file, fresh ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.Read, 1 << 16))
                    {
                        if (fresh) { fs.Write(Head); fs.Write(BitConverter.GetBytes(Format)); onDisk = 0; }
                        foreach (byte[] b in mine) fs.Write(b);
                        fs.Flush(true);
                    }
                    onDisk += mine.Count;
                    LastError = "";
                    int live;
                    lock (gate) live = book.Count;
                    if (onDisk > 2L * live + 10_000) Compact();
                }
                catch (Exception ex) { LastError = ex.Message; lock (gate) pending.InsertRange(0, mine); }
            }
        }

        // rewrite the file with only what is live (under fileGate; the readers only wait for the copy of the records)
        static void Compact()
        {
            List<byte[]> all = new List<byte[]>();
            lock (gate) foreach (var kv in book) all.Add(Bytes(1, kv.Key.Item1, kv.Key.Item2, kv.Value));
            string file = FilePath, part = file + ".part";
            using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                fs.Write(Head);
                fs.Write(BitConverter.GetBytes(Format));
                foreach (byte[] b in all) fs.Write(b);
                fs.Flush(true);
            }
            File.Move(part, file, true);
            onDisk = all.Count;
        }

        // as after a restart: what is pending is written, then the next use loads the file again
        public static void Forget()
        {
            Save(true);
            lock (gate) { book = null; fulls = null; }
        }

        // under the gate: the file read once; a damaged or older file is not used (everything is proven again)
        static void Load()
        {
            book = new Dictionary<(uint, ulong), Rec>();
            fulls = new List<Full32>();
            onDisk = 0;
            oldFile = false;
            try
            {
                lock (fileGate)
                {
                    if (!File.Exists(FilePath)) return;
                    using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                    {
                        var head = new byte[Head.Length + 4];
                        if (fs.Read(head, 0, head.Length) != head.Length || !head.AsSpan(0, Head.Length).SequenceEqual(Head) || BitConverter.ToInt32(head, Head.Length) != Format) { oldFile = true; return; }
                        var b = new byte[RecBytes];
                        while (fs.Read(b, 0, RecBytes) == RecBytes)              // a record cut short at the end is simply left out
                        {
                            onDisk++;
                            uint vol = BitConverter.ToUInt32(b, 1);
                            ulong idx = BitConverter.ToUInt64(b, 5);
                            if (b[0] == 2) { book.Remove((vol, idx)); continue; }
                            if (b[0] != 1) continue;
                            var r = new Rec
                            {
                                PathHash = BitConverter.ToUInt64(b, 13), Size = BitConverter.ToInt64(b, 21), Write = BitConverter.ToInt64(b, 29), Change = BitConverter.ToInt64(b, 37),
                                QuickN = b[45], Q0 = BitConverter.ToUInt64(b, 46), Q1 = BitConverter.ToUInt64(b, 54), Full = -1
                            };
                            if (b[62] == 1)
                            {
                                fulls.Add(new Full32 { A = BitConverter.ToUInt64(b, 63), B = BitConverter.ToUInt64(b, 71), C = BitConverter.ToUInt64(b, 79), D = BitConverter.ToUInt64(b, 87) });
                                r.Full = fulls.Count - 1;
                            }
                            book[(vol, idx)] = r;
                        }
                    }
                }
            }
            catch { book = new Dictionary<(uint, ulong), Rec>(); fulls = new List<Full32>(); }
        }

        // the self-test measures the memory of a million records (made up: nothing is written)
        internal static object MadeUp(int n)
        {
            var d = new Dictionary<(uint, ulong), Rec>(n);
            for (int i = 0; i < n; i++) d[(7u, (ulong)i)] = new Rec { PathHash = (ulong)i * 31, Size = i, Write = i, Change = i, Q0 = (ulong)i, Q1 = (ulong)i, Full = -1, QuickN = 3 };
            return d;
        }
    }

    // what is being read right now (the working line shows it)
    public sealed class DupNow
    {
        public string Name = "", Drive = "";
        public int Copies;
        public long Size;
        public long Read;               // bytes of this file read so far
        public bool Quick;              // the quick look, not the whole file
        public bool Asked;              // he asked for this group (opened, selected, right-clicked, delete): it jumped the queue
    }

    // The plain words of the duplicates view that depend on numbers (kept apart so the self-test can check them).
    public static class DupWords
    {
        public static readonly string LongJobHint = Lang.K("a long one: the size filter \"over 100 MB\" shows the big duplicates in a fraction of the time");     // shown through Lang.T

        // "at most about 9 hours left at this speed": nothing before 10 seconds of reading, always rounded
        public static string Estimate(long bytesLeft, long bytesRead, double secondsReading)
        {
            if (secondsReading < 10 || bytesRead <= 0) return "";
            if (bytesLeft <= 0) return "";
            double speed = bytesRead / secondsReading;
            return Lang.F("at most {0} left", About(bytesLeft / speed));
        }

        // the time something takes, in words worked out from the size and the measured speed (round 3: before, anything
        // under 90 seconds was "about a minute", 781 KB and 4 GB alike)
        public static string About(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 10) return Lang.T("a few seconds");
            if (seconds < 45) return Lang.T("under a minute");
            return Lang.F("about {0}", Rounded(seconds));
        }

        public static string Rounded(double seconds)
        {
            if (seconds < 90) return Lang.T("a minute");
            double minutes = seconds / 60;
            if (minutes < 55)
            {
                int m = (int)Math.Round(minutes);
                if (m > 10) m = (int)(Math.Round(minutes / 5) * 5);
                return Lang.N(m, "{0} minute", "{0} minutes");
            }
            double hours = seconds / 3600;
            if (hours < 48)
            {
                int h = (int)Math.Round(hours);
                return h == 1 ? Lang.T("an hour") : Lang.N(h, "{0} hour", "{0} hours");
            }
            return Lang.N((int)Math.Round(hours / 24), "{0} day", "{0} days");
        }

        // the short note under the working line (its tooltip has the long one)
        public static string Explain(DupChecker c)
        {
            if (c == null || !c.Listed) return "";
            string s = Fmt.Pl(c.FilesTotal, Lang.T("{0} of {1} files share their size with another  ·  at most {2} to read", "one"), Lang.T("{0} of {1} files share their size with another  ·  at most {2} to read"),
                              Fmt.N(c.FilesTotal), Fmt.N(c.FilesInPlace), Fmt.Size(c.BytesTotal));
            if (c.Cloud > 0) s += "  ·  " + Fmt.Pl(c.Cloud, Lang.T("{0} only in the cloud, not read", "one"), Lang.T("{0} only in the cloud, not read"), Fmt.N(c.Cloud));
            // the time left is for what he asked to verify (nothing else is read whole)
            string est = "";
            if (c.Verifying && c.VerifyStartTicks > 0)
            {
                long read = Interlocked.Read(ref c.BytesRead) - c.VerifyStartBytes;
                est = Estimate(c.VerifyToRead - read, read, (DateTime.UtcNow.Ticks - c.VerifyStartTicks) / 1e7);
            }
            return est.Length > 0 ? s + "  ·  " + est : s;
        }

        // what the numbers are, in full
        public static string ExplainLong(DupChecker c)
        {
            if (c == null || !c.Listed) return "";
            return Lang.N(c.FilesTotal, "{0} file shares its exact size with another file: only those can be duplicates ({1} have a size of their own; folders are not counted). at most {2} to read; most of it is usually ruled out by a quick look.",
                          "{0} files share their exact size with another file: only those can be duplicates ({1} have a size of their own; folders are not counted). at most {2} to read; most of it is usually ruled out by a quick look.",
                          Fmt.N(c.FilesTotal), Fmt.N(c.UniqueFiles), Fmt.Size(c.BytesTotal));
        }

        // a job so big that the size filter is worth a word
        public static bool LongJob(DupChecker c, int sizeFilter)
        {
            return c != null && c.Listed && sizeFilter == 0 && (c.BytesTotal > 200L * 1024 * 1024 * 1024 || c.FilesTotal > 1_000_000);
        }

        // the working line: what it is on now, how fast, how far (one line)
        public static string Work(DupChecker c)
        {
            if (c == null) return "";
            if (!c.Listed) return Lang.T("looking for files of the same size…");
            var bits = new List<string>();
            DupNow n = c.Now;
            if (n != null && (!c.Done || c.Verifying))
            {
                string copies = Fmt.N(n.Copies), size = Fmt.Size(n.Size);
                string what = n.Asked ? Lang.F("verifying {0}  ({1} copies, {2} each)", n.Name, copies, size)
                            : n.Quick ? Lang.F("a quick look at {0}  ({1} copies, {2} each)", n.Name, copies, size)
                            : Lang.F("checking {0}  ({1} copies, {2} each)", n.Name, copies, size);
                if (!n.Quick && n.Size > 0) what += "  ·  " + Lang.Pct(((int)Math.Min(100, Interlocked.Read(ref n.Read) * 100 / n.Size)).ToString(CultureInfo.InvariantCulture));
                bits.Add(what + "  ·  " + n.Drive);
            }
            // honest numbers (round 3): during a verify only what THIS verify reads counts, and its speed is measured on
            // that alone; what a stopped verify had already read (it goes on from there) is said apart
            if (c.Verifying && c.VerifyStartTicks > 0)
            {
                long now = Interlocked.Read(ref c.BytesRead) - c.VerifyStartBytes;
                double secs = (DateTime.UtcNow.Ticks - c.VerifyStartTicks) / 1e7;
                if (secs >= 2 && now > 0) bits.Add(Lang.F("{0} a second", Fmt.Size((long)(now / secs))));
                bits.Add(Lang.F("{0} read", Fmt.Size(now)));
                long before = Interlocked.Read(ref c.VerifyResumed);
                if (before > 0) bits.Add(Lang.F("{0} already checked", Fmt.Size(before)));
            }
            else
            {
                if (c.SecondsReading >= 2 && c.BytesPerSecond > 0) bits.Add(Lang.F("{0} a second", Fmt.Size((long)c.BytesPerSecond)));
                bits.Add(Lang.F("{0} read", Fmt.Size(Interlocked.Read(ref c.BytesRead))));
            }
            int toVerify = c.VerifyTotal - c.VerifyDone, toLook = c.SetsTotal - c.SetsLooked;
            if (c.Verifying && toVerify > 0) bits.Add(Fmt.Pl(toVerify, Lang.T("{0} to verify", "one"), Lang.T("{0} to verify"), Fmt.N(toVerify)));
            else if (!c.Done && toLook > 0) bits.Add(Lang.N(toLook, "{0} set left", "{0} sets left", Fmt.N(toLook)));
            return string.Join("  ·  ", bits);
        }

        static string Proven(List<DupGroup> proven)
        {
            return proven.Count > 0 ? Lang.N(proven.Count, "{0} group proven  ·  {1} could be freed", "{0} groups proven  ·  {1} could be freed", Fmt.N(proven.Count), Fmt.Size(proven.Sum(g => g.Waste)))
                                    : Lang.T("nothing proven yet");
        }

        // the panel's title (round 3): one figure, what is proven; "not proven yet" is said beside the buttons
        public static string Title(IList<DupGroup> groups)
        {
            return Proven(groups.Where(g => g.Proven).ToList());
        }

        // the sums on top: proven and likely never mixed ("about" for anything not proven)
        public static string Sums(IList<DupGroup> groups)
        {
            var likely = groups.Where(g => !g.Proven).ToList();
            string p = Proven(groups.Where(g => g.Proven).ToList());
            if (likely.Count == 0) return p;
            return p + "   ·   " + Fmt.Pl(likely.Count, Lang.T("{0} likely  ·  about {1}", "one"), Lang.T("{0} likely  ·  about {1}"), Fmt.N(likely.Count), Fmt.Size(likely.Sum(g => g.Waste)));
        }
    }

    // Finds the duplicates among the files of the stores that fit a query, and PROVES them:
    //   1. candidates: files (never folders, links or empty files) of exactly the same size, from the reading (no disk)
    //   2. each file is opened (read only, sharing everything): it must still have the size and changed time of the
    //      reading; its identity (volume + file index) tells the same physical file under two names apart
    //   3. a quick look (64 KB at 3 places: start, middle, end; at 8 places for files over 100 MB when all of a set is
    //      on SSDs) throws out most different files cheaply. It runs AHEAD of the whole-file reads, for a batch of the
    //      biggest sets at a time. Files whose quick looks match are shown at once as a LIKELY group ("not proven yet").
    //   4. the SHA-256 of the WHOLE file, biggest waste first, or at once for a group he asks for: a likely group is then
    //      proven in place, loses the files that were not the same, or disappears ("looked alike but were not").
    // A stop answers at once and keeps what is proven and the quick looks. A hard disk is read one file at a time.
    public sealed class DupChecker
    {
        public const int Piece = 64 * 1024;
        public const int Batch = 2000;              // how far the quick looks run ahead of the whole-file reads (sets)
        public static long BigSampleFrom = 100L << 20;      // from this size, on SSDs, the quick look samples 8 places

        readonly IList<Store> stores;
        readonly IList<bool> hdd;
        readonly IList<int> disks;
        readonly Query q;
        readonly List<DupGroup> groups = new List<DupGroup>();
        readonly Dictionary<int, SemaphoreSlim> gates = new Dictionary<int, SemaphoreSlim>();
        readonly ConcurrentQueue<Set> asked = new ConcurrentQueue<Set>();
        CancellationTokenSource solo = new CancellationTokenSource();

        public long BytesRead, BytesTotal, BytesSettled;
        public int SetsLooked, FilesInPlace, UniqueFiles, FilesTotal, FilesDone, SetsTotal, SetsDone, Changed, Gone, Refused, FromBook, Workers, NotSame;
        public int Version;             // grows each time a group appears, is proven, or changes (the window redraws then)
        public volatile bool Done, Stopped, Listed;
        public double Seconds;
        public DateTime Started = DateTime.Now;
        public long FirstReadTicks;     // when the first byte was read (UTC ticks; 0 = not yet)
        public volatile DupNow Now;
        public int MaxAtOnce, MaxAtOnceOnHdd;           // how many files were read at the same moment (tests)
        public int SetsDoneAtFirstFull = -1, LikelyAtFirstFull = -1;    // at the first whole-file read (tests)
        public long BytesAtFirstFull = -1;
        public readonly List<DupGroup> ProvenOrder = new List<DupGroup>();  // in which order groups were proven (tests)
        public int Cloud;                               // files left out because they are only in the cloud (never read)
        int atOnce, atOnceHdd, firstFull;
        public Action<DupChecker> AfterSet;             // the self-test stops it after a few sets
        public static int SlowDownMs;                   // tests make each read slow (per 64 KB / 1 MB piece)
        public static ManualResetEventSlim HoldFull;    // tests hold every whole-file read here, to look at the likely groups

        [ThreadStatic] static bool servingAsked;

        public int Unchecked { get { return Changed + Gone + Refused; } }
        public int SetsLeft { get { return Math.Max(0, SetsTotal - SetsDone); } }
        public double SecondsReading { get { long t = Interlocked.Read(ref FirstReadTicks); return t == 0 ? 0 : (DateTime.UtcNow.Ticks - t) / 1e7; } }
        public double BytesPerSecond { get { double s = SecondsReading; return s <= 0 ? 0 : Interlocked.Read(ref BytesRead) / s; } }

        // disks: which physical disk each store is on (-1 = unknown); two hard-disk stores on one disk share one reader
        public DupChecker(IList<Store> stores, IList<bool> hdd, Query q, IList<int> disks = null)
        {
            this.stores = stores;
            this.hdd = hdd;
            this.q = q;
            this.disks = disks;
            for (int p = 0; p < stores.Count; p++)
                if (IsHdd(p)) { int k = DiskKey(p); if (!gates.ContainsKey(k)) gates[k] = new SemaphoreSlim(1, 1); }
        }

        bool IsHdd(int part) { return part < hdd.Count && hdd[part]; }
        int DiskKey(int part) { return disks != null && part < disks.Count && disks[part] >= 0 ? disks[part] : 100000 + part; }

        // the groups (likely and proven), biggest waste first
        public List<DupGroup> Groups()
        {
            lock (groups) return groups.OrderByDescending(g => g.Waste).ThenByDescending(g => g.Size).ToList();
        }

        // a copy was deleted: it leaves its group; a group left with one file disappears
        public void Remove(DupCopy c)
        {
            lock (groups)
            {
                foreach (DupGroup g in groups.Where(x => x.Copies.Contains(c)).ToList())
                {
                    var rest = new List<DupCopy>(g.Copies);
                    rest.Remove(c);
                    g.Copies = rest;
                    Recount(g);
                    if (g.Distinct < 2) groups.Remove(g);
                }
            }
            Interlocked.Increment(ref Version);
        }

        // a group put back to "not proven yet" (a copy changed since its proof, found at a delete) gets its own fresh set,
        // so "verify" proves it again (before round 3 its old set counted as done, and it stayed stuck). What was kept
        // about its files is dropped (it may be exactly what changed); who each file is and its quick look are read
        // afresh (a few small pieces, never a file only in the cloud). Not on the window's thread.
        public void Reopen(DupGroup g)
        {
            if (g == null) return;
            var set = new Set { Size = g.Size, Samples = g.Samples };
            var ones = new List<One>();
            var byId = new Dictionary<(uint, ulong), One>();
            foreach (DupCopy c in g.Copies)
            {
                HashBook.Remove(c.Volume, c.Index);
                if (Native.InCloud(c.Path)) { Interlocked.Increment(ref Cloud); continue; }
                uint vol;
                ulong idx;
                long len, change;
                DateTime w;
                try
                {
                    using (var fs = new FileStream(Store.Long(c.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                        if (!Native.FileIdentity(fs.SafeFileHandle, out vol, out idx, out len, out w, out change) || len != g.Size) continue;
                }
                catch { continue; }
                c.Volume = vol;
                c.Index = idx;
                c.Ticks = w.Ticks;
                c.ChangeTicks = change;
                One known;
                if (byId.TryGetValue((vol, idx), out known)) { c.SameFile = true; known.Aliases.Add(c); continue; }
                c.SameFile = false;
                byte[] quick = QuickLook(c.Path, g.Size, set.Samples);
                if (quick == null) continue;
                var one = new One { Copy = c, Volume = vol, Index = idx, Ticks = w.Ticks, Change = change, Quick = quick };
                byId[(vol, idx)] = one;
                ones.Add(one);
            }
            var candidates = ones.GroupBy(o => Convert.ToHexString(o.Quick)).Where(x => x.Count() >= 2).Select(x => x.ToList()).OrderByDescending(x => x.Count).ToList();
            lock (groups)
            {
                ProvenOrder.Remove(g);
                g.Proven = false;
                g.Hash = null;
                if (candidates.Count == 0) groups.Remove(g);             // no two copies look the same any more
                for (int k = 0; k < candidates.Count; k++)
                {
                    DupGroup target = k == 0 ? g : new DupGroup { Size = g.Size, Samples = set.Samples };
                    var list = new List<DupCopy>();
                    foreach (One o in candidates[k]) { list.Add(o.Copy); list.AddRange(o.Aliases); }
                    target.Copies = list;
                    target.Quick = candidates[k][0].Quick;
                    target.Distinct = candidates[k].Count;
                    target.SetRef = set;
                    set.Likely.Add(target);
                    if (k > 0) groups.Add(target);
                }
            }
            set.Candidates = candidates;
            set.LeftWaste = g.Size * candidates.Sum(x => x.Count - 1);
            Interlocked.Increment(ref Version);
        }

        // which copies are the same physical file (the first name of each is the copy, the others "same file as above")
        public static void Recount(DupGroup g)
        {
            var seen = new HashSet<(uint, ulong)>();
            foreach (DupCopy c in g.Copies) c.SameFile = !seen.Add((c.Volume, c.Index));
            g.Distinct = seen.Count;
        }

        sealed class Set
        {
            public long Size;
            public int Samples = 3;
            public List<long> Items = new List<long>();     // part << 32 | id
            public List<List<One>> Candidates;              // after the quick looks: the files that may still be the same
            public readonly HashSet<int> Finished = new HashSet<int>();     // candidate lists already proven (a stopped verify started again skips them)
            public List<DupGroup> Likely = new List<DupGroup>();
            public long LeftWaste;
            public int Claimed;                             // proving has begun (by the queue or because he asked)
            public TaskCompletionSource<bool> Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // he opened, selected or right-clicked a likely group, or wants to delete from it: it is proven next
        public void Ask(DupGroup g)
        {
            var s = g?.SetRef as Set;
            if (s == null || g.Proven || Volatile.Read(ref s.Claimed) != 0) return;
            asked.Enqueue(s);
        }

        // prove this group now (for a delete): the task ends when its set is settled (true) or the proving stopped (false)
        public Task<bool> ProveSoon(DupGroup g)
        {
            if (g == null) return Task.FromResult(false);
            if (g.Proven) return Task.FromResult(true);
            var s = g.SetRef as Set;
            if (s == null) return Task.FromResult(false);
            if (Volatile.Read(ref s.Claimed) != 0) return s.Settled.Task;               // being verified already
            if (s.Settled.Task.IsCompleted) s.Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> answer = s.Settled;
            CancellationToken ct = solo.Token;
            Task.Run(() =>
            {
                try { Verify(new[] { g }, ct); } catch { }
                answer.TrySetResult(g.Proven);
            });
            return answer.Task;
        }

        public void StopSolo() { try { solo.Cancel(); } catch { } solo = new CancellationTokenSource(); }

        Set NextAsked()
        {
            Set s;
            while (asked.TryDequeue(out s))
                if (Interlocked.CompareExchange(ref s.Claimed, 1, 0) == 0) return s;
            return null;
        }

        void ServeAsked(byte[] buf, CancellationToken ct)
        {
            Set s;
            while (!ct.IsCancellationRequested && (s = NextAsked()) != null)
            {
                servingAsked = true;
                try { ProveSet(s, buf, ct); }
                finally { servingAsked = false; }
            }
        }

        void RunAll(List<Set> list, Action<Set, byte[]> work, CancellationToken ct, bool claim, Action skipped = null)
        {
            int next = -1;
            var threads = new List<Thread>();
            for (int w = 0; w < Workers; w++)
            {
                var t = new Thread(() =>
                {
                    var buf = new byte[1 << 20];
                    int i;
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            ServeAsked(buf, ct);                    // what he asked for first
                            if ((i = Interlocked.Increment(ref next)) >= list.Count) break;
                            Set s = list[i];
                            if (claim && Interlocked.CompareExchange(ref s.Claimed, 1, 0) != 0) { skipped?.Invoke(); continue; }
                            work(s, buf);
                        }
                        ServeAsked(buf, ct);
                    }
                    catch (OperationCanceledException) { }
                }) { IsBackground = true, Name = "finder-dupes-" + w, Priority = ThreadPriority.BelowNormal };
                threads.Add(t);
                t.Start();
            }
            foreach (Thread t in threads) t.Join();
        }

        public void Run(CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                var bySize = new Dictionary<long, Set>();
                int inPlace = 0;
                for (int p = 0; p < stores.Count && !ct.IsCancellationRequested; p++)
                {
                    Store s = stores[p];
                    int part = p;
                    Search.EachFile(s, q, ct, id =>
                    {
                        inPlace++;
                        long size = s.Size(id);
                        Set set;
                        if (!bySize.TryGetValue(size, out set)) bySize[size] = set = new Set { Size = size };
                        set.Items.Add(((long)part << 32) | (uint)id);
                    });
                }
                List<Set> sets = bySize.Values.Where(x => x.Items.Count >= 2).OrderByDescending(x => x.Size * (x.Items.Count - 1)).ThenByDescending(x => x.Size).ToList();
                FilesInPlace = inPlace;
                SetsTotal = sets.Count;
                FilesTotal = sets.Sum(x => x.Items.Count);
                UniqueFiles = inPlace - FilesTotal;
                BytesTotal = sets.Sum(x => x.Size * x.Items.Count);
                bySize = null;
                Listed = true;
                bool anySsd = false;
                for (int p = 0; p < stores.Count; p++) anySsd |= !IsHdd(p);
                // SSDs: several files at once; hard disks only: one reader per disk (the gates keep each disk to one file)
                Workers = anySsd ? Math.Min(4, Math.Max(1, Environment.ProcessorCount)) : Math.Max(1, gates.Count);
                // only the quick looks (user 2026-12-12: "let you pick which you wannt verify"): the likely groups are
                // listed and the reading stops; whole files are read only by Verify (his pick, "verify all", or a delete)
                RunAll(sets, (set, buf) => Fingerprint(set, buf, ct), ct, false);
            }
            finally
            {
                Seconds = clock.Elapsed.TotalSeconds;
                Stopped = ct.IsCancellationRequested;
                Now = null;
                HashBook.Save();
                Done = true;
            }
        }

        // ---- verifying: the whole content of the groups he picked (or all), biggest waste first

        int verifying;
        public bool Verifying { get { return Volatile.Read(ref verifying) > 0; } }
        public int VerifyTotal, VerifyDone;
        public long VerifyToRead, VerifyStartBytes, VerifyStartTicks;     // the running verify: at most this to read, since then
        public long VerifyResumed;              // the running verify: what a stopped one had already read (not read again)
        public long FullBytes;                  // whole-file reading so far (for "about 30 minutes" before a "verify all")
        public double FullSeconds;
        public double FullSpeed { get { return FullBytes >= (1 << 20) && FullSeconds > 0.01 ? FullBytes / FullSeconds : 0; } }

        // what a verify of these groups would read at most (files already proven before are not read again)
        public static long ToRead(IEnumerable<DupGroup> list)
        {
            return list.Where(g => g != null && !g.Proven).Sum(g => g.Size * g.Distinct);
        }

        public void Verify(IEnumerable<DupGroup> list, CancellationToken ct)
        {
            List<Set> sets = list.Where(g => g != null && !g.Proven).Select(g => g.SetRef as Set).Where(s => s != null).Distinct()
                                 .OrderByDescending(s => s.LeftWaste).ThenByDescending(s => s.Size).ToList();
            if (sets.Count == 0) return;
            if (Interlocked.Increment(ref verifying) == 1)
            {
                VerifyToRead = 0;
                VerifyTotal = 0;                // the counters are for this verify, not for every one since the start
                VerifyDone = 0;
                VerifyStartBytes = Interlocked.Read(ref BytesRead);
                VerifyStartTicks = DateTime.UtcNow.Ticks;
                VerifyResumed = 0;
            }
            Interlocked.Add(ref VerifyToRead, ToRead(list));
            Interlocked.Add(ref VerifyTotal, sets.Count);
            var sw = Stopwatch.StartNew();
            long before = Interlocked.Read(ref BytesRead);
            try
            {
                if (Workers <= 0) Workers = 1;
                RunAll(sets, (s, buf) =>
                {
                    servingAsked = true;
                    try { ProveSet(s, buf, ct); }
                    finally { servingAsked = false; Interlocked.Increment(ref VerifyDone); }
                }, ct, true, () => Interlocked.Increment(ref VerifyDone));       // being verified elsewhere: done here
            }
            finally
            {
                Interlocked.Add(ref FullBytes, Interlocked.Read(ref BytesRead) - before);
                if (ct.IsCancellationRequested) Stopped = true;
                FullSeconds += sw.Elapsed.TotalSeconds;
                Now = null;
                HashBook.Save();
                Interlocked.Decrement(ref verifying);
            }
        }

        public void VerifyAll(CancellationToken ct) { Verify(Groups(), ct); }

        // the quick look of one file, read again (the same places as the proof): what a delete compares at the "yes"
        public static byte[] QuickLook(string path, long size, int samples)
        {
            try
            {
                using (var fs = new FileStream(Store.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    if (fs.Length != size) return null;
                    var buf = new byte[Math.Max(Piece, (int)Math.Min(size, 3L * Piece))];
                    Func<long, int, bool> read = (at, count) =>
                    {
                        fs.Position = at;
                        int got = 0;
                        while (got < count) { int n = fs.Read(buf, got, count - got); if (n <= 0) return false; got += n; }
                        return true;
                    };
                    if (size <= 3L * Piece)
                    {
                        if (!read(0, (int)size)) return null;
                        h.AppendData(buf, 0, (int)size);
                        return h.GetHashAndReset().AsSpan(0, 16).ToArray();
                    }
                    h.AppendData(BitConverter.GetBytes(size));
                    foreach (long at in Places(size, samples))
                    {
                        if (!read(at, Piece)) return null;
                        h.AppendData(buf, 0, Piece);
                    }
                    return h.GetHashAndReset().AsSpan(0, 16).ToArray();
                }
            }
            catch { return null; }
        }

        internal void DemoVerifying() { verifying = 1; }       // the pictures only (made-up numbers, nothing is read)

        void Settle(Set set)
        {
            Interlocked.Increment(ref SetsDone);
            Interlocked.Add(ref FilesDone, set.Items.Count);
            Interlocked.Add(ref BytesSettled, set.Size * set.Items.Count);
            set.Candidates = null;
            set.Settled.TrySetResult(true);
            AfterSet?.Invoke(this);
        }

        sealed class One
        {
            public DupCopy Copy;
            public uint Volume;
            public ulong Index;
            public long Ticks;              // exact changed time: the key of what was kept
            public long Change;             // and the NTFS change time
            public byte[] Quick, Full;
            public IncrementalHash Partial;     // a whole-file reading stopped part-way: the hash so far...
            public long PartialAt;              // ...and how far it had read
            public List<DupCopy> Aliases = new List<DupCopy>();
        }

        enum Why { Ok, Changed, Gone, Refused }

        // opened read only, sharing everything; still the size and changed time of the reading?
        static FileStream Open(string path, long size, uint time, out Why why, out uint volume, out ulong index, out long ticks, out long change)
        {
            volume = 0; index = 0; ticks = 0; change = 0;
            FileStream fs = null;
            try
            {
                fs = new FileStream(Store.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                long len;
                DateTime w;
                if (!Native.FileIdentity(fs.SafeFileHandle, out volume, out index, out len, out w, out change)) { fs.Dispose(); why = Why.Refused; return null; }
                if (len != size || Store.Secs(w) != time) { fs.Dispose(); why = Why.Changed; return null; }
                ticks = w.Ticks;
                why = Why.Ok;
                return fs;
            }
            catch (FileNotFoundException) { fs?.Dispose(); why = Why.Gone; return null; }
            catch (DirectoryNotFoundException) { fs?.Dispose(); why = Why.Gone; return null; }
            catch { fs?.Dispose(); why = Why.Refused; return null; }
        }

        void Count(Why why)
        {
            if (why == Why.Changed) Interlocked.Increment(ref Changed);
            else if (why == Why.Gone) Interlocked.Increment(ref Gone);
            else if (why == Why.Refused) Interlocked.Increment(ref Refused);
        }

        // one piece read; the bytes count at once (the line moves while a big file is read); a stop answers here
        int ReadAt(FileStream fs, long at, byte[] buf, int count, CancellationToken ct, DupNow now)
        {
            if (SlowDownMs > 0) ct.WaitHandle.WaitOne(SlowDownMs);
            ct.ThrowIfCancellationRequested();
            Interlocked.CompareExchange(ref FirstReadTicks, DateTime.UtcNow.Ticks, 0);
            fs.Position = at;
            int got = 0;
            while (got < count)
            {
                int n = fs.Read(buf, got, count - got);
                if (n <= 0) break;
                got += n;
            }
            Interlocked.Add(ref BytesRead, got);
            Interlocked.Add(ref now.Read, got);
            return got;
        }

        // a hard disk reads one file at a time: the gate of its disk is held while one file is read
        void Enter(int part, CancellationToken ct)
        {
            SemaphoreSlim gate;
            bool isHdd = IsHdd(part) && gates.TryGetValue(DiskKey(part), out gate);
            if (isHdd) gates[DiskKey(part)].Wait(ct);
            InterlockedMax(ref MaxAtOnce, Interlocked.Increment(ref atOnce));
            if (isHdd) InterlockedMax(ref MaxAtOnceOnHdd, Interlocked.Increment(ref atOnceHdd));
        }

        void Leave(int part)
        {
            SemaphoreSlim gate;
            bool isHdd = IsHdd(part) && gates.TryGetValue(DiskKey(part), out gate);
            Interlocked.Decrement(ref atOnce);
            if (isHdd) { Interlocked.Decrement(ref atOnceHdd); gates[DiskKey(part)].Release(); }
        }

        static void InterlockedMax(ref int target, int value)
        {
            int cur;
            while ((cur = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, cur) != cur) { }
        }

        // the places a quick look samples: 3 (start, middle, end), or 8 spread evenly; the same for every file of a set
        static long[] Places(long size, int n)
        {
            var at = new long[n];
            for (int i = 0; i < n; i++) at[i] = (size - Piece) * i / (n - 1);
            return at;
        }

        // step 1 for one set: who is who, and the quick looks; a set where no two quick looks agree is settled here;
        // the files that do agree are shown at once as likely groups
        void Fingerprint(Set set, byte[] buf, CancellationToken ct)
        {
            long size = set.Size;
            bool allSsd = true;
            foreach (long key in set.Items) if (IsHdd((int)(key >> 32))) allSsd = false;
            set.Samples = size > BigSampleFrom && allSsd ? 8 : 3;        // on a hard disk every place is a seek: 3 there
            var ones = new List<One>();
            // who is who, read from each name itself. NTFS keeps the size and date of a hard link's OTHER name stale in its
            // folder listing (only the name written through is updated): so the names of one file are first put together
            // by identity, then the file must match the reading through at least one of its names; every name is listed
            var order = new List<(uint, ulong)>();
            var byId = new Dictionary<(uint, ulong), List<(DupCopy copy, bool matches)>>();
            foreach (long key in set.Items)
            {
                ct.ThrowIfCancellationRequested();
                int part = (int)(key >> 32), id = (int)(key & 0xFFFFFFFF);
                Store s = stores[part];
                var copy = new DupCopy { Part = part, Id = id, Path = s.FullPath(id), Time = s.Time(id), Kind = s.KindOf(id), From = s };
                // only in the cloud (OneDrive and the like): reading it would download it, so it is never read unasked
                // (round 3, F9). The mark is read from the name, before any opening
                if (Native.InCloud(copy.Path)) { Interlocked.Increment(ref Cloud); continue; }
                uint vol;
                ulong idx;
                long len, change;
                DateTime w;
                try
                {
                    using (var fs = new FileStream(Store.Long(copy.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                        if (!Native.FileIdentity(fs.SafeFileHandle, out vol, out idx, out len, out w, out change)) { Count(Why.Refused); continue; }
                }
                catch (FileNotFoundException) { Count(Why.Gone); continue; }
                catch (DirectoryNotFoundException) { Count(Why.Gone); continue; }
                catch { Count(Why.Refused); continue; }
                copy.Volume = vol;
                copy.Index = idx;
                copy.Ticks = w.Ticks;
                copy.ChangeTicks = change;
                bool matches = len == size && Store.Secs(w) == copy.Time;
                List<(DupCopy copy, bool matches)> names;
                if (!byId.TryGetValue((vol, idx), out names)) { byId[(vol, idx)] = names = new List<(DupCopy copy, bool matches)>(); order.Add((vol, idx)); }
                names.Add((copy, matches));
            }
            foreach (var key in order)
            {
                var names = byId[key];
                int at = names.FindIndex(n => n.matches);
                if (at < 0) { foreach (var n in names) Count(Why.Changed); continue; }      // changed since the reading, under every name
                DupCopy main = names[at].copy;
                var one = new One { Copy = main, Volume = key.Item1, Index = key.Item2, Ticks = main.Ticks, Change = main.ChangeTicks };
                for (int i = 0; i < names.Count; i++) if (i != at) { names[i].copy.SameFile = true; one.Aliases.Add(names[i].copy); }
                ones.Add(one);
            }
            if (ones.Count >= 2)
            {
                foreach (One o in ones.ToList())
                {
                    HashBook.Entry e = HashBook.Get(o.Copy.Path, o.Volume, o.Index, size, o.Ticks, o.Change);
                    if (e != null && e.Quick != null && (e.QuickN == set.Samples || size <= 3L * Piece)) { o.Quick = e.Quick; o.Full = e.Full; Interlocked.Increment(ref FromBook); continue; }
                    if (!Quick(o, size, set.Samples, ones.Count, buf, ct)) ones.Remove(o);
                }
            }
            var candidates = ones.Count >= 2 ? ones.GroupBy(o => Convert.ToHexString(o.Quick)).Where(g => g.Count() >= 2).Select(g => g.ToList()).ToList() : new List<List<One>>();
            if (candidates.Count == 0) { Interlocked.Increment(ref SetsLooked); Settle(set); return; }      // ruled out by the quick looks: never read whole
            set.LeftWaste = size * candidates.Sum(g => g.Count - 1);
            // shown at once, marked "not proven yet"
            foreach (List<One> list in candidates)
            {
                var g = new DupGroup { Size = size, Quick = list[0].Quick, Proven = false, Distinct = list.Count, SetRef = set, Samples = set.Samples };
                foreach (One o in list.OrderBy(x => x.Copy.Path, StringComparer.OrdinalIgnoreCase)) { g.Copies.Add(o.Copy); g.Copies.AddRange(o.Aliases); }
                set.Likely.Add(g);
                lock (groups) groups.Add(g);
            }
            set.Candidates = candidates;
            Interlocked.Increment(ref SetsLooked);
            Interlocked.Increment(ref Version);
            // small files: the quick look WAS the whole content: proven at once (also files proven before, from what was kept)
            if (candidates.All(l => l.All(o => o.Full != null)) && Interlocked.CompareExchange(ref set.Claimed, 1, 0) == 0) Prove(set, buf, ct);
        }

        void ProveSet(Set set, byte[] buf, CancellationToken ct)
        {
            try { Prove(set, buf, ct); }
            catch (OperationCanceledException)
            {
                // stopped in the middle: the set is handed back (still likely), whoever waited hears "not now"
                TaskCompletionSource<bool> old = set.Settled;
                set.Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref set.Claimed, 0);
                old.TrySetResult(false);
                throw;
            }
        }

        // step 2 for one set: the whole files of what is left; a likely group is proven in place, or loses the files that
        // were not the same, or disappears
        void Prove(Set set, byte[] buf, CancellationToken ct)
        {
            long size = set.Size;
            List<List<One>> candidates = set.Candidates;
            if (candidates == null) { set.Settled.TrySetResult(true); return; }
            int copies = candidates.Sum(g => g.Count);
            for (int k = 0; k < candidates.Count; k++)
            {
                lock (set.Finished) if (set.Finished.Contains(k)) continue;        // proven before a stop: not added a second time
                List<One> same = candidates[k];
                DupGroup likely = k < set.Likely.Count ? set.Likely[k] : null;
                var proven = new List<One>();
                int failed = 0;
                foreach (One o in same)
                {
                    if (o.Full == null && !Full(o, size, set.Samples, copies, buf, ct)) { failed++; continue; }
                    proven.Add(o);
                }
                var parts = proven.GroupBy(o => Convert.ToHexString(o.Full)).ToList();
                int notSame = parts.Where(g => g.Count() < 2).Sum(g => g.Count());
                Interlocked.Add(ref NotSame, notSame);
                bool first = true;
                lock (groups)
                {
                    foreach (var g in parts.Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()))
                    {
                        var list = new List<DupCopy>();
                        foreach (One o in g.OrderBy(x => x.Copy.Path, StringComparer.OrdinalIgnoreCase)) { list.Add(o.Copy); list.AddRange(o.Aliases); }
                        DupGroup target = first && likely != null ? likely : new DupGroup { Size = size, Quick = same[0].Quick, SetRef = set, Samples = set.Samples };
                        target.Copies = list;
                        target.Distinct = g.Count();
                        target.Hash = g.First().Full;
                        target.Proven = true;                                       // the same object: its place and open state stay
                        if (target != likely) groups.Add(target);
                        ProvenOrder.Add(target);
                        first = false;
                    }
                    if (first && likely != null) groups.Remove(likely);             // nothing of it was the same
                }
                lock (set.Finished) set.Finished.Add(k);
                Interlocked.Increment(ref Version);
            }
            Settle(set);
        }

        DupNow Begin(One o, long size, int copies, bool quick)
        {
            var now = new DupNow { Name = Path.GetFileName(o.Copy.Path), Drive = Path.GetPathRoot(o.Copy.Path) ?? "", Copies = copies, Size = size, Quick = quick, Asked = servingAsked };
            Now = now;
            return now;
        }

        bool Quick(One o, long size, int samples, int copies, byte[] buf, CancellationToken ct)
        {
            Enter(o.Copy.Part, ct);
            try
            {
                DupNow now = Begin(o, size, copies, true);
                Why why;
                uint vol;
                ulong idx;
                long ticks, change;
                using (FileStream fs = Open(o.Copy.Path, size, o.Copy.Time, out why, out vol, out idx, out ticks, out change))
                {
                    if (fs == null || vol != o.Volume || idx != o.Index || ticks != o.Ticks || change != o.Change) { Count(fs == null ? why : Why.Changed); return false; }
                    try
                    {
                        using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                        {
                            if (size <= 3L * Piece)
                            {
                                int got = ReadAt(fs, 0, buf, (int)size, ct, now);
                                if (got != size) { Count(Why.Changed); return false; }
                                h.AppendData(buf, 0, got);
                                o.Full = h.GetHashAndReset();
                                o.Quick = o.Full.AsSpan(0, 16).ToArray();
                            }
                            else
                            {
                                h.AppendData(BitConverter.GetBytes(size));
                                foreach (long at in Places(size, samples))
                                {
                                    int got = ReadAt(fs, at, buf, Piece, ct, now);
                                    if (got != Piece) { Count(Why.Changed); return false; }
                                    h.AppendData(buf, 0, got);
                                }
                                o.Quick = h.GetHashAndReset().AsSpan(0, 16).ToArray();
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { Count(Why.Refused); return false; }
                }
                HashBook.Put(o.Copy.Path, o.Volume, o.Index, size, o.Ticks, o.Change, o.Quick, (byte)samples, o.Full);
                return true;
            }
            finally { Leave(o.Copy.Part); }
        }

        bool Full(One o, long size, int samples, int copies, byte[] buf, CancellationToken ct)
        {
            HoldFull?.Wait(ct);
            Enter(o.Copy.Part, ct);
            try
            {
                if (Interlocked.CompareExchange(ref firstFull, 1, 0) == 0)
                {
                    SetsDoneAtFirstFull = Volatile.Read(ref SetsDone);
                    BytesAtFirstFull = Interlocked.Read(ref BytesRead);
                    lock (groups) LikelyAtFirstFull = groups.Count(g => !g.Proven);
                }
                DupNow now = Begin(o, size, copies, false);
                Why why;
                uint vol;
                ulong idx;
                long ticks, change;
                using (FileStream fs = Open(o.Copy.Path, size, o.Copy.Time, out why, out vol, out idx, out ticks, out change))
                {
                    if (fs == null || vol != o.Volume || idx != o.Index || ticks != o.Ticks || change != o.Change) { Count(fs == null ? why : Why.Changed); return false; }
                    // a verify stopped part-way goes on where it stopped (this run of the program only): the hash so far
                    // and how far it read are kept with the file; the checks above made sure it is still the same file
                    IncrementalHash h = o.Partial ?? IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long at = o.Partial != null ? o.PartialAt : 0;
                    Interlocked.Add(ref now.Read, at);
                    Interlocked.Add(ref VerifyResumed, at);
                    o.Partial = null;
                    o.PartialAt = 0;
                    bool keep = false;
                    try
                    {
                        while (at < size)
                        {
                            int want = (int)Math.Min(buf.Length, size - at);
                            int got = ReadAt(fs, at, buf, want, ct, now);
                            if (got != want) { Count(Why.Changed); return false; }
                            h.AppendData(buf, 0, got);
                            at += got;
                        }
                        // still the same file when the reading ended?
                        long len;
                        DateTime w;
                        uint v2;
                        ulong i2;
                        long c2;
                        if (!Native.FileIdentity(fs.SafeFileHandle, out v2, out i2, out len, out w, out c2) || len != size || w.Ticks != o.Ticks || c2 != o.Change) { Count(Why.Changed); return false; }
                        o.Full = h.GetHashAndReset();
                    }
                    catch (OperationCanceledException) { o.Partial = h; o.PartialAt = at; keep = true; throw; }
                    catch { Count(Why.Refused); return false; }
                    finally { if (!keep) h.Dispose(); }
                }
                HashBook.Put(o.Copy.Path, o.Volume, o.Index, size, o.Ticks, o.Change, o.Quick, (byte)samples, o.Full);
                return true;
            }
            finally { Leave(o.Copy.Part); }
        }
    }
}
