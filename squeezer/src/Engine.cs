using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Morpher;

namespace Squeezer
{
    public enum What { Pack, Unpack, Shrink }
    public enum WorkState { Waiting, Running, Done, Failed, Stopped }

    // What kind of archive a file is, by its name.
    public static class Archives
    {
        // "7z", "zip", "tar", "tgz", "gz"; "rar" and "other" are archives Squeezer cannot open; "" = not an archive
        public static string KindOf(string path)
        {
            string n = (Path.GetFileName(path) ?? "").ToLowerInvariant();
            if (n.EndsWith(".tar.gz") || n.EndsWith(".tgz")) return "tgz";
            if (n.EndsWith(".7z")) return "7z";
            if (n.EndsWith(".zip")) return "zip";
            if (n.EndsWith(".tar")) return "tar";
            if (n.EndsWith(".gz")) return "gz";
            if (n.EndsWith(".rar")) return "rar";
            if (n.EndsWith(".xz") || n.EndsWith(".bz2") || n.EndsWith(".zst") || n.EndsWith(".cab") || n.EndsWith(".iso")) return "other";
            return "";
        }

        public static bool CanOpen(string path) { string k = KindOf(path); return k == "7z" || k == "zip" || k == "tar" || k == "tgz" || k == "gz"; }

        // the name without what makes it an archive: "photos.tar.gz" -> "photos"
        public static string BaseName(string path)
        {
            string n = Path.GetFileName(path) ?? "archive";
            foreach (string e in new[] { ".tar.gz", ".tgz", ".tar", ".7z", ".zip", ".gz", ".rar" })
                if (n.EndsWith(e, StringComparison.OrdinalIgnoreCase) && n.Length > e.Length) return n.Substring(0, n.Length - e.Length);
            return Path.GetFileNameWithoutExtension(n);
        }
    }

    // One thing to do: a folder or file to pack, an archive to open, or a picture / gif / video / sound to make smaller.
    public sealed class Work
    {
        public string Path = "";
        public bool IsFolder;
        public long Size;                       // of the source (a folder: everything inside)
        public What What;
        public string Format = "7z";            // pack: "7z" (smallest) or "zip" (opens everywhere)
        public int Level = 2;                   // pack: 0 fast, 1 normal, 2 smallest
        public bool Check = true;               // pack: read the archive back before it gets its name
        public string Group = "";               // pack: works with the same non-empty group go into ONE archive
        public MediaInfo Media;                 // shrink: what the file is
        public long MaxBytes;                   // shrink: the result may not be bigger than this
        public string Way = "auto";             // shrink: auto / quality / picture
        public string OutDir = "";              // "" = next to the original

        public volatile WorkState State = WorkState.Waiting;
        public volatile float Progress;
        public volatile string OutPath = "", Note = "", Error = "";
        public volatile string Warn = "";       // made, but not whole (files missing, names left out): said instead of "done", in amber
        public volatile string Placed = "";     // the result was put beside a folder that is packed in the same run (said on the line)
        public volatile string Said = "";       // failed, and the reason is only the engine's own last line (7-Zip, or Morpher's converter): that line
        public long OutBytes;
        public double Seconds;                  // the time it really worked (pauses left out), the same clock as the whole run
        internal double StartedAt = -1;

        public string Name { get { try { return System.IO.Path.GetFileName(Path.TrimEnd('\\')); } catch { return Path; } } }
    }

    public sealed class Snapshot
    {
        public double Percent, SecondsLeft = -1, Elapsed;
        public int Total, Done, Failed, Left, RunningNow;
        public long BytesIn, BytesOut;
    }

    // Runs a list of works. The rules of the family hold: a source is only ever read; a result never overwrites
    // anything (a taken name becomes "name (2)"); a result is made under a temporary name and renamed when complete;
    // a failed or stopped work leaves nothing behind (only our own unfinished file or folder is ever removed).
    public sealed class Runner
    {
        public const string PartMark = ".squeezer-part-";

        public readonly List<Work> Works;
        public volatile bool Running, Paused, Stopping;
        public readonly ConcurrentQueue<KeyValuePair<int, string>> Events = new ConcurrentQueue<KeyValuePair<int, string>>();
        public readonly List<string> LeftBehind = new List<string>();     // folders where something unfinished could not be removed
        public event Action Finished;

        // tests only: called with the free name a result is about to take (to take it first, like another window would)
        internal static Action<string> BeforeMove;

        readonly object gate = new object();
        readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Stopwatch wall = new Stopwatch();
        volatile Process proc;              // the 7-Zip that is running now
        volatile Converter conv;            // the media that are being made smaller now

        sealed class Stop : Exception { }

        public Runner(IEnumerable<Work> works) { Works = works.ToList(); }

        void Say(int level, string text) { Events.Enqueue(new KeyValuePair<int, string>(level, Scrub(text))); }

        // the working clock of the run (stopped while paused): every line's time is counted on it
        double Now() { return wall.Elapsed.TotalSeconds; }
        void Began(Work w) { if (w.StartedAt < 0) w.StartedAt = Now(); }
        void Took(Work w) { w.Seconds = w.StartedAt < 0 ? 0 : Math.Max(0, Now() - w.StartedAt); }

        static string Full(string p) { try { return Path.GetFullPath(p).TrimEnd('\\'); } catch { return ""; } }

