using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Finder
{
    // A reading kept between runs: one file per drive (or per chosen folder) in <data>\index, a plain dump of the
    // store's arrays behind a small header. Written to "<name>.part" and put in place in one step, so a file is either
    // the old complete one or the new complete one. A file that is cut short, has another format number, belongs to
    // another place / disk or does not add up is ignored (and the place is read afresh): it is never trusted.
    //
    //   "FINDER-1"  int format  string place  long readAtUtcTicks  uint volumeSerial  bool systemToo
    //   int count  int blockCount  int usedInLastBlock
    //   per chunk of 16,384: NameAt int[k], NameLen ushort[k], Parent int[k], Size long[k], Time uint[k], Flags byte[k]
    //   per name block: char[262,144] (the last one only as far as it is used)
    //   "FINDEND!"  int count
    public sealed partial class Store
    {
        public const int SaveFormat = 1;
        static readonly byte[] Head = Encoding.ASCII.GetBytes("FINDER-1"), Tail = Encoding.ASCII.GetBytes("FINDEND!");

        public static string IndexDir { get { return Path.Combine(AppPaths.Data, "index"); } }

        internal static System.Threading.ManualResetEventSlim SaveHold;

        // "drive-C.finder" for C:\, "folder-<16 hex>.finder" for a folder
        public static string FileFor(string place)
        {
            if (place.Length == 3 && place[1] == ':' && place[2] == '\\' && char.IsLetter(place[0])) return Path.Combine(IndexDir, "drive-" + char.ToUpperInvariant(place[0]) + ".finder");
            byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(place.ToLowerInvariant()));
            return Path.Combine(IndexDir, "folder-" + Convert.ToHexString(h, 0, 8).ToLowerInvariant() + ".finder");
        }

        public void Save(string file, string place, DateTime readAtUtc, uint serial, bool systemToo)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string part = file + ".part";
            int n = Count;
            using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                SaveHold?.Wait(15000);              // the window test holds a save here (its .part file open), to start a second one
                using (var bw = new BinaryWriter(fs, Encoding.UTF8, true))
                {
                    bw.Write(Head); bw.Write(SaveFormat); bw.Write(place); bw.Write(readAtUtc.Ticks); bw.Write(serial); bw.Write(systemToo);
                    bw.Write(n); bw.Write(blockCount); bw.Write(used);
                }
                int chunksUsed = (n + ChunkMask) >> ChunkBits;
                for (int c = 0; c < chunksUsed; c++)
                {
                    int k = Math.Min(ChunkSize, n - c * ChunkSize);
                    Chunk ch = Chunks[c];
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(ch.NameAt, 0, k)));
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<ushort>(ch.NameLen, 0, k)));
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(ch.Parent, 0, k)));
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<long>(ch.Size, 0, k)));
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<uint>(ch.Time, 0, k)));
                    fs.Write(new ReadOnlySpan<byte>(ch.Flags, 0, k));
                }
                for (int b = 0; b < blockCount; b++)
                    fs.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<char>(Blocks[b], 0, b == blockCount - 1 ? used : BlockSize)));
                using (var bw = new BinaryWriter(fs, Encoding.UTF8, true)) { bw.Write(Tail); bw.Write(n); }
                fs.Flush(true);
            }
            File.Move(part, file, true);            // one step: the old file is replaced only by a complete new one
        }

        // how many bytes the header takes (the self-test damages files at known places)
        internal static long HeadLength(string place)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(Head); bw.Write(SaveFormat); bw.Write(place); bw.Write(0L); bw.Write(0u); bw.Write(false); bw.Write(0); bw.Write(0); bw.Write(0);
                bw.Flush();
                return ms.Length;
            }
        }

        public sealed class SavedInfo
        {
            public string Place = "";
            public DateTime ReadAtUtc;
            public uint Serial;
            public bool SystemToo;
            public int Count;
        }

        // only the header (for "everywhere": which drives have a saved reading)
        public static SavedInfo Peek(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs, Encoding.UTF8, true))
                {
                    var info = new SavedInfo();
                    return ReadHead(br, info) ? info : null;
                }
            }
            catch { return null; }
        }

        static bool ReadHead(BinaryReader br, SavedInfo info)
        {
            byte[] head = br.ReadBytes(Head.Length);
            if (head.Length != Head.Length || !head.AsSpan().SequenceEqual(Head)) return false;
            if (br.ReadInt32() != SaveFormat) return false;
            info.Place = br.ReadString();
            long ticks = br.ReadInt64();
            if (ticks < 0 || ticks > DateTime.MaxValue.Ticks) return false;
            info.ReadAtUtc = new DateTime(ticks, DateTimeKind.Utc);
            info.Serial = br.ReadUInt32();
            info.SystemToo = br.ReadBoolean();
            info.Count = br.ReadInt32();
            return true;
        }

        public static List<SavedInfo> SavedPlaces()
        {
            var list = new List<SavedInfo>();
            try
            {
                if (!Directory.Exists(IndexDir)) return list;
                foreach (string f in Directory.GetFiles(IndexDir, "*.finder"))
                {
                    SavedInfo i = Peek(f);
                    if (i != null && string.Equals(FileFor(i.Place), f, StringComparison.OrdinalIgnoreCase)) list.Add(i);
                }
            }
            catch { }
            return list;
        }

        // the saved reading of a place, or null (why says the reason in plain words)
        public static Store Load(string file, string place, uint serial, bool systemToo, out DateTime readAtUtc, out string why)
        {
            bool never;
            return Load(file, place, serial, systemToo, out readAtUtc, out why, out never);
        }

        // why = the reason in plain words, in the language (shown only); never = there is no saved reading at all (what
        // the program goes by: never the words)
        public static Store Load(string file, string place, uint serial, bool systemToo, out DateTime readAtUtc, out string why, out bool never)
        {
            readAtUtc = DateTime.MinValue;
            why = "";
            never = false;
            if (!File.Exists(file)) { why = Lang.T("never read"); never = true; return null; }
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                using (var br = new BinaryReader(fs, Encoding.UTF8, true))
                {
                    var info = new SavedInfo();
                    if (!ReadHead(br, info)) { why = Lang.T("the saved reading has another format"); return null; }
                    if (!string.Equals(info.Place, place, StringComparison.OrdinalIgnoreCase)) { why = Lang.T("the saved reading is of another place"); return null; }
                    if (serial != 0 && info.Serial != 0 && serial != info.Serial) { why = Lang.T("another drive has this letter now"); return null; }
                    if (info.SystemToo != systemToo) { why = Lang.T("it was read with the other \"system things\" choice"); return null; }
                    int n = info.Count, bc = br.ReadInt32(), u = br.ReadInt32();
                    var s = new Store();
                    if (n < 1 || n > s.Chunks.Length * (long)ChunkSize || bc < 1 || bc > s.Blocks.Length || u < 0 || u > BlockSize) { why = Lang.T("the saved reading does not add up"); return null; }
                    long expect = fs.Position + (long)n * PerThing + (long)(bc - 1) * BlockSize * 2 + (long)u * 2 + Tail.Length + 4;
                    if (fs.Length != expect) { why = Lang.T("the saved reading is cut short"); return null; }

                    // read straight into the store's own arrays: no second copy in memory
                    int chunksUsed = (n + ChunkMask) >> ChunkBits;
                    for (int c = 0; c < chunksUsed; c++)
                    {
                        int k = Math.Min(ChunkSize, n - c * ChunkSize);
                        var ch = new Chunk();
                        s.Chunks[c] = ch;
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<int>(ch.NameAt, 0, k)));
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<ushort>(ch.NameLen, 0, k)));
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<int>(ch.Parent, 0, k)));
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<long>(ch.Size, 0, k)));
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<uint>(ch.Time, 0, k)));
                        fs.ReadExactly(new Span<byte>(ch.Flags, 0, k));
                    }
                    s.chunkCount = chunksUsed;
                    for (int b = 0; b < bc; b++)
                    {
                        s.Blocks[b] = new char[BlockSize];
                        fs.ReadExactly(MemoryMarshal.AsBytes(new Span<char>(s.Blocks[b], 0, b == bc - 1 ? u : BlockSize)));
                    }
                    s.blockCount = bc;
                    s.used = u;
                    byte[] tail = br.ReadBytes(Tail.Length);
                    if (!tail.AsSpan().SequenceEqual(Tail) || br.ReadInt32() != n) { why = Lang.T("the saved reading does not end right"); return null; }

                    // does it add up: every parent comes before its child, every name lies inside the letters read
                    for (int id = 0; id < n; id++)
                    {
                        Chunk ch = s.Chunks[id >> ChunkBits];
                        int j = id & ChunkMask;
                        int p = ch.Parent[j];
                        bool root = (ch.Flags[j] & FRoot) != 0;
                        if ((ch.Flags[j] & FDeleted) != 0) s.deleted++;
                        if (p >= id || p < -1 || (p == -1) != root || (id == 0 && !root)) { why = Lang.T("the saved reading does not add up"); return null; }
                        int at = ch.NameAt[j], blk = at >> BlockBits, off = at & BlockMask;
                        if (at < 0 || blk >= bc || off + ch.NameLen[j] > (blk == bc - 1 ? u : BlockSize)) { why = Lang.T("the saved reading does not add up"); return null; }
                    }
                    s.count = n;
                    readAtUtc = info.ReadAtUtc;
                    return s;
                }
            }
            catch (Exception ex) { why = Lang.F("the saved reading cannot be read ({0})", ex.Message); return null; }
        }
    }
}
