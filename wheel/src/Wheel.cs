using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Morpher;

// The wheel: hold Shift while dragging files, and a ring of what can be done with them opens under the pointer.
// This file is the part without windows: what is offered, how staying on a slice chooses it, and the quick actions.
namespace Wheel
{
    public sealed class Slice
    {
        public string Id = "";          // "ring:squeezer", "open:squeezer", "convert:mp3", "shrink:10", "pack:7z", "unpack", "copy:Pictures"
        public string Label = "";
        public string Sub = "";         // a second, smaller line
        public string Color = "#E8EDF2";
        public bool Dark;               // the slice that opens the program itself
        public string Tool = "";        // hauler, morpher, squeezer, cutter, sizer
        // Label and Sub are the English (Lang.K: the tests and the titles read them); shown through Lang. A format's
        // name (mp3, 7z) and a tool's name are shown as they are.
        public bool PlainLabel, PlainSub;
        public string Display;          // a format's own shown words (Morpher's Target.Shown); Label stays its English id
        public string ShownLabel { get { return Display ?? (PlainLabel ? Label : Lang.T(Label)); } }
        public string ShownSub { get { return PlainSub ? Sub : Lang.T(Sub); } }
    }

    // what is being dragged
    public sealed class Dragged
    {
        public string[] Paths = new string[0];
        public int Folders, Pictures, Videos, Sounds, Moving, Archives, Others;

        public int Files { get { return Paths.Length - Folders; } }
        public int Media { get { return Pictures + Videos + Sounds + Moving; } }
        public bool AllMedia { get { return Paths.Length > 0 && Media == Paths.Length; } }
        // "picture", "video", "sound", "moving" when everything is of that one kind; else ""
        public string OneKind
        {
            get
            {
                int n = Paths.Length;
                return n == 0 ? "" : Pictures == n ? "picture" : Videos == n ? "video" : Sounds == n ? "sound" : Moving == n ? "moving" : "";
            }
        }

        // what is held, in the chosen language (the middle of the wheel). Words (below) stays English: it names the folder
        // that several results are gathered in, and a name on the disk never changes with the language.
        public string Shown
        {
            get
            {
                if (Paths.Length == 0) return Lang.T("nothing");
                if (Folders == Paths.Length) return Lang.N(Folders, "{0} folder", "{0} folders");
                if (Archives == Paths.Length) return Lang.N(Archives, "{0} archive", "{0} archives");
                if (OneKind == "moving") return Lang.N(Moving, "{0} moving picture", "{0} moving pictures");
                if (OneKind == "picture") return Lang.N(Pictures, "{0} picture", "{0} pictures");
                if (OneKind == "video") return Lang.N(Videos, "{0} video", "{0} videos");
                if (OneKind == "sound") return Lang.N(Sounds, "{0} sound", "{0} sounds");
                if (Folders == 0) return Lang.N(Paths.Length, "{0} file", "{0} files");
                return Lang.N(Folders, "{0} folder", "{0} folders") + ", " + Lang.N(Files, "{0} file", "{0} files");
            }
        }

        public string Words
        {
            get
            {
                if (Paths.Length == 0) return "nothing";
                Func<int, string, string> count = (n, word) => n + " " + word + (n == 1 ? "" : "s");
                if (Folders == Paths.Length) return count(Folders, "folder");
                if (Archives == Paths.Length) return count(Archives, "archive");
                if (OneKind == "moving") return count(Moving, "moving picture");
                if (OneKind == "picture") return count(Pictures, "picture");
                if (OneKind == "video") return count(Videos, "video");
                if (OneKind == "sound") return count(Sounds, "sound");
                if (Folders == 0) return count(Paths.Length, "file");
                return count(Folders, "folder") + ", " + count(Files, "file");
            }
        }