        // Results never land inside a folder that is packed in this same run (the archive would hold them, or the next
        // run would pack the old result): they go beside the outermost such folder, and the line says so.
        void Place()
        {
            var packed = Works.Where(x => x.What == What.Pack && x.IsFolder).Select(x => Full(x.Path)).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (packed.Count == 0) return;
            foreach (Work w in Works)
            {
                string dir = Full(OutDirOf(w));
                string inside = packed.Where(p => dir.Equals(p, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Length).FirstOrDefault();
                if (inside == null) continue;
                string beside = Path.GetDirectoryName(inside);
                if (string.IsNullOrEmpty(beside)) continue;
                w.OutDir = beside;
                w.Placed = Lang.F("put beside \"{0}\": a result never goes inside a folder that is being packed", Path.GetFileName(inside));
                Say(2, w.Name + ": " + w.Placed);
            }
        }

        // Our unfinished names ("x.squeezer-part-ab12cd") never reach a message: the path up to and including that
        // name is taken out, what is inside it stays ("…\x.squeezer-part-ab12cd\a b \c.txt" -> "a b \c.txt").
        internal static string Scrub(string m)
        {
            if (string.IsNullOrEmpty(m)) return m ?? "";
            foreach (string mark in new[] { PartMark, Converter.PartMark })
                for (int guard = 0; guard < 20; guard++)
                {
                    int at = m.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    int drive = m.LastIndexOf(":\\", at, StringComparison.Ordinal), unc = m.LastIndexOf("\\\\", at, StringComparison.Ordinal);
                    int start = drive > 0 ? drive - 1 : unc >= 0 ? unc : at;
                    int end = at + mark.Length;
                    while (end < m.Length && char.IsLetterOrDigit(m[end])) end++;
                    if (end < m.Length && m[end] == '.') { int e2 = end + 1; while (e2 < m.Length && char.IsLetterOrDigit(m[e2])) e2++; end = e2; }
                    if (end < m.Length && m[end] == '\\') end++;
                    m = m.Substring(0, start) + m.Substring(end);
                }
            return m;
        }

        public void Start()
        {
            if (Running) return;
            Running = true;
            wall.Restart();
            new Thread(() =>
            {
                try
                {
                    Place();
                    // 1. pictures, gifs, video, sound made smaller: together (the converter runs several at a time)
                    var shrinks = Works.Where(w => w.What == What.Shrink).ToList();
                    if (shrinks.Count > 0 && !Stopping) RunShrinks(shrinks);
                    // 2. archives made, 3. archives opened: one after the other (each one uses every core, or the whole disk)
                    var seen = new HashSet<string>();
                    foreach (Work w in Works.Where(x => x.What == What.Pack).ToList())
                    {
                        if (w.Group.Length > 0 && !seen.Add(w.Group)) continue;
                        WaitIfPaused();
                        if (Stopping) break;
                        RunPack(w.Group.Length > 0 ? Works.Where(x => x.What == What.Pack && x.Group == w.Group).ToList() : new List<Work> { w });
                    }
                    foreach (Work w in Works.Where(x => x.What == What.Unpack).ToList())
                    {
                        WaitIfPaused();
                        if (Stopping) break;
                        RunUnpack(w);
                    }
                }
                catch (Exception ex) { Say(3, ex.Message); }
                foreach (Work w in Works) if (w.State == WorkState.Waiting || w.State == WorkState.Running) w.State = WorkState.Stopped;
                wall.Stop();
                Running = false;
                Finished?.Invoke();
            }) { IsBackground = true, Name = "squeezer" }.Start();
        }

        // the flag flips INSIDE the lock, and a 7-Zip is frozen at most once (NtSuspendProcess counts: two freezes
        // would need two thaws, and the work would stay frozen after "resume")
        public void Pause()
        {
            if (!Running || Paused || Stopping) return;
            lock (gate)
            {
                if (Paused) return;
                Paused = true;
                wall.Stop();
                FreezeProc(proc);
            }
            Converter c = conv;
            if (c != null) c.Pause();
        }

        public void Resume()
        {
            if (!Paused) return;
            lock (gate)
            {
                if (!Paused) return;
                Paused = false;
                ThawProc(proc);
                foreach (Process p in frozen.ToList()) ThawProc(p);
                wall.Start();
            }
            Converter c = conv;
            if (c != null) c.Resume();
        }

        public void Cancel()
        {
            if (!Running) return;
            Stopping = true;
            lock (gate)
            {
                Process p = proc;
                if (p != null)
                {
                    ThawProc(p);
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                }
                foreach (Process q in frozen.ToList()) ThawProc(q);
                Paused = false;
            }
            Converter c = conv;
            if (c != null) c.Cancel();
        }

        readonly HashSet<Process> frozen = new HashSet<Process>();

        internal void FreezeProc(Process p) { lock (gate) { if (p != null && frozen.Add(p)) Native.Freeze(p); } }
        internal void ThawProc(Process p) { lock (gate) { if (p != null && frozen.Remove(p)) Native.Thaw(p); } }

        // every 7-Zip this runner starts: known for pause and stop, frozen at once if a pause is on
        void Started(Process p)
        {
            lock (gate) { proc = p; if (Paused) FreezeProc(p); }
            if (Stopping) { try { p.Kill(true); } catch { } }
        }

        void Ended()
        {
            lock (gate) { Process p = proc; if (p != null) frozen.Remove(p); proc = null; }
        }

        void WaitIfPaused()
        {
            while (Paused && !Stopping) Thread.Sleep(50);
        }

        void Check()
        {
            WaitIfPaused();
            if (Stopping) throw new Stop();
        }

        // ------------------------------------------------------------------------------------------------ names

        static string OutDirOf(Work w)
        {
            return string.IsNullOrEmpty(w.OutDir) ? (Path.GetDirectoryName(w.Path.TrimEnd('\\')) ?? w.Path) : w.OutDir;
        }

        // Our finished file or folder takes the first free name: "name.ext", "name (2).ext"... The name is taken BY the
        // move itself (a rename never replaces anything), so another window taking the same name at the same moment is
        // not an error: the next name is taken. Never overwrites.
        string MoveToFree(string src, string dir, string name, string ext, bool folder)
        {
            for (int n = 1; n < 100000; n++)
            {
                string path = Path.Combine(dir, name + (n == 1 ? "" : " (" + n + ")") + (ext.Length > 0 ? "." + ext : ""));
                lock (gate)
                {
                    if (File.Exists(path) || Directory.Exists(path) || taken.Contains(path)) continue;
                    taken.Add(path);
                }
                BeforeMove?.Invoke(path);
                try
                {
                    if (folder) Directory.Move(src, path); else File.Move(src, path, false);
                    return path;
                }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }      // taken in between: the next one
            }
            throw new Exception(Lang.T("no free name was found for the result"));
        }

