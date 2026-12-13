using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Threading;

namespace Finder
{
    // What a thing is, from its ending. The value is also the number of the "kind" filter (0 = anything).
    public enum Kind : byte { Other = 0, Folder = 1, Picture = 2, Video = 3, Sound = 4, Document = 5, Archive = 6, Program = 7 }

    public static class Kinds
    {
        // the menu's words, by number (the number is what is kept and compared; the words are shown through Lang.T)
        public static readonly string[] Words = { Lang.K("anything"), Lang.K("folders"), Lang.K("pictures"), Lang.K("videos"), Lang.K("sounds"), Lang.K("documents"), Lang.K("archives"), Lang.K("programs") };

        static readonly Dictionary<string, Kind> byEnding = Make();
        static readonly Dictionary<string, Kind>.AlternateLookup<ReadOnlySpan<char>> lookup = byEnding.GetAlternateLookup<ReadOnlySpan<char>>();

        static Dictionary<string, Kind> Make()
        {
            var d = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
            Action<Kind, string> add = (k, list) => { foreach (string e in list.Split(' ')) d[e] = k; };
            add(Kind.Picture, "jpg jpeg jfif png gif bmp webp tif tiff heic heif avif ico svg psd raw cr2 cr3 nef arw dng orf rw2 tga dds exr hdr jxl");
            add(Kind.Video, "mp4 mkv avi mov wmv webm m4v flv mpg mpeg ts m2ts mts 3gp vob ogv");
            add(Kind.Sound, "mp3 wav flac ogg oga m4a aac wma opus aiff aif mid midi amr");
            add(Kind.Document, "txt pdf doc docx xls xlsx ppt pptx odt ods odp rtf md csv epub json xml html htm log ini cfg yaml yml tex pages numbers key");
            add(Kind.Archive, "zip 7z rar tar gz tgz bz2 xz zst iso cab lz lzma img dmg");
            add(Kind.Program, "exe msi bat cmd ps1 lnk appx msix appxbundle msixbundle com scr jar");
            return d;
        }

        public static Kind Of(ReadOnlySpan<char> name)
        {
            int dot = name.LastIndexOf('.');
            if (dot < 0 || dot >= name.Length - 1 || name.Length - dot > 12) return Kind.Other;
            Kind k;
            return lookup.TryGetValue(name.Slice(dot + 1), out k) ? k : Kind.Other;
        }

        public static bool IsMedia(Kind k) { return k == Kind.Picture || k == Kind.Video || k == Kind.Sound; }
    }

    public static class Fmt
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Size(long bytes)
        {
            string[] unit = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
            // French: "1 234,5 Mo" (the space before the unit never breaks a line there)
            string gap = Lang.IsEnglish ? " " : " ";
            if (i == 0) return Lang.Count((long)v) + gap + Lang.Unit("B");
            return Lang.Num(v, v >= 100 ? 0 : v >= 10 ? 1 : 2) + gap + Lang.Unit(unit[i]);
        }

        public static string N(long n) { return Lang.Count(n); }

        // one or many, when the ENGLISH says the same for both ("1 found", "7 found") and French does not ("1 trouvé",
        // "7 trouvés"): the caller gives Lang.T(text, "one") and Lang.T(text). The French rule: 0 and 1 are "one".
        public static string Pl(long n, string one, string many, params object[] values)
        {
            bool single = Lang.Current == "fr" ? n >= -1 && n <= 1 : n == 1 || n == -1;
            string w = single ? one : many;
            try { return string.Format(Inv, w, values); } catch (FormatException) { return w; }
        }

        // words already in the language (Lang.T(text, meaning)) with their places filled; as they are if a place is wrong
        public static string Put(string words, params object[] values)
        {
            try { return string.Format(Inv, words, values); } catch (FormatException) { return words; }
        }

        // "today 14:02", "yesterday 09:13", "3 Dec 14:02" (this year), "3 Dec 2024"; the month's name in the language
        public static string When(DateTime local, DateTime now)
        {
            if (local.Year < 1981) return "";
            if (local.Date == now.Date) return Lang.F("today {0}", local.ToString("HH:mm", Inv));
            if (local.Date == now.Date.AddDays(-1)) return Lang.F("yesterday {0}", local.ToString("HH:mm", Inv));
            if (local.Year == now.Year) return local.ToString("d MMM HH:mm", Lang.Culture);
            return local.ToString("d MMM yyyy", Lang.Culture);
        }