        // Is this a folder? The disk is only asked on a local drive: a network drive that sleeps or is gone must never
        // freeze the drag (the answer is needed while Explorer is waiting). There, a name without an ending is taken
        // for a folder.
        static bool IsFolder(string p)
        {
            try
            {
                if (p.StartsWith(@"\\", StringComparison.Ordinal)) return !Path.HasExtension(p);
                string root = Path.GetPathRoot(p);
                if (!string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network) return !Path.HasExtension(p);
                return Directory.Exists(p);
            }
            catch { return false; }
        }

        public static Dragged Of(IEnumerable<string> paths)
        {
            var d = new Dragged { Paths = (paths ?? new string[0]).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray() };
            int asked = 0;
            foreach (string p in d.Paths)
            {
                // the disk is asked for the first few hundred only: thousands of things must not hold up the drag
                if (asked++ < 400 ? IsFolder(p) : !Path.HasExtension(p)) { d.Folders++; continue; }
                string arc = Squeezer.Archives.KindOf(p);
                if (arc.Length > 0) { d.Archives++; continue; }
                switch (Formats.GuessKind(p))
                {
                    case Kind.Picture: d.Pictures++; break;
                    case Kind.Video: d.Videos++; break;
                    case Kind.Audio: d.Sounds++; break;
                    case Kind.Animation: d.Moving++; break;
                    default: d.Others++; break;
                }
            }
            return d;
        }
    }

    // What the two rings hold. The first ring says what can be DONE (not the names of the programs); the second ring of
    // a program starts, at the top, with the slice that opens the program itself, and goes on with its quick actions.
    public static class Menu
    {
        public const string Hauler = "#37F58B", Morpher = "#B48CFF", Squeezer = "#FF8A4C", Cutter = "#4DD8FF", Sizer = "#FFC857", Renamer = "#FF7AD9", Finder = "#5EEAD4";

        static Slice Ring(string tool, string label, string sub, string color) { return new Slice { Id = "ring:" + tool, Tool = tool, Label = label, Sub = sub, Color = color }; }
        static Slice Quick(string tool, string id, string label, string sub, string color, bool plainLabel = false) { return new Slice { Id = id, Tool = tool, Label = label, Sub = sub, Color = color, PlainLabel = plainLabel }; }

        public static List<Slice> First(Dragged d)
        {
            var s = new List<Slice>();
            if (d.Paths.Length == 0) return s;
            bool one = d.OneKind != "";            // everything held is of one kind (pictures, videos, sounds...)
            if (one) s.Add(Ring("cutter", Lang.K("edit"), Lang.K("cut, crop, words"), Cutter));
            // words of the family: "pack" (into an archive) and "smaller" (the same kind of file, made smaller), never "compress"
            s.Add(d.Archives == d.Paths.Length ? Ring("squeezer", Lang.K("unpack"), Lang.K("open the archive"), Squeezer)
                : one ? Ring("squeezer", Lang.K("smaller"), Lang.K("or pack it"), Squeezer)
                : Ring("squeezer", Lang.K("pack"), Lang.K("7z or zip"), Squeezer));
            if (one) s.Add(Ring("morpher", Lang.K("convert"), d.Paths.Length > 1 ? Lang.K("all of them") : Lang.K("into another kind"), Morpher));
            if (d.Folders == 1 && d.Paths.Length == 1) s.Add(Ring("sizer", Lang.K("size"), Lang.K("what takes the space"), Sizer));
            if (d.Folders == 1 && d.Paths.Length == 1) s.Add(Ring("finder", Lang.K("find"), Lang.K("something inside it"), Finder));
            s.Add(Ring("renamer", Lang.K("rename"), d.Paths.Length > 1 ? Lang.K("all of them") : Lang.K("a new name"), Renamer));
            s.Add(Ring("hauler", Lang.K("copy"), Lang.K("into a folder"), Hauler));        // it copies, it never moves: the word says so
            return s;
        }