        // only ever our own unfinished file (its name carries the mark). False = it is still there after a few tries
        // (an antivirus holding it).
        static bool RemoveFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.Contains(PartMark)) return true;
            for (int i = 0; ; i++)
            {
                try { if (!File.Exists(path)) return true; File.Delete(path); if (!File.Exists(path)) return true; }
                catch { }
                if (i >= 5) return false;
                Thread.Sleep(150 + 100 * i);
            }
        }

        // the files and folders under dir, never going through a link or junction (those are listed, not entered)
        internal static IEnumerable<FileSystemInfo> Walk(string dir)
        {
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(dir));
            while (todo.Count > 0)
            {
                DirectoryInfo d = todo.Pop();
                FileSystemInfo[] items;
                try { items = d.GetFileSystemInfos(); } catch { continue; }
                foreach (FileSystemInfo i in items)
                {
                    yield return i;
                    if (i is DirectoryInfo sub && (i.Attributes & FileAttributes.ReparsePoint) == 0) todo.Push(sub);
                }
            }
        }

        // the links and junctions inside a folder (not followed)
        internal static List<string> Links(string dir)
        {
            var found = new List<string>();
            try { foreach (FileSystemInfo i in Walk(dir)) if ((i.Attributes & FileAttributes.ReparsePoint) != 0) found.Add(i.FullName); }
            catch { }
            return found;
        }

        // only ever a folder WE made a moment ago, with our mark in its name. A link or junction inside it is removed
        // as a link: never followed, nothing is done to what it points at.
        internal static bool RemoveOurFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Path.GetFileName(dir.TrimEnd('\\')).Contains(PartMark)) return true;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var top = new DirectoryInfo(dir);
                    if (!top.Exists) return true;
                    if ((top.Attributes & FileAttributes.ReparsePoint) != 0) { top.Delete(false); return true; }
                    var dirs = new List<DirectoryInfo>();
                    foreach (FileSystemInfo i in Walk(dir).ToList())
                    {
                        bool link = (i.Attributes & FileAttributes.ReparsePoint) != 0;
                        if (link) { try { if (i is DirectoryInfo ld) ld.Delete(false); else i.Delete(); } catch { } continue; }
                        if (i is DirectoryInfo di) { dirs.Add(di); continue; }
                        try { if ((i.Attributes & FileAttributes.ReadOnly) != 0) i.Attributes = FileAttributes.Normal; i.Delete(); } catch { }
                    }
                    foreach (DirectoryInfo d in dirs.OrderByDescending(x => x.FullName.Length)) { try { d.Delete(false); } catch { } }
                    top.Refresh();
                    if (top.Exists) top.Delete(false);
                    return true;
                }
                catch { }
                if (attempt >= 5) return !Directory.Exists(dir);
                Thread.Sleep(150 + 100 * attempt);
            }
        }

        // our own unfinished things removed; if that fails the line and the log say so
        // (the message says WHERE, never our unfinished name itself)
        void RemoveOurs(IList<Work> works, string file, string folder)
        {
            var left = new List<string>();
            if (file != null)
            {
                if (!RemoveFile(file)) left.Add(file);
                if (!RemoveFile(file + ".tmp")) left.Add(file + ".tmp");      // 7-Zip's own temporary next to it
            }
            if (folder != null && !RemoveOurFolder(folder)) left.Add(folder);
            if (left.Count == 0) return;
            string where = Path.GetDirectoryName(left[0].TrimEnd('\\')) ?? "";
            lock (gate) if (!LeftBehind.Contains(where)) LeftBehind.Add(where);
            string word = works.Count > 0 ? Lang.F("the unfinished copy of \"{0}\" could not be removed (in use?): delete it by hand in {1}", works[0].Name, where)
                                          : Lang.F("the unfinished copy could not be removed (in use?): delete it by hand in {0}", where);
            foreach (Work w in works) w.Error = w.Error.Length > 0 ? w.Error + "  ·  " + word : word;
            Say(2, word);
        }

        // .NET's own words for the usual troubles, in plain ones
        // for the window: plain words, the engine's own sentence only after them
        internal static string PlainWords(Exception ex)
        {
            string p = Plain(ex);
            return p == ex.Message ? Lang.F("Windows said: {0}", Scrub(ex.Message).TrimEnd('.')) : p;
        }

        static string Plain(Exception ex)
        {
            int code = ex.HResult & 0xFFFF;
            if (ex is UnauthorizedAccessException || code == 5) return Lang.T("cannot write there (no permission)");
            if (code == 112 || code == 39) return Lang.T("the drive is full");
            if (code == 32 || code == 33) return Lang.T("a file is in use by another program");
            if (ex is PathTooLongException || code == 206) return Lang.T("a name is too long for Windows");
            return ex.Message;
        }

        // what 7-Zip said, in plain words. Only 7-Zip's own sentences about passwords count (a file NAMED
        // "passwords.txt" that failed for another reason is not a password problem).
        // doing: "pack" or "open", said before 7-Zip's own last line (that line is never shown alone)
        internal static string Reason(string errors, string doing = "pack")
        {
            string said;
            return Reason(errors, doing, out said);
        }

        // the same; said = 7-Zip's own last line when that is the whole reason ("" otherwise)
        internal static string Reason(string errors, string doing, out string said)
        {
            said = "";
            string e = errors ?? "";
            if (e.Contains("Wrong password") || e.Contains("Can not open encrypted archive") || e.Contains("Cannot open encrypted archive")
                || e.Contains("Data Error in encrypted file") || e.Contains("CRC Failed in encrypted file"))
                return Lang.T("it is protected by a password: Squeezer cannot open those yet");
            if (e.Contains("There is not enough space") || e.Contains("No space left")) return Lang.T("the drive is full");
            if (e.Contains("Access is denied")) return Lang.T("cannot write there (no permission)");
            if (e.Contains("Cannot open the file as") || e.Contains("is not archive") || e.Contains("Is not archive") || e.Contains("Headers Error") || e.Contains("Data Error"))
                return Lang.T("the archive is damaged, or not what its name says");
            // a name 7-Zip could not make on Windows: said as the name inside the archive
            string bad = e.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains(PartMark) && (l.Contains("Cannot create") || l.Contains("Can not create") || l.Contains("Can not open output file") || l.Contains("Cannot open output file")));
            if (doing == "open" && bad != null)
            {
                int at = bad.IndexOf(PartMark, StringComparison.Ordinal), drive = bad.LastIndexOf(":\\", at, StringComparison.Ordinal);
                string inner = Scrub(bad.Substring(Math.Max(0, drive - 1))).Trim().Trim(':').Trim();
                return inner.Length > 0 ? Lang.F("this archive holds a name Windows cannot keep: \"{0}\": it was not unpacked", inner) : Lang.T("this archive holds a name Windows cannot keep: it was not unpacked");
            }
            string last = Scrub(e.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "");
            if (last.Length > 170) last = last.Substring(0, 170) + "...";
            if (last.Length == 0) return Lang.T("7-Zip stopped without saying why");
            said = last;
            return doing == "open" ? Lang.F("could not open it: {0}", last) : Lang.F("could not pack it: {0}", last);
        }

        // a failure whose reason is 7-Zip's own last line (kept apart in Said: the window never reads the sentence back)
        internal sealed class EngineFailed : Exception
        {
            public readonly string Said;
            public EngineFailed(string errors, string doing) : base(Make(errors, doing, out string s)) { Said = s; }
            static string Make(string errors, string doing, out string said) { return Reason(errors, doing, out said); }
        }

        // ------------------------------------------------------------------------------------------------ media made smaller

        // Morpher says a limit the way it counts (1 MB = 1,000,000 bytes); the window counts like Explorer (1 MB =
        // 1,048,576 bytes): its words are said again in one way only.
        // (Converter.Goal: the goal exactly as Morpher's notes write it, in the language shown: "20.97 MB" / "20,97 Mo")
        internal static string MorpherGoal(long bytes) { return Converter.Goal(bytes); }
        // only what is SHOWN is changed here (the same words, Explorer's number); nothing reads it back
        static string OneWay(string text, long limit) { return string.IsNullOrEmpty(text) || limit <= 0 ? text ?? "" : text.Replace(MorpherGoal(limit), Txt.Size(limit)); }

        // Morpher's engine makes each result inside OUR unfinished folder (marked, next to where it goes); only a
        // complete result leaves it, under the first free name. A failed or stopped one leaves nothing.
        void RunShrinks(List<Work> shrinks)
        {
            var map = new Dictionary<Job, Work>();
            var parts = new Dictionary<Work, string>();
            foreach (Work w in shrinks)
            {
                Target same = w.Media == null ? null : Formats.Same(w.Media);
                if (same == null)
                {
                    w.Error = Lang.T("this format cannot be made smaller as it is");
                    w.State = WorkState.Failed;
                    continue;
                }
                string part;
                try
                {
                    string dir = OutDirOf(w);
                    Directory.CreateDirectory(dir);
                    string stem = Path.GetFileNameWithoutExtension(w.Path);
                    part = Path.Combine(dir, (string.IsNullOrWhiteSpace(stem) ? "file" : stem) + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6));
                    Directory.CreateDirectory(part);
                }
                catch (Exception ex) { w.Error = Lang.F("the result folder cannot be used: {0}", Plain(ex)); w.State = WorkState.Failed; continue; }
                parts[w] = part;
                map[new Job { Src = w.Media, Target = same, OutDir = part, Suffix = " (smaller)", Opt = new Options { MaxBytes = Math.Max(1000, w.MaxBytes), Way = w.Way ?? "auto", Copy = false } }] = w;
            }
            if (map.Count == 0) return;
            Action sync = () =>
            {
                foreach (var kv in map)
                {
                    Job j = kv.Key;
                    Work w = kv.Value;
                    long limit = j.Opt.MaxBytes;
                    w.Progress = Math.Min(0.99f, j.Progress);
                    w.Note = OneWay(Scrub(j.Note), limit);
                    w.Error = OneWay(Scrub(j.Error), limit);
                    w.Said = Scrub(j.Said ?? "");
                    // "done" only once the result has its own name (below)
                    w.State = j.State == JobState.Failed ? WorkState.Failed : j.State == JobState.Stopped ? WorkState.Stopped
                            : j.State == JobState.Running || j.State == JobState.Done ? WorkState.Running : WorkState.Waiting;
                    if (w.State == WorkState.Running) Began(w);
                    if (w.State == WorkState.Failed || w.State == WorkState.Stopped) Took(w);
                }
                KeyValuePair<int, string> ev;
                while (conv != null && conv.Events.TryDequeue(out ev)) Events.Enqueue(new KeyValuePair<int, string>(ev.Key, OneWay(Scrub(ev.Value), map.Count == 1 ? map.Keys.First().Opt.MaxBytes : 0)));
            };
            using (var done = new ManualResetEventSlim(false))
            {
                var c = new Converter(map.Keys, new Options());
                c.Finished += () => done.Set();
                conv = c;
                c.Start();
                if (Paused) c.Pause();
                if (Stopping) c.Cancel();
                while (!done.Wait(100)) sync();
                sync();
                conv = null;
            }
            foreach (var kv in map)
            {
                Job j = kv.Key;
                Work w = kv.Value;
                try
                {
                    if (j.State != JobState.Done) continue;
                    Began(w);
                    string made = j.OutPath, note = w.Note;
                    long bytes = j.OutBytes;
                    if (!Stopping) Closer(w, j, parts[w], ref made, ref bytes, ref note);       // a finished result stays even when stopped
                    string final = MoveToFree(made, OutDirOf(w), Path.GetFileNameWithoutExtension(j.OutPath), Path.GetExtension(j.OutPath).TrimStart('.'), false);
                    w.OutPath = final;
                    w.OutBytes = new FileInfo(final).Length;
                    w.Note = note;
                    w.Progress = 1;
                    Took(w);
                    w.State = WorkState.Done;
                }
                catch (Stop) { w.Note = ""; w.State = WorkState.Stopped; }
                catch (Exception ex)
                {
                    if (Stopping) { w.Note = ""; w.State = WorkState.Stopped; }
                    else
                    {
                        w.Error = ex.GetType() == typeof(Exception) ? Scrub(ex.Message) : Scrub(Plain(ex));
                        w.State = WorkState.Failed;
                        Say(3, w.Name + ": " + w.Error);
                    }
                }
                finally
                {
                    Ended();
                    RemoveOurs(new[] { w }, null, parts[w]);        // a failed or stopped one too: nothing of it is left
                }
            }
        }

        // Morpher stops at the first try that fits, which can be far under the limit (a 3000 x 2000 picture cut to a
        // third for 100 KB came out at 24 KB). For a picture or a gif that had to be turned down, the biggest result
        // that still fits is searched for here, in our own unfinished folder, every try measured; the closest wins.
        void Closer(Work w, Job j, string part, ref string made, ref long bytes, ref string note)
        {
            Options o0 = j.Opt;
            long limit = o0.MaxBytes;
            MediaInfo s = w.Media;
            Target t = j.Target;
            if (limit <= 0 || s == null || t == null || s.Width <= 0 || s.Height <= 0 || bytes >= limit * 0.8 || (o0.Way ?? "auto") == "quality") return;
            if (!j.Fitted) return;          // it fitted as it was: nothing was turned down (Morpher's own field, never its words)
            bool still = t.Group == "picture" && s.Kind == Kind.Picture;
            bool moving = t.Group == "moving picture" && s.Kind == Kind.Animation;
            if (!still && !moving) return;
            Options o = o0.Clone();
            o.MaxBytes = 0;
            string src = Path.GetFullPath(w.Path), start = made, bestFile = made;
            long best = bytes;
            Fit bestFit = null;
            int n = 0;
            Func<Fit, long> attempt = f =>
            {
                Check();
                Plan plan = Recipe.Build(s, t, o, f);
                if (plan.Error.Length > 0) return -1;
                string file = Path.Combine(part, "closer-" + (n++) + "." + (plan.Ext.Length > 0 ? plan.Ext : t.Ext));
                var args = new List<string> { "-i", src };
                args.AddRange(plan.Mid);
                args.Add(file);
                Ffmpeg.Result r = Ffmpeg.Run(args, Started, null, part);
                Ended();
                Check();
                long got = r.ExitCode == 0 && File.Exists(file) ? new FileInfo(file).Length : -1;
                if (got > 0 && got <= limit && got > best)
                {
                    if (bestFile != start) { try { File.Delete(bestFile); } catch { } }
                    bestFile = file; best = got; bestFit = f;
                }
                else { try { File.Delete(file); } catch { } }
                return got;
            };
            Func<double, double, double, Func<double, Fit>, double> search = (lo, hi, guess, fit) =>
            {
                // lo fits (or is the least there is), hi does not: the scale in between that comes closest under the limit
                // halved in proportion (a small picture needs fine steps), at most 12 tries
                double mid = guess;
                for (int i = 0; i < 12 && hi > lo * 1.008; i++)
                {
                    if (i > 0 || mid <= lo || mid >= hi) mid = Math.Sqrt(lo * hi);
                    long got = attempt(fit(mid));
                    if (got > 0 && got <= limit) lo = mid; else hi = mid;
                    if (best >= limit * 0.93) break;
                }
                return lo;
            };

            Func<Fit, string> describe = null;
            // a stop (or the window closed) during the search keeps the best result found so far: it is finished and fits
            try
            {
                if (still)
                {
                    // quality first comes down a little (as Morpher does), then the picture is made as big as still fits
                    int maxStep = (o.Way ?? "auto") == "picture" ? 0 : Math.Min(Recipe.MaxStep(t.Id, o), 3);
                    double minScale = 16.0 / Math.Max(16, Math.Min(s.Width, s.Height));
                    var full = new long[maxStep + 1];
                    int step = 0;
                    for (; step <= maxStep; step++)
                    {
                        full[step] = attempt(new Fit { Step = step });
                        if (full[step] > 0 && full[step] <= limit) break;
                    }
                    int at = step > maxStep ? maxStep : step - 1;          // the step whose full picture is just too big
                    describe = bf =>
                    {
                        string d = Lang.F("made to fit under {0}", Txt.Size(limit)) + (bf.Scale < 0.999 ? "  ·  " + Lang.F("picture at {0}", Txt.Pct(Txt.Num(bf.Scale * 100, "0"))) : "") + (bf.Step > 0 ? "  ·  " + Lang.T("quality lowered") : "");
                        string alpha = Recipe.Build(s, t, o, bf).Note;
                        return alpha.Length > 0 ? d + "  ·  " + alpha : d;
                    };
                    if (at >= 0 && best < limit * 0.93 && full[at] > 0)
                        search(minScale, 1, Math.Sqrt(limit * 0.95 / full[at]), x => new Fit { Step = at, Scale = x });
                }
                else
                {
                    // a gif: the pace and colours Morpher settled on stay; the picture is made as big as still fits
                    // (Morpher's fields, never its words: the pace and colours it chose; the width it got, measured)
                    double baseScale, baseFps, fps = j.FitFps;
                    Recipe.MovingBase(s, o, t.Id, out baseScale, out baseFps);
                    int colors = j.FitColors;
                    if (fps <= 0) return;
                    MediaInfo shape = Prober.Read(made);
                    if (shape == null || shape.Error.Length > 0 || shape.Width <= 0) return;
                    double lo = shape.Width / (double)s.Width;
                    if (lo >= baseScale - 0.004) return;
                    describe = bf => Lang.F("made to fit under {0}", Txt.Size(limit)) + "  ·  " + Lang.F("{0} wide", Math.Max(16, (int)(s.Width * bf.Scale))) + "  ·  " + Lang.F("{0} pictures a second", Txt.Num(fps, "0.#"))
                                     + (colors > 0 ? "  ·  " + Lang.F("{0} colours", colors) : "");
                    search(lo, baseScale, lo * Math.Sqrt(limit * 0.95 / Math.Max(1, bytes)), x => new Fit { Scale = x, Fps = fps, Colors = colors });
                }
            }
            catch (Stop) { Ended(); }
            if (bestFit != null && describe != null) note = describe(bestFit);
            if (bestFile != start) { made = bestFile; bytes = best; }
        }

        // ------------------------------------------------------------------------------------------------ packing

        static string GroupName(List<Work> group)
        {
            if (group.Count == 1)
            {
                Work w = group[0];
                string n = w.IsFolder ? w.Name : Path.GetFileNameWithoutExtension(w.Path);
                return string.IsNullOrWhiteSpace(n) ? "archive" : n;
            }
            // several things in one archive: named after the folder they all sit in, when there is one
            var parents = group.Select(w => (Path.GetDirectoryName(w.Path.TrimEnd('\\')) ?? "").TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string name = parents.Count == 1 ? Path.GetFileName(parents[0]) : "";
            return string.IsNullOrWhiteSpace(name) ? "archive" : name;
        }

        void RunPack(List<Work> group)
        {
            Work first = group[0];
            string temp = null;
            foreach (Work w in group) { w.State = WorkState.Running; w.Progress = 0; Began(w); }
            Action<double> progress = p => { foreach (Work w in group) w.Progress = (float)Math.Max(0, Math.Min(0.999, p)); };
            try
            {
                foreach (Work w in group)
                    if (!(w.IsFolder ? Directory.Exists(w.Path) : File.Exists(w.Path))) throw new Exception(Lang.F("it is not there any more: {0}", w.Name));
                var twice = group.GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                if (twice != null) throw new Exception(Lang.F("two of them are called \"{0}\": they cannot go into one archive", twice.Key));
                string dir = OutDirOf(first);
                Directory.CreateDirectory(dir);
                string name = GroupName(group), ext = first.Format == "zip" ? "zip" : "7z";
                temp = Path.Combine(dir, name + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6) + "." + ext);
                double share = first.Check ? 0.88 : 1;
                Survey before = Look(group, temp);          // what is to be packed, counted before: the archive is compared with it
                long written = 0;
                if (ext == "zip") written = PackZip(group, temp, first.Level, before, p => progress(p * share));
                else Pack7z(group, temp, first.Level, before, p => progress(p * share));
                Check();
                if (!File.Exists(temp) || new FileInfo(temp).Length == 0) throw new Exception(Lang.T("nothing could be read"));
                long inside = ext == "zip" ? written : Count7z(temp);
                Survey now = Look(group, temp);
                bool changed = now.Gone || before.Gone || now.Files.Count != before.Files.Count;
                long all = before.Files.Count, missing = inside >= 0 ? Math.Max(0, all - inside) : 0;
                int links = before.Links;
                if (first.Check)
                {
                    foreach (Work w in group) w.Note = Lang.T("checking the archive");
                    if (ext == "zip") CheckZip(temp, written);
                    else
                    {
                        SevenZip.Result t = SevenZip.Run(new[] { "t", "-bso0", "-bsp1", temp }, Started, p => progress(share + (1 - share) * p / 100.0));
                        Ended();
                        Check();
                        if (t.ExitCode != 0) throw new Exception(Lang.T("the archive did not pass its check: it was not kept"));
                    }
                }
                string final = MoveToFree(temp, dir, name, ext, false);
                temp = null;
                long size = new FileInfo(final).Length;
                // what is not in the archive, said in plain words with what to do (never a plain "done" then)
                var parts = new List<string>();
                if (missing > 0)
                    parts.Add(changed ? Lang.F("the folder changed while it was packed: {0} of {1} files are not in the archive. pack it again when nothing changes it", N(missing), N(Math.Max(all, missing)))
                                      : Lang.N(missing, "{0} file could not be read, so it is not in the archive. close what uses it and pack again",
                                                        "{0} files could not be read, so they are not in the archive. close what uses them and pack again", N(missing)));
                if (before.Unreadable > 0)
                    parts.Add(Lang.N(before.Unreadable, "{0} folder could not be opened (no permission), so what is in it is not in the archive",
                                                        "{0} folders could not be opened (no permission), so what is in them is not in the archive", N(before.Unreadable)));
                if (before.Cloud > 0)
                    parts.Add(Lang.N(before.Cloud, "{0} file is only in the cloud (OneDrive), so not in the archive: make it available on this PC, then pack again",
                                                   "{0} files are only in the cloud (OneDrive), so not in the archive: make them available on this PC, then pack again", N(before.Cloud)));
                string warn = string.Join("  ·  ", parts);
                if (warn.Length > 0) Say(2, Path.GetFileName(final) + ": " + warn);
                string linkNote = links > 0 ? Lang.N(links, "{0} link (shortcut folders or files pointing elsewhere) left out", "{0} links (shortcut folders or files pointing elsewhere) left out") : "";
                foreach (Work w in group)
                {
                    w.OutPath = final;
                    w.OutBytes = w == first ? size : 0;
                    Took(w);
                    w.Warn = warn;
                    w.Note = string.Join("  ·  ", new[] { linkNote, group.Count > 1 ? Lang.F("in {0} with {1} more", Path.GetFileName(final), group.Count - 1) : "", first.Check ? Lang.T("checked") : "" }.Where(x => x.Length > 0));
                    w.Progress = 1;
                    w.State = WorkState.Done;
                }
            }
            catch (Stop) { foreach (Work w in group) { w.Note = ""; Took(w); w.State = WorkState.Stopped; } }
            catch (Exception ex)
            {
                foreach (Work w in group) Took(w);
                if (Stopping) { foreach (Work w in group) { w.Note = ""; w.State = WorkState.Stopped; } }
                else
                {
                    string why = Scrub(ex.GetType() == typeof(Exception) || ex is EngineFailed ? ex.Message : Plain(ex));
                    string said = ex is EngineFailed ? Scrub(((EngineFailed)ex).Said) : "";
                    foreach (Work w in group) { w.Note = ""; w.Error = why; w.Said = said; w.State = WorkState.Failed; }
                    Say(3, first.Name + ": " + why);
                }
            }
            finally
            {
                Ended();
                if (temp != null) RemoveOurs(group, temp, null);
            }
        }

        // ------------------------------------------------------------------------------------------------ what a folder holds

        // Windows marks a file that is only in the cloud (OneDrive and the like): reading it downloads it, so it is
        // never read unasked (family rule F9). 0x400000 = recall on data access, 0x40000 = recall on open, 0x1000 = offline.
        internal static bool CloudOnly(FileAttributes a) { return ((int)a & (0x400000 | 0x40000 | 0x1000)) != 0; }

        // a REAL link (symbolic link, junction): it points elsewhere. Other reparse points (OneDrive files, deduplicated
        // files) are ordinary files and folders and are packed.
        internal static bool IsLink(FileSystemInfo i)
        {
            if ((i.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            try { return i.LinkTarget != null; } catch { return true; }
        }

        internal sealed class Found
        {
            public readonly List<string> Files = new List<string>(), Dirs = new List<string>();
            public readonly List<string> Left = new List<string>();      // links and cloud files, full paths
            public int Links, Cloud, Unreadable;
        }

        // what a folder holds, the way BOTH packers take it: real links left out (never followed), files that are only
        // in the cloud left out (never read unasked), folders that cannot be opened counted.
        internal static Found Scan(string root)
        {
            var f = new Found();
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(root));
            while (todo.Count > 0)
            {
                DirectoryInfo d = todo.Pop();
                FileSystemInfo[] items;
                try { items = d.GetFileSystemInfos(); }
                catch { f.Unreadable++; continue; }
                foreach (FileSystemInfo i in items)
                {
                    FileAttributes a;
                    try { a = i.Attributes; } catch { continue; }
                    if (IsLink(i)) { f.Links++; f.Left.Add(i.FullName); continue; }
                    if (i is DirectoryInfo sub) { f.Dirs.Add(sub.FullName); todo.Push(sub); }
                    else if (CloudOnly(a)) { f.Cloud++; f.Left.Add(i.FullName); }
                    else f.Files.Add(i.FullName);
                }
            }
            return f;
        }

        // what one run packs: the files with the name each gets in the archive, the folders, what is left out
        sealed class Survey
        {
            public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>();   // full path, name inside
            public readonly List<string> Dirs = new List<string>();                                                 // names inside
            public readonly List<string> Leave = new List<string>();                                                // 7-Zip: names inside left out
            public int Links, Cloud, Unreadable;
            public bool Gone;
        }

        static Survey Look(List<Work> group, string temp)
        {
            var s = new Survey();
            string self = Path.GetFullPath(temp);
            foreach (Work w in group)
            {
                string root = w.Path.TrimEnd('\\');
                if (!w.IsFolder)
                {
                    if (File.Exists(root)) s.Files.Add(new KeyValuePair<string, string>(root, Path.GetFileName(root))); else s.Gone = true;
                    continue;
                }
                if (!Directory.Exists(root)) { s.Gone = true; continue; }
                string top = Path.GetFileName(root);
                Found f = Scan(root);
                s.Links += f.Links;
                s.Cloud += f.Cloud;
                s.Unreadable += f.Unreadable;
                s.Dirs.Add(top);
                foreach (string d in f.Dirs) s.Dirs.Add(top + "\\" + Path.GetRelativePath(root, d));
                foreach (string file in f.Files)
                {
                    string full = Path.GetFullPath(file);
                    // our own unfinished archive (the result folder is inside what is packed): not a source
                    if (string.Equals(full, self, StringComparison.OrdinalIgnoreCase) || string.Equals(full, self + ".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    s.Files.Add(new KeyValuePair<string, string>(file, top + "\\" + Path.GetRelativePath(root, file)));
                }
                // what 7-Zip must leave out (it finds the folder's content itself): links, cloud files, our own archive
                foreach (string l in f.Left) s.Leave.Add(top + "\\" + Path.GetRelativePath(root, l));
                foreach (string mine in new[] { self, self + ".tmp" })
                    if (mine.StartsWith(Path.GetFullPath(root) + "\\", StringComparison.OrdinalIgnoreCase)) s.Leave.Add(top + "\\" + Path.GetRelativePath(Path.GetFullPath(root), mine));
            }
            return s;
        }

        static string N(long v) { return Lang.Count(v); }        // 1,234 / 1 234

        // how many files a .7z holds (folders not counted). -1 = it could not be listed.
        static long Count7z(string archive)
        {
            List<string> paths, folders;
            long size;
            return List7z(archive, out paths, out folders, out size) ? paths.Count : -1;
        }

        // A .7z's own list: its files and folders (as stored) and what it holds unpacked. False = it could not be listed.
        internal static bool List7z(string archive, out List<string> files, out List<string> folders, out long size)
        {
            files = new List<string>();
            folders = new List<string>();
            size = 0;
            SevenZip.Result r = SevenZip.Run(new[] { "l", "-slt", "-pno-password-given", "--", archive }, null, null, true);
            if (r.ExitCode != 0) return false;
            bool entries = false;
            string path = null;
            foreach (string line in r.Lines)
            {
                if (line.StartsWith("----------")) { entries = true; continue; }
                if (!entries) continue;
                long v;
                if (line.StartsWith("Path = ")) path = line.Substring(7);
                else if (line.StartsWith("Size = ") && long.TryParse(line.Substring(7).Trim(), out v)) size += v;
                else if (line.StartsWith("Attributes = ") && path != null)
                {
                    if (line.Substring(13).StartsWith("D")) folders.Add(path); else files.Add(path);
                    path = null;
                }
            }
            return true;
        }

        // .7z with 7-Zip's engine: the smallest. Every name goes to 7-Zip through a list file (a command line holds at
        // most 32,767 characters: a few hundred long paths would not fit).
        void Pack7z(List<Work> group, string temp, int level, Survey s, Action<double> progress)
        {
            string list = Path.Combine(Path.GetTempPath(), "squeezer-list-" + Guid.NewGuid().ToString("N") + ".txt"), leave = list.Replace("-list-", "-leave-");
            try
            {
                var utf8 = new System.Text.UTF8Encoding(false);
                File.WriteAllLines(list, group.Select(w => w.Path.TrimEnd('\\')), utf8);
                var args = new List<string> { "a", "-t7z", "-mx=" + (level <= 0 ? 1 : level == 1 ? 5 : 9), "-ssw", "-bsp1", "-bso0", "-y", "-scsUTF-8" };
                if (s.Leave.Count > 0) { File.WriteAllLines(leave, s.Leave, utf8); args.Add("-x@" + leave); }
                args.Add(temp);
                args.Add("@" + list);
                SevenZip.Result r = SevenZip.Run(args, Started, p => progress(p / 100.0));
                Ended();
                if (Stopping) throw new Stop();
                // 1 = "warning": the archive is fine, but something was skipped (counted against the list afterwards)
                if (r.ExitCode != 0 && r.ExitCode != 1) throw new EngineFailed(r.Errors, "pack");
            }
            finally
            {
                try { File.Delete(list); } catch { }
                try { File.Delete(leave); } catch { }
            }
        }

        // .zip with what .NET has: bigger than .7z, but every PC and phone opens it. Returns how many files it wrote.
        // Only a source that cannot be OPENED (or whose first bytes cannot be read) is "not in the archive"; once its
        // entry is begun, any trouble (reading the rest, or writing the archive: a full drive) fails the whole line.
        long PackZip(List<Work> group, string temp, int level, Survey s, Action<double> progress)
        {
            long written = 0;
            long total = Math.Max(1, group.Sum(w => w.Size)), done = 0;
            CompressionLevel how = level <= 0 ? CompressionLevel.Fastest : level == 1 ? CompressionLevel.Optimal : CompressionLevel.SmallestSize;
            byte[] buf = new byte[1 << 20];
            var probe = new MemoryStream();
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (string d in s.Dirs) zip.CreateEntry(d.Replace('\\', '/') + "/");
                foreach (var kv in s.Files)
                {
                    Check();
                    string file = kv.Key;
                    FileStream src;
                    int n;
                    try { src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    using (src)
                    {
                        try { n = src.Read(buf, 0, buf.Length); }
                        catch (IOException) { continue; }
                        catch (UnauthorizedAccessException) { continue; }
                        ZipArchiveEntry e = zip.CreateEntry(kv.Value.Replace('\\', '/'), n > 0 ? Level(buf, n, how, probe) : how);
                        try { e.LastWriteTime = File.GetLastWriteTime(file); } catch { }
                        using (Stream dst = e.Open())
                        {
                            while (n > 0)
                            {
                                Check();
                                dst.Write(buf, 0, n);              // a write error (drive full) is NOT caught here: the line fails
                                done += n;
                                progress(done / (double)total);
                                try { n = src.Read(buf, 0, buf.Length); }
                                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                                { throw new Exception(Lang.F("a file could not be read to its end while packing: {0}", Path.GetFileName(file))); }
                            }
                        }
                    }
                    written++;
                }
            }
            return written;
        }

        // Effort for zip (zip never goes through 7zr: it only knows .7z): .NET's deflate, which is zlib-ng: "fast" =
        // level 1, "normal" = level 6, "smallest" = level 9. zlib-ng's level 1 only knows fixed codes: on text with a
        // small alphabet it does not pack at all (round 3: a folder of such files got BIGGER at every effort, because
        // the old test, packing a sample at level 1, also stored every such file as it is). Now a sample of the file's
        // first bytes is packed at the effort chosen; for "fast", if that does not pack it, at "normal"; only what
        // packs at neither is stored as it is (photos, video, archives).
        internal static CompressionLevel Level(byte[] buf, int n, CompressionLevel how, MemoryStream probe)
        {
            int take = Math.Min(n, 128 * 1024);
            Func<CompressionLevel, long> packed = lv =>
            {
                probe.SetLength(0);
                using (var d = new DeflateStream(probe, lv, true)) d.Write(buf, 0, take);
                return probe.Length;
            };
            long at = packed(how);
            // zlib-ng's level 9 is sometimes a little BIGGER than its level 6: "smallest" takes whichever is smaller
            if (how == CompressionLevel.SmallestSize) { long six = packed(CompressionLevel.Optimal); if (six < at) { how = CompressionLevel.Optimal; at = six; } }
            if (at < take * 0.97) return how;
            if (how == CompressionLevel.Fastest && packed(CompressionLevel.Optimal) < take * 0.97) return CompressionLevel.Optimal;
            return CompressionLevel.NoCompression;
        }

        void CheckZip(string zipFile, long written)
        {
            using (ZipArchive z = ZipFile.OpenRead(zipFile))
            {
                long files = 0;
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    Check();
                    if (e.FullName.EndsWith("/")) continue;
                    files++;
                    using (Stream s = e.Open()) s.CopyTo(Stream.Null);      // every byte is read back and unpacked
                }
                if (files != written) throw new Exception(Lang.T("the archive did not pass its check: it was not kept"));
            }
        }

        // ------------------------------------------------------------------------------------------------ unpacking

        void RunUnpack(Work w)
        {
            string tempDir = null;
            w.State = WorkState.Running;
            w.Progress = 0;
            w.Warn = "";
            Began(w);
            try
            {
                if (!File.Exists(w.Path)) throw new Exception(Lang.T("it is not there any more"));
                string kind = Archives.KindOf(w.Path);
                if (kind == "rar") throw new Exception(Lang.T("rar archives cannot be opened by Squeezer (only 7z, zip, tar, tar.gz, gz)"));
                if (!Archives.CanOpen(w.Path)) throw new Exception(Lang.T("not an archive Squeezer can open (7z, zip, tar, tar.gz, gz)"));
                string dir = OutDirOf(w), name = Archives.BaseName(w.Path);
                Directory.CreateDirectory(dir);

                // what the archive says it holds must fit on the drive it is opened onto
                long need = DeclaredSize(w.Path, kind), free = FreeSpace(dir);
                Check();
                if (need > 0 && free >= 0 && need > free)
                    throw new Exception(Lang.F("it needs {0}, the drive has {1} free: it was not unpacked", Txt.Size(need), Txt.Size(free)));

                tempDir = Path.Combine(dir, name + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(tempDir);
                string inside = Path.GetFullPath(tempDir) + "\\";

                if (kind == "7z")
                {
                    // two names that differ only in case ("A.txt" and "a.txt") are ONE name on Windows: 7-Zip would
                    // silently write the second over the first. Refused, the same as for zip.
                    List<string> listed, listedDirs;
                    long listedSize;
                    if (List7z(w.Path, out listed, out listedDirs, out listedSize))
                    {
                        var seen7 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string d in listedDirs) seen7[d.TrimEnd('\\')] = d;
                        foreach (string f7 in listed)
                        {
                            string other;
                            if (seen7.TryGetValue(f7, out other) && !string.Equals(other, f7, StringComparison.Ordinal))
                                throw new Exception(Lang.F("two things in the archive get the same name on Windows (\"{0}\" and \"{1}\"): it was not unpacked", other, f7));
                            seen7[f7] = f7;
                        }
                    }
                    Check();
                    // a password is always given (a made-up one): an archive without one ignores it, a protected one
                    // answers "wrong password" at once instead of asking a question nobody can answer
                    SevenZip.Result r = SevenZip.Run(new[] { "x", "-y", "-bsp1", "-bso0", "-pno-password-given", "-o" + tempDir, "--", w.Path },
                        Started, p => w.Progress = Math.Max(w.Progress, Math.Min(0.999f, p / 100f)));
                    Ended();
                    Check();
                    if (r.ExitCode != 0) throw new EngineFailed(r.Errors, "open");
                }
                else if (kind == "zip") w.Warn = UnpackZip(w, tempDir, inside);
                else if (kind == "tar")
                {
                    using (var f = File.OpenRead(w.Path))
                    using (var watch = new Watch(f, () => { Check(); w.Progress = Math.Min(0.999f, (float)(f.Position / (double)Math.Max(1, f.Length))); }))
                        TarFile.ExtractToDirectory(watch, tempDir, false);
                }
                else if (kind == "tgz")
                {
                    // a stop is honoured inside a big tar (every read looks); a cut-off one is found by its gzip trailer
                    using (var f = File.OpenRead(w.Path))
                    using (var gz = new GZipStream(f, CompressionMode.Decompress))
                    using (var watch = new Watch(gz, () => { Check(); w.Progress = Math.Min(0.999f, (float)(f.Position / (double)Math.Max(1, f.Length))); }))
                    {
                        TarFile.ExtractToDirectory(watch, tempDir, false);
                        watch.Drain();
                        if (!Whole(w.Path, watch.Total, null)) throw new Exception(Lang.T("the archive is cut off or damaged: it was not unpacked"));
                    }
                }
                else
                {
                    // one file packed with gzip: "notes.txt.gz" -> "notes.txt". Its end says how long it is and its CRC:
                    // a cut-off file (that .NET reads without a word) is refused.
                    uint crc = Crc32.Start;
                    long total = 0;
                    using (var f = File.OpenRead(w.Path))
                    using (var gz = new GZipStream(f, CompressionMode.Decompress))
                    using (var o = new FileStream(Path.Combine(tempDir, name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        byte[] buf = new byte[1 << 20];
                        int n;
                        while ((n = gz.Read(buf, 0, buf.Length)) > 0)
                        {
                            Check();
                            o.Write(buf, 0, n);
                            crc = Crc32.Add(crc, buf, n);
                            total += n;
                            w.Progress = Math.Min(0.999f, (float)(f.Position / (double)Math.Max(1, f.Length)));
                        }
                    }
                    if (!Whole(w.Path, total, Crc32.End(crc))) throw new Exception(Lang.T("the archive is cut off or damaged: it was not unpacked"));
                }
                Check();

                // links (symbolic links, junctions) are never let out of an archive: whatever made them, the whole
                // archive is refused (the unfinished folder is removed without following them)
                if (Links(tempDir).Count > 0) throw new Exception(Lang.T("this archive holds links: it was not unpacked"));

                // what came out takes its place. A FOLDER result is named after the archive ("many.zip" holding one folder
                // "m", or several things -> "many"). Exactly one FILE inside keeps its OWN name and ending (a file's name is
                // its own: space.zip holding fine.txt -> fine.txt), next to the archive, "(2)" if taken.
                string[] got = Directory.GetFileSystemEntries(tempDir);
                if (got.Length == 0) throw new Exception(Lang.T("the archive is empty"));
                string final;
                if (got.Length == 1 && File.Exists(got[0]))
                {
                    string own = Path.GetFileName(got[0]), fx = Path.GetExtension(own).TrimStart('.');
                    final = MoveToFree(got[0], dir, fx.Length > 0 ? Path.GetFileNameWithoutExtension(own) : own, fx, false);
                    try { Directory.Delete(tempDir, false); tempDir = null; } catch { }
                }
                else if (got.Length == 1)
                {
                    final = MoveToFree(got[0], dir, name, "", true);
                    try { Directory.Delete(tempDir, false); tempDir = null; } catch { }
                }
                else
                {
                    final = MoveToFree(tempDir, dir, name, "", true);
                    tempDir = null;
                }
                long bytes = 0;
                int files = 0;
                if (File.Exists(final)) { bytes = new FileInfo(final).Length; files = 1; }
                else foreach (string f in Scan(final).Files) { try { bytes += new FileInfo(f).Length; files++; } catch { } }
                w.OutPath = final;
                w.OutBytes = bytes;
                Took(w);
                w.Note = Lang.N(files, "{0} file", "{0} files", N(files));
                if (w.Warn.Length > 0) Say(2, w.Name + ": " + w.Warn);
                w.Progress = 1;
                w.State = WorkState.Done;
            }
            catch (Stop) { Took(w); w.Warn = ""; w.State = WorkState.Stopped; }
            catch (Exception ex)
            {
                Took(w);
                w.Warn = "";
                if (Stopping) w.State = WorkState.Stopped;
                else
                {
                    string m = ex.Message;
                    if (ex is InvalidDataException) m = m.IndexOf("ncrypt", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                        ? Lang.T("it is protected by a password: Squeezer cannot open those yet") : Lang.T("the archive is damaged, or not what its name says");
                    else if (ex is EndOfStreamException) m = Lang.T("the archive is cut off or damaged: it was not unpacked");
                    else if (m.Contains("outside the specified destination")) m = Lang.T("the archive tries to write outside its own folder: refused, nothing was kept");
                    else if ((ex.HResult & 0xFFFF) == 1314) m = Lang.T("this archive holds links: it was not unpacked");       // Windows refused to make one
                    else if (ex is IOException && tempDir != null && m.IndexOf(PartMark, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string s = Scrub(m);
                        int q1 = s.IndexOf('\''), q2 = s.LastIndexOf('\'');
                        string inner = q2 > q1 + 1 ? s.Substring(q1 + 1, q2 - q1 - 1) : "";
                        m = inner.Length > 0 ? Lang.F("this archive holds a name Windows cannot keep: \"{0}\": it was not unpacked", inner) : Lang.T("this archive holds a name Windows cannot keep: it was not unpacked");
                    }
                    else if (ex.GetType() != typeof(Exception) && !(ex is EngineFailed)) m = Plain(ex);
                    m = Scrub(m);
                    w.Error = m;
                    w.Said = ex is EngineFailed ? Scrub(((EngineFailed)ex).Said) : "";
                    w.State = WorkState.Failed;
                    Say(3, w.Name + ": " + m);
                }
            }
            finally
            {
                Ended();
                if (tempDir != null) RemoveOurs(new[] { w }, null, tempDir);
            }
        }

        // A zip entry written out by us (not .NET's ExtractToFile): a stop or pause is honoured inside one huge entry,
        // and the CRC the archive keeps is checked: a damaged entry (that .NET unpacks without a word) is refused.
        void Extract(ZipArchiveEntry e, string target, long doneBefore, long total, Work w)
        {
            uint crc = Crc32.Start;
            long got = 0;
            byte[] buf = new byte[1 << 20];
            using (Stream src = e.Open())
            using (var o = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            {
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    Check();
                    o.Write(buf, 0, n);
                    crc = Crc32.Add(crc, buf, n);
                    got += n;
                    if (e.Length > 0) w.Progress = Math.Min(0.999f, (float)((doneBefore + e.CompressedLength * (got / (double)e.Length)) / total));
                }
            }
            if (got != e.Length || Crc32.End(crc) != e.Crc32)
                throw new Exception(Lang.F("the archive is damaged (\"{0}\" does not come out as it went in): it was not unpacked", e.FullName));
            try { File.SetLastWriteTime(target, e.LastWriteTime.DateTime); } catch { }
        }

        // a gzip's end holds the CRC and the length (mod 2^32) of what it packed; a cut-off file has something else there
        internal static bool Whole(string gzFile, long length, uint? crc)
        {
            try
            {
                using (var f = File.OpenRead(gzFile))
                {
                    if (f.Length < 18) return false;
                    f.Seek(-8, SeekOrigin.End);
                    var b = new byte[8];
                    if (f.Read(b, 0, 8) != 8) return false;
                    if (BitConverter.ToUInt32(b, 4) != (uint)(length & 0xFFFFFFFF)) return false;
                    return crc == null || BitConverter.ToUInt32(b, 0) == crc.Value;
                }
            }
            catch { return false; }
        }

        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        // why Windows cannot keep this name of a zip entry ("" = it can). The last part of a FILE's name may end in a
        // dot or a space: Windows drops it ("x." -> "x"); a folder cannot (its files would not be found).
        internal static string Unkeepable(string entry, bool folder)
        {
            string[] parts = entry.Replace('\\', '/').TrimEnd('/').Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p == "." || p == "..") continue;
                if (p.Any(c => c < 32 || "<>:\"|?*".IndexOf(c) >= 0)) return Lang.T("a sign Windows does not allow in a name");
                if (Reserved.Contains(p.Split('.')[0].TrimEnd(' '))) return Lang.T("a name Windows keeps for itself");
                bool last = i == parts.Length - 1 && !folder;
                if (!last && p.EndsWith(" ")) return Lang.T("a folder name that ends in a space");
                if (!last && p.EndsWith(".")) return Lang.T("a folder name that ends in a dot");
            }
            return "";
        }

        static string FullOrNull(string dir, string rel) { try { return Path.GetFullPath(Path.Combine(dir, rel)).TrimEnd('\\'); } catch { return null; } }

        // A zip opened with .NET. Names Windows cannot keep (a file and a folder with the same name, a folder name
        // ending in a space, a forbidden sign...) are left out and the rest is opened; the return value says what was
        // left out ("" = nothing). An entry that would land outside, or two that differ only by case: refused whole.
        string UnpackZip(Work w, string tempDir, string inside)
        {
            using (ZipArchive z = ZipFile.OpenRead(w.Path))
            {
                Func<ZipArchiveEntry, bool> isDir = e => e.FullName.EndsWith("/") || e.FullName.EndsWith("\\");
                // 1. nothing may land outside (checked for every entry first, whatever else is wrong with it)
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string target = FullOrNull(tempDir, e.FullName);
                    if (target != null && !(target + "\\").StartsWith(inside, StringComparison.OrdinalIgnoreCase))
                        throw new Exception(Lang.F("the archive tries to write outside its own folder ({0}): refused, nothing was kept", e.FullName));
                }
                // 2. every folder the archive makes (said or implied), as Windows names it
                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string[] parts = e.FullName.Replace('\\', '/').TrimEnd('/').Split('/');
                    int upto = isDir(e) ? parts.Length : parts.Length - 1;
                    for (int i = 1; i <= upto; i++)
                    {
                        string t = FullOrNull(tempDir, string.Join("/", parts, 0, i));
                        if (t != null) folders.Add(t);
                    }
                }
                // 3. what Windows cannot keep is left out
                var skip = new HashSet<ZipArchiveEntry>();
                var said = new List<string>();
                int leftFiles = 0, leftFolders = 0, keep = 0, more = 0;
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    bool dirEntry = isDir(e);
                    string why = Unkeepable(e.FullName, dirEntry);
                    string target = FullOrNull(tempDir, e.FullName);
                    if (why.Length == 0 && target == null) why = Lang.T("a name Windows cannot read");
                    if (why.Length == 0 && !dirEntry && folders.Contains(target)) why = Lang.T("a file and a folder have that name");
                    if (why.Length == 0) { if (!dirEntry) keep++; continue; }
                    skip.Add(e);
                    if (dirEntry) leftFolders++; else leftFiles++;
                    if (dirEntry && leftFiles > 0) continue;
                    if (said.Count < 3) said.Add("\"" + e.FullName.TrimEnd('/') + "\" (" + why + ")"); else more++;
                }
                string list = more > 0 ? Lang.F("{0} and {1} more", string.Join(", ", said), more) : string.Join(", ", said);
                if (leftFiles > 0 && keep == 0) throw new Exception(Lang.F("this archive holds only names Windows cannot keep: {0}: nothing was unpacked", list));

                long total = Math.Max(1, z.Entries.Sum(e => e.CompressedLength)), done = 0;
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    Check();
                    if (skip.Contains(e)) continue;
                    string target = FullOrNull(tempDir, e.FullName);
                    string seen;
                    if (names.TryGetValue(target, out seen) && !isDir(e))
                        throw new Exception(Lang.F("two things in the archive get the same name on Windows (\"{0}\" and \"{1}\"): it was not unpacked", seen, e.FullName));
                    names[target] = e.FullName;
                    try
                    {
                        if (isDir(e)) { Directory.CreateDirectory(target); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        Extract(e, target, done, total, w);
                    }
                    catch (IOException ex) when ((ex.HResult & 0xFFFF) != 112 && (ex.HResult & 0xFFFF) != 39 && !(ex is EndOfStreamException))      // a full drive is said as such
                    { throw new Exception(Lang.F("this archive holds a name Windows cannot keep: \"{0}\": it was not unpacked", e.FullName)); }
                    done += e.CompressedLength;
                    w.Progress = Math.Min(0.999f, (float)(done / (double)total));
                }
                // a file name ending in a dot or a space: Windows keeps it without that ending ("file." -> "file"): said
                var dropped = z.Entries.Where(e => !isDir(e) && !skip.Contains(e)).Select(e => e.FullName.Replace('\\', '/').Split('/').Last()).Where(n => n.EndsWith(".") || n.EndsWith(" ")).ToList();
                string renamed = dropped.Count == 0 ? "" : dropped.Count == 1 ? Lang.F("1 name was changed by Windows (a dot or space at the end is dropped): \"{0}\"", dropped[0])
                               : Lang.F("{0} names were changed by Windows (a dot or space at the end is dropped): \"{1}\" and more", N(dropped.Count), dropped[0]);
                if (leftFiles + leftFolders == 0) return renamed;
                string what = leftFiles > 0 ? Lang.N(leftFiles, "{0} file was left out, the rest is unpacked", "{0} files were left out, the rest is unpacked", N(leftFiles))
                                            : Lang.N(leftFolders, "{0} empty folder was left out, the rest is unpacked", "{0} empty folders were left out, the rest is unpacked", N(leftFolders));
                return Lang.F("this archive holds names Windows cannot keep: {0}: {1}", list, what) + (renamed.Length > 0 ? "  ·  " + renamed : "");
            }
        }

        // what an archive says it holds, unpacked, in bytes (-1 = it does not say). For gz / tar.gz it is the size
        // the gzip trailer gives, which is a lower bound (it only keeps the last 32 bits); for tar, the tar itself.
        internal static long DeclaredSize(string path, string kind)
        {
            try
            {
                if (kind == "zip")
                    using (ZipArchive z = ZipFile.OpenRead(path)) return z.Entries.Sum(e => e.Length);
                if (kind == "tar") return new FileInfo(path).Length;
                if (kind == "gz" || kind == "tgz")
                {
                    using (var f = File.OpenRead(path))
                    {
                        if (f.Length < 18) return -1;
                        f.Seek(-4, SeekOrigin.End);
                        var b = new byte[4];
                        if (f.Read(b, 0, 4) != 4) return -1;
                        return BitConverter.ToUInt32(b, 0);
                    }
                }
                if (kind == "7z")
                {
                    SevenZip.Result r = SevenZip.Run(new[] { "l", "-slt", "-pno-password-given", "--", path }, null, null, true);
                    if (r.ExitCode != 0) return -1;
                    long sum = 0;
                    bool entries = false;
                    foreach (string line in r.Lines)
                    {
                        if (line.StartsWith("----------")) { entries = true; continue; }
                        long v;
                        if (entries && line.StartsWith("Size = ") && long.TryParse(line.Substring(7).Trim(), out v)) sum += v;
                    }
                    return sum;
                }
            }
            catch { }
            return -1;
        }

        static long FreeSpace(string dir)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\")) return -1;
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        // ------------------------------------------------------------------------------------------------ where it stands

        public Snapshot Look()
        {
            var s = new Snapshot { Total = Works.Count, Elapsed = wall.Elapsed.TotalSeconds };
            double all = 0, done = 0;
            foreach (Work w in Works)
            {
                double weight = Math.Max(1, w.Size);
                WorkState st = w.State;
                all += weight;
                if (st == WorkState.Done) { done += weight; s.Done++; s.BytesIn += w.Size; s.BytesOut += w.OutBytes; }
                else if (st == WorkState.Failed) { done += weight; s.Failed++; }
                else if (st == WorkState.Running) { done += weight * w.Progress; s.RunningNow++; s.Left++; }
                else if (st == WorkState.Waiting) s.Left++;
                else done += weight;
            }
            s.Percent = all > 0 ? 100.0 * done / all : 0;
            if (!Running && s.Left == 0) s.Percent = 100;
            if (s.Percent > 0.5 && s.Percent < 100 && s.Elapsed > 1) s.SecondsLeft = s.Elapsed * (100 - s.Percent) / s.Percent;
            return s;
        }

        // how big a folder is, and how many files (links are not followed)
        public static void Measure(string dir, out long bytes, out int files)
        {
            int folders;
            Measure(dir, out bytes, out files, out folders);
        }

        // ... and how many folders it holds (a folder of empty folders is not empty: it is packed, folders and all)
        public static void Measure(string dir, out long bytes, out int files, out int folders)
        {
            folders = 0;
            bytes = 0;
            files = 0;
            try
            {
                Found found = Scan(dir);
                folders = found.Dirs.Count;
                foreach (string f in found.Files)
                {
                    try { bytes += new FileInfo(f).Length; files++; } catch { }
                }
            }
            catch { }
        }
    }

    // Numbers, sizes and times to SHOW, the way the current language writes them (docs\FRENCH.md): the shared Fmt's
    // shown forms ("1.50 MB" / "1,50 Mo", "3m 20s" / "3 min 20 s"), and "42%" / "42 %". Never for a file name, a
    // setting or an engine's argument (those use Fmt.Num, invariant).
    internal static class Txt
    {
        public static string Num(double v, string format) { return Fmt.Show(v, format); }      // "1.5" / "1,5", never grouped
        public static string Size(long bytes) { return Fmt.Size(bytes); }                    // 1 MB = 1,048,576 bytes, Explorer's way
        public static string Time(double seconds) { return Fmt.Time(seconds); }
        public static string Pct(string number) { return Lang.Pct(number); }
    }

    // the CRC-32 that zip and gzip keep for each file
    internal static class Crc32
    {
        static readonly uint[] table = Make();
        public const uint Start = 0xFFFFFFFF;
        static uint[] Make()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        public static uint Add(uint crc, byte[] b, int n) { for (int i = 0; i < n; i++) crc = table[(crc ^ b[i]) & 0xFF] ^ (crc >> 8); return crc; }
        public static uint End(uint crc) { return crc ^ 0xFFFFFFFF; }
    }

    // a stream read through: every read first calls 'each' (a stop or pause is honoured there) and counts the bytes
    internal sealed class Watch : Stream
    {
        readonly Stream inner;
        readonly Action each;
        public long Total;
        public Watch(Stream inner, Action each) { this.inner = inner; this.each = each; }
        public override int Read(byte[] buffer, int offset, int count) { each?.Invoke(); int n = inner.Read(buffer, offset, count); Total += n; return n; }
        public void Drain() { var b = new byte[1 << 16]; while (Read(b, 0, b.Length) > 0) { } }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { return Total; } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