        // the middle of a long text replaced by "…", so the drive and the last folders stay visible
        public static string Middle(string s, int max)
        {
            if (s == null || max <= 0 || s.Length <= max) return s ?? "";
            if (max < 6) return s.Substring(0, max);
            int head = (int)(max * 0.38), tail = max - head - 1;
            return s.Substring(0, head) + "…" + s.Substring(s.Length - tail);
        }
    }

    // Every thing read from a place, kept compact in memory:
    // names in big character blocks (no string per thing), and per thing a name offset and length, a parent number,
    // a size, a changed time (seconds) and one flag byte. About 23 bytes + 2 bytes per letter of the name.
    // Things are only ever added (numbers never change); readers may search while a Reader is still adding.
    public sealed partial class Store
    {
        public const int ChunkBits = 14, ChunkSize = 1 << ChunkBits, ChunkMask = ChunkSize - 1;
        public const int BlockBits = 18, BlockSize = 1 << BlockBits, BlockMask = BlockSize - 1;
        public const byte FFolder = 1, FLink = 2, FGone = 4, FRoot = 8;           // low 4 bits; the high 4 bits = Kind
        const int PerThing = 4 + 2 + 4 + 8 + 4 + 1;

        internal sealed class Chunk
        {
            public readonly int[] NameAt = new int[ChunkSize];
            public readonly ushort[] NameLen = new ushort[ChunkSize];
            public readonly int[] Parent = new int[ChunkSize];
            public readonly long[] Size = new long[ChunkSize];
            public readonly uint[] Time = new uint[ChunkSize];
            public readonly byte[] Flags = new byte[ChunkSize];
        }

        internal readonly Chunk[] Chunks = new Chunk[1 << 15];          // up to 536 million things
        internal readonly char[][] Blocks = new char[1 << 13][];         // up to 2 billion letters
        int count, chunkCount, blockCount, used;
        readonly object gate = new object();

        public int Count { get { return Volatile.Read(ref count); } }

        // what the store holds in memory, in bytes
        public long Bytes
        {
            get { lock (gate) return (long)chunkCount * ChunkSize * PerThing + (long)blockCount * BlockSize * 2 + Chunks.Length * 8L + Blocks.Length * 8L; }
        }

        public static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static uint Secs(DateTime utc)
        {
            double s = (utc - Epoch).TotalSeconds;
            return s <= 0 ? 0u : s >= uint.MaxValue ? uint.MaxValue : (uint)s;
        }

        public static DateTime FromSecs(uint s) { return Epoch.AddSeconds(s); }

        public static byte FlagsFor(ReadOnlySpan<char> name, bool folder, bool link)
        {
            Kind k = folder ? Kind.Folder : Kinds.Of(name);
            return (byte)((folder ? FFolder : 0) | (link ? FLink : 0) | ((int)k << 4));
        }

        // under the lock
        int PutName(ReadOnlySpan<char> name)
        {
            if (blockCount == 0 || used + name.Length > BlockSize)
            {
                if (blockCount >= Blocks.Length) throw new InvalidOperationException("too many names");
                Blocks[blockCount++] = new char[BlockSize];
                used = 0;
            }
            int at = ((blockCount - 1) << BlockBits) | used;
            name.CopyTo(Blocks[blockCount - 1].AsSpan(used));
            used += name.Length;
            return at;
        }

        // under the lock; not visible to searches until count moves
        void Put(int id, ReadOnlySpan<char> name, int parent, long size, uint time, byte flags)
        {
            int c = id >> ChunkBits;
            if (c >= Chunks.Length) throw new InvalidOperationException("too many things");
            if (c >= chunkCount) { Chunks[c] = new Chunk(); chunkCount = c + 1; }
            Chunk ch = Chunks[c];
            int j = id & ChunkMask;
            if (name.Length > ushort.MaxValue) name = name.Slice(0, ushort.MaxValue);
            ch.NameAt[j] = PutName(name);
            ch.NameLen[j] = (ushort)name.Length;
            ch.Parent[j] = parent;
            ch.Size[j] = size;
            ch.Time[j] = time;
            ch.Flags[j] = flags;
        }

        public int Add(ReadOnlySpan<char> name, int parent, long size, uint time, byte flags)
        {
            lock (gate)
            {
                int id = count;
                Put(id, name, parent, size, time, flags);
                Volatile.Write(ref count, id + 1);
                return id;
            }
        }

        internal struct Pending { public int Start; public ushort Len; public long Size; public uint Time; public byte Flags; }

        // the things of one folder, all at once; returns the number of the first
        internal int AddAll(char[] names, Pending[] items, int n, int parent)
        {
            lock (gate)
            {
                int first = count;
                for (int i = 0; i < n; i++)
                {
                    Pending p = items[i];
                    Put(first + i, new ReadOnlySpan<char>(names, p.Start, p.Len), parent, p.Size, p.Time, p.Flags);
                }
                Volatile.Write(ref count, first + n);
                return first;
            }
        }

        public ReadOnlySpan<char> Name(int id)
        {
            Chunk ch = Chunks[id >> ChunkBits];
            int j = id & ChunkMask;
            int at = ch.NameAt[j];
            return new ReadOnlySpan<char>(Blocks[at >> BlockBits], at & BlockMask, ch.NameLen[j]);
        }

        internal ReadOnlySpan<char> Name(Chunk ch, int j)
        {
            int at = ch.NameAt[j];
            return new ReadOnlySpan<char>(Blocks[at >> BlockBits], at & BlockMask, ch.NameLen[j]);
        }

        public int Parent(int id) { return Chunks[id >> ChunkBits].Parent[id & ChunkMask]; }
        public long Size(int id) { return Chunks[id >> ChunkBits].Size[id & ChunkMask]; }
        public uint Time(int id) { return Chunks[id >> ChunkBits].Time[id & ChunkMask]; }
        public byte Flags(int id) { return Chunks[id >> ChunkBits].Flags[id & ChunkMask]; }
        public Kind KindOf(int id) { return (Kind)(Flags(id) >> 4); }
        public bool IsFolder(int id) { return (Flags(id) & FFolder) != 0; }
        public bool IsLink(int id) { return (Flags(id) & FLink) != 0; }
        public void MarkGone(int id) { if (id >= 0 && id < Count) Chunks[id >> ChunkBits].Flags[id & ChunkMask] |= FGone; }

        // deleted from the duplicates view: never found again (kinds use only 3 of the 4 high bits, so the top bit is free)
        public const byte FDeleted = 0x80;
        int deleted;
        public int Deleted { get { return Volatile.Read(ref deleted); } }      // how many are marked deleted (the "things" count leaves them out)
        public void MarkDeleted(int id)
        {
            if (id < 0 || id >= Count) return;
            ref byte f = ref Chunks[id >> ChunkBits].Flags[id & ChunkMask];
            if ((f & FDeleted) == 0) Interlocked.Increment(ref deleted);
            f |= FDeleted;
        }
        public bool IsDeleted(int id) { return (Flags(id) & FDeleted) != 0; }

        [ThreadStatic] static List<int> chain;

        // the whole path of a thing, written into buf (grown when needed); returns its length
        public int WritePath(int id, ref char[] buf)
        {
            List<int> ids = chain ?? (chain = new List<int>(32));
            ids.Clear();
            for (int p = id; p >= 0 && ids.Count < 40000; p = Parent(p)) ids.Add(p);
            int pos = 0;
            for (int i = ids.Count - 1; i >= 0; i--)
            {
                ReadOnlySpan<char> name = Name(ids[i]);
                int need = pos + name.Length + 1;
                if (buf == null || buf.Length < need) Array.Resize(ref buf, Math.Max(need, (buf?.Length ?? 256) * 2));
                if (i != ids.Count - 1 && pos > 0 && buf[pos - 1] != '\\') buf[pos++] = '\\';
                name.CopyTo(buf.AsSpan(pos));
                pos += name.Length;
            }
            return pos;
        }

        public string FullPath(int id)
        {
            char[] buf = null;
            int n = WritePath(id, ref buf);
            return new string(buf, 0, n);
        }

        public static string Join(string folder, string name)
        {
            if (string.IsNullOrEmpty(folder)) return name;
            return folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + "\\" + name;
        }

        // a path Windows takes as it is: names ending in a dot or a space and paths over 260 letters keep working
        public static string Long(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        public static bool Exists(string path)
        {
            try { string l = Long(path); return File.Exists(l) || Directory.Exists(l); }
            catch { return false; }
        }
    }

    // Reads one or more places into a Store, on several background workers, as fast as the disk gives it
    // (the same technique as Sizer: one directory listing per folder, nothing is opened, links never entered).
    public sealed class Reader
    {
        public readonly Store Store = new Store();
        public readonly List<string> Roots = new List<string>();
        public readonly bool SystemToo;
        public string WindowsDir = "";              // the Windows folder of the system drive: left out unless SystemToo
        public int Threads;                         // 0 = pick automatically
        public volatile bool Running, Done, Cancelled;
        public volatile string Current = "";
        public string Error = "";
        public long Denied, Links;
        public int Workers;
        public double Seconds;
        public DateTime FinishedAt;

        readonly CancellationTokenSource cts = new CancellationTokenSource();
        BlockingCollection<Work> work;
        int pending;

        struct Work { public int Id; public string Path; }

        sealed class WorkerState
        {
            public char[] Names = new char[16384];
            public int Used;
            public Store.Pending[] Items = new Store.Pending[512];
            public int N;
            public string Dir;
            public FileSystemEnumerable<byte>.FindPredicate Include;
        }

        static readonly FileSystemEnumerable<byte>.FindTransform Nothing = (ref FileSystemEntry e) => (byte)0;

        static readonly EnumerationOptions ListAll = new EnumerationOptions
        {
            RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false, BufferSize = 64 * 1024
        };

        public Reader(IEnumerable<string> roots, bool systemToo)
        {
            foreach (string r in roots) Roots.Add(r);
            SystemToo = systemToo;
            try { WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); } catch { }
        }

        public static string NormRoot(string p)
        {
            string full = Path.GetFullPath(p.Trim().Trim('"'));
            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        // the fixed drives that are ready ("C:\", "D:\", ...)
        public static List<string> FixedDrives()
        {
            var list = new List<string>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d.RootDirectory.FullName); } catch { }
                }
            }
            catch { }
            return list;
        }

        public void Start()
        {
            new Thread(Run) { IsBackground = true, Name = "finder-read", Priority = ThreadPriority.BelowNormal }.Start();
        }

        public void Cancel()
        {
            Cancelled = true;
            try { cts.Cancel(); } catch { }
        }

        public static int Started;          // how many readings were started in this process (the tests prove "nothing was read")
        public volatile bool Ended;         // its run is over, whatever the outcome (tests wait on this, not on time)

        // a reading that may be saved: it ran to its end, was not stopped, and its place was there
        public bool Complete { get { return Done && !Cancelled && Error.Length == 0; } }

        public void Run()
        {
            Interlocked.Increment(ref Started);
            var sw = Stopwatch.StartNew();
            Running = true;
            try
            {
                work = new BlockingCollection<Work>(new ConcurrentStack<Work>());
                var firsts = new List<Work>();
                bool anyFast = false;
                foreach (string r in Roots)
                {
                    string full;
                    try { full = NormRoot(r); } catch { Error = Add(Error, Lang.F("{0} is not a place that can be read", r)); continue; }
                    if (!Directory.Exists(Store.Long(full))) { Error = Add(Error, Lang.F("{0} is not there", full)); continue; }
                    try
                    {
                        var di = new DirectoryInfo(Store.Long(full));
                        if (full.Length > 3 && (di.Attributes & FileAttributes.ReparsePoint) != 0) { Error = Add(Error, Lang.F("{0} is a link: pick the folder it points to", full)); continue; }
                        int id = Store.Add(full, -1, 0, Store.Secs(di.LastWriteTimeUtc), (byte)(Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4)));
                        firsts.Add(new Work { Id = id, Path = full });
                        if (Native.HasSeekPenalty(full) == false) anyFast = true;
                    }
                    catch (Exception ex) { Error = Add(Error, full + ": " + ex.Message); }
                }
                if (firsts.Count == 0) return;
                Workers = Threads > 0 ? Threads : anyFast ? Math.Min(12, Math.Max(4, Environment.ProcessorCount / 2)) : Math.Min(8, 2 * firsts.Count);
                pending = firsts.Count;
                foreach (Work f in firsts) work.Add(f);

                var threads = new Thread[Workers];
                for (int i = 0; i < Workers; i++)
                {
                    WorkerState ws = MakeState();
                    threads[i] = new Thread(() => Worker(ws)) { IsBackground = true, Name = "finder-" + i, Priority = ThreadPriority.BelowNormal };
                    threads[i].Start();
                }
                foreach (Thread t in threads) t.Join();
            }
            catch (Exception ex) { Error = Add(Error, ex.Message); }
            finally
            {
                Seconds = sw.Elapsed.TotalSeconds;
                FinishedAt = DateTime.Now;
                Current = "";
                if (!cts.IsCancellationRequested) Done = true;
                Running = false;
                Ended = true;
            }
        }

        static string Add(string all, string one) { return all.Length > 0 ? all + "; " + one : one; }

        WorkerState MakeState()
        {
            var ws = new WorkerState();
            // each thing is copied right here into the worker's own buffers: no object is made per thing
            ws.Include = (ref FileSystemEntry e) =>
            {
                ReadOnlySpan<char> name = e.FileName;
                bool dir = e.IsDirectory;
                FileAttributes at = e.Attributes;
                if (dir && !SystemToo && LeftOut(name, ws.Dir)) return false;
                if (ws.Used + name.Length > ws.Names.Length) Array.Resize(ref ws.Names, Math.Max(ws.Names.Length * 2, ws.Used + name.Length));
                if (ws.N == ws.Items.Length) Array.Resize(ref ws.Items, ws.Items.Length * 2);
                name.CopyTo(ws.Names.AsSpan(ws.Used));
                bool link = (at & FileAttributes.ReparsePoint) != 0;
                ws.Items[ws.N++] = new Store.Pending
                {
                    Start = ws.Used, Len = (ushort)Math.Min(name.Length, ushort.MaxValue), Size = dir ? 0 : e.Length,
                    Time = Store.Secs(e.LastWriteTimeUtc.UtcDateTime), Flags = Store.FlagsFor(name, dir, link)
                };
                ws.Used += name.Length;
                return false;
            };
            return ws;
        }

        // the Recycle Bin, System Volume Information and the system drive's Windows folder: left out unless SystemToo
        bool LeftOut(ReadOnlySpan<char> name, string dir)
        {
            const StringComparison IC = StringComparison.OrdinalIgnoreCase;
            if (name.Length == 12 && name.Equals("$Recycle.Bin", IC)) return true;
            if (name.Length == 25 && name.Equals("System Volume Information", IC)) return true;
            if (WindowsDir.Length > 0 && name.Equals(Path.GetFileName(WindowsDir.AsSpan()), IC))
                return string.Equals(Store.Join(dir, name.ToString()), WindowsDir, IC);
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

        internal static int SlowDownMs;     // the window test makes a reading slow, to stop it in the middle
        internal static ManualResetEventSlim Hold;      // the window test holds every folder of a reading until it lets go

        void Process(Work w, WorkerState ws)
        {
            if (SlowDownMs > 0) Thread.Sleep(SlowDownMs);
            Hold?.Wait(cts.Token);              // the window test holds a reading here, to look at it while it runs
            ws.Used = 0;
            ws.N = 0;
            ws.Dir = w.Path;
            Current = w.Path;
            try
            {
                var list = new FileSystemEnumerable<byte>(Store.Long(w.Path), Nothing, ListAll) { ShouldIncludePredicate = ws.Include };
                foreach (byte _ in list) { }
            }
            catch (Exception) { Interlocked.Increment(ref Denied); }
            if (ws.N == 0 || cts.IsCancellationRequested) return;
            int first = Store.AddAll(ws.Names, ws.Items, ws.N, w.Id);
            for (int i = 0; i < ws.N; i++)
            {
                Store.Pending p = ws.Items[i];
                if ((p.Flags & Store.FFolder) == 0) continue;
                if ((p.Flags & Store.FLink) != 0) { Interlocked.Increment(ref Links); continue; }        // listed, never entered
                Interlocked.Increment(ref pending);
                work.Add(new Work { Id = first + i, Path = Store.Join(w.Path, new string(ws.Names, p.Start, p.Len)) });
            }
        }
    }
}