        public static List<Slice> Second(string tool, Dragged d)
        {
            var s = new List<Slice>();
            string name = tool == "hauler" ? "hauler" : tool == "morpher" ? "morpher" : tool == "squeezer" ? "squeezer" : tool == "cutter" ? "cutter" : tool == "renamer" ? "renamer" : tool == "finder" ? "finder" : "sizer";
            string color = tool == "hauler" ? Hauler : tool == "morpher" ? Morpher : tool == "squeezer" ? Squeezer : tool == "cutter" ? Cutter : tool == "renamer" ? Renamer : tool == "finder" ? Finder : Sizer;
            s.Add(new Slice { Id = "open:" + tool, Tool = tool, Label = Lang.K("open"), Sub = name, PlainSub = true, Color = color, Dark = true });
            if (tool == "hauler")
            {
                foreach (string f in new[] { Lang.K("Documents"), Lang.K("Pictures"), Lang.K("Videos"), Lang.K("Music"), Lang.K("Downloads"), Lang.K("Desktop") })
                    s.Add(Quick(tool, "copy:" + f, f, Lang.K("a copy there"), color));
            }
            else if (tool == "morpher")
            {
                string[] to = d.OneKind == "picture" ? new[] { "jpg", "png", "webp" }
                            : d.OneKind == "video" ? new[] { "mp4", "gif", "mp3" }
                            : d.OneKind == "sound" ? new[] { "mp3", "m4a", "flac", "wav" }
                            : d.OneKind == "moving" ? new[] { "mp4", "webp-anim" } : new string[0];
                foreach (string id in to)
                {
                    Target t = Formats.Find(id);
                    if (t != null) { Slice q = Quick(tool, "convert:" + id, t.Label, id == "mp3" && d.OneKind == "video" ? Lang.K("the sound only") : "", color, true); q.Display = t.Shown; s.Add(q); }
                }
            }
            else if (tool == "squeezer")
            {
                if (d.Archives == d.Paths.Length) s.Add(Quick(tool, "unpack", Lang.K("unpack"), Lang.K("into a folder"), color));
                else
                {
                    if (d.OneKind != "")
                    {
                        s.Add(Quick(tool, "shrink:10", Lang.K("10 MB"), Lang.K("or less"), color));
                        s.Add(Quick(tool, "shrink:25", Lang.K("25 MB"), Lang.K("or less"), color));
                        s.Add(Quick(tool, "shrink:50", Lang.K("50 MB"), Lang.K("or less"), color));
                        s.Add(Quick(tool, "shrink:half", Lang.K("half"), Lang.K("of its size"), color));
                    }
                    s.Add(Quick(tool, "pack:7z", "7z", Lang.K("smallest"), color, true));
                    s.Add(Quick(tool, "pack:zip", "zip", Lang.K("for anyone"), color, true));
                }
            }
            return s;
        }
    }

    // The ring under the pointer: which slice it is on, how long it has stayed there, what that chooses.
    // Angles are in degrees, 0 = straight up, clockwise. Slice 0 is centred at the top.
    public sealed class WheelLogic
    {
        public const double Outer = 200, Inner = 66;
        public double DwellSeconds = 1.0;          // his choice, 2026-12-11 (it was 1.5)

        public Dragged What = new Dragged();
        public string Ring = "first", Tool = "";
        public List<Slice> Slices = new List<Slice>();
        public int Hover = -1;              // the slice under the pointer; -2 = the middle; -1 = nothing
        public double Dwell;                // 0..1: how much of the wait on that slice is over
        public Slice Picked;                // an action was chosen: the wheel has done its job
        public bool Cancelled;
        double since;
        bool fresh = true;

        public void Start(Dragged d)
        {
            What = d;
            Ring = "first";
            Tool = "";
            Slices = Menu.First(d);
            Picked = null;
            Cancelled = false;
            Hover = -1;
            Dwell = 0;
            fresh = true;
        }

        public void Angles(int i, out double from, out double to)
        {
            double step = 360.0 / Math.Max(1, Slices.Count);
            from = i * step - step / 2;
            to = from + step;
        }

