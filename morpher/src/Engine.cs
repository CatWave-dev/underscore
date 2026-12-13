using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Morpher
{
    public enum JobState { Waiting, Running, Done, Failed, Stopped }

    // One file to turn into one target.
    public sealed class Job
    {
        public MediaInfo Src;
        public Target Target;
        public string OutDir = "";                  // the folder the result goes into
        public Options Opt;                         // its own options (null = those of the run)
        public string Suffix = "";                  // added to the name of the result: " (smaller)"

        public volatile JobState State = JobState.Waiting;
        public volatile float Progress;             // 0..1
        public volatile string OutPath = "", Note = "", Error = "";
        public volatile string Warn = "";           // done, but something to look at: shorter than the source says, made very small to fit
        // What the words above say, as facts (the words are in the language of the window: never read them back)
        public volatile bool Fitted;                // a size limit turned something down ("made to fit under ...")
        public double FitFps;                       // a moving picture made to fit: its pictures a second (0 = not that)
        public int FitColors;                       // made to fit with fewer colours: how many (0 = as usual)
        public volatile string Said = "";           // failed and the reason is only the converter's own last line: that line ("" otherwise)
        public long OutBytes;
        public double Seconds, Speed;               // how long it took; for video and sound: times faster than it plays
        public string Class = "picture";
        public double Units = 1;

        internal bool Picked;
        internal volatile Process Proc;
        internal readonly Stopwatch Clock = new Stopwatch();
        internal string PageJpeg;                   // "pdf, all in one": this picture as a page, waiting for the others
        internal float Floor;                       // progress already shown: a new attempt carries on from here (it never goes back)
        internal double LastSeconds;                // seconds of media the last engine run got to
        internal string LeftOut = "";               // what the last plan used leaves out of the source (said on the line)
        internal bool CardFailed;                   // an engine run with the graphics card failed (the processor gets one try)
    }

    // What a size limit will do to a file, worked out before converting with the engine's own maths.
    public sealed class Foresight
    {
        public int Width, Height;                   // the picture it will (about) have; 0 = not known
        public int Kbps;                            // sound: the bit rate it will get
        public bool Small;                          // very small: under a quarter of its usual side, under 320 for video and gifs, sound under 48 kb/s
        public bool Impossible;                     // it cannot fit at all
        public string Text = "";                    // what the line says ("" = nothing worth saying)
        public bool NeedsRun;                       // gifs and pictures: only a real run of the engine can tell (Converter.Measure)
    }

    public sealed class ClassRow
    {
        public string Name = "", LeftText = "", Pace = "";
        public int Left;
        public double Seconds;
    }

    public sealed class Estimate
    {
        public double Percent, SecondsLeft, Elapsed;
        public int Total, Done, Failed, Left, RunningNow;
        public long BytesIn, BytesOut;
        public List<ClassRow> Rows = new List<ClassRow>();
    }

    // Runs a list of jobs. Rules that never bend:
    //  - the source file is only ever read;
    //  - a result never overwrites anything (a taken name becomes "name (2).ext");
    //  - a result is written under a temporary name and renamed when complete; a failed or stopped job leaves nothing.
    public sealed class Converter
    {
        public const string PartMark = ".morpher-part-";

        public readonly List<Job> Jobs;
        public readonly Options Opt;
        public readonly int Lanes;                  // how many light jobs (pictures, sound, copies) run side by side
        public volatile bool Running, Paused, Stopping;
        public readonly ConcurrentQueue<KeyValuePair<int, string>> Events = new ConcurrentQueue<KeyValuePair<int, string>>();
        public event Action Finished;

        readonly object gate = new object();
        readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<Process> frozen = new HashSet<Process>();                                     // under gate: each one frozen exactly once
        readonly HashSet<string> madeDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // result folders this run created
        readonly Stopwatch wall = new Stopwatch();
        readonly string tempDir;
        int tempCount;

        sealed class Stop : Exception { }

        // a conversion that failed: the words for the line, and the converter's own last line when that is the reason
        sealed class Failed : Exception
        {
            public readonly string Said;
            public Failed(string words, string said) : base(words) { Said = said ?? ""; }
        }

        public Converter(IEnumerable<Job> jobs, Options opt, int lanes = 0)
        {
            Jobs = jobs.ToList();
            Opt = opt ?? new Options();
            Lanes = lanes > 0 ? lanes : Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2));
            tempDir = Path.Combine(Path.GetTempPath(), "morpher-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            foreach (Job j in Jobs)
            {
                Plan p = Recipe.Build(j.Src, j.Target, O(j));
                j.Class = p.Class;
                j.Units = Math.Max(0.01, p.Units) * (O(j).MaxBytes > 0 && p.Class == "video" ? 1.6 : 1);     // aiming at a size = two passes
            }
        }

        // 0 plain, 1 good, 2 warning, 3 error
        void Say(int level, string text) { Events.Enqueue(new KeyValuePair<int, string>(level, text)); }

        public void Start()
        {
            if (Running) return;
            Running = true;
            wall.Restart();
            var threads = new List<Thread>();
            threads.Add(new Thread(() => Lane(true)) { IsBackground = true, Name = "morpher-heavy" });
            for (int i = 0; i < Lanes; i++) threads.Add(new Thread(() => Lane(false)) { IsBackground = true, Name = "morpher-light-" + i });
            var boss = new Thread(() =>
            {
                foreach (Thread t in threads) t.Start();
                foreach (Thread t in threads) t.Join();
                try { FinishBooks(); } catch (Exception ex) { Say(3, Lang.F("the pdf could not be written: {0}. try again", Plain(ex))); }
                foreach (Job j in Jobs) if (j.State == JobState.Waiting || j.State == JobState.Running) j.State = JobState.Stopped;
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                RemoveEmptyMadeDirs();
                wall.Stop();
                Running = false;
                Finished?.Invoke();
            }) { IsBackground = true, Name = "morpher-boss" };
            boss.Start();
        }

        // Pause and resume flip the flag INSIDE the lock, so an engine that starts at that very moment is either frozen
        // by its start (and thawed by Resume) or not frozen at all; and a process is never frozen twice.
        public void Pause()
        {
            if (!Running || Paused || Stopping) return;
            lock (gate)
            {
                if (Paused) return;
                Paused = true;
                wall.Stop();
                foreach (Job j in Jobs)
                    if (j.State == JobState.Running && j.PageJpeg == null) { FreezeProc(j.Proc); j.Clock.Stop(); }
            }
        }

        public void Resume()
        {
            if (!Paused) return;
            lock (gate)
            {
                if (!Paused) return;
                Paused = false;
                foreach (Job j in Jobs)
                    if (j.State == JobState.Running && j.PageJpeg == null) { ThawProc(j.Proc); j.Clock.Start(); }
                foreach (Process p in frozen.ToList()) ThawProc(p);
                wall.Start();
            }
        }

        public void Cancel()
        {
            if (!Running) return;
            Stopping = true;
            lock (gate)
            {
                foreach (Job j in Jobs)
                {
                    Process p = j.Proc;
                    if (p == null) continue;
                    ThawProc(p);
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                }
                foreach (Process p in frozen.ToList()) ThawProc(p);
                Paused = false;
            }
        }

        // freeze / thaw that match: freezing a frozen process or thawing a running one does nothing (call under gate)
        internal void FreezeProc(Process p)
        {
            lock (gate) { if (p != null && frozen.Add(p)) Native.Freeze(p); }
        }

        internal void ThawProc(Process p)
        {
            lock (gate) { if (p != null && frozen.Remove(p)) Native.Thaw(p); }
        }

        void Lane(bool heavy)
        {
            while (true)
            {
                while (Paused && !Stopping) Thread.Sleep(50);
                if (Stopping) return;
                Job j = null;
                lock (gate)
                    foreach (Job c in Jobs)
                        if (c.State == JobState.Waiting && !c.Picked && (c.Class == "video") == heavy) { c.Picked = true; j = c; break; }
                if (j == null) return;
                RunJob(j);
            }
        }

        string TempFile(string ext)
        {
            Directory.CreateDirectory(tempDir);
            return Path.Combine(tempDir, Interlocked.Increment(ref tempCount) + "." + ext);
        }

        // a name nobody has: not on the disk, and not promised to another job of this run
        string Reserve(string dir, string name, string ext)
        {
            lock (gate)
            {
                for (int n = 1; ; n++)
                {
                    string path = Path.Combine(dir, name + (n == 1 ? "" : " (" + n + ")") + "." + ext);
                    if (File.Exists(path) || Directory.Exists(path) || taken.Contains(path)) continue;
                    taken.Add(path);
                    return path;
                }
            }
        }

        // false = it is still there (an antivirus or an indexer holding it): tried a few times with a short wait first
        internal static bool Remove(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            for (int i = 0; ; i++)
            {
                try { if (!File.Exists(path)) return true; File.Delete(path); if (!File.Exists(path)) return true; }
                catch { }
                if (i >= 5) return false;
                Thread.Sleep(150 + 100 * i);
            }
        }

        // our own unfinished file is removed; if that fails, the line and the log say so
        void RemovePart(Job j, string temp)
        {
            if (temp == null || !temp.Contains(PartMark)) return;          // only ever our own unfinished file
            if (Remove(temp)) return;
            string word = Lang.F("could not remove the unfinished file: {0}", Path.GetFileName(temp));
            j.Error = j.Error.Length > 0 ? j.Error + "  ·  " + word : word;
            Say(2, Lang.F("could not remove the unfinished file: {0} (in {1})", Path.GetFileName(temp), Path.GetDirectoryName(temp)));
        }

        // the folder the result goes into; one this run makes is remembered, so it can go again if it stays empty
        void MakeDir(string dir)
        {
            if (File.Exists(dir)) throw new Exception(Lang.F("the result folder is a file, not a folder: {0}", dir));
            lock (gate)
            {
                try
                {
                    var missing = new List<string>();
                    for (string d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
                    Directory.CreateDirectory(dir);
                    foreach (string d in missing) madeDirs.Add(d);
                }
                catch (Exception ex) { throw new Exception(Lang.F("the result folder cannot be made: {0}", Plain(ex))); }
            }
        }

        // the result folders this run made and left empty (every result failed or was stopped) are taken away again:
        // only those, only when empty, never a folder that was there before
        void RemoveEmptyMadeDirs()
        {
            List<string> dirs;
            lock (gate) dirs = madeDirs.OrderByDescending(d => d.Length).ToList();
            foreach (string d in dirs)
            {
                try
                {
                    var info = new DirectoryInfo(d);
                    if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (info.EnumerateFileSystemInfos().Any()) continue;
                    info.Delete(false);
                }
                catch { }
            }
        }

        // .NET's own words for the usual troubles, in plain ones
        internal static string Plain(Exception ex)
        {
            int code = ex.HResult & 0xFFFF;
            if (ex is UnauthorizedAccessException || code == 5) return Lang.T("cannot write there (no permission)");
            if (code == 112 || code == 39) return Lang.T("the drive is full");
            if (code == 32 || code == 33) return Lang.T("a file is in use by another program");
            if (ex is PathTooLongException || code == 206) return Lang.T("the name is too long for Windows: shorten the file name or pick a shorter folder");
            if (code == 267 || code == 123 || ex is ArgumentException || ex is NotSupportedException) return Lang.T("the folder name is not valid");
            if (code == 183 || code == 80) return Lang.T("a file with that name is in the way");
            if (ex is DirectoryNotFoundException || code == 3) return Lang.T("the folder is not there");
            if (ex is DriveNotFoundException || code == 15 || code == 21) return Lang.T("the drive is not there");
            // anything else: plain words first, Windows' own words after them
            return Lang.F("Windows said: {0}", ex.Message.TrimEnd('.', ' '));
        }

        const int MaxPath = 259;        // what Windows (and the engine) accept for a whole path

        // the result takes its final name; if someone took it in the meantime, the next free one
        string Land(string temp, string final)
        {
            for (int tries = 0; tries < 50; tries++)
            {
                try { File.Move(temp, final, false); return final; }
                catch (IOException) when (File.Exists(final))
                {
                    final = Reserve(Path.GetDirectoryName(final), Path.GetFileNameWithoutExtension(final), Path.GetExtension(final).TrimStart('.'));
                }
            }
            throw new Exception(Lang.T("could not give the result its name"));
        }

        Options O(Job j) { return j.Opt ?? Opt; }

        // a new attempt at the same job: its progress carries on from where it is (it never goes back)
        static void NewAttempt(Job j) { j.Floor = j.Progress; j.LastSeconds = 0; }

        static void Raise(Job j, double p)
        {
            float v = (float)Math.Max(0, Math.Min(0.995, p));
            if (v > j.Progress) j.Progress = v;
        }

        Ffmpeg.Result RunFf(Job j, List<string> args, double share0 = 0, double share1 = 1)
        {
            double total = j.Src.Duration;
            Directory.CreateDirectory(tempDir);
            Process mine = null;
            j.LastSeconds = 0;
            try
            {
                return Ffmpeg.Run(args,
                    p =>
                    {
                        lock (gate) { mine = p; j.Proc = p; if (Paused) FreezeProc(p); }
                        if (Stopping) { try { p.Kill(true); } catch { } }
                    },
                    (seconds, size, speed) =>
                    {
                        if (seconds > 0) j.LastSeconds = seconds;
                        if (total > 0)
                        {
                            double part = share0 + (share1 - share0) * Math.Max(0, Math.Min(0.995, seconds / total));
                            Raise(j, j.Floor + (1 - j.Floor) * part);
                        }
                        if (speed > 0) j.Speed = speed;
                        if (size > 0) j.OutBytes = size;
                    }, tempDir);
            }
            finally { lock (gate) { if (mine != null) frozen.Remove(mine); } }
        }

        // what went wrong, in plain words (said = the converter's own last line, when that is all there is to say)
        static string Reason(string errors, out string said)
        {
            said = "";
            string e = errors ?? "";
            if (e.Contains("Permission denied")) return Lang.T("cannot write there (no permission)");
            if (e.Contains("No space left")) return Lang.T("the drive is full");
            if (e.Contains("Invalid data found")) return Lang.T("the file is damaged, or not what its name says");
            if (e.Contains("does not contain any stream") || e.Contains("matches no streams")) return Lang.T("nothing in it for this format");
            string last = e.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
            int at = last.IndexOf("] ", StringComparison.Ordinal);
            if (last.StartsWith("[") && at > 0) last = last.Substring(at + 2);
            if (last.Length > 160) last = last.Substring(0, 160) + "…";
            // the converter's own last words are never shown alone (and never translated): they are said as what they are
            said = last;
            return last.Length > 0 ? Lang.F("could not convert it: {0}", last) : Lang.T("the converter stopped without saying why");
        }

        // the failure to throw when the engine did not make it
        static Failed Fail(string errors) { string said; string words = Reason(errors, out said); return new Failed(words, said); }

        // One conversion of this job into 'file' (two ffmpeg runs for a two-pass encode). True when something was made.
        // stopAt > 0: the engine stops writing at that many bytes (a first try that turns out far too big is not finished)
        bool Make(Job j, string input, string file, Fit f, out Ffmpeg.Result r, out Plan plan, bool plain = false, long stopAt = 0)
        {
            Remove(file);
            Options o = O(j);
            if (plain) { o = o.Clone(); o.Plain = true; }
            plan = Recipe.Build(j.Src, j.Target, o, f);
            if (plan.Error.Length > 0) throw new Exception(plan.Error);
            j.LeftOut = plan.LeftOut;
            double from = 0;
            if (f != null && f.Pass == 2)
            {
                Fit one = f.Clone();
                one.Pass = 1;
                var first = new List<string> { "-i", input };
                first.AddRange(Recipe.Build(j.Src, j.Target, o, one).Mid);
                first.Add("NUL");
                r = RunFf(j, first, 0, 0.45);
                if (Stopping) throw new Stop();
                if (r.ExitCode != 0 && OnCard(first)) j.CardFailed = true;
                if (r.ExitCode != 0) return false;
                from = 0.45;
            }
            var args = new List<string> { "-i", input };
            args.AddRange(plan.Mid);
            if (stopAt > 0) args.AddRange(new[] { "-fs", stopAt.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            args.Add(file);
            r = RunFf(j, args, from, 1);
            if (Stopping) throw new Stop();
            if (r.ExitCode != 0 && OnCard(args)) j.CardFailed = true;
            return r.ExitCode == 0 && File.Exists(file) && new FileInfo(file).Length > 0;
        }

        static bool OnCard(List<string> args) { return args.Any(a => a.EndsWith("_nvenc", StringComparison.Ordinal) || a.EndsWith("_amf", StringComparison.Ordinal) || a.EndsWith("_qsv", StringComparison.Ordinal)); }

        void RunJob(Job j)
        {
            string temp = null;
            j.State = JobState.Running;
            j.Warn = "";
            j.Fitted = false; j.FitFps = 0; j.FitColors = 0; j.Said = "";
            j.Clock.Restart();
            try
            {
                Ffmpeg.Find(t => Say(0, t));
                // every path absolute: the engine runs in another working folder, so a relative one would not be found
                string src;
                // (a name ending with a dot or a space is kept as it is, and opened in the "\\?\" form)
                try { src = ExactPath.Full(j.Src.Path); } catch { throw new Exception(Lang.T("the file's name is not valid")); }
                if (!File.Exists(ExactPath.Io(src))) throw new Exception(Lang.T("the file is not there any more"));
                if (src.Length > MaxPath) throw new Exception(Lang.T("the file's path is too long for Windows: move it to a shorter folder or shorten its name"));
                Options o = O(j);
                Plan plan = Recipe.Build(j.Src, j.Target, o);
                if (plan.Error.Length > 0) throw new Exception(plan.Error);
                if (plan.Note.Length > 0) j.Note = plan.Note;

                string dir;
                try { dir = ExactPath.Full(string.IsNullOrEmpty(j.OutDir) ? Path.GetDirectoryName(src) : j.OutDir); }
                catch (Exception ex) { throw new Exception(Lang.F("the result folder cannot be used: {0}", Plain(ex))); }
                // Windows cuts a dot or space off the end of a folder's name (the result would land in ANOTHER folder): refused
                if (ExactPath.Odd(dir))
                    throw new Exception(string.IsNullOrEmpty(j.OutDir) ? Lang.T("its folder's name ends with a dot or a space, which Windows handles badly: choose 'one folder' for the results")
                                                                       : Lang.T("the results folder's name ends with a dot or a space, which Windows handles badly: pick another folder"));
                string name = Path.GetFileNameWithoutExtension(ExactPath.Plain(Path.GetFileName(src)));      // "clip.mp4." -> "clip"
                if (string.IsNullOrWhiteSpace(name)) name = "file";
                name += j.Suffix ?? "";
                // "clip.mp4." made into an mp4 beside it would be "clip.mp4": the name Windows shows for the odd original.
                // That name is kept free (the result becomes "clip (2).mp4"), so the two are never mistaken
                if (ExactPath.OddEnd(src)) lock (gate) taken.Add(Path.Combine(dir, ExactPath.Plain(Path.GetFileName(src))));
                string token = Guid.NewGuid().ToString("N").Substring(0, 6);
                // the longest name this job writes is its unfinished file: Windows (and the engine) stop at 260 characters
                if (Path.Combine(dir, name + PartMark + token + "." + (plan.Ext.Length > 0 ? plan.Ext : j.Target.Ext)).Length > MaxPath
                    || Path.Combine(dir, name + PartMark + token + "." + j.Target.Ext).Length > MaxPath)
                    throw new Exception(Lang.T("the name is too long for Windows: shorten the file name or pick a shorter folder"));

                string input = ExactPath.Io(src);
                if (j.Src.ViaWindows)
                {
                    input = TempFile("png");
                    Wic.ToPng(ExactPath.Io(src), input);
                    Raise(j, 0.3);
                    j.Floor = j.Progress;
                }
                if (Stopping) throw new Stop();
                MakeDir(dir);

                if (plan.Special == "ico")
                {
                    string work = Path.Combine(tempDir, "ico-" + token);
                    Directory.CreateDirectory(work);
                    var args = new List<string> { "-i", input };
                    args.AddRange(Recipe.IconArgs(work));
                    Ffmpeg.Result r = RunFf(j, args);
                    if (Stopping) throw new Stop();
                    var pngs = new List<byte[]>();
                    foreach (int z in Recipe.IconSizes)
                    {
                        string png = Path.Combine(work, z + ".png");
                        if (r.ExitCode != 0 || !File.Exists(png)) throw Fail(r.Errors);
                        pngs.Add(File.ReadAllBytes(png));
                    }
                    temp = Path.Combine(dir, name + PartMark + token + ".ico");
                    IcoWriter.Write(temp, Recipe.IconSizes, pngs);
                }
                else
                {
                    // a pdf page is first made as a jpeg in the temp folder; everything else is made next to where it will live
                    bool page = plan.Special == "pdf" || plan.Special == "pdf-all";
                    string made = page ? TempFile("jpg") : Path.Combine(dir, name + PartMark + token + "." + plan.Ext);
                    if (!page) temp = made;
                    if (o.MaxBytes > 0 && plan.Special == "pdf")
                    {
                        // the limit is for the pdf, not only its page: the page gets the limit minus what the pdf adds
                        // around it, and the pdf itself is measured (and made again with more room if it is still over)
                        long reserve = 1024;
                        for (int attempt = 0; ; attempt++)
                        {
                            if (o.MaxBytes - reserve < 1000) throw new Exception(Lang.F("too small for a pdf: it needs about {0} at least", Fmt.Size(reserve + 1000)));
                            FitInto(j, input, made, plan, token, reserve);
                            temp = Path.Combine(dir, name + PartMark + token + ".pdf");
                            PdfWriter.Write(temp, new[] { made });
                            long pdfBytes = new FileInfo(temp).Length, jpgBytes = new FileInfo(made).Length;
                            if (pdfBytes <= o.MaxBytes) break;
                            if (!Remove(temp) || attempt >= 2) throw new Exception(Lang.F("could not get the pdf under {0}", Fmt.Size(o.MaxBytes)));
                            temp = null;
                            reserve = pdfBytes - jpgBytes + 256;
                            NewAttempt(j);
                        }
                    }
                    else if (o.MaxBytes > 0 && plan.Special != "pdf-all") o = CardOrProcessor(j, o, made, () => FitInto(j, input, made, plan, token));
                    else
                    {
                        // the card aims at the size the processor would make (measured on a sample of this video)
                        if (Recipe.CardMakes(j.Target, o) && plan.Class == "video" && o.CardKbps <= 0)
                        {
                            double kbps = Calibrate(j, input, o);
                            if (kbps > 0) { o = o.Clone(); o.CardKbps = kbps; j.Opt = o; }
                        }
                        o = CardOrProcessor(j, o, made, () =>
                        {
                            Ffmpeg.Result r;
                            Plan used;
                            bool ok = Make(j, input, made, null, out r, out used);
                            if (!ok && (plan.Copied || plan.Fragile))
                            {
                                // the streams did not fit as they are (or an extra got in the way): one plain, full conversion
                                NewAttempt(j);
                                ok = Make(j, input, made, null, out r, out used, true);
                                if (ok) j.Note = plan.Copied ? Lang.T("it did not fit as it is: converted in full instead") : Lang.T("converted without its extras (cover picture, subtitles)");
                            }
                            if (!ok) throw Fail(r.Errors);
                        });
                    }
                    if (plan.Special == "pdf-all")
                    {
                        // the book is bound when every page is ready (FinishBooks)
                        j.PageJpeg = made;
                        j.Progress = 0.9f;
                        j.Clock.Stop();
                        j.Seconds = j.Clock.Elapsed.TotalSeconds;
                        return;
                    }
                    if (plan.Special == "pdf" && o.MaxBytes <= 0)
                    {
                        temp = Path.Combine(dir, name + PartMark + token + ".pdf");
                        PdfWriter.Write(temp, new[] { made });
                    }
                }

                string final = Land(temp, Reserve(dir, name, j.Target.Ext));
                temp = null;
                j.OutPath = final;
                j.OutBytes = new FileInfo(final).Length;
                if (j.LeftOut.Length > 0 && !j.Note.Contains(j.LeftOut)) j.Note = j.Note.Length > 0 ? j.Note + "  ·  " + j.LeftOut : j.LeftOut;
                if (plan.Special.Length == 0) Inspect(j, final, o);
                j.Progress = 1;
                j.Clock.Stop();
                j.Seconds = j.Clock.Elapsed.TotalSeconds;
                j.State = JobState.Done;
            }
            catch (Stop)
            {
                j.Clock.Stop();
                j.State = JobState.Stopped;
            }
            catch (Exception ex)
            {
                j.Clock.Stop();
                j.Seconds = j.Clock.Elapsed.TotalSeconds;
                if (Stopping) j.State = JobState.Stopped;
                else
                {
                    // a failed line says only why, in plain words (no note meant for a success)
                    string why = ex.GetType() == typeof(Exception) || ex is Failed ? ex.Message : Plain(ex);
                    j.Note = "";
                    j.Error = why;
                    j.Said = ex is Failed ? ((Failed)ex).Said : "";
                    j.State = JobState.Failed;
                    Say(3, j.Src.Name + ": " + why);
                }
            }
            finally
            {
                j.Proc = null;
                RemovePart(j, temp);
            }
        }

        // The work folders a Morpher left in %TEMP% when it was killed or crashed ("morpher-<its process id>-<6 letters>")
        // are removed, only when no process with that id runs any more. Nothing else is touched; links are not followed.
        // Returns how many went.
        public static int SweepTemp(string tempRoot = null)
        {
            int gone = 0;
            try
            {
                var rx = new System.Text.RegularExpressions.Regex(@"^morpher-(\d+)-[0-9a-f]{6}$");
                foreach (string d in Directory.EnumerateDirectories(tempRoot ?? Path.GetTempPath(), "morpher-*"))
                {
                    var m = rx.Match(Path.GetFileName(d));
                    int pid;
                    if (!m.Success || !int.TryParse(m.Groups[1].Value, out pid) || pid == Environment.ProcessId) continue;
                    bool alive;
                    try { using (Process.GetProcessById(pid)) alive = true; } catch (ArgumentException) { alive = false; } catch { alive = true; }
                    if (alive) continue;
                    try
                    {
                        var info = new DirectoryInfo(d);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        info.Delete(true);
                        gone++;
                    }
                    catch { }
                }
            }
            catch { }
            return gone;
        }

        // ------------------------------------------------------------------------------------------------ the graphics card

        // A conversion the card makes: if the card fails (no H.265 on it, a picture too big for it, a driver that
        // refuses), the same file is made once more by the processor, and the line says so. Returns the options used.
        Options CardOrProcessor(Job j, Options o, string file, Action work)
        {
            if (!Recipe.CardMakes(j.Target, o)) { work(); return o; }
            try { work(); return o; }
            catch (Stop) { throw; }
            catch (Exception) when (!Stopping && j.CardFailed)
            {
                j.CardFailed = false;
                Remove(file);
                Options cpu = o.Clone();
                cpu.Hw = "";
                cpu.CardKbps = 0;
                j.Opt = cpu;
                NewAttempt(j);
                Say(2, Lang.F("{0}: the graphics card could not make it, so the processor makes it", j.Src.Name));
                work();
                // (the note was made in this same language: the words of the card are replaced by those of the processor)
                string byCard = Lang.T("made by the graphics card"), instead = Lang.T("the card could not make it: made by the processor");
                j.Note = j.Note.Contains(byCard) ? j.Note.Replace(byCard, instead) : j.Note.Length > 0 ? j.Note + "  ·  " + instead : instead;
                return cpu;
            }
        }

        // The bit rate the PROCESSOR gives this video at the chosen quality, measured on a sample: the whole video when
        // it is short, else three 1 s pieces (at a quarter, a half and three quarters). 0 = not measured (the card then
        // uses its own quality numbers). The progress of the line does not move meanwhile.
        double Calibrate(Job j, string input, Options o)
        {
            try
            {
                MediaInfo s = j.Src;
                string vf;
                List<string> enc = Recipe.CpuVideoArgs(s, j.Target, o, out vf);
                string map = s.Kind == Kind.Video ? "0:V:0" : "0:v:0", sample = TempFile("mp4");
                var args = new List<string>();
                double seconds;
                if (s.Duration <= 0 || s.Duration <= 6)
                {
                    args.AddRange(new[] { "-i", input, "-map", map, "-vf", vf });
                    seconds = s.Duration;
                }
                else
                {
                    string chain = "";
                    for (int k = 0; k < 3; k++)
                    {
                        args.AddRange(new[] { "-ss", Fmt.Num(s.Duration * (k + 1) / 4, "0.###"), "-t", "1", "-i", input });
                        chain += "[" + k + ":" + map.Substring(2) + "]";
                    }
                    args.AddRange(new[] { "-filter_complex", chain + "concat=n=3:v=1:a=0[mc];[mc]" + vf + "[mo]", "-map", "[mo]" });
                    seconds = 0;
                }
                args.AddRange(enc);
                args.AddRange(new[] { "-an", "-sn", "-dn", sample });
                Ffmpeg.Result r = RunFf(j, args, 0, 0);
                if (Stopping) throw new Stop();
                if (seconds <= 0) seconds = j.LastSeconds;
                if (r.ExitCode != 0 || !File.Exists(sample) || seconds <= 0.2) return 0;
                // the card's rate control overshoots its aim by 8 to 19 % (measured, --cardtable): it aims that much lower
                double kbps = new FileInfo(sample).Length * 8.0 / seconds / 1000 * 0.87;
                Remove(sample);
                return kbps;
            }
            catch (Stop) { throw; }
            catch { return 0; }
        }

        // ------------------------------------------------------------------------------------------------ under a size limit

        static string Rate(double kbps) { return kbps >= 1000 ? Fmt.Show(kbps / 1000, "0.0") + " Mb/s" : Fmt.Show(kbps, "0") + " kb/s"; }

        // "shrinking to 25 MB", "shrinking to 25 MB (try 2)"
        static string Shrinking(string goal, int attempt) { return attempt > 0 ? Lang.F("shrinking to {0} (try {1})", goal, attempt + 1) : Lang.F("shrinking to {0}", goal); }

        // Makes the result fit under the size limit of its options. The usual conversion comes first whenever it can be
        // expected to fit (then nothing is turned down). After that the bit rate, the picture size, the pace or the
        // quality come down, as the chosen way allows, and EVERY attempt is measured: the limit is a promise.
        // reserve: bytes kept free for what is wrapped around this result afterwards (the pdf around its page)
        void FitInto(Job j, string input, string file, Plan usual, string token, long reserve = 0)
        {
            Options o = O(j);
            long promise = o.MaxBytes, limit = Math.Max(1, o.MaxBytes - Math.Max(0, reserve));
            MediaInfo s = j.Src;
            Target t = j.Target;
            string goal = Goal(promise);
            string way = o.Way ?? "auto", madeToFit = Lang.F("made to fit under {0}", goal), couldNot = Lang.F("could not get under {0}", goal);
            bool video = t.Group == "video", moving = t.Group == "moving picture" && s.Kind != Kind.Picture, sound = t.Group == "sound";
            // kilobits per second, everything included; clamped (a very short file with a big limit would overflow the maths)
            double dur = s.Duration, budget = dur > 0 ? Math.Min(limit * 8.0 / dur / 1000 * 0.96, 1000000) : 0;
            double fps0 = s.Fps > 0 ? s.Fps : 25, pixels = Recipe.OutMp(s, o) * 1e6;
            Func<long> size = () => File.Exists(file) ? new FileInfo(file).Length : 0;
            Ffmpeg.Result r;
            Plan plan;

            bool usualFirst = true;
            if (video && dur > 0 && s.Size > limit) usualFirst = budget >= pixels * fps0 * Recipe.BitsPerPixel(t.Id, o) * 4 / 1000 + 256;
            if (sound && dur > 0 && s.Size > limit && Recipe.LossySound(t.Id)) usualFirst = budget >= Recipe.UsualKbps(t.Id, o) * 1.15;
            long got = 0;
            if (usualFirst)
            {
                // video and moving pictures: the engine stops writing one byte past the limit, so a gif of a long video
                // never grows into a huge unfinished file before it is measured ("stopped at the limit" = does not fit)
                long stopAt = video || moving ? limit + 1 : 0;
                bool ok = Make(j, input, file, null, out r, out plan, false, stopAt);
                if (!ok && (usual.Copied || usual.Fragile)) { NewAttempt(j); ok = Make(j, input, file, null, out r, out plan, true, stopAt); }
                if (!ok && !video && !(sound && Recipe.LossySound(t.Id))) throw Fail(r.Errors);
                got = ok ? size() : 0;
                if (ok && got <= limit) return;                 // it fits as it is: nothing is turned down
                if (ok && stopAt > 0 && dur > 0 && j.LastSeconds > 0 && j.LastSeconds < dur * 0.98)
                    got = (long)Math.Min(long.MaxValue / 4, got * (dur / j.LastSeconds));      // stopped early: what the whole would have weighed
            }
            NewAttempt(j);

            if (video)
            {
                if (dur <= 0) throw new Exception(Lang.T("its length is unknown, so a size cannot be aimed at"));
                string why;
                Fit f = VideoFit(s, t, o, limit, out why);
                if (f == null) throw new Exception(why);
                f.PassLog = "pass-" + token;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    j.Note = Shrinking(goal, attempt);
                    NewAttempt(j);
                    if (!Make(j, input, file, f, out r, out plan)) throw Fail(r.Errors);
                    got = size();
                    if (got <= limit)
                    {
                        double k = Math.Sqrt(pixels / Math.Max(1, s.Width * (double)s.Height)) * f.Scale;
                        j.Note = madeToFit + (f.Scale < 0.999 ? "  ·  " + Lang.F("picture {0}x{1}", (int)(s.Width * k / 2) * 2, (int)(s.Height * k / 2) * 2) : "")
                               + (f.Fps > 0 ? "  ·  " + Lang.F("{0} pictures a second", Fmt.Show(f.Fps, "0.#")) : "") + "  ·  " + Rate(f.VideoKbps + f.AudioKbps);
                        j.Fitted = true;
                        j.FitFps = f.Fps;
                        return;
                    }
                    f.VideoKbps *= (double)limit / got * 0.96;
                    if (f.VideoKbps < 30) break;
                }
                Remove(file);
                throw new Exception(couldNot);
            }

            if (sound)
            {
                if (!Recipe.LossySound(t.Id))
                {
                    Remove(file);
                    throw new Exception(Lang.F("{0} keeps every bit of the sound, so its size cannot be chosen (it would be {1}). mp3, m4a or opus can get under {2}", t.Shown, Fmt.Size(got), goal));
                }
                if (dur <= 0) throw new Exception(Lang.T("its length is unknown, so a size cannot be aimed at"));
                int floor = t.Id == "opus" ? 12 : t.Id == "ac3" ? 64 : 32;
                int ceiling = t.Id == "mp3" ? 320 : t.Id == "ac3" ? 640 : 512;          // more than the format takes is no use (and no overflow)
                var f = new Fit { AudioKbps = (int)Math.Floor(Math.Min(budget, ceiling)) };
                if (f.AudioKbps < floor) throw new Exception(Lang.F("too long for {0}: {1} of sound would get {2} kb/s", Fmt.Size(limit), Fmt.Time(dur), f.AudioKbps));
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    j.Note = Shrinking(goal, attempt);
                    NewAttempt(j);
                    if (!Make(j, input, file, f, out r, out plan)) throw Fail(r.Errors);
                    got = size();
                    if (got <= limit) { j.Note = madeToFit + "  ·  " + f.AudioKbps + " kb/s"; j.Fitted = true; return; }
                    f.AudioKbps = (int)(f.AudioKbps * ((double)limit / got) * 0.96);
                    if (f.AudioKbps < floor) break;
                }
                Remove(file);
                throw new Exception(couldNot);
            }

            if (moving)
            {
                double scale, fps;
                Recipe.MovingBase(s, o, t.Id, out scale, out fps);
                int colors = 0, step = 0;
                double minScale = Math.Min(scale, 64.0 / Math.Max(64, s.Width)), minFps = Math.Min(fps, 5), overScale = scale;      // the usual try (this scale) was over
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    double ratio = (double)limit / got * 0.9, fpsF = 1, scaleF = 1;
                    bool changed = false;
                    if (way == "quality")
                    {
                        // the picture keeps its size: fewer pictures a second, then fewer colours
                        if (fps > minFps + 0.01) { fpsF = Math.Max(ratio, minFps / fps); changed = true; }
                        else if (t.Id == "webp-anim" && step < 5) { step++; changed = true; }
                        else if (t.Id == "gif" && colors != 32) { colors = colors == 0 ? 128 : colors / 2; changed = true; }
                    }
                    else if (way == "picture") scaleF = Math.Sqrt(ratio);
                    else
                    {
                        if (ratio < 0.6 && fps > 10) fpsF = Math.Max(Math.Pow(ratio, 1.0 / 3), 10 / fps);
                        scaleF = Math.Sqrt(ratio / fpsF);
                    }
                    double newScale = Math.Max(scale * Math.Min(1, scaleF), minScale), newFps = Math.Max(fps * Math.Min(1, fpsF), minFps);
                    if (newScale < scale - 1e-6 || newFps < fps - 1e-6) changed = true;
                    if (!changed) break;
                    scale = newScale;
                    fps = newFps;
                    var f = new Fit { Scale = scale, Fps = fps, Colors = colors, Step = step };
                    j.Note = Shrinking(goal, attempt + 1);
                    NewAttempt(j);
                    if (!Make(j, input, file, f, out r, out plan)) throw Fail(r.Errors);
                    got = size();
                    if (got > limit) overScale = scale;
                    if (got <= limit)
                    {
                        // it fits, but far under the limit means quality left on the table: a bigger picture between this
                        // one and the last that was too big is tried (at most 3 times); the biggest that fits is kept
                        if (got < limit * 0.85 && way != "quality" && overScale > scale * 1.01)
                        {
                            string best = file + ".best";
                            try
                            {
                                File.Move(file, best, true);
                                long bestGot = got;
                                double bestScale = scale, hi = overScale;
                                for (int grow = 0; grow < 3 && bestGot < limit * 0.85; grow++)
                                {
                                    double next = Math.Min(hi - (hi - bestScale) * 0.15, bestScale * Math.Sqrt(limit * 0.95 / bestGot));
                                    if (next <= bestScale * 1.01) break;
                                    j.Note = Lang.F("shrinking to {0} (closer to it)", goal);
                                    NewAttempt(j);
                                    if (!Make(j, input, file, new Fit { Scale = next, Fps = fps, Colors = colors, Step = step }, out r, out plan)) break;
                                    long g = size();
                                    if (g <= limit && g > bestGot) { File.Move(file, best, true); bestGot = g; bestScale = next; }
                                    else if (g > limit) hi = next;
                                    else break;
                                }
                                Remove(file);
                                File.Move(best, file, false);
                                got = bestGot;
                                scale = bestScale;
                            }
                            finally { Remove(best); }
                        }
                        j.Note = madeToFit + "  ·  " + Lang.F("{0} wide", Math.Max(16, (int)(s.Width * scale))) + "  ·  " + Lang.F("{0} pictures a second", Fmt.Show(fps, "0.#"))
                               + (colors > 0 ? "  ·  " + Lang.F("{0} colours", colors) : "");
                        j.Fitted = true;
                        j.FitFps = fps;
                        j.FitColors = colors;
                        return;
                    }
                }
                Remove(file);
                bool keepSize = way == "quality", gif = t.Id == "gif";
                string time = Fmt.Time(dur);
                throw new Exception(keepSize
                    ? (gif ? Lang.F("cannot get under {0} as {1} at this picture size: {2} is too much for it (animated webp or mp4 would fit)", goal, t.Shown, time)
                           : Lang.F("cannot get under {0} as {1} at this picture size: {2} is too much for it", goal, t.Shown, time))
                    : (gif ? Lang.F("cannot get under {0} as {1}: {2} is too much for it (animated webp or mp4 would fit)", goal, t.Shown, time)
                           : Lang.F("cannot get under {0} as {1}: {2} is too much for it", goal, t.Shown, time)));
            }

            // a picture: quality comes down a little first, then the picture gets smaller (or only one of the two)
            {
                int step = 0, colors = 0, maxStep = Recipe.MaxStep(t.Id, o), soft = Math.Min(maxStep, 3);
                double scale = 1, minScale = 16.0 / Math.Max(16, Math.Min(s.Width, s.Height));
                for (int attempt = 0; attempt < 14; attempt++)
                {
                    double ratio = (double)limit / got * 0.92;
                    bool changed = false;
                    if (way != "picture" && step < (way == "quality" ? maxStep : soft)) { step++; changed = true; }
                    else if (way != "picture" && t.Id == "png" && colors != 16 && (way == "quality" || colors == 0)) { colors = colors == 0 ? 256 : colors / 4; changed = true; }
                    else if (way != "quality")
                    {
                        double ns = Math.Max(scale * Math.Sqrt(Math.Min(1, ratio)), minScale);
                        if (ns < scale - 1e-6) { scale = ns; changed = true; }
                    }
                    if (!changed) break;
                    var f = new Fit { Step = step, Colors = colors, Scale = scale };
                    j.Note = Shrinking(goal, attempt);
                    NewAttempt(j);
                    if (!Make(j, input, file, f, out r, out plan)) throw Fail(r.Errors);
                    got = size();
                    if (got <= limit)
                    {
                        j.Note = madeToFit + (scale < 0.999 ? "  ·  " + Lang.F("picture at {0}", Lang.Pct(Fmt.Show(scale * 100, "0"))) : "") + (step > 0 ? "  ·  " + Lang.T("quality lowered") : "")
                               + (colors > 0 ? "  ·  " + Lang.F("{0} colours", colors) : "") + (plan.Note.Length > 0 ? "  ·  " + plan.Note : "");
                        j.Fitted = true;
                        j.FitColors = colors;
                        return;
                    }
                }
                Remove(file);
                throw new Exception(way == "quality" ? Lang.F("cannot get under {0} without making the picture smaller", goal)
                                  : way == "picture" && maxStep > 0 ? Lang.F("cannot get under {0} by size alone", goal) : Lang.F("cannot get under {0}", goal));
            }
        }

        // A video under a size limit: the bit rates, and (unless the picture must keep its size) the smaller picture and
        // slower pace that look better than a blocky full one. null = it cannot fit (why says it). Used to convert, and
        // to say beforehand what the result will be (Foresee).
        internal static Fit VideoFit(MediaInfo s, Target t, Options o, long limit, out string why)
        {
            why = "";
            string way = o.Way ?? "auto";
            double dur = s.Duration, budget = dur > 0 ? Math.Min(limit * 8.0 / dur / 1000 * 0.96, 1000000) : 0;
            double fps0 = s.Fps > 0 ? s.Fps : 25, pixels = Recipe.OutMp(s, o) * 1e6;
            bool hasSound = s.AudioStreams > 0 && s.Kind != Kind.Animation;
            int ak = !hasSound ? 0 : budget > 1500 ? 128 : budget > 700 ? 96 : budget > 300 ? 64 : 48;
            if (hasSound && ak > budget * 0.3) ak = Math.Max(24, (int)(budget * 0.3));
            double vk = budget - ak;
            if (vk < 40) { why = Lang.F("too long for {0}: {1} of video would get almost nothing per second", Fmt.Size(limit), Fmt.Time(dur)); return null; }
            var f = new Fit { VideoKbps = vk, AudioKbps = ak, Pass = Recipe.TwoPass(t.Id, o) ? 2 : 0 };
            if (way != "quality")
            {
                // below a certain number of bits per pixel a smaller, clean picture looks better than a big, blocky one
                double need = Recipe.BitsPerPixel(t.Id, o) * (way == "picture" ? 1.7 : 1), fps = fps0;
                Func<double> bpp = () => vk * 1000 / (pixels * fps);
                if (way == "auto" && bpp() < need && fps > 31) { f.Fps = 30; fps = 30; }
                if (bpp() < need)
                {
                    f.Scale = Math.Max(0.12, Math.Sqrt(bpp() / need));
                    if (way == "auto" && f.Scale < 0.5 && fps > 24.5) { f.Fps = 24; fps = 24; f.Scale = Math.Max(0.12, Math.Sqrt(bpp() / need)); }
                }
                if (f.Scale > 0.93) f.Scale = 1;            // not worth touching
            }
            return f;
        }

        // a size limit as the user chose it: "25 MB", "500 KB" (1 MB = 1,000,000 bytes), in the language of the window
        public static string Goal(long bytes) { return bytes >= 1000000 ? Fmt.Show(bytes / 1e6, "0.##") + " " + Lang.Unit("MB") : Fmt.Show(bytes / 1e3, "0.#") + " " + Lang.Unit("KB"); }

        // "very small": under a quarter of the side it usually gets, or (video and gifs) under 320 on the long side
        static bool Tiny(Target t, double w, double h, double usualW, double usualH)
        {
            if (w <= 0 || h <= 0 || usualW <= 0 || w >= usualW * 0.999) return false;
            if (w < usualW / 4 || h < usualH / 4) return true;
            return (t.Group == "video" || t.Group == "moving picture") && Math.Max(w, h) < 320 && Math.Max(usualW, usualH) >= 320;
        }

        // Gifs, animated pictures and pictures under a size limit: the engine itself does the fitting, measured, on the
        // picture, or on a 3 s piece of a moving one (with the limit cut to that piece's share). Its result's size is
        // the forecast. Runs the engine: call it off the window's thread. cancelled() = give up (the line changed).
        public static Foresight Measure(MediaInfo s, Target t, Options o, Func<bool> cancelled = null)
        {
            Foresight quick = Foresee(s, t, o);
            if (!quick.NeedsRun) return quick;
            var r = new Foresight();
            string goal = Goal(o.MaxBytes);
            string work = Path.Combine(Path.GetTempPath(), "morpher-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Directory.CreateDirectory(work);
                MediaInfo src = s;
                Options opt = o.Clone();
                bool moving = t.Group == "moving picture" && s.Kind != Kind.Picture;
                const double Piece = 3;
                if (moving && s.Duration > Piece + 1)
                {
                    // a lossless 3 s piece from the middle; it is the same file to the engine (kind, size, pace), only shorter
                    string piece = Path.Combine(work, "piece.mkv");
                    var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-ss", Fmt.Num(Math.Max(0, s.Duration / 2 - Piece / 2), "0.###"),
                                                  "-t", Fmt.Num(Piece, "0.###"), "-i", ExactPath.Io(s.Path), "-map", s.Kind == Kind.Video ? "0:V:0" : "0:v:0",
                                                  "-an", "-sn", "-dn", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", "-pix_fmt", "yuv444p", piece };
                    if (Ffmpeg.Capture(args, 120000).ExitCode != 0 || cancelled?.Invoke() == true) return r;
                    MediaInfo p = Prober.Read(piece);
                    if (p.Error.Length > 0 || p.Duration <= 0) return r;
                    src = new MediaInfo { Path = piece, Size = p.Size, Kind = s.Kind, Format = p.Format, Duration = p.Duration, Width = s.Width, Height = s.Height,
                                          Fps = s.Fps, VideoCodec = p.VideoCodec, PixFmt = p.PixFmt, HasAlpha = s.HasAlpha };
                    opt.MaxBytes = Math.Max(1000, (long)(o.MaxBytes * p.Duration / s.Duration));
                }
                var job = new Job { Src = src, Target = t, OutDir = work, Opt = opt };
                var c = new Converter(new[] { job }, opt, 1);
                using (var done = new ManualResetEventSlim(false))
                {
                    c.Finished += () => done.Set();
                    c.Start();
                    while (!done.Wait(200)) if (cancelled?.Invoke() == true) { c.Cancel(); done.Wait(20000); return r; }
                }
                if (job.State == JobState.Failed) { r.Impossible = true; r.Text = Lang.F("to fit {0}: it cannot get that small. pick a bigger size", goal); return r; }
                if (job.State != JobState.Done) return r;
                MediaInfo made = Prober.Read(job.OutPath);
                if (made.Width <= 0) return r;
                double k0 = Recipe.UsualScale(s, t, o), usualW = s.Width * k0, usualH = s.Height * k0;
                r.Width = made.Width; r.Height = made.Height;
                r.Small = Tiny(t, made.Width, made.Height, usualW, usualH);
                if (r.Small) r.Text = Lang.F("to fit {0} this becomes about {1}x{2}: very small", goal, r.Width, r.Height);
                return r;
            }
            catch { return r; }
            finally { try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { } }
        }

        // What a size limit will make of this file, said BEFORE converting: "to fit 500 KB this becomes about 98 x 41:
        // very small". Video and sound use the very maths of the conversion (exact); gifs and pictures say NeedsRun:
        // Measure runs the engine on them. Text is "" when the limit changes nothing worth saying.
        public static Foresight Foresee(MediaInfo s, Target t, Options o)
        {
            var r = new Foresight();
            if (s == null || t == null || o == null || o.MaxBytes <= 0 || s.Error.Length > 0) return r;
            long limit = o.MaxBytes;
            string goal = Goal(limit);
            double dur = s.Duration;
            double k0 = Recipe.UsualScale(s, t, o), usualW = s.Width * k0, usualH = s.Height * k0, w = 0, h = 0;
            if (t.Group == "video")
            {
                if (dur <= 0 || s.Width <= 0) return r;          // (a source already under the limit can still be made bigger, then shrunk)
                double budget = Math.Min(limit * 8.0 / dur / 1000 * 0.96, 1000000), pixels = Recipe.OutMp(s, o) * 1e6, fps0 = s.Fps > 0 ? s.Fps : 25;
                if (budget >= pixels * fps0 * Recipe.BitsPerPixel(t.Id, o) * 4 / 1000 + 256) return r;      // the usual conversion is tried first, and fits
                string why;
                Fit f = VideoFit(s, t, o, limit, out why);
                if (f == null) { r.Impossible = true; r.Text = Lang.F("too long to fit {0}: pick a bigger size", goal); return r; }
                double k = Math.Sqrt(pixels / Math.Max(1, s.Width * (double)s.Height)) * f.Scale;
                w = (int)(s.Width * k / 2) * 2; h = (int)(s.Height * k / 2) * 2;
            }
            else if (t.Group == "sound")
            {
                if (!Recipe.LossySound(t.Id) || dur <= 0) return r;
                double budget = Math.Min(limit * 8.0 / dur / 1000 * 0.96, 1000000);
                if (budget >= Recipe.UsualKbps(t.Id, o) * 1.15) return r;
                int floor = t.Id == "opus" ? 12 : t.Id == "ac3" ? 64 : 32, ceiling = t.Id == "mp3" ? 320 : t.Id == "ac3" ? 640 : 512;
                r.Kbps = (int)Math.Floor(Math.Min(budget, ceiling));
                if (r.Kbps < floor) { r.Impossible = true; r.Text = Lang.F("too long to fit {0}: pick a bigger size", goal); return r; }
                r.Small = r.Kbps < 48;
                if (r.Small) r.Text = Lang.F("to fit {0} the sound becomes about {1} kb/s: very low quality", goal, r.Kbps);
                return r;
            }
            else if (t.Group == "moving picture" || t.Group == "picture")
            {
                // gifs and pictures: their size cannot be worked out on paper; Measure runs the engine itself
                r.NeedsRun = s.Width > 0 && t.Id != "ico" && t.Id != "pdf-all";
                return r;
            }
            else return r;
            r.Width = (int)w; r.Height = (int)h;
            r.Small = Tiny(t, w, h, usualW, usualH);
            if (r.Small) r.Text = Lang.F("to fit {0} this becomes about {1}x{2}: very small", goal, r.Width, r.Height);
            return r;
        }

        static string Secs(double s) { return s < 60 ? Lang.F("{0} s", Fmt.Show(s, "0.#")) : Fmt.Time(s); }

        // A finished result is looked at once: shorter than the source says it holds (a damaged or cut file reads only
        // in part), or made very small by its size limit. The result is kept; the line says it in amber.
        void Inspect(Job j, string final, Options o)
        {
            MediaInfo s = j.Src;
            Target t = j.Target;
            bool timed = t.Group == "video" || t.Group == "sound" || (t.Group == "moving picture" && s.Kind != Kind.Picture);
            bool limited = o.MaxBytes > 0;
            if (!(timed && s.Duration > 0) && !limited) return;
            MediaInfo r;
            try { r = Prober.Read(final); } catch { return; }
            if (r.Error.Length > 0) return;
            var warn = new List<string>();
            // the result's own header and how far the converter got must BOTH fall short (a length guessed from the bit
            // rate, as in mpg, is not taken for a cut file)
            double read = j.LastSeconds > 0 ? Math.Max(r.Duration, j.LastSeconds) : r.Duration;
            if (timed && s.Duration > 0 && r.Duration > 0 && s.Duration - read > Math.Max(0.5, s.Duration * 0.02))
                warn.Add(Lang.F("only {0} of {1} could be read: the file is damaged or cut", Secs(read), Secs(s.Duration)));
            if (limited)
            {
                string goal = Goal(o.MaxBytes);
                if (t.Group == "sound")
                {
                    double kbps = r.Duration > 0 ? j.OutBytes * 8.0 / r.Duration / 1000 : 0;
                    if (kbps > 0 && kbps < 48 && Recipe.LossySound(t.Id) && j.Fitted)
                        warn.Add(Lang.F("to fit {0} the sound became {1} kb/s: very low quality", goal, Fmt.Show(kbps, "0")));
                }
                else if (r.Width > 0)
                {
                    double k0 = Recipe.UsualScale(s, t, o);
                    if (Tiny(t, r.Width, r.Height, s.Width * k0, s.Height * k0))
                        warn.Add(Lang.F("to fit {0} it became {1}x{2}: very small", goal, r.Width, r.Height));
                }
            }
            j.Warn = string.Join("  ·  ", warn);
            if (j.Warn.Length > 0) Say(2, s.Name + ": " + j.Warn);
        }

        // "pdf, all in one": the pages that are ready become ONE pdf per output folder, in the order of the list
        internal void FinishBooks()
        {
            var pages = Jobs.Where(j => j.PageJpeg != null).ToList();
            if (pages.Count == 0) return;
            Func<Job, string> dirOf = j =>
            {
                try { return Path.GetFullPath(string.IsNullOrEmpty(j.OutDir) ? Path.GetDirectoryName(Path.GetFullPath(j.Src.Path)) : j.OutDir); }
                catch { return j.OutDir ?? ""; }
            };
            // each folder's book on its own: one that cannot be written fails only its own pages, with the reason
            foreach (var group in pages.GroupBy(j => dirOf(j).ToLowerInvariant()))
            {
                var list = group.ToList();
                if (Stopping)
                {
                    foreach (Job j in list) j.State = JobState.Stopped;
                    continue;
                }
                Job first = list[0];
                string dir = dirOf(first);
                string name = Path.GetFileNameWithoutExtension(ExactPath.Plain(Path.GetFileName(first.Src.Path)));
                string temp = null;
                try
                {
                    temp = Path.Combine(dir, name + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6) + ".pdf");
                    PdfWriter.Write(temp, list.Select(j => j.PageJpeg).ToList());
                    string final = Land(temp, Reserve(dir, name, "pdf"));
                    long size = new FileInfo(final).Length;
                    foreach (Job j in list)
                    {
                        j.OutPath = final;
                        j.OutBytes = j == first ? size : 0;
                        j.Note = list.Count == 1 ? "" : Lang.F("page {0} of {1} in {2}", list.IndexOf(j) + 1, list.Count, Path.GetFileName(final));
                        j.Progress = 1;
                        j.State = JobState.Done;
                    }
                }
                catch (Exception ex)
                {
                    string why = ex.GetType() == typeof(Exception) ? ex.Message : Plain(ex);
                    foreach (Job j in list) { j.Note = ""; j.Error = Lang.F("the pdf could not be written: {0}", why); j.State = JobState.Failed; }
                    if (temp != null) RemovePart(first, temp);
                    Say(3, Lang.F("{0}.pdf: the pdf could not be written: {1}", name, why));
                }
            }
        }

        // ------------------------------------------------------------------------------------------------ the estimate

        // What one lane gets through per second before anything has been measured on this PC.
        static double Prior(string cls)
        {
            switch (cls)
            {
                case "video": return 45;        // megapixel-frames of H.264 per second
                case "sound": return 60;        // seconds of sound per second
                case "copy": return 120;        // MB per second
                default: return 5;              // megapixels of picture per second
            }
        }

        static readonly string[] Classes = { "video", "sound", "picture", "copy" };

        // Time left = for each kind of work, what is left of it divided by the pace MEASURED for that kind in this run
        // (pictures, sound, video and plain copies go at very different paces, so one global speed would be wrong).
        public Estimate Snapshot()
        {
            var e = new Estimate { Total = Jobs.Count, Elapsed = wall.Elapsed.TotalSeconds };
            double doneCost = 0, leftCost = 0, heavyLeft = 0, lightLeft = 0;
            int lightJobsLeft = 0;
            foreach (string cls in Classes)
            {
                double doneUnits = 0, spent = 0, leftUnits = 0, speedSum = 0;
                int left = 0, finished = 0, speedCount = 0;
                foreach (Job j in Jobs)
                {
                    if (j.Class != cls) continue;
                    JobState st = j.State;
                    float pr = j.Progress;
                    if (st == JobState.Done || (st == JobState.Running && j.PageJpeg != null)) { doneUnits += j.Units; spent += j.Seconds; finished++; }
                    else if (st == JobState.Running)
                    {
                        left++;
                        leftUnits += j.Units * (1 - pr);
                        if (pr > 0) { doneUnits += j.Units * pr; spent += j.Clock.Elapsed.TotalSeconds; }
                        if (j.Speed > 0) { speedSum += j.Speed; speedCount++; }
                    }
                    else if (st == JobState.Waiting) { left++; leftUnits += j.Units; }
                }
                double rate = spent > 0.4 && doneUnits > 0 ? doneUnits / spent : Prior(cls);
                double seconds = leftUnits / rate;
                doneCost += doneUnits / rate;
                leftCost += seconds;
                if (cls == "video") heavyLeft = seconds; else { lightLeft += seconds; lightJobsLeft += left; }
                if (left == 0 && finished == 0) continue;
                // Name stays English (shown with Lang.T); LeftText and Pace are words already
                var row = new ClassRow { Name = cls == "video" ? Lang.K("video") : cls == "sound" ? Lang.K("sound") : cls == "copy" ? Lang.K("copied") : Lang.K("pictures"), Left = left, Seconds = seconds };
                row.LeftText = left == 0 ? Lang.T("done") : Lang.N(left, "{0} file", "{0} files");
                bool measured = spent > 0.4 && doneUnits > 0;
                if (cls == "video") row.Pace = speedCount > 0 ? Fmt.Show(speedSum / speedCount, "0.0") + "x" : measured ? Fmt.Show(rate, "0") + " Mpx/s" : "";
                else if (cls == "sound") row.Pace = measured ? Fmt.Show(rate, "0") + "x" : "";
                else if (cls == "copy") row.Pace = measured ? Fmt.Show(rate, "0") + " " + Lang.Unit("MB/s") : "";
                else row.Pace = measured && finished > 0 ? Lang.F("{0} /s each", Fmt.Show(finished / Math.Max(0.01, spent), "0.0")) : "";
                e.Rows.Add(row);
            }
            double lanes = Math.Max(1, Math.Min(Lanes, lightJobsLeft));
            e.SecondsLeft = Math.Max(heavyLeft, lightLeft / lanes);
            double all = doneCost + leftCost;
            e.Percent = all > 0 ? 100.0 * doneCost / all : 0;
            foreach (Job j in Jobs)
            {
                JobState st = j.State;
                if (st == JobState.Done) { e.Done++; e.BytesIn += j.Src.Size; e.BytesOut += j.OutBytes; }
                else if (st == JobState.Failed) e.Failed++;
                else if (st == JobState.Running) { e.RunningNow++; e.Left++; }
                else if (st == JobState.Waiting) e.Left++;
            }
            if (!Running && e.Left == 0) { e.Percent = 100; e.SecondsLeft = 0; }
            return e;
        }

        // which graphics card encoder works on this PC: "nvenc", "amf", "qsv" or "" (tries a tiny real encode)
        public static string DetectHw()
        {
            // what will really be used: H.264 in the picture format the conversion gives it
            foreach (string c in new[] { "nvenc", "amf", "qsv" })
                if (CardWorks(c, false)) return c;
            return "";
        }

        // does this card make H.265 (hevc = true) or H.264 here? A tiny real encode, the way the conversion runs it
        public static bool CardWorks(string card, bool hevc)
        {
            if (string.IsNullOrEmpty(card)) return false;
            try
            {
                Ffmpeg.Result r = Ffmpeg.Capture(new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=640x360:r=25:d=0.4",
                                                         "-c:v", (hevc ? "hevc_" : "h264_") + card, "-pix_fmt", card == "qsv" ? "nv12" : "yuv420p", "-f", "null", "-" }, 20000);
                return r.ExitCode == 0;
            }
            catch { return false; }
        }
    }
}