        // which slice a point is on (dx, dy from the middle of the wheel)
        public int Hit(double dx, double dy)
        {
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r < Inner) return -2;
            if (r > Outer + 14 || Slices.Count == 0) return -1;
            double a = Math.Atan2(dx, -dy) * 180 / Math.PI;       // 0 = up, clockwise
            double step = 360.0 / Slices.Count;
            a = ((a + step / 2) % 360 + 360) % 360;
            return Math.Min(Slices.Count - 1, (int)(a / step));
        }

        // the pointer is there now ('now' in seconds, from any clock that only goes forward)
        public void Point(double dx, double dy, double now)
        {
            if (Picked != null || Cancelled) return;
            int h = Hit(dx, dy);
            if (h != Hover || fresh)
            {
                Hover = h;
                since = now;
                Dwell = 0;
                fresh = false;
                return;
            }
            bool waits = h >= 0 || (h == -2 && Ring == "second");
            Dwell = waits ? Math.Max(0, Math.Min(1, (now - since) / DwellSeconds)) : 0;
            if (waits && Dwell >= 1) Choose(h);
        }

        // the button was let go (or clicked) there: what is under it is chosen at once
        public void Release(double dx, double dy)
        {
            if (Picked != null || Cancelled) return;
            int h = Hit(dx, dy);
            if (h >= 0 || (h == -2 && Ring == "second")) Choose(h);
            else Cancelled = true;
        }

        void Choose(int h)
        {
            Dwell = 0;
            fresh = true;
            if (h == -2)
            {
                // the middle of a second ring: back to the first
                Ring = "first";
                Tool = "";
                Slices = Menu.First(What);
                return;
            }
            Slice s = Slices[h];
            if (!s.Id.StartsWith("ring:", StringComparison.Ordinal)) { Picked = s; return; }
            List<Slice> second = Menu.Second(s.Tool, What);
            if (second.Count <= 1) { Picked = second[0]; return; }       // a program without quick actions opens at once
            Ring = "second";
            Tool = s.Tool;
            Slices = second;
        }
    }

    // Decides, from what the mouse and the keyboard are doing right now, the moment the wheel must open: Shift pressed
    // while something is being dragged that was picked up in a file window. No hook: it is asked a few times a second.
    public sealed class Watcher
    {
        bool wasButton, wasShift, armed, asked, dragging, wanted, shown;
        int downX, downY;

        public static bool FileWindow(string process)
        {
            return string.Equals(process, "explorer", StringComparison.OrdinalIgnoreCase);
        }

        // true = open the wheel now. 'down' is called at the moment the button goes down (to remember the window it went
        // down in); 'who' = the program of that window, asked only once per drag and only when Shift is pressed in it.
        public bool Tick(bool button, bool shift, int x, int y, Func<string> who, Action down = null)
        {
            bool open = false;
            if (button && !wasButton)
            {
                downX = x; downY = y;
                dragging = false; wanted = false; shown = false; asked = false; armed = false;
                if (down != null) { try { down(); } catch { } }
            }
            if (!button) { dragging = false; wanted = false; }
            if (button)
            {
                if (!dragging && (Math.Abs(x - downX) > 5 || Math.Abs(y - downY) > 5)) dragging = true;
                if (shift && !wasShift) wanted = true;          // Shift must be pressed WHILE the button is down
                if (!shift) wanted = false;
                if (dragging && wanted && !shown)
                {
                    if (!asked)
                    {
                        asked = true;
                        string program = "";
                        try { program = who() ?? ""; } catch { }
                        armed = FileWindow(program);
                    }
                    if (armed) { shown = true; open = true; }
                }
            }
            wasButton = button;
            wasShift = shift;
            return open;
        }
    }

    // One quick action, done in the background. What it makes goes into a folder of its own ("hold"); from there the user
    // drags it where it belongs. The originals are only ever read.
    public sealed class QuickRun
    {
        public Slice What;
        public string[] Paths = new string[0];
        public string Hold = "";                    // the folder the results are made in
        public string Exe = "";                     // Underscore itself, to open a program

        public volatile float Progress;
        public volatile bool Done;
        public volatile string Error = "";
        public volatile string Said = "";           // one line about what was done
        public bool Opened;                         // a program was opened: there is nothing to show
        public bool AllOpened;                      // ... with every path (the id: Said is words)
        public bool Copied;                         // copied to a folder: nothing to drag out
        public string CopiedTo = "";
        public List<string> Results = new List<string>();
        volatile bool cancelled;
        Converter converting;
        Squeezer.Runner squeezing;
        Hauler.Engine hauling;

        // the small window was closed while this was still working: the work stops (what it had made is then thrown away)
        public void Cancel()
        {
            cancelled = true;
            try { if (converting != null) converting.Cancel(); } catch { }
            try { if (squeezing != null) squeezing.Cancel(); } catch { }
            try { if (hauling != null) hauling.Cancel(); } catch { }
        }

        public static string KnownFolder(string name)
        {
            switch (name)
            {
                case "Documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                case "Pictures": return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                case "Videos": return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                case "Music": return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                case "Desktop": return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                case "Downloads": return Downloads();
            }
            return Path.IsPathRooted(name) ? name : "";
        }

        // Downloads, as Windows itself knows it (OTHER PC 9: a friend may have moved it to another drive; the profile
        // folder + "Downloads" would then be the old, empty place)
        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string Downloads()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                    return System.Runtime.InteropServices.Marshal.PtrToStringUni(p) ?? "";
            }
            catch { }
            finally { if (p != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public void Start() { Task.Run(() => Work()); }

        public void Work()
        {
            try
            {
                string id = What.Id, arg = id.Contains(":") ? id.Substring(id.IndexOf(':') + 1) : "";
                if (id.StartsWith("open:", StringComparison.Ordinal)) Open(arg);
                else if (id.StartsWith("copy:", StringComparison.Ordinal)) Copy(arg);
                else if (id.StartsWith("convert:", StringComparison.Ordinal)) Convert(arg, 0, false);
                else if (id.StartsWith("shrink:", StringComparison.Ordinal)) Convert("", arg == "half" ? -1 : long.Parse(arg) * 1000000, true);
                else if (id.StartsWith("pack:", StringComparison.Ordinal)) Squeeze(Squeezer.What.Pack, arg);
                else if (id == "unpack") Squeeze(Squeezer.What.Unpack, "");
                else Error = Lang.F("the wheel does not know '{0}'", id);
            }
            catch (Exception ex) { Error = ex.Message; }
            Progress = 1;
            Done = true;
        }

        void Open(string tool)
        {
            var si = new ProcessStartInfo(Exe) { UseShellExecute = false };
            si.ArgumentList.Add("--tool");
            si.ArgumentList.Add(tool);
            // Windows takes about 32000 letters on one command line: what does not fit is said, not dropped in silence
            int used = 0, passed = 0;
            foreach (string p in Paths)
            {
                if (used + p.Length + 3 > 30000) break;
                si.ArgumentList.Add(p);
                used += p.Length + 3;
                passed++;
            }
            using (Process.Start(si)) { }
            Opened = true;
            AllOpened = passed == Paths.Length;
            Said = passed < Paths.Length ? Lang.F("opened with the first {0} of {1}: too many for one go", passed, Paths.Length) : Lang.T("opened");
        }

        void Copy(string where)
        {
            string dest = KnownFolder(where);
            if (dest.Length == 0 || !Directory.Exists(dest)) { Error = Lang.F("the folder '{0}' was not found", where); return; }
            var items = Paths.Select(p => new Hauler.HaulItem { Source = p, DestFolder = dest, Mode = Hauler.HaulMode.Copy }).ToList();
            var engine = new Hauler.Engine();
            hauling = engine;
            Task run = Task.Run(() => engine.Run(items, new Hauler.HaulOptions { Exists = Hauler.ExistsPolicy.KeepBoth }));
            while (!run.Wait(120)) Progress = engine.TotalBytes > 0 ? Math.Min(0.99f, (float)engine.DoneBytes / engine.TotalBytes) : 0;
            if (cancelled) { Error = Lang.T("stopped"); return; }
            if (run.IsFaulted) { Error = run.Exception.GetBaseException().Message; return; }
            if (engine.Fatal.Length > 0) { Error = engine.Fatal; return; }
            // a line that Hauler refused (it is already in that folder, a folder into itself) counts as not done
            Hauler.HaulItem bad = items.FirstOrDefault(i => i.Failed > 0 || i.State == "failed" || i.State == "problems" || i.State == "cancelled");
            if (bad != null || engine.Failed > 0)
            {
                string why = bad != null && bad.Note.Length > 0 ? bad.Note : "";
                string said;
                if (why.Length == 0 && engine.Problems.TryPeek(out said)) why = said.Replace("FAILED  ", "").Replace("NOTE    ", "");
                Error = why.Length > 0 ? why : Lang.T("it could not be copied there");
                return;
            }
            Copied = true;
            CopiedTo = dest;
            Said = Lang.F("a copy is in {0}", Path.GetFileName(dest.TrimEnd('\\')));
        }

        // a name for the folder that holds several results: "3 sounds as flac"
        static string FolderName(string words)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) words = words.Replace(c, ' ');
            words = words.Trim().TrimEnd('.');
            return words.Length == 0 ? "results" : words;
        }

        // several results are handed over as ONE folder (the user's wish); one result as itself
        void Gather(string folder, string what)
        {
            if (folder.Length == 0 || !Directory.Exists(folder)) return;
            int files = 0;
            long bytes = 0;
            try { foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) { files++; bytes += new FileInfo(f).Length; } } catch { }
            if (files == 0 && Directory.GetDirectories(folder).Length == 0) return;
            Results.Clear();
            Results.Add(folder);
            Said = Lang.F("{0} in one folder", what) + "  ·  " + Fmt.Size(bytes);
        }

        // into another kind (target id), or into the same kind made smaller ('limit' bytes; -1 = half of what it is)
        void Convert(string target, long limit, bool shrink)
        {
            Directory.CreateDirectory(Hold);
            Target named = shrink ? null : Formats.Find(target);
            string many = Paths.Length > 1 ? Path.Combine(Hold, FolderName(Dragged.Of(Paths).Words + (shrink ? ", smaller" : " as " + (named != null ? named.Ext : target)))) : "";
            if (many.Length > 0) Directory.CreateDirectory(many);
            var jobs = new List<Job>();
            string first = "";
            foreach (string p in Paths)
            {
                MediaInfo m = Prober.Read(p);
                if (m.Error.Length > 0) { if (first.Length == 0) first = Path.GetFileName(p) + ": " + m.Error; continue; }
                Target t = shrink ? Formats.Same(m) : Formats.Find(target);
                if (t == null) { if (first.Length == 0) first = Lang.F("{0} cannot be made into that", Path.GetFileName(p)); continue; }
                var job = new Job { Src = m, Target = t, OutDir = many.Length > 0 ? many : Hold };
                if (shrink)
                {
                    long size = new FileInfo(p).Length;
                    job.Suffix = " (smaller)";
                    job.Opt = new Options { MaxBytes = limit < 0 ? Math.Max(1000, size / 2) : limit };
                }
                jobs.Add(job);
            }
            if (jobs.Count == 0) { Error = first.Length > 0 ? first : Lang.T("nothing to do"); return; }
            var done = new ManualResetEventSlim();
            var conv = new Converter(jobs, new Options(), 0);
            converting = conv;
            conv.Finished += () => done.Set();
            conv.Start();
            while (!done.Wait(120)) Progress = Math.Min(0.99f, jobs.Average(j => j.State == JobState.Done || j.State == JobState.Failed ? 1f : j.Progress));
            foreach (Job j in jobs)
            {
                if (j.State == JobState.Done && File.Exists(j.OutPath)) Results.Add(j.OutPath);
                else if (first.Length == 0) first = Path.GetFileName(j.Src.Path) + ": " + (j.Error.Length > 0 ? j.Error : Lang.T("it could not be made"));
            }
            if (Results.Count == 0) Error = first.Length > 0 ? first : Lang.T("nothing was made: try again, or open it in the program itself");
            else if (many.Length > 0)
            {
                int made = Results.Count;
                Gather(many, Lang.F("{0} of {1}", made, Paths.Length));
                if (made < Paths.Length && first.Length > 0) Said += "  ·  " + Lang.F("not done: {0}", first);
            }
            else if (shrink) Said = Lang.F("was {0}, now {1}", Fmt.Size(new FileInfo(Paths[0]).Length), Fmt.Size(new FileInfo(Results[0]).Length));
            else Said = Fmt.Size(new FileInfo(Results[0]).Length) + (jobs[0].Note.Length > 0 ? "  ·  " + jobs[0].Note : "");
            if (cancelled) { Results.Clear(); Error = Lang.T("stopped"); }
        }

        void Squeeze(Squeezer.What what, string format)
        {
            Directory.CreateDirectory(Hold);
            string many = what == Squeezer.What.Unpack && Paths.Length > 1 ? Path.Combine(Hold, FolderName(Paths.Length + " archives, unpacked")) : "";
            if (many.Length > 0) Directory.CreateDirectory(many);
            var works = new List<Squeezer.Work>();
            foreach (string p in Paths)
            {
                bool dir = Directory.Exists(p);
                long size = 0;
                int files;
                if (dir) Squeezer.Runner.Measure(p, out size, out files); else size = new FileInfo(p).Length;
                var w = new Squeezer.Work { Path = p, IsFolder = dir, Size = size, What = what, OutDir = many.Length > 0 ? many : Hold, Level = 1 };
                if (what == Squeezer.What.Pack) { w.Format = format; w.Group = Paths.Length > 1 ? "wheel" : ""; }
                works.Add(w);
            }
            var done = new ManualResetEventSlim();
            var run = new Squeezer.Runner(works);
            squeezing = run;
            run.Finished += () => done.Set();
            run.Start();
            while (!done.Wait(120)) Progress = Math.Min(0.99f, works.Average(w => w.State == Squeezer.WorkState.Done || w.State == Squeezer.WorkState.Failed ? 1f : w.Progress));
            string first = "";
            foreach (Squeezer.Work w in works)
            {
                if (w.State == Squeezer.WorkState.Done && w.OutPath.Length > 0 && (File.Exists(w.OutPath) || Directory.Exists(w.OutPath))) { if (!Results.Contains(w.OutPath)) Results.Add(w.OutPath); }
                else if (first.Length == 0 && w.Error.Length > 0) first = w.Name + ": " + w.Error;
            }
            if (cancelled) { Results.Clear(); Error = Lang.T("stopped"); }
            else if (Results.Count == 0) Error = first.Length > 0 ? first : Lang.T("nothing was made: try again, or open it in the program itself");
            else if (many.Length > 0) Gather(many, Lang.F("{0} of {1}", Results.Count, Paths.Length));
            else Said = Results.Count == 1 && File.Exists(Results[0]) ? Fmt.Size(new FileInfo(Results[0]).Length) : Results.Count == 1 ? Lang.T("a folder") : Lang.F("{0} things", Results.Count);
        }

        // What was made and not taken is thrown away (the user's choice: closing the popup discards it). Only a folder
        // that the wheel made itself, directly inside its own "hold" place, is ever removed; never through a link.
        public void Discard()
        {
            try
            {
                if (Hold.Length == 0 || !Directory.Exists(Hold)) return;
                var mine = new DirectoryInfo(Path.GetFullPath(Hold).TrimEnd('\\'));
                DirectoryInfo place = mine.Parent;
                if (place == null || !string.Equals(place.Name, "hold", StringComparison.OrdinalIgnoreCase)) return;
                if ((mine.Attributes & FileAttributes.ReparsePoint) != 0 || (place.Attributes & FileAttributes.ReparsePoint) != 0) return;
                mine.Delete(true);
            }
            catch { }
        }
    }
}
