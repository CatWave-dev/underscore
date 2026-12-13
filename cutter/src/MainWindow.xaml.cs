using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Morpher;
using IOPath = System.IO.Path;

namespace Cutter
{
    public sealed class Settings
    {
        public bool UseCard { get; set; } = true;               // the graphics card makes the video when there is one
        [System.Text.Json.Serialization.JsonIgnore]
        public double PictureSeconds { get; set; } = 4;         // how long a new picture clip shows (this session only: a choice
                                                                // that changes a result is never applied by itself at the next start)
        public double WinW { get; set; }                        // the window as it was left
        public double WinH { get; set; }
        public bool WinMax { get; set; }
        public double WinLeft { get; set; }                     // and where it was (only used again if it still fits a screen)
        public double WinTop { get; set; }
        public bool WinPlaced { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;

        static string FilePath { get { return IOPath.Combine(AppPaths.Data, "settings.json"); } }

        public static Settings Load()
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            if (Frozen) return;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }

    static class Ink
    {
        public static readonly Brush Text = Make("#CDEFFA"), Bright = Make("#ECFAFF"), Dim = Make("#6A98A8"), Faint = Make("#3B5560"), Accent = Make("#4DD8FF"), Line = Make("#1D3640"),
                                     Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Teal = Make("#5EEAD4"), Panel = Make("#0B1216"), Shade = Make("#A0000000");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // The editor. Two faces: ONE picture (crop, turn, size, looks), or a FILM (a row of clips on a timeline, with
    // sounds laid under it). Every change goes through Do(), so everything can be undone.
    public partial class MainWindow : Window
    {
        public const string PartMark = ".cutter-part-";

        sealed class Snap
        {
            public Project P;
            public Clip E;
            public int W, H, Sel, SelSound, SelOver;
        }

        internal string mode = "";                  // "", "film", "picture"
        internal Project proj = new Project();
        internal int sel = -1, selSound = -1;       // the selected clip / the selected sound under the film
        internal double time;                       // the marker, in seconds of the film

        internal string picPath = "";
        BitmapSource picFull, picSmall;
        internal Clip picEdit = new Clip();
        internal int picW, picH;                    // the size asked for (0 = the size it has after cropping)

        internal bool cropping;
        internal string cropShape = "free";
        readonly List<Snap> undo = new List<Snap>(), redo = new List<Snap>();

        Settings set;
        string card = "";
        bool testing, playing, loadingMedia;
        internal volatile bool saving;
        volatile Process saveProc;
        volatile bool stopSave;
        internal string savedPath = "";
        readonly DispatcherTimer playTimer, exactTimer;
        int exactTicket;
        DateTime lastTick;
        int loaded = -1;
        string loadedPath = "", musicPath = "";
        readonly string tempDir;
        readonly Dictionary<string, BitmapSource> thumbs = new Dictionary<string, BitmapSource>();
        readonly HashSet<string> thumbBusy = new HashSet<string>();
        readonly Dictionary<string, string> proxies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // source -> its preview copy ("" = being made, "!" = failed)
        readonly HashSet<string> needsProxy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string drag = "";
        int dragIndex;
        double dragX, dragAt, dragPps, dragLen0;
        bool dragMoved;
        internal bool dirty;                        // something was changed since it was opened or saved
        bool warned;                                // "not saved" was said once: the next try goes through
        string savePart = "";
        internal bool quiet;                        // the play test makes no sound
        readonly List<Process> helpers = new List<Process>();
        internal double zoom = 1, scroll;           // the timeline: 1 = the whole film fits its width; scroll is in pixels
        internal string namedPath = "";             // where SAVE writes once 'save as' gave the edit a file of its own
        internal bool replaceOk, pendingReplace;    // replacing an original: was agreed to once / is being asked right now
        internal Func<string, string> recycle;      // the tests put their own bin here
        internal Func<string, long, string> binRoom;  // the tests: whether "the bin" can take a file ("" = yes)
        internal Func<string, long> binCount;       // the tests: how many things "the bin" holds
        internal Action<string, string> moveInto;   // the tests: the last step (the result takes the old one's place) fails
        int copyTicket;
        double dragIn, dragOut, defW, defH, dragLen;
        internal int selOver = -1;                  // the selected thing on top of the film (a picture, words)
        bool inGap;                                 // playing through a place where there is no clip
        double pendingPos = -1;                     // a file is still being opened by the player: where it must go once it is open
        bool pendingPlay;
        bool playWhenReady;                         // play was pressed while a preview copy was being made: it starts when the copy is ready
        DateTime loadingSince;                      // when the player was handed the file it is opening
        bool saidStuck;
        string overDrag = "";                       // in the picture: "first" / "second" (its two places), "size"
        Point overFrom;
        double ox0, oy0, os0;
        bool overMoved;
        DateTime closeAskedAt = DateTime.MinValue;  // when "still saving: close again to stop it" was said (it holds 6 seconds)
        DateTime warnedAt = DateTime.MinValue;      // when "not saved: again to leave it" was said (it holds 6 seconds)
        bool cropMoved;
        double ux0, uy0, uw0, uh0;                  // the crop as it was before the mouse went down on it
        Sound musicOf;                              // the sound under the film that is playing right now
        Imaging.Kept picKeep;                       // what the open picture file carries besides its dots
        internal List<string> siblings = new List<string>();        // the pictures of the folder the open picture is in
        string cropDrag = "";
        Point cropFrom;
        double cx0, cy0, cw0, ch0;

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            FitStateTag();
            // French runs longer: the small panels (the keys list) get more room; English stays as it was
            if (!Lang.IsEnglish && MorePop.Child is Border popBox) popBox.MaxWidth = 900;
            set = Settings.Load();
            defW = Width; defH = Height;
            try
            {
                if (set.WinW >= 760 && set.WinH >= 560)
                {
                    Width = Math.Min(set.WinW, SystemParameters.VirtualScreenWidth);
                    Height = Math.Min(set.WinH, SystemParameters.VirtualScreenHeight);
                }
                if (set.WinMax) WindowState = WindowState.Maximized;
            }
            catch { }
            tempDir = IOPath.Combine(IOPath.GetTempPath(), "cutter-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Render.TextDir = IOPath.Combine(tempDir, "words");
            playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            playTimer.Tick += PlayTick;
            exactTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            exactTimer.Tick += ExactTick;
            Viewport.MouseLeftButtonDown += (s, e) => { if (mode == "film" && !cropping && !saving) TogglePlay(); };
            Music.MediaOpened += (s, e) => { try { if (musicOf != null && playing) Music.Position = TimeSpan.FromSeconds(Math.Max(0, musicOf.In + (time - musicOf.At))); } catch { } };
            Loaded += (s, e) => { if (!testing) Task.Run(() => SweepOld()); };
            Loaded += (s, e) =>
            {
                if (testing) return;
                string fixedUp = RecoverLeftovers();
                string noPlayer = PlayerMissing() ? NoPlayerLine : "";
                if (fixedUp.Length > 0 || noPlayer.Length > 0) Say(2, fixedUp.Length > 0 ? fixedUp : noPlayer);
            };
            Loaded += (s, e) => { if (!testing) Task.Run(() => { try { return Media.Card(); } catch { return ""; } }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => card = t.Result ?? ""))); };
            Changed();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                int on = 1;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
            }
            catch { }
            if (!testing) RestorePlace();
            if (!testing) { try { FitToWorkArea(SystemParameters.WorkArea); } catch { } }
        }

        // the window comes back where it was, if that place still fits a screen (a screen may have gone since)
        void RestorePlace()
        {
            try
            {
                if (set == null || !set.WinPlaced || set.WinW < 760 || set.WinH < 560) return;
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (!Native.FitsAScreen((int)(set.WinLeft * m.M11), (int)(set.WinTop * m.M22), (int)((set.WinLeft + set.WinW) * m.M11), (int)((set.WinTop + set.WinH) * m.M22))) return;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = set.WinLeft;
                Top = set.WinTop;
            }
            catch { }
        }

        // F1: the state tag has ONE width in every state, so the header never moves. 112 holds the English; another
        // language gets the width of its longest tag (measured in the tag's own font), never less.
        void FitStateTag()
        {
            if (Lang.IsEnglish) return;
            double widest = 112;
            try
            {
                var face = new Typeface(StateTag.FontFamily, StateTag.FontStyle, StateTag.FontWeight, StateTag.FontStretch);
                double dpi = 1;
                try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
                foreach (string tag in new[] { Lang.T("[ saving ]"), Lang.T("[ sound ]"), Lang.T("[ video ]"), Lang.T("[ picture ]"), Lang.T("[ idle ]") })
                {
                    var ft = new FormattedText(tag, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, StateTag.FontSize, Brushes.White, dpi);
                    widest = Math.Max(widest, Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 2);
                }
            }
            catch { }
            StateTag.Width = widest;
        }

        // 0 plain, 1 good, 2 warning, 3 error
        internal void Say(int level, string text)
        {
            LastLine.Text = text;
            LastLine.ToolTip = string.IsNullOrEmpty(text) ? null : text;          // a long line is trimmed on screen: all of it here
            LastLine.Foreground = level == 1 ? Ink.Go : level == 2 ? Ink.Amber : level == 3 ? Ink.Red : Ink.Dim;
        }

        static string Clock(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
            int m = (int)(seconds / 60);
            return m + ":" + (seconds - m * 60).ToString("00.0", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------------------------------------ undo

        Snap Take() { return new Snap { P = proj.Clone(), E = picEdit.Clone(), W = picW, H = picH, Sel = sel, SelSound = selSound, SelOver = selOver }; }

        void Restore(Snap s)
        {
            proj = s.P.Clone();
            picEdit = s.E.Clone();
            picW = s.W; picH = s.H;
            sel = Math.Min(s.Sel, proj.Clips.Count - 1);
            selSound = Math.Min(s.SelSound, proj.Sounds.Count - 1);
            selOver = Math.Min(s.SelOver, proj.Overs.Count - 1);
            time = Math.Max(0, Math.Min(time, proj.Length));
            loaded = -1;
            pendingReplace = false;
        }

        // every change of the film or of the picture goes through here
        internal void Do(Action change)
        {
            if (saving) return;
            undo.Add(Take());
            if (undo.Count > 200) undo.RemoveAt(0);
            redo.Clear();
            change();
            dirty = true;
            warned = false;
            pendingReplace = false;
            Changed();
        }

        // Leaving an edit that is not saved takes two tries: the first one only says so.
        bool MayLeave(string how)
        {
            if (testing || !dirty || mode == "") return true;
            if (warned && (DateTime.Now - warnedAt).TotalSeconds <= 6) return true;       // the question holds 6 seconds, then it is asked again
            warned = true;
            warnedAt = DateTime.Now;
            Say(2, Lang.F("this edit is not saved: {0} again to leave it, or save first", Lang.T(how)));
            return false;
        }

        internal void Undo()
        {
            if (undo.Count == 0 || saving) return;
            redo.Add(Take());
            Restore(undo[undo.Count - 1]);
            undo.RemoveAt(undo.Count - 1);
            dirty = true; warned = false;
            Changed();
        }

        internal void Redo()
        {
            if (redo.Count == 0 || saving) return;
            undo.Add(Take());
            Restore(redo[redo.Count - 1]);
            redo.RemoveAt(redo.Count - 1);
            dirty = true; warned = false;
            Changed();
        }

        void OnUndo(object sender, RoutedEventArgs e) { Undo(); }
        void OnRedo(object sender, RoutedEventArgs e) { Redo(); }

        // ------------------------------------------------------------------------------------------------ opening

        public void AddFromCommandLine(string[] args)
        {
            var paths = (args ?? new string[0]).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
            if (paths.Count > 0) OpenFiles(paths, true);
        }

        void OnOpen(object sender, RoutedEventArgs e)
        {
            if (saving || !MayLeave(Lang.K("press open"))) return;
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("a video, a sound or a picture to edit (several = joined into one video)"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) OpenFiles(d.FileNames, true);
        }

        void OnAddClip(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("videos or pictures to add after the last clip"),CheckFileExists = true };
            if (d.ShowDialog(this) == true) OpenFiles(d.FileNames, false);
        }

        void OnAddSound(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("a sound to lay under the video"),CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddSounds(d.FileNames);
        }

        void OnFilesDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !saving && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnFilesDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && !saving && (mode == "film" || MayLeave(Lang.K("drop it")))) OpenFiles(paths, mode != "film");       // onto a film: they are added to it
            e.Handled = true;
        }

        // true = another program holds this file so that it cannot even be read (a sharing error, not "not a video")
        static bool HeldByAnother(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { } return false; }
            catch (IOException ex) { return (ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33; }
            catch { return false; }
        }

        // fresh = what is open is replaced; else the files join the film that is open
        internal void OpenFiles(IEnumerable<string> paths, bool fresh)
        {
            if (saving) return;
            StopPlaying();
            var infos = new List<MediaInfo>();
            int unread = 0, held = 0, odd = 0;
            foreach (string raw in paths ?? new string[0])
            {
                string p = (raw ?? "").Trim('"');
                if (!File.Exists(p) && File.Exists(p.Trim().Trim('"'))) p = p.Trim().Trim('"');
                if (OddName(p)) { odd++; unread++; continue; }       // "a.mp4 ": Windows would hand over "a.mp4" instead
                if (p.Length == 0 || !File.Exists(p)) { unread++; continue; }
                MediaInfo m = Prober.Read(IOPath.GetFullPath(p));
                if (m.Error.Length > 0 || m.Kind == Kind.Unknown || m.Kind == Kind.Subtitle)
                {
                    unread++;
                    if (HeldByAnother(p)) held++;
                    continue;
                }
                infos.Add(m);
            }
            if (infos.Count == 0)
            {
                Say(2, odd > 0 ? Lang.T("its name ends in a dot or a space, which Windows mixes up with another file: rename it, then open it again")
                     : held > 0 ? Lang.T("it is open in another program: close it there, then try again")
                     : unread > 0 ? Lang.T("that cannot be opened here: Cutter edits videos, sounds and pictures") : Lang.T("nothing to open"));
                return;
            }

            if (fresh || mode != "film")
            {
                // one picture alone = the picture editor; anything else = a film
                if (infos.Count == 1 && infos[0].Kind == Kind.Picture) { StartPicture(infos[0].Path); return; }
                undo.Clear(); redo.Clear();
                dirty = false; warned = false; playWhenReady = false;
                namedPath = ""; pendingReplace = false; zoom = 1; scroll = 0; selOver = -1;
                proj = new Project();
                mode = "film";
                sel = -1; selSound = -1; time = 0; loaded = -1; cropping = false; savedPath = "";
                foreach (MediaInfo m in infos) Join(m);
                sel = proj.Clips.Count > 0 ? 0 : -1;
                if (proj.Clips.Count == 0) { mode = ""; Say(2, Lang.T("nothing in there that can go on a timeline")); }
                else Say(0, proj.Clips.Count == 1 ? Lang.T("split (s) cuts the clip in two at the marker") : Lang.F("{0} clips, joined in this order", proj.Clips.Count));
                Changed();
                return;
            }
            Do(() => { foreach (MediaInfo m in infos) Join(m); });
            Say(0, held > 0 ? Lang.F("added {0} ({1} open in another program: close it there, then add it again)", infos.Count, held)
                 : unread > 0 ? Lang.F("added {0} ({1} could not be read)", infos.Count, unread) : Lang.F("added {0}", infos.Count));
        }

        // a file takes its place: videos and pictures in the row of clips, a sound UNDER a film (or in the row of a sound project)
        void Join(MediaInfo m)
        {
            Clip c = Project.Make(m, set.PictureSeconds);
            if (c == null) return;
            bool hasPictures = proj.Clips.Any(x => x.Kind != ClipKind.Sound);
            if (c.Kind == ClipKind.Sound && hasPictures) proj.Sounds.Add(new Sound { Path = m.Path, Info = m, In = 0, Out = m.Duration, At = Math.Max(0, Math.Min(time, proj.Length)) });
            else if (c.Kind != ClipKind.Sound && proj.SoundOnly) Say(2, Lang.F("this is a sound project: {0} was left out (open it on its own)", m.Name));
            else proj.Clips.Add(c);
        }

        internal void AddSounds(IEnumerable<string> paths)
        {
            if (mode != "film" || saving) return;
            var infos = (paths ?? new string[0]).Where(File.Exists).Select(p => Prober.Read(IOPath.GetFullPath(p))).Where(m => m.Error.Length == 0 && m.AudioStreams > 0 && m.Duration > 0).ToList();
            if (infos.Count == 0) { Say(2, Lang.T("no sound in that")); return; }
            Do(() =>
            {
                foreach (MediaInfo m in infos)
                {
                    if (proj.SoundOnly) proj.Clips.Add(new Clip { Path = m.Path, Info = m, Kind = ClipKind.Sound, In = 0, Out = m.Duration });
                    else proj.Sounds.Add(new Sound { Path = m.Path, Info = m, In = 0, Out = m.Duration, At = Math.Max(0, Math.Min(time, proj.Length)) });
                }
                selSound = proj.Sounds.Count - 1;
                selOver = -1;
            });
            Say(0, proj.SoundOnly ? Lang.T("added to the row") : Lang.F("the sound lies under the video from {0}: drag it left or right to move it", Clock(time)));
        }

        internal void StartPicture(string path)
        {
            BitmapSource full;
            try { full = Imaging.Load(path); }
            catch (Exception ex) { Say(3, Lang.F("could not open the picture: {0}. try another picture", Plain(ex))); return; }
            StartPictureWith(full, path);
        }

        // path "" = a picture that came from the clipboard: it has no file yet
        internal void StartPictureWith(BitmapSource full, string path)
        {
            try
            {
                picSmall = Imaging.Shrink(full, 1400);
                picFull = full;
            }
            catch (Exception ex) { Say(3, Lang.F("could not open the picture: {0}. try another picture", Plain(ex))); return; }
            StopPlaying();
            undo.Clear(); redo.Clear();
            dirty = false; warned = false;
            namedPath = ""; pendingReplace = false;
            picPath = path ?? "";
            picKeep = picPath.Length > 0 ? Imaging.Keep(picPath) : null;
            siblings = Siblings();
            picEdit = new Clip();
            picW = picH = 0;
            mode = "picture";
            cropping = false;
            cropShape = "free";
            savedPath = "";
            Say(0, picPath.Length == 0 ? Lang.T("pasted: crop it, then 'copy' it back or save it") : Lang.T("crop, turn, resize or change the light, then save"));
            Changed();
        }

        // the pictures in the folder of the open picture, in Explorer's order
        List<string> Siblings()
        {
            var list = new List<string>();
            try
            {
                if (picPath.Length == 0) return list;
                foreach (string f in Directory.GetFiles(IOPath.GetDirectoryName(picPath)))
                    if (!f.Contains(PartMark) && Formats.GuessKind(f) == Kind.Picture) list.Add(f);
                list.Sort((a, b) => Bin.Natural(IOPath.GetFileName(a), IOPath.GetFileName(b)));
            }
            catch { }
            return list;
        }

        // left / right in the picture editor: the picture before / after in the same folder
        internal bool StepPicture(int by)
        {
            if (mode != "picture" || picPath.Length == 0 || saving) return false;
            siblings = Siblings();
            int i = siblings.FindIndex(f => string.Equals(f, picPath, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || siblings.Count < 2) return false;
            int to = i + by;
            if (to < 0 || to >= siblings.Count) { Say(0, by < 0 ? Lang.T("that is the first picture of this folder") : Lang.T("that is the last picture of this folder")); return false; }
            if (!MayLeave(by < 0 ? Lang.K("press left") : Lang.K("press right"))) return false;
            StartPicture(siblings[to]);
            return true;
        }

        // ------------------------------------------------------------------------------------------------ the film: what the buttons do

        internal Clip Sel { get { return mode == "film" && sel >= 0 && sel < proj.Clips.Count ? proj.Clips[sel] : null; } }

        internal void SeekTo(double t)
        {
            if (mode != "film") return;
            time = Math.Max(0, Math.Min(proj.Length, t));
            double into;
            int i = proj.ClipAt(time, out into);
            if (i >= 0 && drag == "") { sel = i; }
            EnsureHead();
            ShowFilm();
            DrawTimeline();
            Buttons();
        }

        internal bool SplitHere()
        {
            if (mode != "film" || saving) return false;
            double into;
            int i = proj.ClipAt(time, out into);
            if (i < 0 || into < 0.05 || into > proj.Clips[i].Length - 0.05) { Say(2, Lang.T("move the marker inside a clip first (not on its very edge)")); return false; }
            Do(() => { proj.Split(time); sel = i + 1; });
            Say(0, Lang.T("split: select a piece and remove it, move it, or keep cutting"));
            return true;
        }

        internal bool StartHere()
        {
            double into;
            int i = mode == "film" && !saving ? proj.ClipAt(time, out into) : -1;
            if (i < 0) return false;
            proj.ClipAt(time, out into);
            Clip c = proj.Clips[i];
            if (into < 0.03 || into > c.Length - 0.05) { Say(2, Lang.T("move the marker inside the clip first")); return false; }
            Do(() =>
            {
                if (c.Kind == ClipKind.Picture) c.Out -= into; else c.In += into * c.Speed;
                c.FadeIn = Math.Min(c.FadeIn, c.Length);
                time = proj.StartOf(i);
                sel = i;
            });
            return true;
        }

        internal bool EndHere()
        {
            double into;
            int i = mode == "film" && !saving ? proj.ClipAt(time, out into) : -1;
            if (i < 0) return false;
            proj.ClipAt(time, out into);
            Clip c = proj.Clips[i];
            if (into < 0.05 || into > c.Length - 0.03) { Say(2, Lang.T("move the marker inside the clip first")); return false; }
            Do(() => { c.Out = c.In + into * c.Speed; sel = i; });
            return true;
        }

        // dragging an end of a clip: 'left' = its start. t = where the pointer is, in seconds of the film.
        internal void TrimTo(int index, bool left, double t)
        {
            if (index < 0 || index >= proj.Clips.Count) return;
            Clip c = proj.Clips[index];
            double start = proj.StartOf(index), source = c.Kind == ClipKind.Picture ? 120 : (c.Info == null ? c.Out : c.Info.Duration);
            if (left)
            {
                double into = Math.Min(t - start, c.Length - 0.1);
                if (c.Kind == ClipKind.Picture) c.Out = Math.Max(0.2, Math.Min(120, c.Out - into));
                else c.In = Math.Max(0, Math.Min(c.Out - 0.1 * c.Speed, c.In + into * c.Speed));
            }
            else
            {
                double len = Math.Max(0.1, t - start);
                c.Out = Math.Max(c.In + 0.1 * c.Speed, Math.Min(source, c.In + len * c.Speed));
            }
        }

        internal void RemoveSelected()
        {
            if (mode != "film") return;
            if (selOver >= 0 && selOver < proj.Overs.Count) { Do(() => { proj.Overs.RemoveAt(selOver); selOver = -1; }); return; }
            if (selSound >= 0 && selSound < proj.Sounds.Count) { Do(() => { proj.Sounds.RemoveAt(selSound); selSound = -1; }); return; }
            if (Sel == null) return;
            if (proj.Clips.Count == 1) { Say(2, Lang.T("that is the only clip: open another file instead")); return; }
            Do(() =>
            {
                double before = proj.Clips[sel].Gap;        // the black before it stays where it is
                proj.Clips.RemoveAt(sel);
                if (sel < proj.Clips.Count) proj.Clips[sel].Gap += before;
                sel = Math.Min(sel, proj.Clips.Count - 1);
                time = Math.Min(time, proj.Length);
                loaded = -1;
            });
        }

        internal void MoveSelected(int by)
        {
            if (Sel == null) return;
            int to = sel + by;
            if (to < 0 || to >= proj.Clips.Count) return;
            Do(() =>
            {
                Clip c = proj.Clips[sel];
                proj.Clips.RemoveAt(sel);
                proj.Clips.Insert(to, c);
                sel = to;
                time = proj.StartOf(to);
                loaded = -1;
            });
        }

        void OnSplit(object sender, RoutedEventArgs e) { SplitHere(); }
        void OnStartHere(object sender, RoutedEventArgs e) { StartHere(); }
        void OnEndHere(object sender, RoutedEventArgs e) { EndHere(); }
        void OnDelete(object sender, RoutedEventArgs e) { RemoveSelected(); }
        void OnMoveLeft(object sender, RoutedEventArgs e) { MoveSelected(-1); }
        void OnMoveRight(object sender, RoutedEventArgs e) { MoveSelected(1); }

        // the selected clip once more, right after itself
        internal void Duplicate()
        {
            if (Sel == null || selSound >= 0) return;
            Do(() =>
            {
                Clip twin = proj.Clips[sel].Clone();
                twin.Gap = 0;
                proj.Clips.Insert(sel + 1, twin);
                sel++;
                time = proj.StartOf(sel);
                loaded = -1;
            });
        }

        internal bool CanDetach(Clip c) { return mode == "film" && !proj.SoundOnly && c != null && c.Kind == ClipKind.Video && c.HasSound && c.Speed == 1; }

        // The sound of the selected clip is taken off it and laid under the film, exactly where it was: from then on it can
        // be moved, cut, faded or removed on its own (and the clip can get another sound).
        internal bool DetachSound()
        {
            Clip c = Sel;
            if (!CanDetach(c) || saving) return false;
            int i = sel;
            Do(() =>
            {
                proj.Sounds.Add(new Sound { Path = c.Path, Info = c.Info, In = c.In, Out = c.Out, At = proj.StartOf(i), Volume = c.Volume });
                c.Mute = true;
                selSound = proj.Sounds.Count - 1;
            });
            Say(0, Lang.T("its sound now lies under the video as a sound of its own: move it, drag its ends, fade it or remove it"));
            return true;
        }

        // An end of a sound under the film is dragged to second t of the film. at0 / in0 / out0 = how it was when the drag began.
        internal void TrimSoundTo(int index, bool left, double t, double at0, double in0, double out0)
        {
            if (index < 0 || index >= proj.Sounds.Count) return;
            Sound s = proj.Sounds[index];
            double whole = s.Info != null && s.Info.Duration > 0 ? s.Info.Duration : out0;
            if (left)
            {
                // the rest of the sound stays where it is: it only starts later (or earlier, as far as the file goes)
                double at = Math.Max(Math.Max(0, at0 - in0), Math.Min(at0 + (out0 - in0) - 0.1, t));
                s.In = in0 + (at - at0);
                s.At = at;
            }
            else s.Out = Math.Max(s.In + 0.1, Math.Min(whole, s.In + (t - s.At)));
        }

        // A clip is put somewhere else on the timeline. Where nothing is, the film is black. It cannot lie on another clip:
        // pushed past the middle of its neighbour, it changes places with it. Returns where it is in the row now.
        internal int MoveClipTo(int i, double start)
        {
            if (i < 0 || i >= proj.Clips.Count) return i;
            Clip c = proj.Clips[i];
            double len = c.Length;
            for (int guard = 0; guard < 64; guard++)
            {
                double prevEnd = i == 0 ? 0 : proj.StartOf(i - 1) + proj.Clips[i - 1].Length;
                bool last = i == proj.Clips.Count - 1;
                double nextStart = last ? double.MaxValue : proj.StartOf(i + 1);
                if (i > 0 && start < prevEnd && start + len / 2 < prevEnd - proj.Clips[i - 1].Length / 2) { SwapClips(i - 1); i--; continue; }
                if (!last && start + len > nextStart && start + len / 2 > nextStart + proj.Clips[i + 1].Length / 2) { SwapClips(i); i++; continue; }
                start = Math.Max(prevEnd, last ? start : Math.Min(start, Math.Max(prevEnd, nextStart - len)));
                c.Gap = start - prevEnd;
                if (!last) proj.Clips[i + 1].Gap = Math.Max(0, nextStart - (start + len));
                break;
            }
            return i;
        }

        // two neighbours change places; everything after them stays where it is
        void SwapClips(int first)
        {
            Clip a = proj.Clips[first], b = proj.Clips[first + 1];
            double ga = a.Gap, gb = b.Gap;
            proj.Clips[first] = b;
            proj.Clips[first + 1] = a;
            b.Gap = ga;
            a.Gap = gb;
        }

        // the moments things like to stick to: the start, the marker, and both ends of every clip, sound and thing on top
        List<double> Stops(int skipClip = -1, int skipOver = -1, int skipSound = -1)
        {
            var stops = new List<double> { 0, time };
            for (int i = 0; i < proj.Clips.Count; i++) if (i != skipClip) { stops.Add(proj.StartOf(i)); stops.Add(proj.StartOf(i) + proj.Clips[i].Length); }
            for (int i = 0; i < proj.Overs.Count; i++) if (i != skipOver) { stops.Add(proj.Overs[i].At); stops.Add(proj.Overs[i].At + proj.Overs[i].Len); }
            for (int i = 0; i < proj.Sounds.Count; i++) if (i != skipSound) { stops.Add(proj.Sounds[i].At); stops.Add(proj.Sounds[i].At + proj.Sounds[i].Length); }
            return stops;
        }

        // the start of something 'len' long, pulled onto a stop when its start or its end comes within a few pixels of one
        internal double Stick(double start, double len, List<double> stops, double pps)
        {
            double best = 8 / Math.Max(0.0001, pps), to = start;
            foreach (double stop in stops)
            {
                if (Math.Abs(stop - start) < best) { best = Math.Abs(stop - start); to = stop; }
                if (len > 0 && Math.Abs(stop - (start + len)) < best) { best = Math.Abs(stop - (start + len)); to = stop - len; }
            }
            return to;
        }

        // ---- what lies ON TOP of the film: pictures and words

        internal void AddWords(string text = null)
        {
            text = text ?? Lang.T("your words");          // the first words a title gets: in the language of the window
            if (mode != "film" || proj.SoundOnly || saving) return;
            Do(() =>
            {
                double at = Math.Max(0, Math.Min(time, Math.Max(0, proj.Length - 0.5)));
                proj.Overs.Add(new Over { IsText = true, Text = text, At = at, Len = Math.Max(0.5, Math.Min(4, proj.Length - at)), X = 0.5, Y = 0.82, X2 = 0.5, Y2 = 0.82, Size = 0.09 });
                selOver = proj.Overs.Count - 1;
                selSound = -1;
                time = at;
            });
            Say(0, Lang.T("type the words in the box below  ·  drag them in the picture, drag their corner to make them bigger  ·  drag their ends in the timeline"));
        }

        internal void AddPictures(IEnumerable<string> paths)
        {
            if (mode != "film" || proj.SoundOnly || saving) return;
            var infos = (paths ?? new string[0]).Where(File.Exists).Select(f => Prober.Read(IOPath.GetFullPath(f))).Where(m => m.Error.Length == 0 && m.Kind == Kind.Picture && m.Width > 0).ToList();
            if (infos.Count == 0) { Say(2, Lang.T("that is not a picture (a picture goes on top; a video goes in the row of clips)")); return; }
            Do(() =>
            {
                double at = Math.Max(0, Math.Min(time, Math.Max(0, proj.Length - 0.5)));
                foreach (MediaInfo m in infos) proj.Overs.Add(new Over { Path = m.Path, Info = m, At = at, Len = Math.Max(0.5, Math.Min(4, proj.Length - at)), Size = 0.35 });
                selOver = proj.Overs.Count - 1;
                selSound = -1;
                time = at;
            });
            Say(0, Lang.T("drag it in the picture, drag its corner to make it bigger  ·  drag its ends in the timeline  ·  'moves across' makes it go from one place to another"));
        }

        void OnAdd(object sender, RoutedEventArgs e) { OpenMore("add"); }

        void OnAddOnTop(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("a picture to lay on top of the video"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddPictures(d.FileNames);
        }

        internal void MoveOver(int i, double at)
        {
            if (i < 0 || i >= proj.Overs.Count) return;
            proj.Overs[i].At = Math.Max(0, Math.Min(Math.Max(0, proj.Length - 0.2), at));
        }

        // an end of a thing on top is dragged to second t; at0 / len0 = how it was when the drag began
        internal void TrimOver(int i, bool left, double t, double at0, double len0)
        {
            if (i < 0 || i >= proj.Overs.Count) return;
            Over v = proj.Overs[i];
            if (left)
            {
                double at = Math.Max(0, Math.Min(at0 + len0 - 0.2, t));
                v.Len = at0 + len0 - at;
                v.At = at;
            }
            else v.Len = Math.Max(0.2, t - v.At);
        }

        internal void SetTravel(bool on)
        {
            if (selOver < 0 || selOver >= proj.Overs.Count) return;
            Over v = proj.Overs[selOver];
            Do(() =>
            {
                v.Moves = on;
                if (on && Math.Abs(v.X2 - v.X) < 0.02 && Math.Abs(v.Y2 - v.Y) < 0.02) { v.X2 = v.X > 0.6 ? v.X - 0.3 : v.X + 0.3; v.Y2 = v.Y; }
            });
        }

        // the cut (the start or the end of a clip) just before or just after the marker
        double CutNear(bool after)
        {
            var cuts = new List<double> { 0 };
            for (int i = 0; i < proj.Clips.Count; i++) { cuts.Add(proj.StartOf(i)); cuts.Add(proj.StartOf(i) + proj.Clips[i].Length); }
            cuts.Sort();
            if (after)
            {
                foreach (double c in cuts) if (c > time + 0.01) return c;
                return proj.Length;
            }
            for (int i = cuts.Count - 1; i >= 0; i--) if (cuts[i] < time - 0.01) return cuts[i];
            return 0;
        }

        // ------------------------------------------------------------------------------------------------ everything on screen follows the state

        internal void Changed()
        {
            if (mode == "film" && proj.Clips.Count == 0) mode = "";
            exactTicket++;
            Buttons();
            DrawTimeline();
            BuildTools();
            if (mode == "film") ShowFilm();
            else if (mode == "picture") ShowPicture();
            else { Viewport.Visibility = Visibility.Collapsed; EmptyHint.Visibility = Visibility.Visible; }
        }

        void Buttons()
        {
            bool film = mode == "film", pic = mode == "picture";
            EmptyHint.Visibility = mode == "" ? Visibility.Visible : Visibility.Collapsed;
            TimelinePanel.Visibility = film ? Visibility.Visible : Visibility.Collapsed;
            ToolsPanel.Visibility = film || pic ? Visibility.Visible : Visibility.Collapsed;
            AddBtn.Visibility = film ? Visibility.Visible : Visibility.Hidden;          // hidden, not collapsed: the header buttons keep their place
            SoundLane.Visibility = film && proj.Sounds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveBtn.IsEnabled = (film || pic) && !saving;
            SaveAsBtn.IsEnabled = SaveBtn.IsEnabled;
            SaveBtn.Content = saving ? Lang.T("[ SAVING ]") : pendingReplace ? Lang.T("[ REPLACE ]") : Lang.T("[ SAVE ]");
            string doc = pic ? (picPath.Length > 0 ? IOPath.GetFileName(picPath) : Lang.T("pasted picture")) : film && proj.Clips.Count > 0 ? (proj.Clips.Count > 1 ? Lang.F("{0} + {1} more", proj.Clips[0].Name, proj.Clips.Count - 1) : proj.Clips[0].Name) : "";
            Title = "Cutter" + (doc.Length > 0 ? "  ·  " + doc + (dirty ? " *" : "") : "");
            StopBtn.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
            SaveBar.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
            UndoBtn.IsEnabled = undo.Count > 0 && !saving;
            RedoBtn.IsEnabled = redo.Count > 0 && !saving;
            FastBox.Visibility = film && proj.CanBeFast ? Visibility.Visible : Visibility.Collapsed;
            FastBox.IsChecked = proj.Fast && proj.CanBeFast;
            ShowBtn.Visibility = savedPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            OpenBtn.IsEnabled = !saving;
            if (film)
            {
                bool clip = Sel != null && selSound < 0 && selOver < 0;
                DeleteBtn.IsEnabled = (clip && proj.Clips.Count > 1) || selSound >= 0 || selOver >= 0;
                BarHint.Text = Lang.T("drag a clip to move it  ·  drag its start or end to cut it");        // the cut hint: here, once
                TimeText.Text = Clock(time) + " / " + Clock(proj.Length);
                PlayBtn.Content = playing ? Lang.T("pause") : Lang.T("play");
                int w, h;
                proj.Size(out w, out h);
                string zoomText = zoom.ToString("0.#", CultureInfo.InvariantCulture).Replace(".", Lang.Dec);
                TimelineLegend.Text = (proj.Sounds.Count == 0 ? Lang.N(proj.Clips.Count, "timeline  ·  {0} clip", "timeline  ·  {0} clips")
                                      : Lang.N(proj.Sounds.Count, "timeline  ·  {0} + {1} sound under", "timeline  ·  {0} + {1} sounds under",
                                               Lang.N(proj.Clips.Count, "{0} clip", "{0} clips"), proj.Sounds.Count))
                    + (zoom > 1.001 ? Lang.F("  ·  zoom x{0}  (ctrl+wheel, 0 = all of it)", zoomText) : MaxZoom > 1.05 ? Lang.T("  ·  ctrl+wheel = zoom") : "");
                StageLegend.Text = proj.SoundOnly ? Lang.T("sound") : Lang.F("preview  ·  the video will be {0} x {1}", w, h);
            }
            else if (pic)
            {
                int w, h;
                PictureSize(out w, out h);
                int at = siblings.FindIndex(f => string.Equals(f, picPath, StringComparison.OrdinalIgnoreCase));
                StageLegend.Text = Lang.F("preview  ·  the picture will be {0} x {1}", w, h) + (cropping ? Lang.T("  ·  drag the frame, or its edges") : at >= 0 && siblings.Count > 1 ? Lang.F("  ·  {0} of {1} in this folder (left / right)", at + 1, siblings.Count) : "");
            }
            else StageLegend.Text = Lang.T("preview");
            StateTag.Text = saving ? Lang.T("[ saving ]") : film ? (proj.SoundOnly ? Lang.T("[ sound ]") : Lang.T("[ video ]")) : pic ? Lang.T("[ picture ]") : Lang.T("[ idle ]");
            StateTag.Foreground = saving ? Ink.Accent : Ink.Dim;
        }

        // the size a picture gets: what was asked for, else what is left after turning and cropping
        internal void PictureSize(out int w, out int h)
        {
            w = picW; h = picH;
            if ((w > 0 && h > 0) || picFull == null) return;
            double sw = picFull.PixelWidth, sh = picFull.PixelHeight;
            if (picEdit.Turns % 2 != 0) { double t = sw; sw = sh; sh = t; }
            w = Math.Max(1, (int)Math.Round(sw * picEdit.CropW));
            h = Math.Max(1, (int)Math.Round(sh * picEdit.CropH));
        }

        // The picture is laid out 720 units high whatever the size of the window, and the layout itself (a Viewbox) brings
        // it to the size of the stage: nothing has to be worked out again when the window changes.
        void FitViewport(double aspect)
        {
            if (aspect <= 0) aspect = 16.0 / 9;
            Viewport.Height = 720;
            Viewport.Width = Math.Max(2, Math.Round(720 * aspect));
            Viewport.Visibility = Visibility.Visible;
            CropLayer.Width = OverLayer.Width = OverView.Width = Viewport.Width;
            CropLayer.Height = OverLayer.Height = OverView.Height = Viewport.Height;
        }

        // how many of those units one pixel of the screen is: frames and handles keep their size on screen
        double Unit
        {
            get
            {
                double sw = Stage.ActualWidth > 20 ? Stage.ActualWidth : 960, sh = Stage.ActualHeight > 20 ? Stage.ActualHeight : 420;
                double shown = Math.Min(sh, sw * Viewport.Height / Math.Max(1, Viewport.Width));
                return shown > 1 ? Viewport.Height / shown : 1;
            }
        }

        void OnStageSized(object sender, SizeChangedEventArgs e)
        {
            if (mode == "film") ShowFilm();
            else if (mode == "picture") ShowPicture();
        }

        // ------------------------------------------------------------------------------------------------ the picture editor

        void ShowPicture()
        {
            if (picSmall == null) return;
            BitmapSource b = Imaging.Apply(picSmall, picEdit, 0, 0, cropping);
            FitViewport(b.PixelWidth / (double)b.PixelHeight);
            Player.Visibility = Visibility.Collapsed;
            Still.Visibility = Visibility.Collapsed;
            SoundSign.Visibility = Visibility.Collapsed;
            Exact.Source = b;
            Exact.Visibility = Visibility.Visible;
            OverView.Children.Clear();
            OverLayer.Visibility = Visibility.Collapsed;
            DrawCrop();
        }

        // ------------------------------------------------------------------------------------------------ the film preview

        // The clip the crop tool works on, or null.
        Clip CropTarget { get { return mode == "picture" ? picEdit : cropping && Sel != null && Sel.Kind != ClipKind.Sound ? Sel : null; } }

        void ShowFilm()
        {
            if (mode != "film" || proj.Clips.Count == 0) return;
            Buttons();
            DrawHead();
            if (proj.SoundOnly)
            {
                double stageW = Stage.ActualWidth > 20 ? Stage.ActualWidth : 960, stageH = Stage.ActualHeight > 20 ? Stage.ActualHeight : 420;
                FitViewport(stageW / Math.Max(60, Math.Min(stageH, 340)));
                Player.Visibility = Visibility.Collapsed; Still.Visibility = Visibility.Collapsed;
                OverView.Children.Clear();
                OverLayer.Visibility = Visibility.Collapsed;
                ShowWave();
                if (!testing && !playing) LoadClip(false);
                return;
            }
            SoundSign.Visibility = Visibility.Collapsed;
            Clip crop = CropTarget;
            int w, h;
            proj.Size(out w, out h);
            double aspect = w > 0 && h > 0 ? w / (double)h : 16.0 / 9;
            if (crop != null)
            {
                // the crop tool shows the WHOLE picture of the clip, turned, with the frame drawn over it
                double sw = crop.Info.Width, sh = crop.Info.Height;
                aspect = crop.Turns % 2 != 0 ? sh / sw : sw / sh;
            }
            FitViewport(aspect);
            DrawCrop();
            PlaceLoaded();
            ShowOvers();
            if (testing) return;
            if (!playing)
            {
                LoadClip(false);
                Exact.Visibility = Visibility.Collapsed;
                OverView.Visibility = Visibility.Visible;
                exactTicket++;
                exactTimer.Stop();
                exactTimer.Start();
            }
        }

        // A sound project has no picture: the stage shows the shape of the clip under the marker, and where in it we are.
        void ShowWave()
        {
            double into;
            int i = proj.ClipAt(Math.Min(time, Math.Max(0, proj.Length - 0.001)), out into);
            Clip c = i >= 0 ? proj.Clips[i] : null;
            BitmapSource wave = c == null ? null : BigWave(c);
            CropLayer.Children.Clear();
            if (wave == null || c.Info == null || c.Info.Duration <= 0)
            {
                Exact.Visibility = Visibility.Collapsed;
                CropLayer.Visibility = Visibility.Collapsed;
                SoundSign.Text = Lang.F("sound  ·  {0}", Clock(proj.Length));
                SoundSign.FontSize = 16 * Unit;
                SoundSign.Visibility = Visibility.Visible;
                return;
            }
            SoundSign.Visibility = Visibility.Collapsed;
            double dur = c.Info.Duration;
            int x0 = (int)Math.Max(0, Math.Min(wave.PixelWidth - 1, Math.Floor(c.In / dur * wave.PixelWidth)));
            int w = (int)Math.Max(1, Math.Min(wave.PixelWidth - x0, Math.Ceiling((c.Out - c.In) / dur * wave.PixelWidth)));
            Exact.Source = new CroppedBitmap(wave, new Int32Rect(x0, 0, w, wave.PixelHeight));
            Exact.Visibility = Visibility.Visible;
            double hx = c.Length > 0 ? Math.Max(0, Math.Min(1, into / c.Length)) * Viewport.Width : 0;
            CropLayer.Children.Add(new Line { X1 = hx, X2 = hx, Y1 = 0, Y2 = Viewport.Height, Stroke = Ink.Bright, StrokeThickness = 1.5 * Unit, IsHitTestVisible = false });
            CropLayer.Children.Add(new TextBlock { Text = c.Name + "  ·  " + Clock(into) + " / " + Clock(c.Length), Foreground = Ink.Text, Background = Ink.Shade, FontSize = 13 * Unit, Padding = new Thickness(6 * Unit, 1, 6 * Unit, 2), IsHitTestVisible = false });
            CropLayer.Cursor = null;
            CropLayer.Visibility = Visibility.Visible;
        }

        BitmapSource BigWave(Clip c)
        {
            string key = "W|" + c.Path;
            BitmapSource b;
            if (thumbs.TryGetValue(key, out b)) return b;
            if (testing || !thumbBusy.Add(key)) return null;
            Directory.CreateDirectory(tempDir);
            string png = IOPath.Combine(tempDir, "wave-" + thumbBusy.Count + ".png"), path = c.Path;
            Task.Run(() =>
            {
                try
                {
                    if (!Media.Wave(path, 1600, 360, "#4DD8FF", png)) return null;
                    BitmapSource r = LoadNow(png);
                    try { File.Delete(png); } catch { }
                    return r;
                }
                catch { return null; }
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => { thumbs[key] = t.Result; if (t.Result != null && mode == "film" && proj.SoundOnly && !playing) ShowFilm(); })));
            return null;
        }

        // the part of a sound's shape that a clip uses (a clip can be a piece of its file)
        static Rect WavePart(Clip c)
        {
            double dur = c.Info != null ? c.Info.Duration : 0;
            return dur > 0 ? new Rect(Math.Max(0, Math.Min(1, c.In / dur)), 0, Math.Max(0.0001, Math.Min(1, (c.Out - c.In) / dur)), 1) : new Rect(0, 0, 1, 1);
        }

        // what the player (or the still picture) shows is put in place again
        void PlaceLoaded()
        {
            if (loaded < 0 || loaded >= proj.Clips.Count) return;
            Clip c = proj.Clips[loaded];
            bool whole = CropTarget != null;
            if (c.Kind == ClipKind.Picture)
            {
                var b = Still.Source as BitmapSource;
                if (b != null) Place(Still, c, b.PixelWidth, b.PixelHeight, whole);
            }
            else if (c.Kind == ClipKind.Video && c.Info != null) Place(Player, c, c.Info.Width, c.Info.Height, whole);
        }

        static readonly FontFamily WordsFont = new FontFamily("Segoe UI");

        // one thing on top as it is drawn live in the picture, and its size there
        FrameworkElement OverElement(Over v, out double w, out double h)
        {
            double vw = Viewport.Width, vh = Viewport.Height;
            if (!v.IsText)
            {
                BitmapSource b = PictureOf(v.Path);
                double iw = b != null ? b.PixelWidth : v.Info != null ? v.Info.Width : 16, ih = b != null ? b.PixelHeight : v.Info != null ? v.Info.Height : 9;
                w = Math.Max(2, v.Size * vw);
                h = iw > 0 ? w * ih / iw : w;
                return new Image { Source = b, Width = w, Height = h, Stretch = Stretch.Fill };
            }
            double size = Math.Max(4, v.Size * vh);
            Brush ink = v.Colour == "black" ? Brushes.Black : v.Colour == "yellow" ? Ink.Make("#FFE14D") : v.Colour == "red" ? Ink.Make("#FF4D4D") : v.Colour == "cyan" ? Ink.Accent : Brushes.White;
            var words = new TextBlock { Text = v.Text, FontFamily = WordsFont, FontWeight = FontWeights.Bold, FontSize = size, Foreground = ink, TextAlignment = TextAlignment.Left,
                                        Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = size * 0.14, Color = v.Colour == "black" ? Colors.White : Colors.Black, Opacity = 1 } };
            FrameworkElement el = words;
            if (v.Box) el = new Border { Background = Ink.Make("#8C000000"), Padding = new Thickness(size * 0.35), Child = words };
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            w = el.DesiredSize.Width;
            h = el.DesiredSize.Height;
            return el;
        }

        // What lies on top of the film, as it looks at the marker. It is drawn live while the film plays or a thing is
        // being moved; when the film stands still, the exact picture made by the engine shows it. And the frame around
        // the selected one (two frames when it travels: where it starts, where it ends).
        void ShowOvers()
        {
            OverView.Children.Clear();
            OverLayer.Children.Clear();
            bool film = mode == "film" && !proj.SoundOnly && CropTarget == null;
            OverLayer.Visibility = film && selOver >= 0 && selOver < proj.Overs.Count ? Visibility.Visible : Visibility.Collapsed;
            if (!film) return;
            double vw = Viewport.Width, vh = Viewport.Height, u = Unit;
            for (int i = 0; i < proj.Overs.Count; i++)
            {
                Over v = proj.Overs[i];
                double seen = v.Seen(time);
                if (!v.Shows || seen <= 0) continue;
                double x, y, w, h;
                v.Place(time, out x, out y);
                FrameworkElement el = OverElement(v, out w, out h);
                el.Opacity = seen;
                Canvas.SetLeft(el, x * vw - w / 2);
                Canvas.SetTop(el, y * vh - h / 2);
                OverView.Children.Add(el);
            }
            if (OverLayer.Visibility != Visibility.Visible) return;
            Over s = proj.Overs[selOver];
            double bw, bh;
            OverElement(s, out bw, out bh);
            Action<double, double, bool> box = (cx, cy, second) =>
            {
                var r = new Rectangle { Width = bw + 8 * u, Height = bh + 8 * u, Stroke = second ? Ink.Amber : Ink.Accent, StrokeThickness = 1.5 * u, IsHitTestVisible = false };
                if (second) r.StrokeDashArray = new DoubleCollection { 4, 3 };
                Canvas.SetLeft(r, cx * vw - bw / 2 - 4 * u);
                Canvas.SetTop(r, cy * vh - bh / 2 - 4 * u);
                OverLayer.Children.Add(r);
                if (second || s.Moves)
                {
                    var label = new TextBlock { Text = second ? Lang.T("ends here") : Lang.T("starts here"), Foreground = second ? Ink.Amber : Ink.Accent, FontSize = 12 * u, IsHitTestVisible = false };
                    Canvas.SetLeft(label, cx * vw - bw / 2 - 4 * u);
                    Canvas.SetTop(label, second ? cy * vh + bh / 2 + 6 * u : cy * vh - bh / 2 - 22 * u);
                    OverLayer.Children.Add(label);
                }
                if (second) return;
                var k = new Rectangle { Width = 11 * u, Height = 11 * u, Fill = Ink.Accent, IsHitTestVisible = false };
                Canvas.SetLeft(k, cx * vw + bw / 2 + 4 * u - 5.5 * u);
                Canvas.SetTop(k, cy * vh + bh / 2 + 4 * u - 5.5 * u);
                OverLayer.Children.Add(k);
            };
            if (s.Moves)
            {
                OverLayer.Children.Add(new Line { X1 = s.X * vw, Y1 = s.Y * vh, X2 = s.X2 * vw, Y2 = s.Y2 * vh, Stroke = Ink.Amber, StrokeThickness = 1 * u, StrokeDashArray = new DoubleCollection { 2, 4 }, IsHitTestVisible = false });
                box(s.X2, s.Y2, true);
            }
            box(s.X, s.Y, false);
        }

        void OnOverBoxDown(object sender, MouseButtonEventArgs e)
        {
            if (selOver < 0 || selOver >= proj.Overs.Count || saving) return;
            Over s = proj.Overs[selOver];
            Point p = e.GetPosition(OverLayer);
            double vw = Viewport.Width, vh = Viewport.Height, u = Unit, bw, bh;
            OverElement(s, out bw, out bh);
            Func<double, double, bool> inside = (cx, cy) => Math.Abs(p.X - cx * vw) <= bw / 2 + 6 * u && Math.Abs(p.Y - cy * vh) <= bh / 2 + 6 * u;
            bool corner = Math.Abs(p.X - (s.X * vw + bw / 2 + 4 * u)) <= 10 * u && Math.Abs(p.Y - (s.Y * vh + bh / 2 + 4 * u)) <= 10 * u;
            string how = corner ? "size" : inside(s.X, s.Y) ? "first" : s.Moves && inside(s.X2, s.Y2) ? "second" : "";
            if (how == "")
            {
                // a click beside it lets go of it
                selOver = -1;
                Changed();
                return;
            }
            StopPlaying();
            undo.Add(Take());
            redo.Clear();
            overDrag = how;
            overFrom = p;
            overMoved = false;
            ox0 = how == "second" ? s.X2 : s.X;
            oy0 = how == "second" ? s.Y2 : s.Y;
            os0 = s.Size;
            exactTimer.Stop();
            exactTicket++;
            Exact.Visibility = Visibility.Collapsed;
            OverView.Visibility = Visibility.Visible;
            OverLayer.CaptureMouse();
            e.Handled = true;
        }

        void OnOverBoxMove(object sender, MouseEventArgs e)
        {
            if (overDrag == "" || selOver < 0 || selOver >= proj.Overs.Count) return;
            Point p = e.GetPosition(OverLayer);
            DragOverBox(overDrag, p.X - overFrom.X, p.Y - overFrom.Y, overFrom);
            overMoved = true;
            ShowOvers();
        }

        // the selected thing on top after a drag of (dx, dy) units that began at 'from'
        internal void DragOverBox(string how, double dx, double dy, Point from)
        {
            Over s = proj.Overs[selOver];
            double vw = Viewport.Width, vh = Viewport.Height, u = Unit;
            if (how == "size")
            {
                double cx = s.X * vw, cy = s.Y * vh;
                double d0 = Math.Sqrt((from.X - cx) * (from.X - cx) + (from.Y - cy) * (from.Y - cy)), d1 = Math.Sqrt((from.X + dx - cx) * (from.X + dx - cx) + (from.Y + dy - cy) * (from.Y + dy - cy));
                if (d0 > 1) s.Size = Math.Max(s.IsText ? 0.02 : 0.03, Math.Min(s.IsText ? 0.6 : 3, os0 * d1 / d0));
                return;
            }
            double nx = Math.Max(0, Math.Min(1, ox0 + dx / vw)), ny = Math.Max(0, Math.Min(1, oy0 + dy / vh));
            if (Math.Abs(nx - 0.5) * vw < 7 * u) nx = 0.5;         // the middle of the picture holds on to it a little
            if (Math.Abs(ny - 0.5) * vh < 7 * u) ny = 0.5;
            if (how == "second") { s.X2 = nx; s.Y2 = ny; }
            else
            {
                s.X = nx; s.Y = ny;
                if (!s.Moves) { s.X2 = nx; s.Y2 = ny; }
            }
        }

        void OnOverBoxUp(object sender, MouseButtonEventArgs e)
        {
            if (overDrag == "") return;
            overDrag = "";
            OverLayer.ReleaseMouseCapture();
            if (!overMoved && undo.Count > 0) undo.RemoveAt(undo.Count - 1);
            if (overMoved) { dirty = true; warned = false; pendingReplace = false; }
            Changed();
        }

        // where an element showing the whole source must sit so that the viewport shows what the film will show
        void Place(FrameworkElement el, Clip c, double sw, double sh, bool whole)
        {
            double vw = Viewport.Width, vh = Viewport.Height;
            if (sw <= 0 || sh <= 0) { sw = 16; sh = 9; }
            double tw = c.Turns % 2 != 0 ? sh : sw, th = c.Turns % 2 != 0 ? sw : sh;
            double cw = whole ? tw : tw * c.CropW, ch = whole ? th : th * c.CropH;
            double s = proj.Fill && !whole ? Math.Max(vw / cw, vh / ch) : Math.Min(vw / cw, vh / ch);
            double ox = whole ? 0 : (c.CropX + c.CropW / 2 - 0.5) * tw, oy = whole ? 0 : (c.CropY + c.CropH / 2 - 0.5) * th;
            el.Width = sw;
            el.Height = sh;
            Canvas.SetLeft(el, (vw - sw) / 2);
            Canvas.SetTop(el, (vh - sh) / 2);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            var g = new TransformGroup();
            g.Children.Add(new ScaleTransform(c.Mirror ? -1 : 1, 1));
            g.Children.Add(new RotateTransform(90 * c.Turns));
            g.Children.Add(new ScaleTransform(s, s));
            g.Children.Add(new TranslateTransform(-ox * s, -oy * s));
            el.RenderTransform = g;
        }

        // the file the player can show for a clip: the original, or its preview copy; null while that copy is being made
        string PlayPath(Clip c)
        {
            if (Media.PlaysDirect(c.Info) && !needsProxy.Contains(c.Path)) return c.Path;
            string p;
            if (proxies.TryGetValue(c.Path, out p)) return p.Length > 1 ? p : null;
            proxies[c.Path] = "";
            string source = c.Path;
            MediaInfo info = c.Info;
            Directory.CreateDirectory(tempDir);
            string file = IOPath.Combine(tempDir, "preview-" + proxies.Count + (info.Kind == Kind.Audio ? ".m4a" : ".mp4"));
            StageNote.Text = Lang.F("making a preview copy of {0} (the saved video uses the original)", c.Name);
            StageNote.Visibility = Visibility.Visible;
            string who = card;
            Task.Run(() => Media.Proxy(source, info, file, who, pr => { lock (helpers) helpers.Add(pr); }, f => Dispatcher.BeginInvoke(new Action(() => StageNote.Text = Lang.F("making a preview copy of {0}: {1}", IOPath.GetFileName(source), Lang.Pct((f * 100).ToString("0", CultureInfo.InvariantCulture)))))))
                .ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
                {
                    proxies[source] = t.Status == TaskStatus.RanToCompletion && t.Result ? file : "!";
                    StageNote.Visibility = Visibility.Collapsed;
                    if (proxies[source] == "!") Say(2, Lang.F("no preview for {0} (saving still works)", IOPath.GetFileName(source)));
                    loaded = -1;
                    if (mode == "film") ShowFilm();
                    // a play press that came while this copy was being made starts now
                    if (playWhenReady && mode == "film" && !playing && !saving && proxies[source] != "!") { playWhenReady = false; TogglePlay(); }
                })));
            return null;
        }

        BitmapSource PictureOf(string path)
        {
            BitmapSource b;
            if (thumbs.TryGetValue("full|" + path, out b)) return b;
            try { b = Imaging.Shrink(Imaging.Load(path), 1280); } catch { b = null; }
            thumbs["full|" + path] = b;
            return b;
        }

        // puts the clip under the marker in the player (or its picture on the stage), at the right moment
        bool LoadClip(bool play)
        {
            double into;
            int i = proj.ClipAt(time, out into);
            if (i < 0)
            {
                // nothing there: the film is black, and silent
                if (proj.Clips.Count == 0) return false;
                try { Player.Pause(); } catch { }
                Player.Visibility = Visibility.Collapsed;
                Still.Visibility = Visibility.Collapsed;
                loaded = -1;
                inGap = true;
                return true;
            }
            inGap = false;
            Clip c = proj.Clips[i];
            bool whole = CropTarget != null;
            if (c.Kind == ClipKind.Picture)
            {
                BitmapSource b = PictureOf(c.Path);
                Player.Pause();
                Player.Visibility = Visibility.Collapsed;
                Still.Source = b;
                Still.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
                if (b != null) Place(Still, c, b.PixelWidth, b.PixelHeight, whole);
                loaded = i;
                loadedPath = "";
                return true;
            }
            string path = PlayPath(c);
            if (path == null) return false;
            Still.Visibility = Visibility.Collapsed;
            Player.Visibility = c.Kind == ClipKind.Sound ? Visibility.Collapsed : Visibility.Visible;
            if (c.Kind != ClipKind.Sound) Place(Player, c, c.Info.Width, c.Info.Height, whole);
            if (loadedPath != path)
            {
                loadingMedia = true;
                loadingSince = DateTime.Now;
                // "scrubbing" (a picture shown while paused) makes Windows' player wait about 8 s for a picture a sound
                // file never has before it says the file is open: off for sounds (found by the real-use test)
                Player.ScrubbingEnabled = c.Kind != ClipKind.Sound;
                Player.Source = new Uri(path);
                loadedPath = path;
            }
            loaded = i;
            Player.SpeedRatio = c.Speed;
            Player.IsMuted = quiet;
            Player.Volume = c.Mute ? 0 : Math.Min(1, 0.5 * c.Volume / 100.0);
            double goTo = Math.Max(c.In, Math.Min(c.Out - 0.02, c.In + into * c.Speed));
            if (loadingMedia)
            {
                // The file is still being opened. Windows' player must not be told where to go before it is open (it
                // forgets the place, and now and then gives up on the file): the place is kept and given once it is open.
                pendingPos = goTo;
                pendingPlay = play;
                try { Player.Pause(); } catch { }           // this is what makes the player open the file
                return true;
            }
            Player.Position = TimeSpan.FromSeconds(goTo);
            if (play) Player.Play(); else Player.Pause();
            return true;
        }

        internal int openedCount;
        void OnMediaOpened(object sender, RoutedEventArgs e)
        {
            openedCount++;
            stumbles.Remove(loadedPath);            // it opened: earlier stumbles of this file no longer count
            if (pendingPos >= 0)
            {
                double want = pendingPos;
                try
                {
                    Player.Position = TimeSpan.FromSeconds(want);
                    if (pendingPlay && playing) Player.Play(); else Player.Pause();
                }
                catch { }
                pendingPos = -1;
                // Windows' player now and then forgets a place given right after it opened a file again (seen after a save:
                // the film played from 0:00 with the marker at 0:01.9): looked at once more a moment later
                var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                string openedPath = loadedPath;
                again.Tick += (s2, e2) =>
                {
                    again.Stop();
                    try { if (loadedPath == openedPath && !loadingMedia && want > 0.3 && Player.Position.TotalSeconds < want - 0.3) Player.Position = TimeSpan.FromSeconds(want); } catch { }
                };
                again.Start();
            }
            loadingMedia = false;
            // a video filmed with the phone held upright: when Windows' player shows it lying on its side, a preview copy shows it right
            Clip c = loaded >= 0 && loaded < proj.Clips.Count ? proj.Clips[loaded] : null;
            if (c == null || c.Kind != ClipKind.Video || c.Path != loadedPath || needsProxy.Contains(c.Path)) return;
            int nw = Player.NaturalVideoWidth, nh = Player.NaturalVideoHeight;
            if (nw <= 0 || nh <= 0 || c.Info.Width == c.Info.Height || (nw > nh) == (c.Info.Width > c.Info.Height)) return;
            bool was = playing;
            StopPlaying();
            needsProxy.Add(c.Path);
            loadedPath = "";
            loaded = -1;
            ShowFilm();
            if (was) Buttons();
        }

        readonly Dictionary<string, int> stumbles = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal string lastStumble = "";

        void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            loadingMedia = false;
            try { lastStumble = e != null && e.ErrorException != null ? e.ErrorException.Message : ""; } catch { }
            Clip c = loaded >= 0 && loaded < proj.Clips.Count ? proj.Clips[loaded] : null;
            string failed = loadedPath;
            int times;
            stumbles.TryGetValue(failed, out times);
            stumbles[failed] = times + 1;
            if (c != null && failed.Length > 0 && times < 2 && mode == "film")
            {
                // Now and then Windows' player stumbles when it is handed another file, though it can play it: the file
                // is handed over once more (twice at most), and the film goes on from where it was.
                bool go = playing;
                loadedPath = "";
                try { Player.Close(); Player.Source = null; } catch { }
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (mode == "film" && !saving && loadedPath.Length == 0) LoadClip(go && playing); }));
                return;
            }
            // it really cannot show this one: a preview copy will do (a play press is kept: it plays once the copy is ready)
            pendingPos = -1;
            if (playing || pendingPlay) playWhenReady = true;
            StopPlaying();
            loadedPath = "";
            if (c == null || needsProxy.Contains(c.Path)) { Buttons(); return; }
            needsProxy.Add(c.Path);
            loaded = -1;
            ShowFilm();
        }

        void OnPlay(object sender, RoutedEventArgs e) { TogglePlay(); }

        internal void TogglePlay()
        {
            if (mode != "film" || saving) return;
            if (playing) { playWhenReady = false; StopPlaying(); ShowFilm(); return; }
            if (playWhenReady) { playWhenReady = false; Say(0, Lang.T("it will not start by itself now")); return; }        // a second press while waiting = no
            if (testing) return;
            if (time >= proj.Length - 0.05) time = 0;
            if (cropping) { cropping = false; BuildTools(); }
            ShowFilm();
            Exact.Visibility = Visibility.Collapsed;
            exactTimer.Stop();
            if (!LoadClip(true)) { playWhenReady = true; Say(0, Lang.T("the preview copy is being made: it plays as soon as it is ready")); return; }      // the press is remembered, never dropped
            playWhenReady = false;
            playing = true;
            lastTick = DateTime.Now;
            playTimer.Start();
            Buttons();
        }

        void StopPlaying()
        {
            if (!playing) return;
            playing = false;
            playTimer.Stop();
            try { Player.Pause(); Music.Pause(); } catch { }
            musicOf = null;
        }

        void PlayTick(object sender, EventArgs e)
        {
            if (!playing || mode != "film") { StopPlaying(); return; }
            DateTime now = DateTime.Now;
            double passed = (now - lastTick).TotalSeconds;
            lastTick = now;
            if (inGap)
            {
                // nothing there: black, and the clock runs on until the next clip
                time += passed;
                double gi;
                if (time >= proj.Length - 0.01) { time = proj.Length; StopPlaying(); ShowFilm(); return; }
                if (proj.ClipAt(time, out gi) >= 0 && !LoadClip(true)) { StopPlaying(); Say(2, Lang.T("the preview copy of the next clip is not ready yet")); }
            }
            else
            {
                if (loaded < 0 || loaded >= proj.Clips.Count)
                {
                    // the clip was let go of while playing (a file handed over again, the film changed): take it up again
                    // rather than stopping by itself
                    if (proj.ClipAt(time, out double _) >= 0 && LoadClip(true)) return;
                    StopPlaying(); Buttons(); return;
                }
                Clip c = proj.Clips[loaded];
                double start = proj.StartOf(loaded), into;
                if (c.Kind == ClipKind.Picture) into = time - start + passed;
                else if (loadingMedia)
                {
                    // Windows' player has not opened the file yet. If that takes too long while playing, the clock runs
                    // on by itself, so the marker still moves and split still works (the player is left alone)
                    double waited = (DateTime.Now - loadingSince).TotalSeconds;
                    into = waited > 3 ? time - start + passed : time - start;
                    if (waited > 3 && !saidStuck) { saidStuck = true; Say(2, Lang.T("Windows' player does not start this file: the time runs on without it (saving is not affected)")); }
                }
                else into = (Player.Position.TotalSeconds - c.In) / c.Speed;
                if (into >= c.Length - 0.02)
                {
                    if (loaded + 1 >= proj.Clips.Count)
                    {
                        time = proj.Length;
                        StopPlaying();
                        ShowFilm();
                        return;
                    }
                    time = start + c.Length + 0.001;
                    if (!LoadClip(true)) { StopPlaying(); Say(2, Lang.T("the preview copy of the next clip is not ready yet")); }
                }
                else time = start + Math.Max(0, into);
            }
            ShowOvers();

            // a sound lying under the film at this moment
            Sound under = proj.Sounds.FirstOrDefault(s => time >= s.At && time < s.At + s.Length);
            if (under == null) { if (musicOf != null) { Music.Pause(); musicOf = null; } }
            else if (!ReferenceEquals(musicOf, under))
            {
                musicOf = under;
                try
                {
                    Music.IsMuted = quiet;
                    Music.Volume = Math.Min(1, 0.5 * under.Volume / 100.0);
                    if (musicPath != under.Path)
                    {
                        // another file: the player is told where to start once it has opened it (see the Music.MediaOpened handler)
                        musicPath = under.Path;
                        Music.Source = new Uri(under.Path);
                    }
                    else Music.Position = TimeSpan.FromSeconds(Math.Max(0, under.In + (time - under.At)));
                    Music.Play();
                }
                catch { }
            }
            TimeText.Text = Clock(time) + " / " + Clock(proj.Length);
            if (proj.SoundOnly) ShowWave();
            if (EnsureHead()) DrawTimeline(); else DrawHead();
        }

        // When nothing moves, the stage shows ONE exact picture of the film (crop, frame, looks and all), made by the
        // same engine that saves it.
        void ExactTick(object sender, EventArgs e)
        {
            exactTimer.Stop();
            if (testing || playing || mode != "film" || proj.SoundOnly || proj.Clips.Count == 0) return;
            int ticket = exactTicket;
            Project p = proj.Clone();
            double at = time;
            Clip crop = CropTarget;
            if (crop != null)
            {
                // the whole picture of the selected clip, turned, at the moment of the marker when it is inside that clip
                double start = proj.StartOf(sel), into = Math.Max(0, Math.Min(crop.Length - 0.05, time - start));
                Clip whole = crop.Clone();
                whole.CropX = whole.CropY = 0; whole.CropW = whole.CropH = 1;
                p = new Project { Clips = { whole } };
                at = into;
            }
            at = Math.Min(at, Math.Max(0, p.Length - 0.04));
            Directory.CreateDirectory(tempDir);
            string png = IOPath.Combine(tempDir, "frame-" + ticket + ".png");
            Task.Run(() =>
            {
                try
                {
                    var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                    args.AddRange(Render.FrameArgs(p, at, png, 720));
                    Ffmpeg.Result r = Ffmpeg.Capture(args, 30000);
                    if (r.ExitCode != 0 || !File.Exists(png)) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(png);
                    bi.EndInit();
                    bi.Freeze();
                    try { File.Delete(png); } catch { }
                    return (BitmapSource)bi;
                }
                catch { return null; }
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ticket != exactTicket || playing || t.Result == null || mode != "film" || overDrag != "") return;
                Exact.Source = t.Result;
                Exact.Visibility = Visibility.Visible;
                OverView.Visibility = Visibility.Collapsed;         // the exact picture has what lies on top in it
            })));
        }

        // ------------------------------------------------------------------------------------------------ the timeline

        double TrackWidth { get { return Track.ActualWidth > 20 ? Track.ActualWidth : 1000; } }
        double FitPps { get { return proj.Length > 0 ? (TrackWidth - 2) / proj.Length : 0; } }
        internal double Pps { get { return drag == "L" || drag == "R" || drag == "move" ? dragPps : FitPps * zoom; } }

        // the timeline can be made longer until a second is this wide; it is never shorter than "all of it fits"
        const double WidestSecond = 240;
        internal double MaxZoom { get { double fit = FitPps; return fit <= 0 ? 1 : Math.Max(1, WidestSecond / fit); } }

        void ClampView()
        {
            zoom = Math.Max(1, Math.Min(MaxZoom, zoom));
            double total = proj.Length * FitPps * zoom;
            scroll = Math.Max(0, Math.Min(Math.Max(0, total - (TrackWidth - 2)), scroll));
        }

        // makes the timeline longer or shorter (never higher), keeping what is under the pointer where it is
        internal void ZoomBy(double factor, double atX)
        {
            if (mode != "film" || drag != "" || Pps <= 0) return;
            double t = (atX + scroll) / Pps;
            zoom *= factor;
            if (zoom < 1.03) zoom = 1;
            zoom = Math.Max(1, Math.Min(MaxZoom, zoom));
            scroll = t * Pps - atX;
            ClampView();
            DrawTimeline();
            Buttons();
        }

        // ctrl+wheel: longer / shorter. the wheel alone: along a timeline that is longer than the window.
        void OnTimelineWheel(object sender, MouseWheelEventArgs e)
        {
            if (mode != "film" || drag != "") return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) ZoomBy(e.Delta > 0 ? 1.3 : 1 / 1.3, e.GetPosition(Track).X);
            else if (zoom > 1.001)
            {
                scroll -= e.Delta * 0.9;
                ClampView();
                DrawTimeline();
            }
            else return;
            e.Handled = true;
        }

        // keeps the marker in view on a timeline that is longer than the window; true = the view moved
        bool EnsureHead()
        {
            if (zoom <= 1.001 || drag != "") return false;
            double w = TrackWidth - 2, x = time * Pps, was = scroll;
            if (x < scroll) scroll = x - w * 0.1;
            else if (x > scroll + w) scroll = x - w * (playing ? 0.05 : 0.9);
            ClampView();
            return Math.Abs(scroll - was) > 0.5;
        }

        void BarTo(double x)
        {
            double w = TrackWidth - 2, total = proj.Length * Pps;
            scroll = x / w * total - w / 2;
            ClampView();
            DrawTimeline();
        }

        void OnZoomBarDown(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || drag != "" || zoom <= 1.001) return;      // all of it is in view: nothing to move
            drag = "bar";
            ZoomBar.CaptureMouse();
            BarTo(e.GetPosition(ZoomBar).X);
        }

        void OnZoomBarMove(object sender, MouseEventArgs e) { if (drag == "bar") BarTo(e.GetPosition(ZoomBar).X); }

        void OnZoomBarUp(object sender, MouseButtonEventArgs e)
        {
            if (drag != "bar") return;
            drag = "";
            ZoomBar.ReleaseMouseCapture();
        }

        // the mouse was taken away in the middle of a drag (alt+tab, a window of Windows): the drag ends there
        void OnZoomBarLost(object sender, MouseEventArgs e) { if (drag == "bar") drag = ""; }

        // while the START of a clip is dragged, the clip keeps its end where it was: this is the gap before it
        double DragGap { get { return drag == "L" && dragIndex < proj.Clips.Count ? (dragLen0 - proj.Clips[dragIndex].Length) * dragPps : 0; } }

        void OnTimelineSized(object sender, SizeChangedEventArgs e) { DrawTimeline(); }

        void WantThumb(Clip c)
        {
            if (testing || c.Kind == ClipKind.Picture && thumbs.ContainsKey("t|" + c.Path)) return;
            string key = c.Kind == ClipKind.Sound ? "w|" + c.Path : "t|" + c.Path + "|" + Math.Round(c.In, 1).ToString(CultureInfo.InvariantCulture);
            if (c.Kind == ClipKind.Picture) key = "t|" + c.Path;
            if (thumbs.ContainsKey(key) || !thumbBusy.Add(key)) return;
            Directory.CreateDirectory(tempDir);
            string png = IOPath.Combine(tempDir, "thumb-" + thumbBusy.Count + ".png");
            string path = c.Path;
            double at = c.In + 0.05;
            ClipKind kind = c.Kind;
            Task.Run(() =>
            {
                try
                {
                    bool ok = kind == ClipKind.Sound ? Media.Wave(path, 900, 56, "#4DD8FF", png) : Media.Thumb(path, kind == ClipKind.Picture ? 0 : at, 56, png);
                    if (!ok) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(png);
                    bi.EndInit();
                    bi.Freeze();
                    try { File.Delete(png); } catch { }
                    return (BitmapSource)bi;
                }
                catch { return null; }
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => { thumbs[key] = t.Result; if (t.Result != null && drag == "") DrawTimeline(); })));
        }

        BitmapSource ThumbOf(Clip c)
        {
            string key = c.Kind == ClipKind.Sound ? "w|" + c.Path : c.Kind == ClipKind.Picture ? "t|" + c.Path : "t|" + c.Path + "|" + Math.Round(c.In, 1).ToString(CultureInfo.InvariantCulture);
            BitmapSource b;
            if (thumbs.TryGetValue(key, out b)) return b;
            WantThumb(c);
            // meanwhile: any picture of the same file is better than nothing
            string any = thumbs.Keys.FirstOrDefault(k => k.StartsWith("t|" + c.Path, StringComparison.Ordinal) && thumbs[k] != null);
            return any == null ? null : thumbs[any];
        }

        const double OverRow = 22;
        static readonly Brush OverFill = Ink.Make("#2A2210");

        // which row of the lane above the film each thing on top lies in: the first row where it touches no other
        int[] OverRows(out int rows)
        {
            var row = new int[proj.Overs.Count];
            var ends = new List<double>();
            foreach (int i in Enumerable.Range(0, proj.Overs.Count).OrderBy(k => proj.Overs[k].At))
            {
                Over v = proj.Overs[i];
                int r = ends.FindIndex(end => end <= v.At + 0.0005);
                if (r < 0) { r = ends.Count; ends.Add(0); }
                ends[r] = v.At + v.Len;
                row[i] = r;
            }
            rows = ends.Count;
            return row;
        }

        // the thing on top under a point of its lane, or -1
        int OverAt(Point p)
        {
            int rows;
            int[] row = OverRows(out rows);
            double pps = Pps, t = pps > 0 ? (p.X + scroll) / pps : 0;
            int r = rows - 1 - (int)Math.Floor(p.Y / OverRow);
            for (int i = proj.Overs.Count - 1; i >= 0; i--)
                if (row[i] == r && t >= proj.Overs[i].At && t <= proj.Overs[i].At + Math.Max(proj.Overs[i].Len, 6 / Math.Max(0.0001, pps))) return i;
            return -1;
        }

        internal void DrawTimeline()
        {
            Track.Children.Clear();
            SoundLane.Children.Clear();
            OverLane.Children.Clear();
            ZoomBar.Children.Clear();
            Ruler.Children.Clear();
            if (mode != "film" || proj.Clips.Count == 0) { HeadLayer.Children.Clear(); ZoomBar.Visibility = Visibility.Collapsed; OverLane.Visibility = Visibility.Collapsed; return; }
            if (drag != "L" && drag != "R" && drag != "move") ClampView();
            double pps = Pps, height = 58, wide = TrackWidth, from = scroll - 40, to = scroll + wide + 40;
            for (int i = 0; i < proj.Clips.Count; i++)
            {
                Clip c = proj.Clips[i];
                double x = proj.StartOf(i) * pps + (drag == "L" && i >= dragIndex ? DragGap : 0);
                double w = Math.Max(4, c.Length * pps - 1);
                bool on = i == sel && selSound < 0 && selOver < 0;
                if (x + w < from || x > to) continue;
                // only the part that is in view is drawn: on a timeline made longer a clip can be very wide.
                // its name stays at the left of that part, so it can always be read
                double left = Math.Max(x, from), right = Math.Min(x + w, to);
                var inner = new Grid();
                BitmapSource th = ThumbOf(c);
                if (th != null)
                {
                    // a row of the same small picture, like a strip of film (a sound: its shape, stretched over the clip)
                    if (c.Kind == ClipKind.Sound) inner.Background = new ImageBrush(th) { Stretch = Stretch.Fill, Viewbox = WavePart(c), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(x - left, 0, w, height), Opacity = 0.85 };
                    else
                    {
                        double tile = height * th.PixelWidth / th.PixelHeight;
                        inner.Background = new ImageBrush(th) { TileMode = TileMode.Tile, Stretch = Stretch.UniformToFill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(-((left - x) % tile), 0, tile, height), Opacity = 0.8 };
                    }
                }
                string label = c.Name + "  " + Clock(c.Length) + (c.Speed != 1 ? "  " + c.Speed.ToString("0.##", CultureInfo.InvariantCulture).Replace(".", Lang.Dec) + "x" : "") + (c.Mute ? Lang.T("  (no sound)") : "");
                inner.Children.Add(new TextBlock { Text = label, Foreground = Ink.Bright, Background = Ink.Shade, Padding = new Thickness(4, 0, 4, 1), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis });
                var block = new Border { Width = right - left, Height = height, Background = Ink.Panel, BorderBrush = on ? Ink.Accent : Ink.Line, BorderThickness = new Thickness(on ? 2 : 1), ClipToBounds = true, Child = inner, ToolTip = c.Path };
                Canvas.SetLeft(block, left - scroll);
                Canvas.SetTop(block, 2);
                Track.Children.Add(block);
                if (on)
                {
                    // the two ends that can be dragged
                    foreach (double hx in new[] { x, x + w - 6 })
                    {
                        if (hx < from || hx > to) continue;
                        var handle = new Rectangle { Width = 6, Height = height, Fill = Ink.Accent, Cursor = Cursors.SizeWE, ToolTip = Lang.T("drag: where the clip starts / ends") };
                        Canvas.SetLeft(handle, hx - scroll);
                        Canvas.SetTop(handle, 2);
                        Track.Children.Add(handle);
                    }
                }
            }

            // what lies on top of the film: a lane above it, with as many rows as needed
            int rows;
            int[] row = OverRows(out rows);
            bool lane = rows > 0 && !proj.SoundOnly;
            OverLane.Height = lane ? rows * OverRow : 0;
            OverLane.Visibility = lane ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; lane && i < proj.Overs.Count; i++)
            {
                Over v = proj.Overs[i];
                bool on = i == selOver;
                double ox = v.At * pps, ow = Math.Max(6, v.Len * pps);
                if (ox + ow < from || ox > to) continue;
                double left = Math.Max(ox, from), right = Math.Min(ox + ow, to), top = (rows - 1 - row[i]) * OverRow + 1;
                var block = new Border { Width = right - left, Height = OverRow - 2, Background = OverFill, BorderBrush = on ? Ink.Amber : Ink.Line, BorderThickness = new Thickness(on ? 2 : 1), ClipToBounds = true,
                                         Child = new TextBlock { Text = (v.IsText ? "T  " : "") + v.Name + (v.Moves ? Lang.T("  (moves)") : ""), Foreground = Ink.Amber, FontSize = 11, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                                         ToolTip = v.IsText ? Lang.T("words on top of the video") : v.Path };
                Canvas.SetLeft(block, left - scroll);
                Canvas.SetTop(block, top);
                OverLane.Children.Add(block);
                if (on)
                {
                    foreach (double hx in new[] { ox, ox + ow - 5 })
                    {
                        if (hx < from || hx > to) continue;
                        var handle = new Rectangle { Width = 5, Height = OverRow - 2, Fill = Ink.Amber, Cursor = Cursors.SizeWE, ToolTip = Lang.T("drag: when it appears / goes") };
                        Canvas.SetLeft(handle, hx - scroll);
                        Canvas.SetTop(handle, top);
                        OverLane.Children.Add(handle);
                    }
                }
            }

            for (int i = 0; i < proj.Sounds.Count; i++)
            {
                Sound s = proj.Sounds[i];
                bool on = i == selSound;
                double sx = s.At * pps, sw = Math.Max(4, Math.Min(s.Length, Math.Max(0, proj.Length - s.At)) * pps);
                if (sx + sw < from || sx > to) continue;
                double left = Math.Max(sx, from), right = Math.Min(sx + sw, to);
                var block = new Border { Width = right - left, Height = 20, Background = Ink.Make("#0F2A30"), BorderBrush = on ? Ink.Teal : Ink.Line, BorderThickness = new Thickness(on ? 2 : 1), ClipToBounds = true,
                                         Child = new TextBlock { Text = s.Name + (s.Volume != 100 ? "  " + Lang.Pct(s.Volume.ToString(CultureInfo.InvariantCulture)) : ""), Foreground = Ink.Teal, FontSize = 11, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                                         ToolTip = s.Path };
                Canvas.SetLeft(block, left - scroll);
                Canvas.SetTop(block, 2);
                SoundLane.Children.Add(block);
                if (on)
                {
                    foreach (double hx in new[] { sx, sx + sw - 5 })
                    {
                        if (hx < from || hx > to) continue;
                        var handle = new Rectangle { Width = 5, Height = 20, Fill = Ink.Teal, Cursor = Cursors.SizeWE, ToolTip = Lang.T("drag: where the sound starts / ends") };
                        Canvas.SetLeft(handle, hx - scroll);
                        Canvas.SetTop(handle, 2);
                        SoundLane.Children.Add(handle);
                    }
                }
            }

            // the times along the top: as many as fit without touching
            double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 };
            double step = steps.FirstOrDefault(v => v * pps >= 76);
            if (step <= 0) step = 3600 * Math.Ceiling(76 / (3600 * pps));
            for (long n = (long)Math.Floor(Math.Max(0, scroll) / pps / step); n * step <= proj.Length + 0.0001 && n * step * pps <= scroll + wide; n++)
            {
                double tx = n * step * pps - scroll;
                if (tx < -1) continue;
                Ruler.Children.Add(new Line { X1 = tx, X2 = tx, Y1 = 9, Y2 = 16, Stroke = Ink.Faint, StrokeThickness = 1 });
                var mark = new TextBlock { Text = Tick(n * step, step), Foreground = Ink.Faint, FontSize = 10 };
                Canvas.SetLeft(mark, tx + 4);
                Canvas.SetTop(mark, 1);
                Ruler.Children.Add(mark);
            }

            // a timeline longer than the window: a small bar shows which part of it is in view
            double total = proj.Length * pps;
            bool longer = zoom > 1.001 && total > wide;
            // The bar is always there (his wish: it looked odd popping up at the first zoom). When all of the film
            // fits, it spans the whole width, paler: nothing to move yet.
            ZoomBar.Visibility = Visibility.Visible;
            ZoomBar.Cursor = longer ? Cursors.Hand : Cursors.Arrow;
            ZoomBar.ToolTip = longer ? null : Lang.T("all of the video is in view  ·  ctrl+wheel on the timeline makes it longer");
            {
                var part = new Rectangle { Width = longer ? Math.Max(14, wide * wide / total) : wide, Height = 6, Fill = Ink.Dim, Opacity = longer ? 1 : 0.4 };
                Canvas.SetLeft(part, longer ? Math.Min(wide - part.Width, scroll / total * wide) : 0);
                Canvas.SetTop(part, 1);
                ZoomBar.Children.Add(part);
            }
            DrawHead();
        }

        void DrawHead()
        {
            HeadLayer.Children.Clear();
            if (mode != "film") return;
            double over = OverLane.Visibility == Visibility.Visible ? OverLane.Height + 3 : 0;
            double x = time * Pps + DragGap - scroll, h = 16 + over + 62 + (proj.Sounds.Count > 0 ? 27 : 0);
            if (x < -6 || x > TrackWidth + 6) return;
            HeadLayer.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = Ink.Bright, StrokeThickness = 1.5 });
            var tip = new Polygon { Points = new PointCollection { new Point(x - 5, 0), new Point(x + 5, 0), new Point(x, 7) }, Fill = Ink.Bright };
            HeadLayer.Children.Add(tip);
        }

        static string Tick(double t, double step)
        {
            int whole = (int)Math.Floor(t + 0.0001), h = whole / 3600, m = whole / 60 % 60, sec = whole % 60;
            string text = h > 0 ? h + ":" + m.ToString("00") + ":" + sec.ToString("00") : m + ":" + sec.ToString("00");
            return step < 1 ? text + "." + ((int)Math.Round((t - whole) * 10)).ToString() : text;
        }

        // a click on the times: the marker goes there (and follows the pointer)
        void OnRulerDown(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "" || Pps <= 0) return;
            StopPlaying();
            drag = "seek";
            Track.CaptureMouse();
            time = Math.Max(0, Math.Min(proj.Length, (e.GetPosition(Track).X + scroll) / Pps));
            double into;
            int i = proj.ClipAt(time, out into);
            if (i >= 0) { sel = i; selSound = -1; selOver = -1; }
            Changed();
        }

        // the right button on a clip: what can be done with it, right there
        void OnTrackMenu(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "" || Pps <= 0) return;
            StopPlaying();
            double t = Math.Max(0, Math.Min(proj.Length - 0.001, (e.GetPosition(Track).X + scroll) / Pps)), into;
            int i = proj.ClipAt(t, out into);
            if (i < 0) return;
            sel = i;
            selSound = -1;
            selOver = -1;
            time = t;
            Changed();
            OpenMore("menu");
            e.Handled = true;
        }

        void OnLaneMenu(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "" || Pps <= 0) return;
            StopPlaying();
            double x = e.GetPosition(SoundLane).X + scroll, pps = Pps;
            int hit = -1;
            for (int i = proj.Sounds.Count - 1; i >= 0 && hit < 0; i--)
                if (x >= proj.Sounds[i].At * pps && x <= (proj.Sounds[i].At + proj.Sounds[i].Length) * pps) hit = i;
            if (hit < 0) return;
            selSound = hit;
            selOver = -1;
            Changed();
            OpenMore("under", SoundLane);
            e.Handled = true;
        }

        void OnTrackDown(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "") return;
            StopPlaying();
            double pps = Pps, x = e.GetPosition(Track).X + scroll;
            if (pps <= 0) return;
            selSound = -1;
            selOver = -1;
            // an end of the selected clip?
            if (Sel != null)
            {
                double a = proj.StartOf(sel) * pps, b = a + Math.Max(4, Sel.Length * pps - 1);
                if (Math.Abs(x - a) <= 7 || Math.Abs(x - b) <= 7)
                {
                    dragPps = pps;
                    dragLen0 = Sel.Length;
                    dragX = x;          // an end only moves once the pointer really moved (a click is not a cut)
                    drag = Math.Abs(x - a) <= Math.Abs(x - b) ? "L" : "R";
                    dragIndex = sel;
                    dragMoved = false;
                    undo.Add(Take());
                    redo.Clear();
                    Track.CaptureMouse();
                    return;
                }
            }
            double into;
            int i = proj.ClipAt(x / pps, out into);
            if (i >= 0 && x / pps > proj.StartOf(i) + proj.Clips[i].Length) i = -1;          // after the last clip: nothing is there
            time = Math.Max(0, Math.Min(proj.Length, x / pps));
            if (i >= 0)
            {
                // on a clip: it is selected, and from here it can be dragged somewhere else
                sel = i;
                drag = "pick";
                dragIndex = i;
                dragX = x;
                dragAt = proj.StartOf(i);
                dragPps = pps;
                dragMoved = false;
            }
            else drag = "seek";
            Track.CaptureMouse();
            cropping = cropping && Sel != null && Sel.Kind != ClipKind.Sound;
            Changed();
        }

        void OnTrackMove(object sender, MouseEventArgs e)
        {
            if (drag == "" || mode != "film") return;
            double sx = e.GetPosition(Track).X, pps = Pps;
            if (pps <= 0) return;
            if (drag == "seek")
            {
                // at the edges of a timeline longer than the window, the view moves along
                double was = scroll;
                if (zoom > 1.001)
                {
                    if (sx < 0) scroll -= 24; else if (sx > TrackWidth) scroll += 24;
                    ClampView();
                }
                time = Math.Max(0, Math.Min(proj.Length, (Math.Max(0, Math.Min(TrackWidth, sx)) + scroll) / pps));
                if (scroll != was) DrawTimeline();
                ShowFilm();
                return;
            }
            if (drag == "pick")
            {
                if (Math.Abs(sx + scroll - dragX) < 5 || dragIndex >= proj.Clips.Count) return;
                drag = "move";              // from here on the timeline keeps the scale it had when the drag began
                undo.Add(Take());
                redo.Clear();
            }
            if (drag == "move")
            {
                // the clip goes where the pointer takes it; its ends hold on to what they come close to
                dragMoved = true;
                Clip c = proj.Clips[dragIndex];
                double start = Stick(dragAt + (sx + scroll - dragX) / pps, c.Length, Stops(dragIndex), pps);
                dragIndex = MoveClipTo(dragIndex, Math.Max(0, start));
                sel = dragIndex;
                loaded = -1;
                DrawTimeline();
                return;
            }
            if (drag == "L" || drag == "R")
            {
                if (!dragMoved && Math.Abs(sx + scroll - dragX) < 4) return;
                // the timeline keeps its scale while an end is dragged, so the end follows the pointer
                dragMoved = true;
                double start = proj.StartOf(dragIndex);
                TrimTo(dragIndex, drag == "L", (sx + scroll - DragGap) / pps);
                Clip c = proj.Clips[dragIndex];
                time = drag == "L" ? start : start + c.Length - 0.02;
                loaded = -1;
                DrawTimeline();
                ShowFilm();
            }
        }

        void OnTrackUp(object sender, MouseButtonEventArgs e)
        {
            if (drag != "seek" && drag != "L" && drag != "R" && drag != "pick" && drag != "move") return;
            string was = drag;
            double kept = dragPps;
            drag = "";
            Track.ReleaseMouseCapture();
            bool trim = was == "L" || was == "R";
            if (trim && !dragMoved && undo.Count > 0) undo.RemoveAt(undo.Count - 1);
            if ((trim || was == "move") && dragMoved)
            {
                dirty = true; warned = false; pendingReplace = false;
                if (zoom > 1.001 && FitPps > 0) zoom = kept / FitPps;       // a timeline made longer keeps its scale
                if (was == "move")
                {
                    time = Math.Max(0, Math.Min(proj.Length, time));
                    if (proj.Clips.Any(c => c.Gap > 0.02)) Say(0, Lang.T("where there is no clip, the video is black and silent"));
                }
            }
            Changed();
        }

        void OnLaneDown(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "") return;
            StopPlaying();
            double x = e.GetPosition(SoundLane).X + scroll, pps = Pps;
            selOver = -1;
            // an end of the selected sound?
            if (selSound >= 0 && selSound < proj.Sounds.Count && pps > 0)
            {
                Sound cur = proj.Sounds[selSound];
                double a = cur.At * pps, b = a + Math.Max(4, Math.Min(cur.Length, Math.Max(0, proj.Length - cur.At)) * pps);
                if (Math.Abs(x - a) <= 6 || Math.Abs(x - b) <= 6)
                {
                    drag = Math.Abs(x - a) <= Math.Abs(x - b) ? "sL" : "sR";
                    dragIndex = selSound;
                    dragAt = cur.At; dragIn = cur.In; dragOut = cur.Out;
                    dragMoved = false;
                    undo.Add(Take());
                    redo.Clear();
                    SoundLane.CaptureMouse();
                    return;
                }
            }
            selSound = -1;
            for (int i = proj.Sounds.Count - 1; i >= 0; i--)
            {
                Sound s = proj.Sounds[i];
                if (x >= s.At * pps && x <= (s.At + s.Length) * pps) { selSound = i; break; }
            }
            if (selSound >= 0)
            {
                drag = "sound";
                dragIndex = selSound;
                dragX = x;
                dragAt = proj.Sounds[selSound].At;
                dragMoved = false;
                undo.Add(Take());
                redo.Clear();
                SoundLane.CaptureMouse();
            }
            Changed();
        }

        void OnLaneMove(object sender, MouseEventArgs e)
        {
            if ((drag != "sound" && drag != "sL" && drag != "sR") || Pps <= 0) return;
            double x = e.GetPosition(SoundLane).X + scroll, pps = Pps;
            dragMoved = true;
            if (drag != "sound")
            {
                TrimSoundTo(dragIndex, drag == "sL", Stick(x / pps, 0, Stops(-1, -1, dragIndex), pps), dragAt, dragIn, dragOut);
                DrawTimeline();
                return;
            }
            // its start or its end holds on to cuts, to the marker, to other things
            double at = Stick(dragAt + (x - dragX) / pps, proj.Sounds[dragIndex].Length, Stops(-1, -1, dragIndex), pps);
            proj.Sounds[dragIndex].At = Math.Max(0, Math.Min(Math.Max(0, proj.Length - 0.2), at));
            DrawTimeline();
        }

        void OnLaneUp(object sender, MouseButtonEventArgs e)
        {
            if (drag != "sound" && drag != "sL" && drag != "sR") return;
            drag = "";
            SoundLane.ReleaseMouseCapture();
            if (!dragMoved && undo.Count > 0) undo.RemoveAt(undo.Count - 1);
            if (dragMoved) { dirty = true; warned = false; pendingReplace = false; }
            Changed();
        }

        // ---- the lane of what lies on top
        void OnOverDown(object sender, MouseButtonEventArgs e)
        {
            if (mode != "film" || saving || drag != "" || Pps <= 0) return;
            StopPlaying();
            Point p = e.GetPosition(OverLane);
            double x = p.X + scroll, pps = Pps;
            selSound = -1;
            // an end of the selected one?
            if (selOver >= 0 && selOver < proj.Overs.Count)
            {
                Over cur = proj.Overs[selOver];
                int rows;
                int[] row = OverRows(out rows);
                bool sameRow = rows - 1 - (int)Math.Floor(p.Y / OverRow) == row[selOver];
                double a = cur.At * pps, b = a + Math.Max(6, cur.Len * pps);
                if (sameRow && (Math.Abs(x - a) <= 6 || Math.Abs(x - b) <= 6))
                {
                    drag = Math.Abs(x - a) <= Math.Abs(x - b) ? "oL" : "oR";
                    dragIndex = selOver;
                    dragAt = cur.At; dragLen = cur.Len;
                    dragMoved = false;
                    undo.Add(Take());
                    redo.Clear();
                    OverLane.CaptureMouse();
                    return;
                }
            }
            SelectOver(OverAt(p));
            if (selOver >= 0)
            {
                drag = "over";
                dragIndex = selOver;
                dragX = x;
                dragAt = proj.Overs[selOver].At;
                dragMoved = false;
                undo.Add(Take());
                redo.Clear();
                OverLane.CaptureMouse();
            }
            Changed();
        }

        // a thing on top is selected: the marker goes into it when it was elsewhere, so that it is seen in the picture
        internal void SelectOver(int i)
        {
            selOver = i >= 0 && i < proj.Overs.Count ? i : -1;
            if (selOver < 0) return;
            selSound = -1;
            Over v = proj.Overs[selOver];
            if (time < v.At || time >= v.At + v.Len) time = v.At + Math.Min(0.05, v.Len / 2);
        }

        void OnOverMove(object sender, MouseEventArgs e)
        {
            if ((drag != "over" && drag != "oL" && drag != "oR") || Pps <= 0 || dragIndex >= proj.Overs.Count) return;
            double x = e.GetPosition(OverLane).X + scroll, pps = Pps;
            dragMoved = true;
            if (drag == "over") MoveOver(dragIndex, Stick(dragAt + (x - dragX) / pps, proj.Overs[dragIndex].Len, Stops(-1, dragIndex), pps));
            else TrimOver(dragIndex, drag == "oL", Stick(x / pps, 0, Stops(-1, dragIndex), pps), dragAt, dragLen);
            DrawTimeline();
        }

        void OnOverUp(object sender, MouseButtonEventArgs e)
        {
            if (drag != "over" && drag != "oL" && drag != "oR") return;
            drag = "";
            OverLane.ReleaseMouseCapture();
            if (!dragMoved && undo.Count > 0) undo.RemoveAt(undo.Count - 1);
            if (dragMoved) { dirty = true; warned = false; pendingReplace = false; }
            Changed();
        }

        // ------------------------------------------------------------------------------------------------ the crop frame

        // the shape the crop frame is held to, as width / height of the result (0 = free)
        double ShapeRatio()
        {
            if (mode == "film" && proj.Frame != "") return Project.Aspect(proj.Frame);
            switch (cropShape)
            {
                case "1:1": return 1;
                case "4:3": return 4.0 / 3;
                case "3:4": return 3.0 / 4;
                case "16:9": return 16.0 / 9;
                case "9:16": return 9.0 / 16;
                case "4:5": return 4.0 / 5;
            }
            return 0;
        }

        // the size of the picture the crop frame is drawn on (turned), in pixels of the source
        void TurnedSize(Clip c, out double tw, out double th)
        {
            double sw, sh;
            if (mode == "picture") { sw = picFull.PixelWidth; sh = picFull.PixelHeight; }
            else { sw = c.Info.Width; sh = c.Info.Height; }
            tw = c.Turns % 2 != 0 ? sh : sw;
            th = c.Turns % 2 != 0 ? sw : sh;
        }

        // the biggest frame of the wanted shape, in the middle of the frame there is now
        internal void ApplyShape()
        {
            Clip c = CropTarget;
            double r = ShapeRatio();
            if (c == null || r <= 0) return;
            double tw, th;
            TurnedSize(c, out tw, out th);
            double w = c.CropW * tw, h = c.CropH * th, mx = (c.CropX + c.CropW / 2) * tw, my = (c.CropY + c.CropH / 2) * th;
            if (w / h > r) w = h * r; else h = w / r;
            c.CropW = w / tw; c.CropH = h / th;
            c.CropX = Math.Max(0, Math.Min(1 - c.CropW, mx / tw - c.CropW / 2));
            c.CropY = Math.Max(0, Math.Min(1 - c.CropH, my / th - c.CropH / 2));
        }

        internal void SetCrop(bool on)
        {
            if (on && mode == "film" && (Sel == null || Sel.Kind == ClipKind.Sound)) return;
            StopPlaying();
            if (on && !cropping)
            {
                cropping = true;
                if (ShapeRatio() > 0 && CropTarget != null && !CropTarget.HasCrop) Do(ApplyShape); else Changed();
                return;
            }
            cropping = on;
            Changed();
        }

        void DrawCrop()
        {
            CropLayer.Children.Clear();
            Clip c = CropTarget;
            bool show = cropping && c != null;
            CropLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            double vw = Viewport.Width, vh = Viewport.Height, x = c.CropX * vw, y = c.CropY * vh, w = c.CropW * vw, h = c.CropH * vh;
            Action<double, double, double, double> shade = (sx, sy, sw, sh) =>
            {
                if (sw <= 0 || sh <= 0) return;
                var r = new Rectangle { Width = sw, Height = sh, Fill = Ink.Shade, IsHitTestVisible = false };
                Canvas.SetLeft(r, sx); Canvas.SetTop(r, sy);
                CropLayer.Children.Add(r);
            };
            shade(0, 0, vw, y); shade(0, y + h, vw, vh - y - h); shade(0, y, x, h); shade(x + w, y, vw - x - w, h);
            var frame = new Rectangle { Width = Math.Max(1, w), Height = Math.Max(1, h), Stroke = Ink.Accent, StrokeThickness = 2 * Unit, IsHitTestVisible = false };
            Canvas.SetLeft(frame, x); Canvas.SetTop(frame, y);
            CropLayer.Children.Add(frame);
            foreach (double hx in new[] { x, x + w / 2, x + w })
                foreach (double hy in new[] { y, y + h / 2, y + h })
                {
                    if (hx == x + w / 2 && hy == y + h / 2) continue;
                    double ku = 9 * Unit;
                    var k = new Rectangle { Width = ku, Height = ku, Fill = Ink.Accent, IsHitTestVisible = false };
                    Canvas.SetLeft(k, hx - ku / 2); Canvas.SetTop(k, hy - ku / 2);
                    CropLayer.Children.Add(k);
                }
        }

        // what a drag that starts at p does to the frame: an edge or a corner ("T", "BR"...), "move", or "new" (a new frame)
        string CropZone(Clip c, Point p)
        {
            double vw = Viewport.Width, vh = Viewport.Height, x = c.CropX * vw, y = c.CropY * vh, w = c.CropW * vw, h = c.CropH * vh;
            double near = 10 * Unit;
            bool l = Math.Abs(p.X - x) <= near, r = Math.Abs(p.X - (x + w)) <= near, t = Math.Abs(p.Y - y) <= near, b = Math.Abs(p.Y - (y + h)) <= near;
            bool insideX = p.X > x - near && p.X < x + w + near, insideY = p.Y > y - near && p.Y < y + h + near;
            string m = (t && insideX ? "T" : b && insideX ? "B" : "") + (l && insideY ? "L" : r && insideY ? "R" : "");
            if (m == "") m = p.X > x && p.X < x + w && p.Y > y && p.Y < y + h ? "move" : "new";
            return m;
        }

        static Cursor CursorFor(string zone)
        {
            switch (zone)
            {
                case "TL": case "BR": return Cursors.SizeNWSE;
                case "TR": case "BL": return Cursors.SizeNESW;
                case "T": case "B": return Cursors.SizeNS;
                case "L": case "R": return Cursors.SizeWE;
                case "move": return Cursors.SizeAll;
            }
            return Cursors.Cross;
        }

        void OnCropDown(object sender, MouseButtonEventArgs e)
        {
            Clip c = CropTarget;
            if (c == null || saving) return;
            Point p = e.GetPosition(CropLayer);
            double vw = Viewport.Width, vh = Viewport.Height;
            string m = CropZone(c, p);
            ux0 = c.CropX; uy0 = c.CropY; uw0 = c.CropW; uh0 = c.CropH;
            cropMoved = false;
            undo.Add(Take());
            redo.Clear();
            if (m == "new") { c.CropX = p.X / vw; c.CropY = p.Y / vh; c.CropW = 0.001; c.CropH = 0.001; m = "BR"; }
            cropDrag = m;
            cropFrom = p;
            cx0 = c.CropX; cy0 = c.CropY; cw0 = c.CropW; ch0 = c.CropH;
            CropLayer.CaptureMouse();
        }

        void OnCropMove(object sender, MouseEventArgs e)
        {
            Clip c = CropTarget;
            if (c != null && cropDrag == "") CropLayer.Cursor = CursorFor(CropZone(c, e.GetPosition(CropLayer)));
            if (cropDrag == "" || c == null) return;
            Point p = e.GetPosition(CropLayer);
            if (!cropMoved && Math.Abs(p.X - cropFrom.X) < 3 * Unit && Math.Abs(p.Y - cropFrom.Y) < 3 * Unit) return;
            cropMoved = true;
            MoveCrop(c, cropDrag, (p.X - cropFrom.X) / Viewport.Width, (p.Y - cropFrom.Y) / Viewport.Height);
            DrawCrop();
            Buttons();
        }

        // the frame after a drag of (dx, dy), as fractions of the picture, from where it was when the drag began
        internal void MoveCrop(Clip c, string how, double dx, double dy)
        {
            double x1 = cx0, y1 = cy0, x2 = cx0 + cw0, y2 = cy0 + ch0;
            if (how == "move")
            {
                dx = Math.Max(-cx0, Math.Min(1 - x2, dx));
                dy = Math.Max(-cy0, Math.Min(1 - y2, dy));
                c.CropX = cx0 + dx; c.CropY = cy0 + dy; c.CropW = cw0; c.CropH = ch0;
                return;
            }
            const double min = 0.03;
            if (how.Contains("L")) x1 = Math.Max(0, Math.Min(x2 - min, x1 + dx));
            if (how.Contains("R")) x2 = Math.Min(1, Math.Max(x1 + min, x2 + dx));
            if (how.Contains("T")) y1 = Math.Max(0, Math.Min(y2 - min, y1 + dy));
            if (how.Contains("B")) y2 = Math.Min(1, Math.Max(y1 + min, y2 + dy));
            double ratio = ShapeRatio();
            if (ratio > 0)
            {
                // held to a shape: the side that was not dragged follows, without leaving the picture
                double tw, th;
                TurnedSize(c, out tw, out th);
                double k = ratio * th / tw;                       // width as a fraction = k x height as a fraction
                double w = x2 - x1, h = y2 - y1;
                bool byWidth = how == "L" || how == "R" || (how.Length == 2 && Math.Abs(dx) * th >= Math.Abs(dy) * tw);
                if (byWidth) h = w / k; else w = h * k;
                double maxW = how.Contains("L") ? x2 : 1 - x1, maxH = how.Contains("T") ? y2 : 1 - y1;
                if (how == "T" || how == "B") maxW = Math.Min(1, 2 * Math.Min(x1 + (x2 - x1) / 2, 1 - (x1 + (x2 - x1) / 2)));
                if (how == "L" || how == "R") maxH = Math.Min(1, 2 * Math.Min(y1 + (y2 - y1) / 2, 1 - (y1 + (y2 - y1) / 2)));
                if (w > maxW) { w = maxW; h = w / k; }
                if (h > maxH) { h = maxH; w = h * k; }
                if (how == "T" || how == "B") { double mid = (x1 + x2) / 2; x1 = mid - w / 2; x2 = mid + w / 2; }
                else if (how.Contains("L")) x1 = x2 - w; else x2 = x1 + w;
                if (how == "L" || how == "R") { double mid = (y1 + y2) / 2; y1 = mid - h / 2; y2 = mid + h / 2; }
                else if (how.Contains("T")) y1 = y2 - h; else y2 = y1 + h;
            }
            c.CropX = Math.Max(0, x1); c.CropY = Math.Max(0, y1);
            c.CropW = Math.Min(1 - c.CropX, x2 - x1); c.CropH = Math.Min(1 - c.CropY, y2 - y1);
        }

        void OnCropUp(object sender, MouseButtonEventArgs e)
        {
            if (cropDrag == "") return;
            cropDrag = "";
            CropLayer.ReleaseMouseCapture();
            Clip c = CropTarget;
            if (!cropMoved)
            {
                // only a click: the frame stays as it was, and there is nothing to undo
                if (c != null) { c.CropX = ux0; c.CropY = uy0; c.CropW = uw0; c.CropH = uh0; }
                if (undo.Count > 0) undo.RemoveAt(undo.Count - 1);
                Changed();
                return;
            }
            if (c != null && (c.CropW < 0.02 || c.CropH < 0.02)) { c.CropX = c.CropY = 0; c.CropW = c.CropH = 1; ApplyShape(); }
            if (mode == "picture") { picW = picH = 0; }
            dirty = true; warned = false;
            Changed();
        }

        // ------------------------------------------------------------------------------------------------ the tools

        Button Tool(string text, string tip, Action click, bool lit = false)
        {
            var b = new Button { Content = text, Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 6, 8), ToolTip = tip };
            if (lit) { b.Foreground = Ink.Accent; b.BorderBrush = Ink.Accent; }
            b.Click += (s, e) => click();
            return b;
        }

        TextBlock Word(string text) { return new TextBlock { Text = text, Foreground = Ink.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) }; }

        FrameworkElement Pills(string[] labels, int on, Action<int> pick, string[] tips = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            string group = "g" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < labels.Length; i++)
            {
                int n = i;
                var b = new RadioButton { Content = labels[i], IsChecked = i == on, GroupName = group, Style = (Style)FindResource("Pill"), ToolTip = tips == null ? null : tips[i] };
                b.Checked += (s, e) => pick(n);        // being CHOSEN does it (a click, the keyboard, a screen reader, UI Automation): once
                row.Children.Add(b);
            }
            return new Border { BorderBrush = Ink.Line, BorderThickness = new Thickness(1), Child = row, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 18, 8) };
        }

        static readonly string[] Frames = { "", "16:9", "9:16", "1:1", "4:5", "4:3" };
        static readonly string[] Shapes = { "free", "1:1", "4:3", "16:9", "9:16", "4:5" };

        // a row of tools with its name in front: "the film", "this clip", "the picture"
        WrapPanel ToolRow(string label)
        {
            var d = new DockPanel();
            var l = new TextBlock { Text = label, Foreground = Ink.Dim, Width = 128, Margin = new Thickness(0, 5, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(l, Dock.Left);
            var row = new WrapPanel();
            d.Children.Add(l);
            d.Children.Add(row);
            ToolBar.Children.Add(d);
            return row;
        }

        internal int ToolCount() { return ToolBar.Children.OfType<DockPanel>().Sum(d => d.Children.OfType<WrapPanel>().Sum(w => w.Children.Count)); }

        // Only what concerns what is open and selected: a row for the whole film, a row for what is selected. Every button
        // says one plain thing and opens a small panel about just that.
        void BuildTools()
        {
            ToolBar.Children.Clear();
            if (mode == "film" && !proj.SoundOnly)
            {
                WrapPanel film = ToolRow(Lang.T("the video"));
                // no word in front of the shapes: every row's first control starts at the same x (one label column)
                film.Children.Add(Pills(new[] { Lang.T("original"), Lang.T("wide 16:9"), Lang.T("phone 9:16"), Lang.T("square"), Lang.T("post 4:5") }, Math.Max(0, Math.Min(4, Array.IndexOf(Frames, proj.Frame))), i => SetFrame(Frames[i]),
                    new[] { Lang.T("the shape of the video: the shape of the first clip"), Lang.T("the shape of the video: wide, for screens, YouTube"), Lang.T("the shape of the video: upright, for phones, shorts, stories"), Lang.T("the shape of the video: square"), Lang.T("the shape of the video: upright posts") }));
            }
            if (mode == "film" && selOver >= 0 && selOver < proj.Overs.Count)
            {
                Over v = proj.Overs[selOver];
                WrapPanel top = ToolRow(v.IsText ? Lang.T("these words") : Lang.T("this picture"));
                if (v.IsText)
                {
                    var box = new TextBox { Style = (Style)FindResource("Field"), Width = 260, Text = v.Text, Tag = Lang.T("the words"), Margin = new Thickness(0, 0, 10, 8), ToolTip = Lang.T("the words: they change in the picture as you type") };
                    bool kept = false;
                    box.TextChanged += (s2, e2) =>
                    {
                        if (box.Text == v.Text || saving) return;
                        if (!kept) { undo.Add(Take()); redo.Clear(); kept = true; }
                        v.Text = box.Text;
                        dirty = true; warned = false; pendingReplace = false;
                        Buttons();
                        DrawTimeline();
                        ShowOvers();
                        if (!testing && !playing)
                        {
                            Exact.Visibility = Visibility.Collapsed;
                            OverView.Visibility = Visibility.Visible;
                            exactTicket++;
                            exactTimer.Stop();
                            exactTimer.Start();
                        }
                    };
                    box.KeyDown += (s2, e2) => { if (e2.Key == Key.Enter || e2.Key == Key.Escape) { Keyboard.ClearFocus(); Focus(); e2.Handled = true; } };
                    top.Children.Add(box);
                    string[] inks = { "white", "black", "yellow", "red", "cyan" };                // ids, kept in the edit
                    string[] inkWords = { Lang.T("white"), Lang.T("black"), Lang.T("yellow"), Lang.T("red"), Lang.T("cyan") };
                    top.Children.Add(Pills(inkWords, Math.Max(0, Array.IndexOf(inks, v.Colour)), i => Do(() => v.Colour = inks[i])));
                    top.Children.Add(Tool(Lang.T("box behind"), Lang.T("a dark box behind the words, so they can be read on anything"), () => Do(() => v.Box = !v.Box), v.Box));
                }
                top.Children.Add(Pills(new[] { Lang.T("stays put"), Lang.T("moves across") }, v.Moves ? 1 : 0, i => SetTravel(i == 1),
                    new[] { Lang.T("it stays where you put it"), Lang.T("it moves across the picture while it shows: drag the two frames, where it starts and where it ends") }));
                top.Children.Add(Tool(Lang.T("fades in and out"), Lang.T("it appears and goes softly instead of at once"), () => Do(() => v.Soft = !v.Soft), v.Soft));
                top.Children.Add(Word(v.Moves ? Lang.T("drag the two frames in the picture: where it starts, where it ends") : Lang.T("drag it in the picture, its corner makes it bigger")));
                return;
            }
            if (mode == "film" && selSound >= 0 && selSound < proj.Sounds.Count)
            {
                Sound under = proj.Sounds[selSound];
                WrapPanel sound = ToolRow(Lang.T("this sound"));
                sound.Children.Add(Tool(Lang.T("loudness"), Lang.T("how loud it is, and whether it comes and goes softly"), () => OpenMore("under"), under.Volume != 100 || under.FadeIn > 0 || under.FadeOut > 0));
                sound.Children.Add(Word(Lang.T("drag it to move it, drag its ends to cut it")));
                return;
            }
            Clip c = mode == "picture" ? picEdit : Sel;
            if (c == null) return;
            bool pic = mode == "picture", seen = pic || c.Kind != ClipKind.Sound;
            WrapPanel row = ToolRow(pic ? Lang.T("the picture") : Lang.T("this clip"));
            if (seen)
            {
                row.Children.Add(Tool(cropping ? Lang.T("crop: done") : Lang.T("crop"), Lang.T("choose the part of the picture that stays: drag the frame or its edges"), () => SetCrop(!cropping), cropping));
                if (cropping && pic)
                    row.Children.Add(Pills(Shapes.Select(x => x == "free" ? Lang.T("free") : x).ToArray(), Math.Max(0, Array.IndexOf(Shapes, cropShape)), i => { cropShape = Shapes[i]; Do(ApplyShape); }));
                if (cropping && !pic && (proj.Frame != "" || proj.Clips.Count > 1))
                    row.Children.Add(Pills(new[] { Lang.T("fill the picture"), Lang.T("show all of it") }, proj.Fill ? 0 : 1, i => Do(() => proj.Fill = i == 0),
                        new[] { Lang.T("a clip of another shape than the video fills the picture: what sticks out is cut"), Lang.T("a clip of another shape is shown whole, with black at its sides") }));
                if (cropping && c.HasCrop) row.Children.Add(Tool(Lang.T("whole picture"), Lang.T("no crop"), () => Do(() => { c.CropX = c.CropY = 0; c.CropW = c.CropH = 1; if (pic) picW = picH = 0; })));
                row.Children.Add(Tool(Lang.T("turn"), Lang.T("a quarter turn (press again to keep turning)"), () => Do(() => { c.TurnRight(); if (pic) { int t = picW; picW = picH; picH = t; } })));
                row.Children.Add(Tool(Lang.T("mirror"), Lang.T("left becomes right"), () => Do(c.Flip)));
            }
            if (pic)
            {
                row.Children.Add(Tool(Lang.T("size"), Lang.T("make the picture smaller (or bigger)"), () => OpenMore("size"), picW > 0));
                row.Children.Add(Tool(Lang.T("looks"), Lang.T("black and white, warm, cold; light, contrast, colour"), () => OpenMore("looks"), picEdit.Look != "" || picEdit.Light != 0 || picEdit.Contrast != 0 || picEdit.Colour != 0));
                row.Children.Add(Tool(Lang.T("copy"), Lang.T("copy the picture as it is now (ctrl+c): paste it anywhere"), CopyPicture));
                return;
            }
            row.Children.Add(Tool(c.Kind == ClipKind.Picture ? Lang.T("how long") : Lang.T("speed"), c.Kind == ClipKind.Picture ? Lang.T("how long the picture shows") : Lang.T("slower or faster"), () => OpenMore("speed"), c.Speed != 1));
            if (c.Kind != ClipKind.Picture && c.Info != null && c.Info.AudioStreams > 0)
                row.Children.Add(Tool(Lang.T("sound"), Lang.T("how loud it is, effects on it, or take it off the clip"), () => OpenMore("sound"), c.Mute || c.Volume != 100 || c.Sfx != ""));
            row.Children.Add(Tool(Lang.T("fades"), Lang.T("it comes in and goes out softly"), () => OpenMore("fades"), c.FadeIn > 0 || c.FadeOut > 0));
            if (seen)
            {
                row.Children.Add(Tool(Lang.T("looks"), Lang.T("black and white, vintage, warm, cold…; light, contrast, colour"), () => OpenMore("looks"), c.Look != "" || c.Light != 0 || c.Contrast != 0 || c.Colour != 0));
                row.Children.Add(Tool(Lang.T("effects"), Lang.T("blur, grain, dark edges, pixels, a slow move closer…"), () => OpenMore("effects"), c.Fx != ""));
            }
        }

        // the picture as it will be saved
        internal BitmapSource ResultPicture()
        {
            int w, h;
            PictureSize(out w, out h);
            return Imaging.Apply(picFull, picEdit, picW > 0 ? w : 0, picW > 0 ? h : 0);
        }

        // ctrl+c: the edited picture, or the frame of the film under the marker in its full size, goes to the clipboard
        internal void CopyPicture()
        {
            try
            {
                if (mode == "picture")
                {
                    BitmapSource b = ResultPicture();
                    Clipboard.SetImage(b);
                    Say(1, Lang.F("copied ({0} x {1}): paste it anywhere", b.PixelWidth, b.PixelHeight));
                    return;
                }
                if (mode != "film" || proj.SoundOnly || proj.Clips.Count == 0 || saving) return;
                StopPlaying();
                Project p = proj.Clone();
                double at = Math.Min(time, Math.Max(0, p.Length - 0.04));
                Directory.CreateDirectory(tempDir);
                string png = IOPath.Combine(tempDir, "copy-" + (++copyTicket) + ".png");
                Say(0, Lang.T("copying this frame…"));
                Task.Run(() =>
                {
                    try
                    {
                        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                        args.AddRange(Render.FrameArgs(p, at, png, 4320));
                        if (Ffmpeg.Capture(args, 60000).ExitCode != 0 || !File.Exists(png)) return null;
                        BitmapSource b = LoadNow(png);
                        try { File.Delete(png); } catch { }
                        return b;
                    }
                    catch { return null; }
                }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (t.Result == null) { Say(3, Lang.T("that frame could not be copied")); return; }
                        Clipboard.SetImage(t.Result);
                        Say(1, Lang.F("copied this frame ({0} x {1}): paste it anywhere", t.Result.PixelWidth, t.Result.PixelHeight));
                    }
                    catch (Exception ex) { Say(3, Lang.F("could not copy it: {0}. try again", Plain(ex))); }
                })));
            }
            catch (Exception ex) { Say(3, Lang.F("could not copy it: {0}. try again", Plain(ex))); }
        }

        // ctrl+v: files that were copied in Explorer are opened; a picture that was copied (a screenshot) becomes a picture to edit
        internal void Paste()
        {
            if (saving) return;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                    if (files.Count > 0 && (mode == "film" || MayLeave(Lang.K("paste")))) OpenFiles(files, mode != "film");
                    return;
                }
                if (Clipboard.ContainsImage())
                {
                    if (!MayLeave(Lang.K("paste"))) return;
                    BitmapSource b = Clipboard.GetImage();
                    if (b == null) { Say(2, Lang.T("that picture could not be read from the clipboard")); return; }
                    // through a format without see-through: some programs put pictures there whose every dot says "invisible"
                    BitmapSource solid = new FormatConvertedBitmap(new FormatConvertedBitmap(b, PixelFormats.Bgr32, null, 0), PixelFormats.Bgra32, null, 0);
                    solid.Freeze();
                    StartPictureWith(solid, "");
                    return;
                }
                Say(2, Lang.T("nothing on the clipboard that can be opened here"));
            }
            catch (Exception ex) { Say(3, Lang.F("could not paste it: {0}. try again", Plain(ex))); }
        }

        internal void SetFrame(string frame)
        {
            if (mode != "film") return;
            Do(() =>
            {
                proj.Frame = frame ?? "";
                if (cropping) ApplyShape();
            });
        }

        // atPointer: the popup opens where the pointer is (a right click), over that element
        void OpenMore(string what, UIElement atPointer = null)
        {
            MorePop.IsOpen = false;
            MorePop.Tag = what;
            FillMore();
            if (what == "menu") atPointer = Track;
            MorePop.PlacementTarget = atPointer ?? (what == "keys" ? (UIElement)KeysBtn : what == "add" ? AddBtn : ToolBar);
            MorePop.Placement = atPointer != null ? PlacementMode.MousePoint : what == "keys" || what == "add" ? PlacementMode.Bottom : PlacementMode.Top;
            MorePop.IsOpen = true;
        }

        void OnKeys(object sender, RoutedEventArgs e) { OpenMore("keys"); }

        static void Row(Panel root, string label, FrameworkElement what)
        {
            var d = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var l = new TextBlock { Text = label, Foreground = Ink.Dim, Width = 104, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(l, Dock.Left);
            d.Children.Add(l);
            d.Children.Add(what);
            root.Children.Add(d);
        }

        FrameworkElement Steps(double[] values, string[] labels, double now, Action<double> pick)
        {
            int on = -1;
            for (int i = 0; i < values.Length; i++) if (Math.Abs(values[i] - now) < 1e-6) on = i;
            return Pills(labels, on, i => pick(values[i]));
        }

        // switches that can be on together (effects): a row of buttons, lit when on
        FrameworkElement Switches(string[] ids, string[] names, string[] tips, Func<string, bool> isOn, Action<string> flip)
        {
            var wrap = new WrapPanel { MaxWidth = 560 };
            for (int i = 0; i < ids.Length; i++)
            {
                string id = ids[i];
                wrap.Children.Add(Tool(names[i], tips[i], () => flip(id), isOn(id)));
            }
            return wrap;
        }

        // one line of a menu: what it does at the left, its key at the right, lit under the pointer
        void MenuLine(Panel root, string text, string key, bool can, Action act)
        {
            var line = new DockPanel();
            var k = new TextBlock { Text = key, Foreground = Ink.Faint, Margin = new Thickness(28, 0, 0, 0) };
            DockPanel.SetDock(k, Dock.Right);
            line.Children.Add(k);
            line.Children.Add(new TextBlock { Text = text, Foreground = can ? Ink.Bright : Ink.Faint });
            var b = new Border { Child = line, Background = Brushes.Transparent, Padding = new Thickness(8, 4, 8, 4), Tag = can };
            if (can)
            {
                b.Cursor = Cursors.Hand;
                b.MouseEnter += (s2, e2) => b.Background = MenuLit;
                b.MouseLeave += (s2, e2) => b.Background = Brushes.Transparent;
                b.MouseLeftButtonUp += (s2, e2) => { MorePop.IsOpen = false; act(); };
            }
            root.Children.Add(b);
        }

        static readonly Brush MenuLit = Ink.Make("#143543");
        static readonly double[] Tone = { -60, -40, -20, 0, 20, 40, 60 };
        static readonly string[] ToneLabels = { "-60", "-40", "-20", "0", "+20", "+40", "+60" };
        static readonly string[] LookIds = { "", "bw", "sepia", "vivid", "warm", "cold", "vintage", "faded", "cinema", "negative" };

        // 'all' = every look (a clip of a film); a picture on its own knows the first six
        void LookRows(Panel root, Clip c, bool all)
        {
            int at = Array.IndexOf(LookIds, c.Look);
            string[] LookLabels = { Lang.T("none"), Lang.T("black and white"), Lang.T("sepia"), Lang.T("vivid"), Lang.T("warm"), Lang.T("cold"), Lang.T("vintage"), Lang.T("faded"), Lang.T("cinema"), Lang.T("negative") };
            Row(root, Lang.T("look"), Pills(LookLabels.Take(6).ToArray(), at >= 0 && at < 6 ? at : -1, i => More(() => c.Look = LookIds[i])));
            if (all) Row(root, "", Pills(LookLabels.Skip(6).ToArray(), at >= 6 ? at - 6 : -1, i => More(() => c.Look = LookIds[i + 6])));
            Row(root, Lang.T("light"), Steps(Tone, ToneLabels, c.Light, v => More(() => c.Light = (int)v)));
            Row(root, Lang.T("contrast"), Steps(Tone, ToneLabels, c.Contrast, v => More(() => c.Contrast = (int)v)));
            Row(root, Lang.T("colour"), Steps(Tone, ToneLabels, c.Colour, v => More(() => c.Colour = (int)v)));
        }

        // a change made in a panel: done, then the panel shows the new state and stays open
        void More(Action change)
        {
            Do(change);
            FillMore();
        }

        // The small panel that is open: built anew after every click in it.
        internal void FillMore()
        {
            string what = MorePop.Tag as string ?? "";
            var root = new StackPanel { MinWidth = 420 };
            double[] fades = { 0, 0.5, 1, 2, 3 };
            string[] fadeLabels = { Lang.T("none"), "0.5 s".Replace(".", Lang.Dec), "1 s", "2 s", "3 s" };
            Clip c = Sel;
            if (what == "speed" && c != null)
            {
                MoreTitle.Text = c.Name;
                if (c.Kind == ClipKind.Picture)
                    Row(root, Lang.T("shown for"), Steps(new double[] { 1, 2, 3, 4, 5, 8, 10 }, new[] { "1 s", "2 s", "3 s", "4 s", "5 s", "8 s", "10 s" }, c.Out - c.In, v => More(() => { c.In = 0; c.Out = v; set.PictureSeconds = v; set.Save(); })));
                else
                    Row(root, Lang.T("speed"), Steps(new[] { 0.5, 0.75, 1, 1.25, 1.5, 2 }, new[] { "0.5x", "0.75x", "1x", "1.25x", "1.5x", "2x" }.Select(x => x.Replace(".", Lang.Dec)).ToArray(), c.Speed, v => More(() => c.Speed = v)));
            }
            else if (what == "sound" && c != null)
            {
                MoreTitle.Text = Lang.F("{0}  ·  its sound", c.Name);
                Row(root, Lang.T("loudness"), Steps(new double[] { 0, 25, 50, 75, 100, 150, 200 }, new[] { Lang.T("off", "sound"), Lang.Pct("25"), Lang.Pct("50"), Lang.Pct("75"), Lang.Pct("100"), Lang.Pct("150"), Lang.Pct("200") }, c.Mute ? 0 : c.Volume, v => More(() => { c.Mute = v == 0; if (v > 0) c.Volume = (int)v; })));
                Row(root, Lang.T("effects"), Switches(new[] { "even", "clean", "echo", "deep", "high" }, new[] { Lang.T("even loudness"), Lang.T("less noise"), Lang.T("echo"), Lang.T("deep voice"), Lang.T("high voice") },
                    new[] { Lang.T("quiet parts louder, loud parts quieter"), Lang.T("takes away a steady hiss or hum"), Lang.T("an echo, as in a big room"), Lang.T("a lower voice, at the same pace"), Lang.T("a higher voice, at the same pace") },
                    id => c.HasS(id), id => More(() => c.Sfx = Cutter.Clip.Toggle(c.Sfx, id))));
                root.Children.Add(new TextBlock { Text = Lang.T("effects on the sound are heard in the saved video, not while it plays here"), Foreground = Ink.Faint, Margin = new Thickness(104, 2, 0, 0) });
                if (CanDetach(c))
                {
                    var apart = Tool(Lang.T("its sound as a sound of its own"), Lang.T("the sound is taken off the clip and laid under the video: then it can be moved, cut, faded or removed on its own"), () => { MorePop.IsOpen = false; DetachSound(); });
                    apart.Margin = new Thickness(104, 10, 0, 2);
                    apart.HorizontalAlignment = HorizontalAlignment.Left;
                    root.Children.Add(apart);
                }
            }
            else if (what == "fades" && c != null)
            {
                MoreTitle.Text = c.Name;
                Row(root, Lang.T("comes in"), Steps(fades, fadeLabels, c.FadeIn, v => More(() => c.FadeIn = v)));
                Row(root, Lang.T("goes out"), Steps(fades, fadeLabels, c.FadeOut, v => More(() => c.FadeOut = v)));
            }
            else if (what == "looks" && mode == "picture")
            {
                MoreTitle.Text = Lang.T("looks");
                LookRows(root, picEdit, false);
            }
            else if (what == "looks" && c != null)
            {
                MoreTitle.Text = c.Name;
                LookRows(root, c, true);
            }
            else if (what == "effects" && c != null)
            {
                MoreTitle.Text = Lang.F("{0}  ·  effects (several can be on)", c.Name);
                root.Children.Add(Switches(new[] { "blur", "sharp", "edges", "grain", "pixels", "zoom" }, new[] { Lang.T("blur"), Lang.T("sharper"), Lang.T("dark edges"), Lang.T("grain"), Lang.T("pixels"), Lang.T("comes closer") },
                    new[] { Lang.T("the picture out of focus"), Lang.T("edges a little crisper"), Lang.T("the corners get darker, like an old lens"), Lang.T("grain, as on old film"), Lang.T("big square pixels"), Lang.T("the picture slowly comes closer during the clip") },
                    id => c.Has(id), id => More(() => c.Fx = Cutter.Clip.Toggle(c.Fx, id))));
                root.Children.Add(new TextBlock { Text = Lang.T("effects and looks show when the video stands still, and in the saved video"), Foreground = Ink.Faint, Margin = new Thickness(0, 4, 0, 0) });
            }
            else if (what == "under" && selSound >= 0 && selSound < proj.Sounds.Count)
            {
                Sound s = proj.Sounds[selSound];
                MoreTitle.Text = Lang.F("{0}  (under the video from {1})", s.Name, Clock(s.At));
                Row(root, Lang.T("loudness"), Steps(new double[] { 10, 25, 50, 75, 100, 150 }, new[] { Lang.Pct("10"), Lang.Pct("25"), Lang.Pct("50"), Lang.Pct("75"), Lang.Pct("100"), Lang.Pct("150") }, s.Volume, v => More(() => s.Volume = (int)v)));
                Row(root, Lang.T("comes in"), Steps(fades, fadeLabels, s.FadeIn, v => More(() => s.FadeIn = v)));
                Row(root, Lang.T("goes out"), Steps(fades, fadeLabels, s.FadeOut, v => More(() => s.FadeOut = v)));
            }
            else if (what == "size" && mode == "picture")
            {
                int w, h;
                PictureSize(out w, out h);
                int cw = picW, ch = picH;
                picW = picH = 0;
                int fullW, fullH;
                PictureSize(out fullW, out fullH);
                picW = cw; picH = ch;
                MoreTitle.Text = Lang.F("size: now {0} x {1} ({2} x {3} without resizing)", w, h, fullW, fullH);
                double[] parts = { 1, 0.75, 0.5, 0.25 };
                double now = fullW > 0 ? w / (double)fullW : 1;
                Row(root, Lang.T("part of it"), Steps(parts, new[] { Lang.T("all", "size"), Lang.Pct("75"), Lang.Pct("50"), Lang.Pct("25") }, parts.Any(p => Math.Abs(p - now) < 0.004) ? parts.First(p => Math.Abs(p - now) < 0.004) : -1,
                    v => More(() => { picW = v == 1 ? 0 : Math.Max(1, (int)Math.Round(fullW * v)); picH = v == 1 ? 0 : Math.Max(1, (int)Math.Round(fullH * v)); })));
                int[] wides = new[] { 3840, 2560, 1920, 1280, 1024, 800, 512, 256 }.Where(v => v < fullW).ToArray();
                if (wides.Length > 0)
                    Row(root, Lang.T("wide"), Steps(wides.Select(v => (double)v).ToArray(), wides.Select(v => v.ToString()).ToArray(), w,
                        v => More(() => { picW = (int)v; picH = Math.Max(1, (int)Math.Round(v * fullH / fullW)); })));
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                var box = new TextBox { Style = (Style)FindResource("Field"), Width = 80, Tag = Lang.T("width"), Text = "", ToolTip = Lang.T("another width, in pixels: type it, then enter (the height follows)") };
                box.KeyDown += (s2, e2) =>
                {
                    if (e2.Key != Key.Enter) return;
                    int v;
                    if (int.TryParse(box.Text.Trim(), out v) && v > 0 && v <= 20000) More(() => { picW = v; picH = Math.Max(1, (int)Math.Round(v * (double)fullH / fullW)); });
                    e2.Handled = true;
                };
                line.Children.Add(box);
                line.Children.Add(new TextBlock { Text = Lang.T("  pixels wide, then enter"), Foreground = Ink.Dim, VerticalAlignment = VerticalAlignment.Center });
                Row(root, Lang.T("another"), line);
            }
            else if (what == "add")
            {
                MoreTitle.Text = Lang.T("add to the video");
                root.MinWidth = 330;
                if (proj.SoundOnly) MenuLine(root, Lang.T("another sound, after the last one"), "", true, () => OnAddSound(this, null));
                else
                {
                    MenuLine(root, Lang.T("a video or a picture, after the last clip"), "", true, () => OnAddClip(this, null));
                    MenuLine(root, Lang.T("a picture or a logo, on top of the video"), "", true, () => OnAddOnTop(this, null));
                    MenuLine(root, Lang.T("a title: words on top of the video"), "", true, () => AddWords());
                    MenuLine(root, Lang.T("a sound under the video"), "", true, () => OnAddSound(this, null));
                }
                root.Children.Add(new TextBlock { Text = Lang.T("they go where the marker is  ·  files can also be dropped in"), Foreground = Ink.Faint, Margin = new Thickness(8, 6, 0, 0) });
            }
            else if (what == "keys")
            {
                MoreTitle.Text = Lang.T("keys and mouse");
                string[] k =
                {
                    Lang.T("space  ·  a click on the picture"), Lang.T("play / pause"),
                    Lang.T("left  ·  right"), Lang.T("one picture back / on  (with shift: one second)"),
                    Lang.T("up  ·  down"), Lang.T("to the cut or clip start before / after"),
                    Lang.T("ctrl+left  ·  ctrl+right"), Lang.T("the same"),
                    "i  ·  o", Lang.T("the clip starts here / ends here (at the marker)"),
                    "home  ·  end", Lang.T("to the start / to the end"),
                    "s", Lang.T("split the clip at the marker"),
                    "delete", Lang.T("remove what is selected"),
                    "ctrl+d", Lang.T("the selected clip once more"),
                    Lang.T("drag a clip"), Lang.T("move it: its ends hold on to what is near; no clip = black"),
                    Lang.T("drag the ends of anything"), Lang.T("where it starts / ends"),
                    Lang.T("ctrl+wheel  ·  +  ·  -"), Lang.T("the timeline longer / shorter"),
                    Lang.T("wheel  ·  0"), Lang.T("along a long timeline / see all of it"),
                    "ctrl+z  ·  ctrl+y", Lang.T("undo / redo"),
                    "ctrl+s  ·  ctrl+shift+s", Lang.T("save / save as"),
                    "ctrl+c", Lang.T("copy the picture, or the frame under the marker"),
                    "ctrl+v", Lang.T("paste a picture (a screenshot) or copied files"),
                    "ctrl+o", Lang.T("open"),
                    "esc", Lang.T("close a panel, leave the crop; while saving: twice to stop"),
                    Lang.T("the right button on a clip"), Lang.T("what can be done with it"),
                    Lang.T("left  ·  right  (a picture)"), Lang.T("the picture before / after in its folder"),
                };
                for (int i = 0; i + 1 < k.Length; i += 2)
                {
                    var line = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
                    var key = new TextBlock { Text = k[i], Foreground = Ink.Accent, Width = Lang.IsEnglish ? 270 : 300 };
                    DockPanel.SetDock(key, Dock.Left);
                    line.Children.Add(key);
                    line.Children.Add(new TextBlock { Text = k[i + 1], Foreground = Ink.Text });
                    root.Children.Add(line);
                }
            }
            else if (what == "menu" && c != null)
            {
                double into = time - proj.StartOf(sel);
                MoreTitle.Text = Lang.F("{0}  ·  at {1}", c.Name, Clock(time));
                root.MinWidth = 330;
                MenuLine(root, Lang.T("split here"), "s", into > 0.05 && into < c.Length - 0.05, () => SplitHere());
                MenuLine(root, Lang.T("this clip once more"), "ctrl+d", true, Duplicate);
                if (proj.Clips.Count > 1) MenuLine(root, Lang.T("remove"), "delete", true, RemoveSelected);
                if (CanDetach(c)) MenuLine(root, Lang.T("its sound as a sound of its own"), "", true, () => DetachSound());
            }
            MoreHost.Content = root;
        }

        // ------------------------------------------------------------------------------------------------ saving

        static string Unique(string dir, string name, string ext)
        {
            for (int n = 1; ; n++)
            {
                string path = IOPath.Combine(dir, name + (n == 1 ? "" : " (" + n + ")") + "." + ext);
                if (!File.Exists(path) && !Directory.Exists(path)) return path;
            }
        }

        void OnSave(object sender, RoutedEventArgs e) { SaveNow(); }
        void OnSaveAs(object sender, RoutedEventArgs e) { SaveAs(); }
        void OnStop(object sender, RoutedEventArgs e) { StopSaving(); }
        void OnFast(object sender, RoutedEventArgs e) { bool on = FastBox.IsChecked == true; if (proj.CanBeFast && on != (proj.Fast && proj.CanBeFast)) Do(() => proj.Fast = on); }      // ticked or unticked by anything; set by the window itself = nothing to do

        void OnShow(object sender, RoutedEventArgs e)
        {
            try { if (File.Exists(savedPath)) Process.Start("explorer.exe", "/select,\"" + savedPath + "\""); }
            catch (Exception ex) { Say(2, Lang.F("could not show it in Explorer: {0}", Plain(ex))); }
        }

        internal void StopSaving()
        {
            if (!saving) return;
            stopSave = true;
            Process p = saveProc;
            try { if (p != null && !p.HasExited) p.Kill(true); } catch { }
        }

        // the files the edit is made from
        IEnumerable<string> Sources()
        {
            if (mode == "picture") return picPath.Length > 0 ? new[] { picPath } : new string[0];
            return proj.Clips.Select(c => c.Path).Concat(proj.Sounds.Select(s => s.Path));
        }

        string DocName { get { return mode == "picture" ? (picPath.Length > 0 ? IOPath.GetFileNameWithoutExtension(picPath) : "pasted picture") : proj.Clips.Count > 0 ? IOPath.GetFileNameWithoutExtension(proj.Clips[0].Path) : "video"; } }
        string DocExt { get { return mode == "picture" ? (picPath.Length > 0 ? Imaging.OutExt(picPath) : "png") : Render.OutExt(proj); } }

        string DocDir
        {
            get
            {
                string first = Sources().FirstOrDefault();
                return first != null ? IOPath.GetDirectoryName(first) : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            }
        }

        // The ORIGINAL that SAVE replaces: the one file the edit was opened from, when the result can keep its name.
        // "" when there is none: several files joined, a pasted picture, a kind of file that cannot be written back.
        internal string Original()
        {
            if (mode == "picture")
            {
                if (picPath.Length == 0) return "";
                if (picKeep != null && picKeep.Frames > 1) return "";
                string e = Formats.ExtOf(picPath);
                return e == Imaging.OutExt(picPath) || e == "jpeg" || e == "jfif" || e == "tif" ? picPath : "";
            }
            if (mode != "film" || proj.Clips.Count == 0) return "";
            string first = proj.Clips[0].Path;
            if (proj.Clips.Any(c => !string.Equals(c.Path, first, StringComparison.OrdinalIgnoreCase))) return "";
            return Formats.ExtOf(first) == Render.OutExt(proj) ? first : "";
        }

        // SAVE: the edited version takes the place of the original, whose old version goes to the Recycle Bin. The first
        // time in a session it only says so, and the button becomes [ REPLACE ]. An edit with no original to replace is
        // asked once where it goes ('save as'), and SAVE then rewrites that file.
        internal bool SaveNow()
        {
            if (saving || mode == "") return false;
            if (namedPath.Length > 0 && mode == "film" && !FitsFilm(Formats.ExtOf(namedPath))) namedPath = "";
            bool original = namedPath.Length == 0;
            string target = original ? Original() : namedPath;
            if (target.Length == 0) return SaveAs();
            if (OddName(target))
            {
                // a name ending in a dot or a space: much of Windows reads it as another file's name. SAVE asks where
                Log("save: " + target + " ends in a dot or a space: asked like save as");
                if (testing) { Say(2, Lang.T("this name ends in a dot or a space, which Windows mixes up with another name: use 'save as'")); return false; }
                return SaveAs();
            }
            if (original && !dirty) { Say(0, Lang.T("nothing was changed: there is nothing to save")); return false; }
            if (original && !replaceOk && !pendingReplace)
            {
                pendingReplace = true;
                Say(2, Lang.F("save REPLACES {0} with the edited one (the old one goes to the Recycle Bin): press it again  ·  'save as' keeps both", IOPath.GetFileName(target)));
                Buttons();
                return false;
            }
            if (original) replaceOk = true;
            pendingReplace = false;
            return SaveTo(target);
        }

        // the kinds of file the film can be saved as: its own kind, and (when it has pictures and is not a fast cut) mp4 or gif
        bool FitsFilm(string ext)
        {
            if (ext == Render.OutExt(proj)) return true;
            return !proj.SoundOnly && !(proj.Fast && proj.CanBeFast) && (ext == "mp4" || ext == "gif");
        }

        // SAVE AS: a new file, where and under the name the user says. SAVE then goes there too.
        internal bool SaveAs()
        {
            if (saving || mode == "") return false;
            if (testing) { Say(2, Lang.T("save as needs a place")); return false; }
            StopPlaying();
            string ext = DocExt, dir = DocDir;
            string suggested = namedPath.Length > 0 ? IOPath.GetFileName(namedPath) : IOPath.GetFileName(Unique(dir, DocName + (Sources().Any() ? " (edited)" : ""), ext));
            var d = new Microsoft.Win32.SaveFileDialog { Title = Lang.T("save as a new file"), OverwritePrompt = true, AddExtension = true, DefaultExt = "." + ext, FileName = suggested };
            try { if (Directory.Exists(dir)) d.InitialDirectory = dir; } catch { }
            string[] kinds = { "png", "jpg", "webp", "gif", "bmp", "tiff", "avif" };
            bool both = mode == "film" && FitsFilm("mp4") && FitsFilm("gif");
            d.Filter = mode == "picture" ? "PNG|*.png|JPEG|*.jpg|WebP|*.webp|GIF|*.gif|BMP|*.bmp|TIFF|*.tiff|AVIF|*.avif"
                     : both ? Lang.T("MP4 video") + "|*.mp4|" + Lang.T("GIF (no sound, best for a few seconds)") + "|*.gif" : ext.ToUpperInvariant() + "|*." + ext;
            if (mode == "picture") d.FilterIndex = 1 + Math.Max(0, Array.IndexOf(kinds, ext));
            else if (both) d.FilterIndex = ext == "gif" ? 2 : 1;
            if (d.ShowDialog(this) != true) return false;
            return SaveAsTo(d.FileName);
        }

        internal bool SaveAsTo(string path)
        {
            if (saving || mode == "") return false;
            string ext = Formats.ExtOf(path);
            bool fits = mode == "picture" ? new[] { "png", "jpg", "jpeg", "jfif", "webp", "gif", "bmp", "tiff", "tif", "avif" }.Contains(ext) : FitsFilm(ext);
            if (!fits) path += "." + DocExt;
            namedPath = IOPath.GetFullPath(path);
            pendingReplace = false;
            return SaveTo(namedPath);
        }

        // true = no other program holds this file (it can be opened alone)
        static bool Alone(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { } return true; }
            catch (FileNotFoundException) { return true; }
            catch { return false; }
        }

        // a line in logs\save.txt: every step of a save, written before it is done (for whoever looks into it later)
        internal static void Log(string text)
        {
            try
            {
                string d = IOPath.Combine(AppPaths.Data, "logs");
                Directory.CreateDirectory(d);
                File.AppendAllText(IOPath.Combine(d, "save.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\r\n");
            }
            catch { }
        }

        // a file whose content changed: what was remembered about it is forgotten
        void Forget(string path)
        {
            foreach (string k in thumbs.Keys.Where(k => k.Contains(path)).ToList()) thumbs.Remove(k);
            proxies.Remove(path);
            needsProxy.Remove(path);
            loadedPath = "";
            loaded = -1;
        }

        void Saved(string final, string target, string note, string facts)
        {
            bool inPlace = string.Equals(final, target, StringComparison.OrdinalIgnoreCase);
            bool wasSource = Sources().Any(s => string.Equals(s, final, StringComparison.OrdinalIgnoreCase));
            dirty = false; warned = false; pendingReplace = false;
            if (!inPlace && string.Equals(target, namedPath, StringComparison.OrdinalIgnoreCase)) namedPath = "";
            long size = 0;
            try { size = new FileInfo(final).Length; } catch { }
            string line = !inPlace && note.Length > 0 ? note + "  ·  " + Fmt.Size(size)        // kept next to it: what happened comes first
                        : (wasSource ? Lang.F("saved over the original: {0}", IOPath.GetFileName(final)) : Lang.F("saved: {0}", IOPath.GetFileName(final))) + "  ·  " + facts + "  ·  " + Fmt.Size(size) + (note.Length > 0 ? "  ·  " + note : "");
            savedPath = final;
            if (wasSource)
            {
                // what is on screen is now the file as it was saved (the version before is in the Recycle Bin, not here)
                Forget(final);
                if (!Reopen(final))
                {
                    // it cannot be read back at this moment: the old edit is NOT left on screen over the new file (its
                    // clips would show the new file with the old sizes and crop); the screen is emptied, and it is tried
                    // again for a few seconds
                    ShowNothing();
                    Say(2, Lang.F("saved: {0}, but it cannot be read back right now (another program has it): it opens again in a moment", IOPath.GetFileName(final)));
                    Buttons();
                    ReopenLater(final, inPlace ? 1 : 2, line);
                    return;
                }
                savedPath = final;          // opening forgets the last saved file: this one is it
            }
            Say(inPlace ? 1 : 2, line);
            Buttons();
        }

        // opens the saved file in place of the edit; false = it cannot be read (yet), and nothing changed on screen
        internal Func<string, bool> readable;      // the tests: "this file cannot be read right now"
        bool Reopen(string path)
        {
            try
            {
                if (readable != null && !readable(path)) return false;
                if (mode == "picture")
                {
                    Imaging.Load(path);
                    StartPicture(path);
                    return picPath == path;
                }
                MediaInfo m = Prober.Read(path);
                if (m.Error.Length > 0 || m.Kind == Kind.Unknown || m.Kind == Kind.Subtitle) return false;
                OpenFiles(new[] { path }, true);
                return mode == "film" && proj.Clips.Count == 1 && string.Equals(proj.Clips[0].Path, path, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        void ShowNothing()
        {
            StopPlaying();
            try { Player.Stop(); Player.Close(); Player.Source = null; } catch { }
            loadedPath = ""; loaded = -1;
            undo.Clear(); redo.Clear();
            dirty = false; warned = false; pendingReplace = false; namedPath = "";
            proj = new Project();
            picPath = ""; picFull = picSmall = null;
            sel = selSound = selOver = -1; cropping = false;
            mode = "";
            Changed();
        }

        async void ReopenLater(string path, int level, string line)
        {
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(250);
                if (mode != "" || saving) return;              // something else was opened meanwhile
                if (Reopen(path)) { savedPath = path; Say(level, line); Buttons(); return; }
            }
            savedPath = path;
            Say(2, Lang.F("saved: {0}, but it cannot be read back: another program holds it. open it again in a moment (it is whole)", IOPath.GetFileName(path)));
            Buttons();
        }

        // Makes the result under an unfinished name next to where it goes, then puts it in place (see LandAsync).
        internal bool SaveTo(string target)
        {
            if (saving || mode == "") return false;
            StopPlaying();
            string dir = IOPath.GetDirectoryName(target), name = IOPath.GetFileNameWithoutExtension(target), ext = Formats.ExtOf(target);
            if (mode == "picture")
            {
                if (ext == "jpeg" || ext == "jfif") ext = "jpg";
                if (ext == "tif") ext = "tiff";
                string temp = IOPath.Combine(dir, name + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6) + "." + ext);
                BitmapSource b;
                try
                {
                    b = ResultPicture();
                    Journal.Begin(temp, target);
                    Imaging.Save(b, temp, picPath.Length > 0 && Imaging.Family(picPath) == Imaging.Family(target) ? picKeep : null);
                }
                catch (Exception ex)
                {
                    try { if (temp.Contains(PartMark) && File.Exists(temp)) File.Delete(temp); } catch { }
                    Journal.Done(temp);
                    Say(3, Lang.F("could not save it: {0}. try again, or use 'save as'", Plain(ex)));
                    return false;
                }
                saving = true;
                savePart = temp;
                Buttons();
                LandAndSay(temp, target, dir, name, ext, b.PixelWidth + " x " + b.PixelHeight, "picture");
                return true;
            }

            Project p = proj.Clone();
            if (p.Clips.Count == 0 || p.Length < 0.05) { Say(2, Lang.T("there is nothing to save")); return false; }
            if (!wordsWarned)
            {
                string cannot = p.Overs.Where(v => v.IsText).Select(v => Render.Undrawable(v.Text)).FirstOrDefault(x => x.Length > 0);
                if (cannot != null) { wordsWarned = true; Say(2, Lang.F("{0}: press save again to save anyway", cannot)); return false; }
            }
            string part = IOPath.Combine(dir, name + PartMark + Guid.NewGuid().ToString("N").Substring(0, 6) + "." + ext);
            string useCard = set.UseCard ? card : "";
            List<string> args;
            try { args = Render.Args(p, part, useCard); }
            catch (Exception ex) { Say(3, Lang.F("could not save it: {0}", Plain(ex))); return false; }
            savePart = part;
            saving = true;
            stopSave = false;
            closeAskedAt = DateTime.MinValue;
            savedPath = "";
            SaveBar.Value = 0;
            try { Taskbar.ProgressState = TaskbarItemProgressState.Normal; Taskbar.ProgressValue = 0; } catch { }
            Log("save: " + target + "  ·  " + p.Clips.Count + " clip(s), " + p.Length.ToString("0.000", CultureInfo.InvariantCulture) + " s  ·  "
                + string.Join("  ·  ", p.Clips.Select((c, i) => "clip " + (i + 1) + " " + IOPath.GetFileName(c.Path) + " from " + c.In.ToString("0.000", CultureInfo.InvariantCulture)
                    + " to " + c.Out.ToString("0.000", CultureInfo.InvariantCulture) + " = " + c.Length.ToString("0.000", CultureInfo.InvariantCulture) + " s")));
            Say(0, Lang.F("saving {0} of video…", Clock(p.Length)));
            Buttons();
            RenderAndLand(p, args, part, target, dir, name, ext, useCard);
            return true;
        }

        bool wordsWarned;                           // "these words cannot be drawn" was said once: the next save goes on

        // one render of the video into its part file; the window stays alive
        Task<Ffmpeg.Result> RenderOnce(List<string> args, double length, Stopwatch clock)
        {
            return Task.Run(() => Ffmpeg.Run(args, pr => saveProc = pr, (seconds, size, speed) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!saving || stopSave) return;
                double pct = Math.Max(0, Math.Min(100, 100 * seconds / length));
                SaveBar.Value = pct;
                try { Taskbar.ProgressValue = pct / 100; } catch { }
                double left = pct > 3 ? clock.Elapsed.TotalSeconds * (100 - pct) / pct : 0;
                if ((DateTime.Now - escAsked).TotalSeconds <= 3 || (DateTime.Now - closeAskedAt).TotalSeconds <= 6) return;     // the question stays readable
                LastLine.Text = left >= 3 ? Lang.F("saving  {0}  ·  about {1} left", Lang.Pct(pct.ToString("0", CultureInfo.InvariantCulture)), Fmt.Time(left)) : Lang.F("saving  {0}", Lang.Pct(pct.ToString("0", CultureInfo.InvariantCulture)));
            }))));
        }

        internal string forceCardFail = "";        // the tests: the card that "fails" (its encode is made to fail)

        async void RenderAndLand(Project p, List<string> args, string part, string target, string dir, string name, string ext, string useCard)
        {
            var clock = Stopwatch.StartNew();
            double length = p.Length;
            string cardNote = "";
            Ffmpeg.Result r = null;
            bool ok = false;
            try
            {
                Journal.Begin(part, target);
                r = await RenderOnce(args, length, clock);
                ok = !stopSave && r.ExitCode == 0 && File.Exists(part) && new FileInfo(part).Length > 0 && !(useCard.Length > 0 && useCard == forceCardFail);
                if (!ok && !stopSave && useCard.Length > 0)
                {
                    // the graphics card could not make it (an older card, another maker, a very wide picture): once more on
                    // the processor, and say so
                    string lastLine = (r.Errors ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
                    Log("save: the graphics card (" + useCard + ") could not make it: " + lastLine + " | once more on the processor");
                    try { if (part.Contains(PartMark) && File.Exists(part)) File.Delete(part); } catch { }
                    SaveBar.Value = 0;
                    r = await RenderOnce(Render.Args(p, part, ""), length, clock);
                    ok = !stopSave && r.ExitCode == 0 && File.Exists(part) && new FileInfo(part).Length > 0;
                    if (ok) cardNote = Lang.T("made by the processor (the graphics card could not make it)");
                }
            }
            catch (Exception ex) { Log("save: the render could not run: " + ex.Message); ok = false; }
            saveProc = null;
            if (!ok)
            {
                saving = false;
                savePart = "";
                try { if (part.Contains(PartMark) && File.Exists(part)) File.Delete(part); } catch { }
                Journal.Done(part);
                if (stopSave) Say(2, Lang.T("stopped: nothing was saved, the unfinished file is gone"));
                else
                {
                    string why = r == null ? "the saving program could not start" : (r.Errors ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
                    if (why.Length > 120) why = why.Substring(0, 120) + "…";
                    Log("save failed: " + why);         // the log stays English
                    if (r == null) why = Lang.T("the saving program could not start");
                    Say(3, why.Length > 0 ? Lang.F("could not save it (the converter said: {0}). try again, or use 'save as'", why) : Lang.T("could not save it. try again, or use 'save as'"));
                }
                try { Taskbar.ProgressState = TaskbarItemProgressState.None; } catch { }
                Buttons();
                return;
            }
            // the player lets go of the file that may be about to be replaced
            try { Player.Close(); Player.Source = null; Music.Close(); Music.Source = null; } catch { }
            loadedPath = ""; loaded = -1; musicPath = ""; pendingPos = -1; loadingMedia = false;
            LandAndSay(part, target, dir, name, ext, Clock(length) + Lang.F("  ·  in {0}", Fmt.Time(clock.Elapsed.TotalSeconds)) + (cardNote.Length > 0 ? "  ·  " + cardNote : ""), "video");
        }

        // puts the finished part in place and says what happened; a "death" in a test leaves the disk exactly as it is
        async void LandAndSay(string part, string target, string dir, string name, string ext, string facts, string kind)
        {
            string final = null, note = "";
            string failed = "", failedEn = "";
            try
            {
                if (stopSave) throw new OperationCanceledException();
                var res = await LandAsync(part, target);
                final = res.final; note = res.note;
            }
            catch (Died) { saving = false; savePart = ""; lastDeath = true; Buttons(); return; }
            catch (Exception ex) { failed = ex is OperationCanceledException ? "" : Plain(ex); failedEn = ex is OperationCanceledException ? "" : PlainEn(ex); }
            saving = false;
            savePart = "";
            if (final != null && !final.Contains(PartMark)) { Saved(final, target, note, facts); }
            else if (failed.Length == 0 && final == null)
            {
                // stopped while it waited for its place: nothing is replaced, the unfinished file goes
                try { if (part.Contains(PartMark) && File.Exists(part)) File.Delete(part); } catch { }
                Journal.Done(part);
                Say(2, Lang.T("stopped: nothing was saved, the unfinished file is gone"));
            }
            else
            {
                // made, but it could not get its name: it is never thrown away, and gets a real name
                string kept = File.Exists(part) ? await AsideAsync(part, dir, name, ext) : final ?? "";
                savedPath = kept;
                Log("save: " + failedEn + " | kept as " + kept);
                string made = kind == "picture" ? Lang.T("the picture is made but could not be put in place") : Lang.T("the video is made but could not be put in place");
                Say(3, Lang.F(File.Exists(target) ? Lang.K("{0}{1}: it is kept as {2}. the original is untouched") : Lang.K("{0}{1}: it is kept as {2}"), made, failed.Length > 0 ? " (" + failed + ")" : "", IOPath.GetFileName(kept)));
            }
            try { Taskbar.ProgressState = TaskbarItemProgressState.None; } catch { }
            Buttons();
            if (!testing) { try { if (!IsActive) Native.FlashUntilFront(new WindowInteropHelper(this).Handle); } catch { } }
        }

        internal bool lastDeath;                    // the tests: the last save "died" on the way

        // ------------------------------------------------------------------------------------------------ keys, closing

        void OnKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            if (drag != "" || overDrag != "" || cropDrag != "") { e.Handled = true; return; }      // not in the middle of a drag
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool film = mode == "film";
            double step = shift ? 1 : 1 / (film ? proj.Fps : 25);
            Key k = e.Key;
            if (ctrl && k == Key.Z) Undo();
            else if (ctrl && k == Key.Y) Redo();
            else if (ctrl && shift && k == Key.S) SaveAs();
            else if (ctrl && k == Key.S) SaveNow();
            else if (ctrl && k == Key.O) OnOpen(this, null);
            else if (ctrl && k == Key.V) Paste();
            else if (ctrl && k == Key.C) CopyPicture();
            else if (ctrl && k == Key.D && film) Duplicate();
            else if (ctrl && k == Key.Left && film) { StopPlaying(); SeekTo(CutNear(false)); }
            else if (ctrl && k == Key.Right && film) { StopPlaying(); SeekTo(CutNear(true)); }
            else if (ctrl) return;
            else if (k == Key.Escape)
            {
                if (MorePop.IsOpen) MorePop.IsOpen = false;
                else if (!saving && !cropping && !pendingReplace && (selOver >= 0 || selSound >= 0)) { selOver = -1; selSound = -1; Changed(); }     // esc with nothing running: unselect
                else if (saving) EscWhileSaving();
                else if (pendingReplace) { pendingReplace = false; Say(0, ""); Buttons(); }
                else if (cropping) SetCrop(false);
            }
            else if (mode == "picture" && (k == Key.Left || k == Key.PageUp)) StepPicture(-1);
            else if (mode == "picture" && (k == Key.Right || k == Key.PageDown)) StepPicture(1);
            else if (!film) return;
            else if (k == Key.Space) TogglePlay();
            else if (k == Key.S) SplitHere();
            else if (k == Key.I) StartHere();
            else if (k == Key.O) EndHere();
            else if (k == Key.Delete) RemoveSelected();
            else if (k == Key.Left) { StopPlaying(); SeekTo(time - step); }
            else if (k == Key.Right) { StopPlaying(); SeekTo(time + step); }
            else if (k == Key.Up) { StopPlaying(); SeekTo(CutNear(false)); }
            else if (k == Key.Down) { StopPlaying(); SeekTo(CutNear(true)); }
            else if (k == Key.Home) { StopPlaying(); SeekTo(0); }
            else if (k == Key.End) { StopPlaying(); SeekTo(proj.Length); }
            else if (k == Key.Add || k == Key.OemPlus) ZoomBy(1.3, time * Pps - scroll);
            else if (k == Key.Subtract || k == Key.OemMinus) ZoomBy(1 / 1.3, time * Pps - scroll);
            else if (k == Key.D0 || k == Key.NumPad0) ZoomBy(0, 0);
            else return;
            e.Handled = true;
        }

        // Esc while saving only asks; a second esc within 3 seconds stops (a stray esc must not throw the work away)
        DateTime escAsked = DateTime.MinValue;
        internal void EscWhileSaving()
        {
            if (!saving) return;
            if ((DateTime.Now - escAsked).TotalSeconds <= 3) { escAsked = DateTime.MinValue; StopSaving(); return; }
            escAsked = DateTime.Now;
            Say(2, Lang.T("press esc again to stop saving (nothing unfinished is left behind)"));
        }

        // The folder for previews and small pictures. true = it is gone.
        bool DropTemp()
        {
            try { if (Directory.Exists(tempDir) && IOPath.GetFileName(tempDir).StartsWith("cutter-")) Directory.Delete(tempDir, true); } catch { }
            return !Directory.Exists(tempDir);
        }

        // Such folders left by a Cutter that is no longer running (it was ended the hard way) are taken away at the next start.
        static void SweepOld()
        {
            try
            {
                foreach (string d in Directory.GetDirectories(IOPath.GetTempPath(), "cutter-*"))
                {
                    Match m = Regex.Match(IOPath.GetFileName(d), @"^cutter-(\d+)-[0-9a-f]{6}$");
                    if (!m.Success) continue;
                    int pid;
                    if (!int.TryParse(m.Groups[1].Value, out pid) || pid == Environment.ProcessId) continue;
                    bool alive = false;
                    try
                    {
                        using (Process p = Process.GetProcessById(pid))
                            alive = p.ProcessName.Equals("Cutter", StringComparison.OrdinalIgnoreCase) || p.ProcessName.StartsWith("Underscore", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                    if (!alive) try { Directory.Delete(d, true); } catch { }
                }
            }
            catch { }
        }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (saving && !testing && (DateTime.Now - closeAskedAt).TotalSeconds > 6)
            {
                closeAskedAt = DateTime.Now;
                e.Cancel = true;
                Say(2, Lang.T("the video is still being saved: close again to stop it (nothing unfinished is left behind)"));
                return;
            }
            if (!saving && !MayLeave(Lang.K("close"))) { e.Cancel = true; return; }
            if (!testing)
            {
                try
                {
                    set.WinMax = WindowState == WindowState.Maximized;
                    Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                    if (!b.IsEmpty && !double.IsNaN(b.Left) && b.Width >= 200 && b.Height >= 200)
                    {
                        set.WinW = b.Width; set.WinH = b.Height;
                        set.WinLeft = b.Left; set.WinTop = b.Top; set.WinPlaced = true;
                    }
                    set.Save();
                }
                catch { }
            }
            StopPlaying();
            if (saving)
            {
                // the engine is stopped and its unfinished file goes: the window will not be there to do it later
                Process p = saveProc;
                StopSaving();
                try { if (p != null) p.WaitForExit(4000); } catch { }
                try { if (savePart.Contains(PartMark) && File.Exists(savePart)) File.Delete(savePart); } catch { }
            }
            lock (helpers)
                foreach (Process h in helpers)
                    try { if (!h.HasExited) { h.Kill(true); h.WaitForExit(2000); } } catch { }
            try { Player.Stop(); Player.Close(); Player.Source = null; Music.Stop(); Music.Close(); Music.Source = null; } catch { }
            loadedPath = ""; loaded = -1; musicPath = "";
            DropTemp();         // when the player has not let go yet, the next start takes it away (SweepOld)
        }

        // ------------------------------------------------------------------------------------------------ pictures and self-checks (off screen)

        void OffScreen()
        {
            testing = true;
            WindowState = WindowState.Normal;
            Width = defW; Height = defH;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
        }

        static bool Sample(params string[] args)
        {
            var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            full.AddRange(args);
            return Ffmpeg.Capture(full, 120000).ExitCode == 0;
        }

        static BitmapSource LoadNow(string png)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(png);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }

        // Cutter.exe --shot <png> empty | video | picture | more
        // The pictures of the window use films made on the spot by the engine: nothing from this PC is shown.
        public void Shot(string png, string state)
        {
            OffScreen();
            set = new Settings { Frozen = true };
            FrameworkElement what = Root;
            try
            {
                Directory.CreateDirectory(tempDir);
                string a = IOPath.Combine(tempDir, "holiday.mp4"), b = IOPath.Combine(tempDir, "beach walk.mp4"), m = IOPath.Combine(tempDir, "song.mp3"), pic = IOPath.Combine(tempDir, "portrait.png");
                if (state == "sound")
                {
                    string v = IOPath.Combine(tempDir, "interview.mp3"), j = IOPath.Combine(tempDir, "jingle.mp3");
                    Sample("-f", "lavfi", "-i", "anoisesrc=d=40:c=pink:a=0.95,volume='0.12+0.88*abs(sin(1.7*t)*sin(0.53*t))':eval=frame", "-c:a", "libmp3lame", v);
                    Sample("-f", "lavfi", "-i", "anoisesrc=d=12:c=brown:a=0.95,volume=2.5,tremolo=f=1.5:d=0.9", "-c:a", "libmp3lame", j);
                    OpenFiles(new[] { v, j }, true);
                    proj.Clips[0].In = 6; proj.Clips[0].Out = 31;
                    time = 9.2;
                    sel = 0;
                    foreach (Clip c in proj.Clips)
                    {
                        string t = IOPath.Combine(tempDir, "w" + proj.Clips.IndexOf(c) + ".png"), big = IOPath.Combine(tempDir, "W" + proj.Clips.IndexOf(c) + ".png");
                        if (Media.Wave(c.Path, 900, 56, "#4DD8FF", t)) thumbs["w|" + c.Path] = LoadNow(t);
                        if (Media.Wave(c.Path, 1600, 360, "#4DD8FF", big)) thumbs["W|" + c.Path] = LoadNow(big);
                    }
                    Changed();
                    Say(0, Lang.T("split (s) cuts the clip in two at the marker"));
                }
                else if (state == "video" || state == "more" || state == "keys" || state == "menu" || state == "top" || state == "add")
                {
                    Sample("-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=8", "-f", "lavfi", "-i", "sine=frequency=330:duration=8", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", a);
                    Sample("-f", "lavfi", "-i", "smptehdbars=size=1280x720:rate=30:duration=5", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", b);
                    Sample("-f", "lavfi", "-i", "sine=frequency=220:duration=9", "-c:a", "libmp3lame", m);
                    OpenFiles(new[] { a, b }, true);
                    time = 3.4;
                    AddSounds(new[] { m });
                    proj.Sounds[0].At = 1.5;
                    proj.Clips[0].In = 1.2;
                    selSound = -1;
                    sel = 0;
                    undo.Clear();
                    foreach (Clip c in proj.Clips)
                    {
                        string t = IOPath.Combine(tempDir, "t" + proj.Clips.IndexOf(c) + ".png");
                        if (Media.Thumb(c.Path, c.In + 1, 56, t)) thumbs["t|" + c.Path + "|" + Math.Round(c.In, 1).ToString(CultureInfo.InvariantCulture)] = LoadNow(t);
                    }
                    if (state == "top")
                    {
                        string logo = IOPath.Combine(tempDir, "logo.png");
                        Sample("-f", "lavfi", "-i", "testsrc=size=300x200", "-frames:v", "1", logo);
                        AddPictures(new[] { logo });
                        Over lo = proj.Overs[0];
                        lo.X = 0.2; lo.Y = 0.24; lo.Size = 0.22; lo.At = 2; lo.Len = 5; lo.Moves = true; lo.X2 = 0.78; lo.Y2 = 0.3;
                        AddWords(Lang.T("holiday 2026"));
                        proj.Overs[1].At = 2.6;
                        proj.Overs[1].Len = 3;
                        SelectOver(0);
                        time = 3.4;
                        undo.Clear();
                    }
                    Changed();
                    string f = IOPath.Combine(tempDir, "f.png");
                    var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                    args.AddRange(Render.FrameArgs(proj, time, f, 720));
                    if (Ffmpeg.Capture(args, 30000).ExitCode == 0) { Exact.Source = LoadNow(f); Exact.Visibility = Visibility.Visible; }
                    Player.Visibility = Visibility.Collapsed;
                    Say(0, Lang.T("split (s) cuts the clip in two at the marker"));
                    if (state == "more" || state == "keys" || state == "menu" || state == "add")
                    {
                        if (state == "more") { proj.Clips[0].Look = "warm"; proj.Clips[0].Fx = "grain,edges"; }
                        MorePop.Tag = state == "more" ? "effects" : state;
                        FillMore();
                        var panel = (UIElement)MoreHost.Content;
                        MoreHost.Content = null;
                        var stack = new StackPanel();
                        stack.Children.Add(new TextBlock { Text = MoreTitle.Text, Foreground = Ink.Dim, Margin = new Thickness(0, 0, 0, 4) });
                        stack.Children.Add(panel);
                        var frame = new Border { Background = Ink.Panel, BorderBrush = (Brush)FindResource("LineHi"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 18, 8), Child = stack, HorizontalAlignment = HorizontalAlignment.Left };
                        TextElement.SetFontFamily(frame, FontFamily);
                        TextElement.SetFontSize(frame, FontSize);
                        TextElement.SetForeground(frame, Foreground);
                        frame.Measure(new Size((MorePop.Child as Border)?.MaxWidth ?? 760, double.PositiveInfinity));
                        frame.Arrange(new Rect(frame.DesiredSize));
                        what = frame;
                    }
                }
                else if (state == "picture")
                {
                    Sample("-f", "lavfi", "-i", "testsrc2=size=1600x1000", "-frames:v", "1", pic);
                    StartPicture(pic);
                    cropShape = "1:1";
                    cropping = true;
                    ApplyShape();
                    picEdit.Look = "vivid";
                    Changed();
                }
            }
            catch { }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 0;
                try
                {
                    UpdateLayout();
                    if (what == Root && mode != "") { Changed(); UpdateLayout(); }
                    what.UpdateLayout();
                    const double scale = 1.25;
                    var bmp = new RenderTargetBitmap((int)(what.ActualWidth * scale), (int)(what.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(what);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = File.Create(png)) enc.Save(fs);
                }
                catch (Exception ex)
                {
                    code = 1;
                    try { File.WriteAllText(png + ".error.txt", ex.ToString()); } catch { }
                }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                Application.Current.Shutdown(code);
            }));
        }

        // a picture of an element as it is drawn right now
        static BitmapSource Grab(FrameworkElement el)
        {
            int w = Math.Max(1, (int)el.ActualWidth), h = Math.Max(1, (int)el.ActualHeight);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.Fill }, null, new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        // how much of two pictures is not the same thing: both are cut into 12 x 12 fields, a field counts when its
        // average colour is far off. 0 = the same picture, 1 = nothing alike.
        static double Differs(BitmapSource a, BitmapSource b)
        {
            const int n = 12;
            Func<BitmapSource, double[]> fields = src =>
            {
                var f = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = f.PixelWidth, h = f.PixelHeight, stride = w * 4;
                byte[] px = new byte[stride * h];
                f.CopyPixels(px, stride, 0);
                double[] mean = new double[n * n * 3];
                for (int gy = 0; gy < n; gy++)
                    for (int gx = 0; gx < n; gx++)
                    {
                        // the middle of each field only: the edges between two colours do not count
                        int x0 = (int)((gx + 0.25) * w / n), x1 = Math.Max(x0 + 1, (int)((gx + 0.75) * w / n)), y0 = (int)((gy + 0.25) * h / n), y1 = Math.Max(y0 + 1, (int)((gy + 0.75) * h / n));
                        double r = 0, g = 0, bl = 0;
                        int count = 0;
                        for (int y = y0; y < y1 && y < h; y += 2)
                            for (int x = x0; x < x1 && x < w; x += 2)
                            {
                                int i = y * stride + x * 4;
                                bl += px[i]; g += px[i + 1]; r += px[i + 2];
                                count++;
                            }
                        if (count == 0) count = 1;
                        int k = (gy * n + gx) * 3;
                        mean[k] = r / count; mean[k + 1] = g / count; mean[k + 2] = bl / count;
                    }
                return mean;
            };
            double[] ma = fields(a), mb = fields(b);
            int off = 0;
            for (int k = 0; k < n * n; k++)
                if (Math.Abs(ma[k * 3] - mb[k * 3]) > 70 || Math.Abs(ma[k * 3 + 1] - mb[k * 3 + 1]) > 70 || Math.Abs(ma[k * 3 + 2] - mb[k * 3 + 2]) > 70) off++;
            return off / (double)(n * n);
        }

        async Task<bool> Until(Func<bool> what, int seconds)
        {
            var t = Stopwatch.StartNew();
            while (!what() && t.Elapsed.TotalSeconds < seconds) await Task.Delay(40);
            return what();
        }

        // Cutter.exe --playtest <folder> <resultFile> : what the window test cannot see: Windows' own player really plays the
        // films (off screen, without sound), the exact picture arrives when it stops, a preview copy is made when needed.
        public async void PlayTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                string W = IOPath.GetFullPath(folder);
                TestFolder.Fresh(W);
                AppPaths.Use(IOPath.Combine(W, "data"));
                Func<string, string> P = n => IOPath.Combine(W, n);
                bool ok = Sample("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=6", "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("trip.mp4"));
                ok &= Sample("-f", "lavfi", "-i", "smptehdbars=size=640x360:rate=25:duration=3", "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", P("second.mp4"));
                ok &= Sample("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=3", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("flat.mp4"));
                ok &= Sample("-display_rotation", "-90", "-i", P("flat.mp4"), "-c", "copy", P("phone.mp4"));
                ok &= Sample("-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25:duration=3", "-c:v", "libvpx-vp9", "-b:v", "300k", P("web.webm"));
                ok &= Sample("-f", "lavfi", "-i", "sine=frequency=220:duration=8", "-c:a", "libmp3lame", P("song.mp3"));
                check("test files made", ok, "");

                OffScreen();
                testing = false;                 // the real player this time
                quiet = true;
                set = new Settings { Frozen = true };
                card = "";
                await Task.Delay(100);

                OpenFiles(new[] { P("trip.mp4") }, true);
                bool shown = await Until(() => Exact.Visibility == Visibility.Visible && Exact.Source != null, 15);
                check("a film that is open and still shows one exact picture of it, made by the engine", shown && Player.Source != null, "");
                TogglePlay();
                bool moved = await Until(() => playing && time > 0.6, 12);
                int nw = Player.NaturalVideoWidth, nh = Player.NaturalVideoHeight;
                check("play: Windows' player shows the film and the marker moves with it", moved && nw == 640 && nh == 360 && Exact.Visibility != Visibility.Visible && PlayBtn.Content as string == "pause", time.ToString("0.00") + " s, " + nw + "x" + nh);
                TogglePlay();
                double stopped = time;
                await Task.Delay(400);
                bool again = await Until(() => Exact.Visibility == Visibility.Visible, 15);
                check("pause: the marker stays, the exact picture comes back", !playing && Math.Abs(time - stopped) < 0.01 && again && PlayBtn.Content as string == "play", "");

                // the moving picture (Windows' player, put in place by Place) must show the same part of the film as the exact one
                var setups = new (string name, Action<Clip> set, string frame, bool fill)[]
                {
                    ("plain", c => { }, "", true),
                    ("cropped", c => { c.CropX = 0.1; c.CropY = 0.2; c.CropW = 0.5; c.CropH = 0.6; }, "", true),
                    ("turned right", c => { c.Turns = 1; }, "", true),
                    ("turned left and mirrored", c => { c.Turns = 3; c.Mirror = true; }, "", true),
                    ("upright video, filled", c => { }, "9:16", true),
                    ("square video, bars", c => { }, "1:1", false),
                    ("upright video, cropped and turned", c => { c.Turns = 1; c.CropX = 0.2; c.CropY = 0.1; c.CropW = 0.6; c.CropH = 0.5; }, "9:16", true),
                };
                var apartBy = new List<string>();
                bool alike = true;
                BitmapSource plainExact = null;
                double other = 0;
                foreach (var st in setups)
                {
                    Clip c0 = proj.Clips[0];
                    c0.Turns = 0; c0.Mirror = false; c0.CropX = c0.CropY = 0; c0.CropW = c0.CropH = 1;
                    st.set(c0);
                    proj.Frame = st.frame;
                    proj.Fill = st.fill;
                    time = 2;
                    Changed();
                    bool ready = await Until(() => Exact.Visibility == Visibility.Visible && !loadingMedia && Player.NaturalVideoWidth > 0, 20);
                    await Task.Delay(200);
                    BitmapSource exact = Grab(Viewport);
                    Exact.Visibility = Visibility.Collapsed;
                    await Task.Delay(450);
                    BitmapSource moving = Grab(Viewport);
                    double off = ready ? Differs(exact, moving) : 1;
                    if (off > 0.12) alike = false;
                    if (st.name == "plain") plainExact = exact;
                    if (st.name == "turned left and mirrored") other = Differs(plainExact, moving);      // the test itself must tell two different pictures apart
                    apartBy.Add(st.name + " " + (off * 100).ToString("0") + "%");
                }
                check("the moving preview shows the same part of the picture as the saved film will: plain, cropped, turned, mirrored, in another shape with fill or bars", alike && other > 0.4, string.Join(", ", apartBy) + "; a different picture: " + (other * 100).ToString("0") + "%");
                Clip back0 = proj.Clips[0];
                back0.Turns = 0; back0.Mirror = false; back0.CropX = back0.CropY = 0; back0.CropW = back0.CropH = 1;
                proj.Frame = ""; proj.Fill = true;
                Changed();

                OpenFiles(new[] { P("second.mp4") }, false);
                SeekTo(5.4);
                TogglePlay();
                bool crossed = await Until(() => playing && loaded == 1 && time > 6.3, 15);
                check("two clips: playing runs from the end of the first into the second", crossed, "clip " + loaded + " at " + time.ToString("0.00"));
                bool ended = await Until(() => !playing, 15);
                check("the film stops by itself at its end", ended && Math.Abs(time - proj.Length) < 0.05, time.ToString("0.00") + " of " + proj.Length.ToString("0.00"));

                proj.Clips[1].Gap = 1;
                Changed();
                SeekTo(5.6);
                TogglePlay();
                bool going = await Until(() => playing && !loadingMedia && time > 5.65, 8);
                string dbg = "stumbles " + stumbles.Values.Sum() + (lastStumble.Length > 0 ? " (" + lastStumble + ")" : "") + " from " + time.ToString("0.00") + " playing " + playing + " loading " + loadingMedia + " pos " + Player.Position.TotalSeconds.ToString("0.00") + " open " + Player.NaturalDuration.HasTimeSpan + " pending " + pendingPos + " loaded " + loaded + " src " + (Player.Source == null ? "-" : IOPath.GetFileName(Player.Source.LocalPath)) + " timer " + playTimer.IsEnabled;
                bool rightPlace = going && time < 6.5;          // it plays on from where the marker was put, in a file that had to be opened again
                bool black = await Until(() => playing && inGap && Player.Visibility != Visibility.Visible, 8);
                Width += 220;
                Height += 160;
                bool onward = await Until(() => playing && !inGap && loaded == 1 && time > 7.3, 10);
                Rect onStage = Viewport.TransformToAncestor(Stage).TransformBounds(new Rect(0, 0, Viewport.Width, Viewport.Height));
                Rect video = Player.TransformToAncestor(Viewport).TransformBounds(new Rect(0, 0, Player.Width, Player.Height));
                double room = Math.Min(Stage.ActualHeight, Stage.ActualWidth * Viewport.Height / Viewport.Width);
                bool fills = Math.Abs(onStage.Height - room) < 3 && Math.Abs(video.Width - Viewport.Width) < 2 && Math.Abs(video.Height - Viewport.Height) < 2 && Math.Abs(video.X) < 2 && Math.Abs(video.Y) < 2;
                if (playing) TogglePlay();
                proj.Clips[1].Gap = 0;
                Changed();
                check("where a clip was moved away the preview is black and the clock runs on, then the next clip plays", rightPlace && black && onward, rightPlace + " " + black + " " + onward + " at " + time.ToString("0.00") + " | " + dbg);
                check("the window made bigger while the film plays: the picture fills the stage, the video fills the picture", fills, onStage.Width.ToString("0") + "x" + onStage.Height.ToString("0") + " in a stage of " + Stage.ActualWidth.ToString("0") + "x" + Stage.ActualHeight.ToString("0") + ", video " + video.ToString());

                SeekTo(0.5);
                AddSounds(new[] { P("song.mp3") });
                Func<string> state = () => "playing " + playing + " loading " + loadingMedia + " time " + time.ToString("0.00") + " pos " + Player.Position.TotalSeconds.ToString("0.00")
                    + " src " + (Player.Source == null ? "-" : IOPath.GetFileName(Player.Source.LocalPath)) + " music " + (Music.Source == null ? "-" : IOPath.GetFileName(Music.Source.LocalPath))
                    + " pending " + pendingPos.ToString("0.00") + " loaded " + loaded + " timer " + playTimer.IsEnabled + " stumbles " + stumbles.Values.Sum() + (lastStumble.Length > 0 ? " (" + lastStumble + ")" : "") + " line '" + LastLine.Text + "'";
                TogglePlay();
                string pressed = state();
                var underClock = Stopwatch.StartNew();
                bool under = await Until(() => playing && Music.Source != null && time > 1.2, 12);
                double underWait = underClock.Elapsed.TotalSeconds;
                string atEnd = state();
                if (playing) TogglePlay();
                check("a sound under the film plays along with it", under, "waited " + underWait.ToString("0.00") + " s | at the press: " + pressed + " | then: " + atEnd);
                // play pressed in the very moment a sound is added (the clip under the marker still being opened): ten times,
                // never lost
                var pressWaits = new List<string>();
                int pressOk = 0;
                for (int k = 0; k < 10; k++)
                {
                    if (playing) TogglePlay();
                    double from = k % 2 == 0 ? 0.5 : 5.5;            // the other clip each time: the player must open another file
                    SeekTo(from);
                    AddSounds(new[] { P("song.mp3") });
                    TogglePlay();
                    var pc = Stopwatch.StartNew();
                    bool went = await Until(() => playing && Music.Source != null && time > from + 0.7, 12);
                    pressWaits.Add(pc.Elapsed.TotalSeconds.ToString("0.00") + (went ? "" : " LOST (" + state() + ")"));
                    if (went) pressOk++;
                    if (playing) TogglePlay();
                    Undo();
                }
                check("play pressed in the same moment a sound is added, 10 times: it always plays (a press while a file opens is never lost)", pressOk == 10, string.Join(", ", pressWaits));

                OpenFiles(new[] { P("web.webm") }, true);
                bool direct = Media.PlaysDirect(proj.Clips[0].Info);
                bool copied = await Until(() => { string v; return proxies.TryGetValue(P("web.webm"), out v) && v.Length > 1 && File.Exists(v); }, 60);
                TogglePlay();
                bool webPlays = await Until(() => playing && time > 0.5, 15);
                if (playing) TogglePlay();
                check("a film Windows' player cannot show gets a preview copy, and plays", !direct && copied && webPlays, "direct " + direct + ", copy " + copied + ", plays " + webPlays);

                OpenFiles(new[] { P("phone.mp4") }, true);
                MediaInfo ph = proj.Clips[0].Info;
                TogglePlay();
                bool phonePlays = await Until(() => playing && time > 0.5, 40) || await Until(() => { string v; return proxies.TryGetValue(P("phone.mp4"), out v) && v.Length > 1; }, 40);
                if (!playing) { TogglePlay(); phonePlays = await Until(() => playing && time > 0.5, 20); }
                bool upright = Player.NaturalVideoHeight > Player.NaturalVideoWidth;
                bool viaCopy = needsProxy.Contains(P("phone.mp4"));
                if (playing) TogglePlay();
                check("a video filmed upright (stored on its side) plays upright" + (viaCopy ? ", through a preview copy" : ""), ph.Height > ph.Width && phonePlays && upright, ph.Width + "x" + ph.Height + " shown as " + Player.NaturalVideoWidth + "x" + Player.NaturalVideoHeight);

                dirty = false;
                OnWindowClosing(this, new CancelEventArgs());        // what closing does (a real Close would end the test here)
                bool gone = await Until(() => DropTemp(), 8);
                check("closing takes its temporary folder away (at the latest once the player has let go of its file)", gone, tempDir);
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { check("play test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "PLAYTEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "PLAYTEST FAIL (" + bad + " failed)");
            try { File.WriteAllLines(resultFile, lines); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }

        // every element of kind T inside this one (the logical tree: no layout needed)
        static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
        {
            var todo = new Stack<DependencyObject>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                DependencyObject d = todo.Pop();
                if (d is T t && !ReferenceEquals(d, root)) yield return t;
                foreach (object o in LogicalTreeHelper.GetChildren(d)) if (o is DependencyObject c) todo.Push(c);
            }
        }

        // Cutter.exe --savetest <folder> <resultFile> : his first real save, again. A film like his (3440x1440, 60 a second,
        // 17 s, H.264 + AAC) is reframed to a square and SAVED over itself with the real player on screen, playing or not;
        // then saved as a new name and saved again onto that name. Each time: the result is where it belongs, no part file
        // is left, the film on screen plays (1440x1440), and the file plays in a fresh player.
        public async void SaveTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                string W = IOPath.GetFullPath(folder);
                TestFolder.Fresh(W);
                AppPaths.Use(IOPath.Combine(W, "data"));
                Func<string, string> P = n => IOPath.Combine(W, n);
                bool made = Environment.GetEnvironmentVariable("CUTTER_ONLY_SOUND") == "1" || Sample("-f", "lavfi", "-i", "testsrc2=size=3440x1440:rate=60:duration=17", "-f", "lavfi", "-i", "sine=frequency=440:duration=17",
                    "-c:v", "libx264", "-preset", "ultrafast", "-profile:v", "high", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("capture.mp4"));
                check("a film like his: 3440x1440, 60 a second, 17 s, H.264 + AAC", made, "");

                OffScreen();
                testing = false;                 // the real player, the real flow
                quiet = true;
                set = new Settings { Frozen = true };
                try { card = Media.Card() ?? ""; } catch { card = ""; }
                string bin = P("bin");
                Directory.CreateDirectory(bin);
                int binned = 0;
                recycle = f => { File.Move(f, IOPath.Combine(bin, (++binned) + " " + IOPath.GetFileName(f))); return ""; };
                binCount = f => Directory.GetFiles(bin).Length;
                await Task.Delay(100);

                // D. (first, in a window whose player never showed a video, as when Cutter is started with a sound) a sound
                // file: the time moves while it plays, and split cuts it where it stopped. mp3 and wav.
                Sample("-f", "lavfi", "-i", "sine=frequency=330:duration=8", "-c:a", "libmp3lame", P("tone.mp3"));
                Sample("-f", "lavfi", "-i", "sine=frequency=550:duration=8", P("tone.wav"));
                // as when Cutter.exe is started with a sound: a NEW window, the file handed to it the moment it is shown
                foreach (string tone in new[] { "tone.mp3", "tone.wav" })
                {
                    var w2 = new MainWindow();
                    w2.OffScreen();
                    w2.testing = false;
                    w2.quiet = false;           // not muted, as he uses it (the sound is made silent by its own loudness: 0)
                    w2.set = new Settings { Frozen = true };
                    w2.AddFromCommandLine(new[] { P(tone) });
                    if (w2.proj.Clips.Count > 0) w2.proj.Clips[0].Volume = 0;
                    var openClock = Stopwatch.StartNew();
                    await Until(() => w2.openedCount > 0, 30);
                    double openedIn = openClock.Elapsed.TotalSeconds;
                    await Task.Delay(300);
                    w2.TogglePlay();
                    bool runs2 = await Until(() => w2.playing && w2.time > 1.2, 12);
                    bool heard2 = !w2.loadingMedia && w2.Player.Position.TotalSeconds > 1;          // the player itself plays it (not only the clock)
                    string dbg2 = "opened " + w2.openedCount + " src " + (w2.Player.Source == null ? "-" : IOPath.GetFileName(w2.Player.Source.LocalPath)) + " vis " + w2.Player.Visibility + " time " + w2.time.ToString("0.00") + " loading " + w2.loadingMedia + " pos " + w2.Player.Position.TotalSeconds.ToString("0.00");
                    if (w2.playing) w2.TogglePlay();
                    bool split2 = w2.SplitHere();
                    check("D. started with a sound (" + tone + "): the time moves while it plays, and split cuts it at the marker", w2.proj.SoundOnly && openedIn < 2 && runs2 && heard2 && split2, "opened in " + openedIn.ToString("0.00") + " s | " + dbg2 + " | " + w2.LastLine.Text);
                    w2.dirty = false;
                    w2.Close();
                }
                foreach (string tone in new[] { "tone.mp3", "tone.wav" })
                {
                    OpenFiles(new[] { P(tone) }, true);
                    await Task.Delay(300);
                    TogglePlay();
                    bool soundRuns = await Until(() => playing && time > 1.2, 12);
                    bool heard = !loadingMedia && Player.Position.TotalSeconds > 1;
                    string soundDbg = "time " + time.ToString("0.00") + " loading " + loadingMedia + " pos " + Player.Position.TotalSeconds.ToString("0.00") + " " + lastStumble;
                    if (playing) TogglePlay();
                    bool soundSplit = SplitHere();
                    check("D. a sound (" + tone + ") plays with the time moving, and split cuts it at the marker", proj.SoundOnly && soundRuns && heard && soundSplit && proj.Clips.Count == 2, soundDbg + " | " + LastLine.Text);
                }

                if (Environment.GetEnvironmentVariable("CUTTER_ONLY_SOUND") == "1") goto done;          // a quick run of the sound checks alone

                // does the file play, in the window and in a fresh player of its own?
                Func<string, Task<string>> playsOnScreen = async (path) =>
                {
                    bool shows = string.Equals(proj.Clips.Count > 0 ? proj.Clips[0].Path : "", path, StringComparison.OrdinalIgnoreCase) || savedPath != path;
                    SeekTo(1);
                    if (!playing) TogglePlay();
                    bool moves = await Until(() => playing && time > 2.2 && Player.NaturalVideoWidth > 0, 20);
                    string seen = Player.NaturalVideoWidth + "x" + Player.NaturalVideoHeight;
                    if (playing) TogglePlay();
                    return moves ? seen : "did not play (" + seen + ", " + lastStumble + ")";
                };
                Func<string, Task<string>> playsFresh = async (path) =>
                {
                    var mp = new MediaPlayer { IsMuted = true };
                    bool open = false, failedOpen = false;
                    mp.MediaOpened += (s, e) => open = true;
                    mp.MediaFailed += (s, e) => failedOpen = true;
                    mp.Open(new Uri(path));
                    await Until(() => open || failedOpen, 20);
                    if (!open) { mp.Close(); return "would not open"; }
                    mp.Play();
                    bool on = await Until(() => mp.Position.TotalSeconds > 1, 15);
                    string seen = mp.NaturalVideoWidth + "x" + mp.NaturalVideoHeight + (on ? "" : " but did not move");
                    mp.Stop(); mp.Close();
                    return seen;
                };

                foreach (bool playingAtSave in new[] { true, false })
                {
                    string how = playingAtSave ? "playing" : "paused";
                    // ---- SAVE over the original
                    string orig = P("capture " + how + ".mp4");
                    File.Copy(P("capture.mp4"), orig);
                    replaceOk = false;
                    OpenFiles(new[] { orig }, true);
                    await Until(() => !loadingMedia && Player.Source != null, 15);
                    SetFrame("1:1");
                    if (playingAtSave) { TogglePlay(); await Until(() => playing && time > 0.8, 15); }
                    bool asked = !SaveNow();
                    if (playingAtSave && !playing) { TogglePlay(); await Until(() => playing, 10); }
                    bool started = SaveNow();
                    await Until(() => !saving, 300);
                    MediaInfo r = File.Exists(orig) ? Prober.Read(orig) : new MediaInfo { Error = "gone" };
                    string[] parts = Directory.GetFiles(W, "*" + PartMark + "*", SearchOption.AllDirectories);
                    string said = LastLine.Text;
                    bool shown = mode == "film" && proj.Clips.Count == 1 && string.Equals(proj.Clips[0].Path, orig, StringComparison.OrdinalIgnoreCase) && proj.Clips[0].Info.Width == 1440 && !proj.Clips[0].HasCrop && proj.Frame == "";
                    string screen = await playsOnScreen(orig);
                    string fresh = r.Error == "" ? await playsFresh(orig) : "-";
                    check("SAVE over the original (" + how + " when pressed): the square film takes its place, no part file, the screen plays it (1440x1440), a fresh player plays it",
                        asked && started && r.Error == "" && r.Width == 1440 && r.Height == 1440 && parts.Length == 0 && shown && screen == "1440x1440" && fresh == "1440x1440",
                        said + " | file " + (r.Error == "" ? r.Width + "x" + r.Height : r.Error) + " | parts " + parts.Length + " | shown " + shown + " | screen " + screen + " | fresh " + fresh);

                    // ---- SAVE AS a new name, then SAVE onto that name (his "123321")
                    string named = P("123321 " + how + ".mp4");
                    Do(() => proj.Clips[0].Mirror = true);
                    bool asStarted = SaveAsTo(named);
                    await Until(() => !saving, 300);
                    Do(() => proj.Clips[0].Mirror = false);
                    if (playingAtSave) { TogglePlay(); await Until(() => playing && time > 0.8, 15); }
                    bool again = SaveNow();
                    await Until(() => !saving, 300);
                    MediaInfo r2 = File.Exists(named) ? Prober.Read(named) : new MediaInfo { Error = "gone" };
                    parts = Directory.GetFiles(W, "*" + PartMark + "*", SearchOption.AllDirectories);
                    said = LastLine.Text;
                    string screen2 = await playsOnScreen(named);
                    string fresh2 = r2.Error == "" ? await playsFresh(named) : "-";
                    check("SAVE AS a new name, then SAVE onto it (" + how + "): the file is there, no part file, the screen still plays, a fresh player plays the file",
                        asStarted && again && r2.Error == "" && r2.Width == 1440 && parts.Length == 0 && savedPath == named && screen2 == "1440x1440" && fresh2 == "1440x1440",
                        said + " | file " + (r2.Error == "" ? r2.Width + "x" + r2.Height : r2.Error) + " | parts " + parts.Length + " | screen " + screen2 + " | fresh " + fresh2);
                }

                // ---- another program holds the OLD file (opened without letting it be moved): it is not sent to the bin
                string held = P("held.mp4");
                File.Copy(P("capture.mp4"), held);
                long heldSize = new FileInfo(held).Length;
                OpenFiles(new[] { held }, true);
                SetFrame("1:1");
                replaceOk = true;
                int binnedBefore = binned;
                using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    SaveNow();
                    await Until(() => !saving, 300);
                }
                string[] left = Directory.GetFiles(W, "*" + PartMark + "*", SearchOption.AllDirectories);
                check("another program holds the old file: it is not sent to the bin; the edit is saved next to it under a real name, said plainly",
                    File.Exists(held) && new FileInfo(held).Length == heldSize && binned == binnedBefore && savedPath == P("held (edited).mp4") && File.Exists(savedPath) && left.Length == 0
                    && LastLine.Text.StartsWith("held.mp4 is open in another program, so it was not replaced: the edit is saved next to it as held (edited).mp4. the original is untouched"), LastLine.Text + " | parts " + left.Length);

                // ---- the old one went to the bin, but the new one cannot take its place (any error): the old one comes back
                string swap = P("swap.mp4");
                File.Copy(P("capture.mp4"), swap);
                OpenFiles(new[] { swap }, true);
                SetFrame("1:1");
                moveInto = (a, b) => { throw new UnauthorizedAccessException("access to the path is denied"); };
                SaveNow();
                await Until(() => !saving, 300);
                moveInto = null;
                left = Directory.GetFiles(W, "*" + PartMark + "*", SearchOption.AllDirectories);
                MediaInfo oldBack = File.Exists(swap) ? Prober.Read(swap) : new MediaInfo { Error = "gone" };
                MediaInfo kept = File.Exists(P("swap (edited).mp4")) ? Prober.Read(P("swap (edited).mp4")) : new MediaInfo { Error = "gone" };
                check("the new video cannot take the name after the old one was renamed aside: the old one gets its name back, the new one is kept next to it as 'swap (edited)', no part file, nothing in the bin",
                    oldBack.Error == "" && oldBack.Width == 3440 && kept.Error == "" && kept.Width == 1440 && left.Length == 0 && !File.Exists(P("swap (old).mp4")) && LastLine.Text.Contains("the original is untouched"),
                    LastLine.Text + " | old " + (oldBack.Error == "" ? oldBack.Width + "" : oldBack.Error) + " | kept " + (kept.Error == "" ? kept.Width + "" : kept.Error) + " | parts " + left.Length);

                // ---- the saved file cannot be read back at once: the old edit is never shown over it; it opens when it can
                string late = P("late.mp4");
                File.Copy(P("capture.mp4"), late);
                OpenFiles(new[] { late }, true);
                SetFrame("1:1");
                var sw = Stopwatch.StartNew();
                readable = f => sw.Elapsed.TotalSeconds > 999;
                SaveNow();
                await Until(() => !saving, 300);
                bool emptied = mode == "" && LastLine.Text.Contains("cannot be read back right now");
                readable = null;
                bool reopened = await Until(() => mode == "film", 10);
                bool rightFile = reopened && proj.Clips.Count == 1 && proj.Clips[0].Path == late && proj.Clips[0].Info.Width == 1440 && proj.Frame == "";
                string lateScreen = rightFile ? await playsOnScreen(late) : "-";
                check("the saved file cannot be read back at once: the screen is emptied (never the old edit over the new file), then the file opens and plays",
                    emptied && rightFile && lateScreen == "1440x1440", emptied + " " + rightFile + " " + lateScreen + " | " + LastLine.Text);

                // ---- the real-use test (2026-12-12) --------------------------------------------------------------
                // A. a path longer than Windows' bin can take: the old one is never sent (it would be destroyed)
                string deep = W;
                while (deep.Length < 230) deep = IOPath.Combine(deep, "a folder with a long name");
                Directory.CreateDirectory(deep);
                string longFile = IOPath.Combine(deep, new string('x', Math.Max(1, 262 - deep.Length - 5)) + ".mp4");
                File.Copy(P("capture.mp4"), longFile);
                OpenFiles(new[] { longFile }, true);
                SetFrame("1:1");
                replaceOk = true;
                binnedBefore = binned;
                SaveNow();
                await Until(() => !saving, 300);
                MediaInfo longOld = File.Exists(longFile) ? Prober.Read(longFile) : new MediaInfo { Error = "gone" };
                string longAside = IOPath.Combine(deep, IOPath.GetFileNameWithoutExtension(longFile) + " (old).mp4");
                MediaInfo longKept = File.Exists(longAside) ? Prober.Read(longAside) : new MediaInfo { Error = "gone" };
                check("A. a file whose path is longer than 259 characters: the edit takes its name; the old version is never sent to the bin (Windows would destroy it): it stays next to it as '(old)', said plainly",
                    longFile.Length > 260 && longOld.Error == "" && longOld.Width == 1440 && longKept.Error == "" && longKept.Width == 3440 && binned == binnedBefore
                    && LastLine.Text.Contains("(old).mp4 (the path of this file is too long for the Recycle Bin)"), longFile.Length + " characters | " + LastLine.Text);

                // B. a video that another program holds alone
                string locked = P("locked.mp4");
                File.Copy(P("capture.mp4"), locked);
                using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    OpenFiles(new[] { locked }, true);
                check("B. a video another program holds alone: says it is open in another program", LastLine.Text.StartsWith("it is open in another program: close it there, then try again"), LastLine.Text);

                // C. SAVE onto a 'save as' file while the film stays on screen: play starts at the marker
                string cfile = P("c.mp4");
                File.Copy(P("capture.mp4"), cfile);
                OpenFiles(new[] { cfile }, true);
                SetFrame("1:1");
                SaveAsTo(P("c named.mp4"));
                await Until(() => !saving, 300);
                Do(() => proj.Clips[0].Mirror = true);
                SeekTo(1.9);
                SaveNow();
                await Until(() => !saving, 300);
                double markerAt = time;
                string cState = "before play: loaded " + loaded + " path '" + IOPath.GetFileName(loadedPath) + "' src " + (Player.Source == null ? "-" : IOPath.GetFileName(Player.Source.LocalPath)) + " loading " + loadingMedia + " pending " + pendingPos.ToString("0.00") + " pos " + Player.Position.TotalSeconds.ToString("0.00");
                TogglePlay();
                cState += " | after: loading " + loadingMedia + " pending " + pendingPos.ToString("0.00") + " pos " + Player.Position.TotalSeconds.ToString("0.00");
                await Until(() => playing && !loadingMedia, 15);
                await Task.Delay(400);
                double playerAt = Player.Position.TotalSeconds, clockAt = time;
                if (playing) TogglePlay();
                check("C. after SAVE onto a 'save as' file, play starts where the marker is", Math.Abs(markerAt - 1.9) < 0.01 && playerAt > 1.85 && playerAt < 4 && clockAt > 1.85,
                    "marker " + markerAt.ToString("0.00") + ", player " + playerAt.ToString("0.00") + ", clock " + clockAt.ToString("0.00") + " | " + cState);

                // E. the round option buttons do their work when CHOSEN (keyboard, screen reader, UI Automation), not only on a click
                string efile = P("e.mp4");
                File.Copy(P("capture.mp4"), efile);
                OpenFiles(new[] { efile }, true);
                Func<string, RadioButton> pill = text => Below<RadioButton>(ToolBar).FirstOrDefault(r => (r.Content as string) == text);
                RadioButton sq = pill("square");
                if (sq != null) ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(sq)).Select();
                bool squareChosen = proj.Frame == "1:1";
                SaveAsTo(P("e square.mp4"));
                await Until(() => !saving, 300);
                MediaInfo es = File.Exists(P("e square.mp4")) ? Prober.Read(P("e square.mp4")) : new MediaInfo { Error = "gone" };
                RadioButton tall = pill("phone 9:16");
                if (tall != null) ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(tall)).Select();
                bool tallChosen = proj.Frame == "9:16";
                SaveAsTo(P("e tall.mp4"));
                await Until(() => !saving, 300);
                MediaInfo et = File.Exists(P("e tall.mp4")) ? Prober.Read(P("e tall.mp4")) : new MediaInfo { Error = "gone" };
                int undoBefore = undo.Count;
                RadioButton wide = pill("wide 16:9");
                if (wide != null) typeof(System.Windows.Controls.Primitives.ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(wide, null);
                bool onceOnClick = proj.Frame == "16:9" && undo.Count == undoBefore + 1;
                check("E. a shape chosen without a click (UI Automation) is applied and saved: square 1440x1440, upright 810x1440; a real click does it once",
                    squareChosen && es.Width == 1440 && es.Height == 1440 && tallChosen && et.Width == 810 && et.Height == 1440 && onceOnClick,
                    squareChosen + " " + es.Width + "x" + es.Height + " " + tallChosen + " " + et.Width + "x" + et.Height + " click once " + onceOnClick + " (" + (undo.Count - undoBefore) + ")");

                // F. five SAVEs in a row over the original, playing each time: Cutter's own player never makes one "(edited)"
                string ffile = P("f.mp4");
                File.Copy(P("capture.mp4"), ffile);
                OpenFiles(new[] { ffile }, true);
                replaceOk = true;
                var endings = new List<string>();
                for (int k = 0; k < 5; k++)
                {
                    Do(() => proj.Clips[0].Mirror = !proj.Clips[0].Mirror);
                    TogglePlay();
                    await Until(() => playing && time > 0.6, 15);
                    SaveNow();
                    await Until(() => !saving, 300);
                    endings.Add(IOPath.GetFileName(savedPath));
                }
                check("F. five SAVEs in a row over the original, the film playing each time: every one takes the original's place", endings.All(e => e == "f.mp4") && !File.Exists(P("f (edited).mp4")),
                    string.Join(", ", endings) + " | " + LastLine.Text);

                // ---- round 3: SAVE's new order (old renamed aside, new takes the name, only then the old one to the bin) --------
                // "dies" between the steps: what the disk holds then, and after the next start has put it right
                Func<string, string> disk = stem => string.Join(", ", Directory.GetFiles(W).Select(IOPath.GetFileName)
                    .Where(n => n.StartsWith(stem, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n).Select(n =>
                    {
                        MediaInfo m = Prober.Read(P(n));
                        return (n.Contains(PartMark) ? "PART " : "") + n + " " + (m.Error == "" ? m.Width + "x" + m.Height : "?");
                    }));
                replaceOk = true;
                foreach (string step in new[] { "1", "2", "3" })
                {
                    string stem = "die" + step;
                    File.Copy(P("capture.mp4"), P(stem + ".mp4"));
                    OpenFiles(new[] { P(stem + ".mp4") }, true);
                    SetFrame("1:1");
                    lastDeath = false;
                    dieAt = s => s == step;
                    SaveNow();
                    await Until(() => !saving, 300);
                    dieAt = null;
                    string atDeath = disk(stem);
                    string said = RecoverLeftovers(true);
                    string after = disk(stem);
                    MediaInfo named = File.Exists(P(stem + ".mp4")) ? Prober.Read(P(stem + ".mp4")) : new MediaInfo { Error = "gone" };
                    bool noPart = !Directory.GetFiles(W, stem + "*" + PartMark + "*").Any();
                    bool right = step == "1" ? named.Width == 3440 && !File.Exists(P(stem + " (old).mp4"))                          // nothing had changed yet: the original as it was
                               : step == "2" ? named.Width == 3440 && !File.Exists(P(stem + " (old).mp4"))                          // the original gets its name back
                               : named.Width == 1440 && File.Exists(P(stem + " (old).mp4"));                                        // the new one has the name, the old one is safe beside it
                    lines.Add("      dies before step " + step + ": on the disk then: " + atDeath + "  |  after the next start: " + after);
                    check("round 3: Cutter dies before step " + step + " of a SAVE: no original lost, no part name left as a result after the next start, and it says so",
                        lastDeath && right && noPart && said.Length > 0 && named.Error == "", "then: " + atDeath + " | after: " + after + " | " + said);
                    OpenFiles(new[] { P("capture.mp4") }, true);
                }
                // fails at each step: the original is never lost, the result always has a real name
                foreach (string step in new[] { "1", "2", "3" })
                {
                    string stem = "fail" + step;
                    File.Copy(P("capture.mp4"), P(stem + ".mp4"));
                    OpenFiles(new[] { P(stem + ".mp4") }, true);
                    SetFrame("1:1");
                    failAt = s => s == step ? "made to fail by the test" : null;
                    SaveNow();
                    await Until(() => !saving, 300);
                    failAt = null;
                    string now = disk(stem);
                    MediaInfo named = File.Exists(P(stem + ".mp4")) ? Prober.Read(P(stem + ".mp4")) : new MediaInfo { Error = "gone" };
                    bool noPart = !Directory.GetFiles(W, stem + "*" + PartMark + "*").Any();
                    bool right = step == "3" ? named.Width == 1440 && File.Exists(P(stem + " (old).mp4")) && LastLine.Text.Contains("the old version is kept next to it as " + stem + " (old).mp4")
                               : named.Width == 3440 && File.Exists(P(stem + " (edited).mp4")) && !File.Exists(P(stem + " (old).mp4")) && LastLine.Text.Contains("the original is untouched");
                    lines.Add("      step " + step + " fails: on the disk: " + now);
                    check("round 3: step " + step + " of a SAVE fails: the original is safe (in its place, or beside it as '(old)'), the edit has a real name, said plainly", right && noPart, now + " | " + LastLine.Text);
                    OpenFiles(new[] { P("capture.mp4") }, true);
                }
                // a part left by a save that was cut short (Cutter ended hard while it rendered): the next start sends it to the
                // bin and says so; a part file that is NOT in the list is never touched
                File.Copy(P("capture.mp4"), P("crash.mp4"));
                File.WriteAllBytes(P("crash.cutter-part-a1b2c3.mp4"), new byte[50000]);
                File.WriteAllBytes(P("stranger.cutter-part-d4e5f6.mp4"), new byte[50000]);
                Journal.Begin(P("crash.cutter-part-a1b2c3.mp4"), P("crash.mp4"));
                int binnedNow = binned;
                string crashSaid = RecoverLeftovers(true);
                check("round 3: a part file left by a save that was cut short goes to the Recycle Bin at the next start (one line says so); one not in Cutter's list is left alone",
                    !File.Exists(P("crash.cutter-part-a1b2c3.mp4")) && binned == binnedNow + 1 && File.Exists(P("stranger.cutter-part-d4e5f6.mp4")) && File.Exists(P("crash.mp4"))
                    && crashSaid.Contains("went to the Recycle Bin") && !Journal.Read().Any(), crashSaid);
                File.Delete(P("stranger.cutter-part-d4e5f6.mp4"));

                // a name ending in a space or a dot: never opened as its neighbour; SAVE over it asks like SAVE AS
                File.Copy(P("capture.mp4"), P("odd.mp4"));
                File.Copy(P("capture.mp4"), @"\\?\" + P("odd.mp4 "));
                long neighbour = new FileInfo(P("odd.mp4")).Length;
                OpenFiles(new[] { P("odd.mp4 ") }, true);
                bool oddRefused = mode != "film" || proj.Clips.All(c => !c.Path.EndsWith("odd.mp4", StringComparison.OrdinalIgnoreCase)) ? LastLine.Text.Contains("ends in a dot or a space") : false;
                check("round 3: a file whose name ends in a space or a dot is not opened as the file next to it; SAVE over such a name asks where (like SAVE AS)",
                    oddRefused && OddName(@"D:\a\b.mp4 ") && OddName(@"D:\a.\b.mp4") && !OddName(@"D:\a\b.mp4") && new FileInfo(P("odd.mp4")).Length == neighbour, LastLine.Text);
                try { File.Delete(@"\\?\" + P("odd.mp4 ")); } catch { }

                // the graphics card cannot make the video: once more on the processor, said
                if (card.Length > 0)
                {
                    File.Copy(P("capture.mp4"), P("nocard.mp4"));
                    OpenFiles(new[] { P("nocard.mp4") }, true);
                    SetFrame("1:1");
                    forceCardFail = card;
                    SaveNow();
                    await Until(() => !saving, 300);
                    forceCardFail = "";
                    MediaInfo nc = Prober.Read(P("nocard.mp4"));
                    check("round 3: the graphics card fails: the video is made once more by the processor, and it says so", nc.Error == "" && nc.Width == 1440 && LastLine.Text.Contains("made by the processor"), LastLine.Text);
                }
                else lines.Add("SKIP  round 3: no graphics card here, so the fall-back to the processor was not tried");

                // every save writes each clip's start, end and length to logs\save.txt (to read the next "shorter video")
                string saveLog = File.ReadAllText(IOPath.Combine(AppPaths.Data, "logs", "save.txt"));
                check("round 3: logs\\save.txt holds every step before it is done, and each clip's start, end and length at every save",
                    saveLog.Contains("save step 1:") && saveLog.Contains("save step 2:") && saveLog.Contains("save step 3:") && Regex.IsMatch(saveLog, @"clip 1 \S.* from \d+\.\d{3} to \d+\.\d{3} = \d+\.\d{3} s"), "");

                // Windows "N": no player, one line naming the Media Feature Pack
                pretendNoPlayer = () => true;
                bool noPlayer = PlayerMissing() && NoPlayerLine.Contains("Media Feature Pack");
                pretendNoPlayer = null;
                check("round 3: on a Windows without its video player (N editions) one line names the Media Feature Pack", noPlayer && !PlayerMissing(), NoPlayerLine);

            done:
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { check("save test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "SAVETEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "SAVETEST FAIL (" + bad + " failed)");
            try { File.WriteAllLines(resultFile, lines); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }

        // Cutter.exe --uitest <folder> <resultFile> : the real window, off screen, driven through what its buttons call
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                string W = IOPath.GetFullPath(folder);
                TestFolder.Fresh(W);
                AppPaths.Use(IOPath.Combine(W, "data"));
                set = Settings.Load();
                Func<string, string> P = n => IOPath.Combine(W, n);
                bool ok = Sample("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=6", "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("trip.mp4"));
                ok &= Sample("-f", "lavfi", "-i", "testsrc2=size=360x640:rate=30:duration=3", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("tall.mp4"));
                ok &= Sample("-f", "lavfi", "-i", "testsrc=size=800x600", "-frames:v", "1", P("photo.png"));
                ok &= Sample("-f", "lavfi", "-i", "sine=frequency=220:duration=8", "-c:a", "libmp3lame", P("song.mp3"));
                ok &= Sample("-f", "lavfi", "-i", "sine=frequency=660:duration=4", P("voice.wav"));
                File.WriteAllText(P("notes.txt"), "not something to edit");
                check("test files made", ok, "");

                OffScreen();
                await Task.Delay(50);
                check("starts empty: just the place to drop a file", mode == "" && EmptyHint.Visibility == Visibility.Visible && TimelinePanel.Visibility == Visibility.Collapsed && ToolsPanel.Visibility == Visibility.Collapsed
                    && !SaveBtn.IsEnabled && !SaveNow(), "");
                OpenFiles(new[] { P("notes.txt") }, true);
                check("a file that is not a video, a sound or a picture: says so, opens nothing", mode == "" && LastLine.Text == Lang.T("that cannot be opened here: Cutter edits videos, sounds and pictures"), LastLine.Text);

                // ---- the easy case: one video, cut it, reframe it, save
                OpenFiles(new[] { P("trip.mp4") }, true);
                check("one video opens as a film with one clip, the timeline and the few tools that matter", mode == "film" && proj.Clips.Count == 1 && Math.Abs(proj.Length - 6) < 0.2 && sel == 0 && TimelinePanel.Visibility == Visibility.Visible
                    && ToolsPanel.Visibility == Visibility.Visible && SaveBtn.IsEnabled && FastBox.Visibility == Visibility.Visible && AddBtn.Visibility == Visibility.Visible && !DeleteBtn.IsEnabled
                    && StageLegend.Text.Contains("640 x 360") && ToolCount() >= 6 && Ruler.Children.Count >= 4, StageLegend.Text + " / " + ToolCount() + " tools");
                SeekTo(1);
                bool a1 = StartHere();
                SeekTo(4);
                bool a2 = EndHere();
                check("'start here' and 'end here' cut the clip to seconds 1 to 5", a1 && a2 && Math.Abs(proj.Clips[0].In - 1) < 0.01 && Math.Abs(proj.Clips[0].Out - 5) < 0.01 && Math.Abs(proj.Length - 4) < 0.01 && undo.Count == 2
                    && TimeText.Text.EndsWith("0:04.0"), proj.Clips[0].In + " - " + proj.Clips[0].Out + " / " + TimeText.Text);
                undo.Add(Take());
                TrimTo(0, false, 3);
                TrimTo(0, true, 0.5);
                Changed();
                check("dragging the ends of the clip trims it too (and cannot go past the source)", Math.Abs(proj.Clips[0].In - 1.5) < 0.01 && Math.Abs(proj.Clips[0].Out - 4) < 0.01 && Math.Abs(proj.Length - 2.5) < 0.01, proj.Clips[0].In + " - " + proj.Clips[0].Out);
                TrimTo(0, false, 99);
                TrimTo(0, true, -99);
                bool whole = Math.Abs(proj.Clips[0].In) < 0.001 && Math.Abs(proj.Clips[0].Out - proj.Clips[0].Info.Duration) < 0.001;
                Undo();
                check("an end dragged far out stops at the end of the source; undo brings the cut back", whole && Math.Abs(proj.Clips[0].In - 1) < 0.01 && Math.Abs(proj.Clips[0].Out - 5) < 0.01, "");
                SetFrame("9:16");
                int fw, fh;
                proj.Size(out fw, out fh);
                check("shape 9:16: the film becomes upright, 'fill / bars' and the crop tool are there", fw == 202 && fh == 360 && FastBox.Visibility == Visibility.Collapsed && StageLegend.Text.Contains("202 x 360"), fw + "x" + fh);
                SetCrop(true);
                Clip c0 = proj.Clips[0];
                bool framed = cropping && c0.HasCrop && Math.Abs(c0.CropW * 640 / (c0.CropH * 360) - 9.0 / 16) < 0.01 && Math.Abs(c0.CropX + c0.CropW / 2 - 0.5) < 0.01 && CropLayer.Visibility == Visibility.Visible;
                cx0 = c0.CropX; cy0 = c0.CropY; cw0 = c0.CropW; ch0 = c0.CropH;
                MoveCrop(c0, "move", -1, 0);
                bool moved = Math.Abs(c0.CropX) < 0.001 && Math.Abs(c0.CropW - cw0) < 0.001;
                cx0 = c0.CropX; cy0 = c0.CropY; cw0 = c0.CropW; ch0 = c0.CropH;
                MoveCrop(c0, "BR", -0.1, -0.5);
                bool kept = Math.Abs(c0.CropW * 640 / (c0.CropH * 360) - 9.0 / 16) < 0.02 && c0.CropH < 0.75 && c0.CropX == 0 && c0.CropY == 0;
                SetCrop(false);
                check("crop: the frame starts in the middle in the shape of the film, can be dragged to the edge, and keeps its shape when resized", framed && moved && kept && !cropping, framed + " " + moved + " " + kept);
                int ew, eh;
                proj.Size(out ew, out eh);              // the crop was made smaller above: the film is as big as what is kept
                string bin = P("bin");
                Directory.CreateDirectory(bin);
                int binned = 0;
                Func<string, string> toBin = f => { File.Move(f, IOPath.Combine(bin, (++binned) + " " + IOPath.GetFileName(f))); return ""; };
                recycle = toBin;                        // this test's own "Recycle Bin"
                bool onlySaid = !SaveNow() && !saving && pendingReplace && LastLine.Text == Lang.F("save REPLACES {0} with the edited one (the old one goes to the Recycle Bin): press it again  ·  'save as' keeps both", "trip.mp4") && (SaveBtn.Content as string) == Lang.T("[ REPLACE ]");
                check("SAVE on an original first only says what it will do: nothing is written yet", onlySaid && binned == 0 && Math.Abs(Prober.Read(P("trip.mp4")).Duration - 6) < 0.2, LastLine.Text);
                check("SAVE AS starts saving and locks the window", SaveAsTo(P("trip cut.mp4")) && saving && !SaveBtn.IsEnabled && !SaveAsBtn.IsEnabled && StopBtn.Visibility == Visibility.Visible && !SplitHere() && !pendingReplace, "");
                await Until(() => !saving, 120);
                MediaInfo r1 = File.Exists(P("trip cut.mp4")) ? Prober.Read(P("trip cut.mp4")) : new MediaInfo { Error = LastLine.Text };
                check("save as: a NEW file, upright (9:16), 4 seconds; the original is still whole and still what is being edited", savedPath == P("trip cut.mp4") && r1.Error == "" && r1.Width == ew && r1.Height == eh && eh > ew
                    && Math.Abs(ew / (double)eh - 9.0 / 16) < 0.02 && Math.Abs(r1.Duration - 4) < 0.2 && Math.Abs(Prober.Read(P("trip.mp4")).Duration - 6) < 0.2 && LastLine.Text.StartsWith(Lang.F("saved: {0}", "trip cut.mp4"))
                    && ShowBtn.Visibility == Visibility.Visible && Math.Abs(proj.Clips[0].In - 1) < 0.01 && !dirty && binned == 0 && Title.Contains("trip.mp4") && !Title.Contains("*"), LastLine.Text + " | " + r1.Width + "x" + r1.Height + " " + r1.Duration);
                Do(() => proj.Clips[0].Mirror = true);
                bool starred = Title.EndsWith("*");
                bool straight = SaveNow() && saving;
                await Until(() => !saving, 120);
                check("after 'save as', SAVE rewrites that file without asking; the version before goes to the Recycle Bin", starred && straight && savedPath == P("trip cut.mp4") && binned == 1 && File.Exists(P("trip cut.mp4"))
                    && Directory.GetFiles(bin).Length == 1 && !File.Exists(P("trip cut (2).mp4")) && LastLine.Text.Contains(Lang.F("the old version is in the Recycle Bin, as {0}", "trip cut (old).mp4")), LastLine.Text);
                Do(() => proj.Clips[0].Mirror = false);

                // ---- more: split, remove, join, move, a picture, a sound under
                SetFrame("");
                Clip only = proj.Clips[0];
                only.CropX = only.CropY = 0; only.CropW = only.CropH = 1;
                SeekTo(2);
                bool s1 = SplitHere();
                check("split at the marker: two clips that add up to the same", s1 && proj.Clips.Count == 2 && Math.Abs(proj.Length - 4) < 0.01 && sel == 1 && Math.Abs(proj.Clips[0].Out - 3) < 0.01 && Math.Abs(proj.Clips[1].In - 3) < 0.01
                    && DeleteBtn.IsEnabled, proj.Clips.Count + " clips, sel " + sel);
                MoveSelected(-1);
                check("'earlier' moves the selected piece before the other", sel == 0 && Math.Abs(proj.Clips[0].In - 3) < 0.01 && Math.Abs(proj.Clips[1].In - 1) < 0.01, "");
                RemoveSelected();
                check("'remove' takes the selected piece off the timeline; undo twice puts it back where it was", proj.Clips.Count == 1 && Math.Abs(proj.Length - 2) < 0.01, proj.Length.ToString("0.00"));
                Undo(); Undo();
                bool back = proj.Clips.Count == 2 && Math.Abs(proj.Clips[0].In - 1) < 0.01;
                Redo(); Redo();
                check("undo and redo walk through every step", back && proj.Clips.Count == 1 && Math.Abs(proj.Clips[0].In - 1) < 0.01 && Math.Abs(proj.Length - 2) < 0.01 && UndoBtn.IsEnabled && !RedoBtn.IsEnabled, "");
                OpenFiles(new[] { P("tall.mp4"), P("photo.png") }, false);
                check("more files join the film: a video and a picture (shown 4 seconds) after the first clip", proj.Clips.Count == 3 && proj.Clips[1].Kind == ClipKind.Video && proj.Clips[2].Kind == ClipKind.Picture
                    && Math.Abs(proj.Length - 9) < 0.2 && AddBtn.Visibility == Visibility.Visible, proj.Clips.Count + " clips, " + proj.Length.ToString("0.0") + " s");
                SeekTo(1.5);
                OpenFiles(new[] { P("song.mp3") }, false);
                check("a sound added to a film goes UNDER it, from the marker; it does not make the film longer", proj.Clips.Count == 3 && proj.Sounds.Count == 1 && Math.Abs(proj.Sounds[0].At - 1.5) < 0.01 && Math.Abs(proj.Length - 9) < 0.2
                    && SoundLane.Visibility == Visibility.Visible && TimelineLegend.Text.StartsWith(Lang.N(1, "timeline  ·  {0} + {1} sound under", "timeline  ·  {0} + {1} sounds under", Lang.N(3, "{0} clip", "{0} clips"), 1)), TimelineLegend.Text);
                // ---- a clip can be moved away: black where nothing is; near another its end holds on; past its neighbour's middle they change places
                int movedTo = MoveClipTo(2, 12);
                double gapInto;
                bool away = movedTo == 2 && Math.Abs(proj.Clips[2].Gap - 7) < 0.001 && Math.Abs(proj.Length - 16) < 0.2 && proj.ClipAt(8, out gapInto) == -1 && proj.ClipAt(12.5, out gapInto) == 2;
                SeekTo(8);
                bool blackThere = Math.Abs(time - 8) < 0.001;
                double stuck = Stick(5.04, 4, Stops(2), Pps), free = Stick(8.5, 4, Stops(2), Pps);
                MoveClipTo(2, stuck);
                bool touching = Math.Abs(stuck - 5) < 0.001 && Math.Abs(free - 8.5) < 0.001 && proj.Clips[2].Gap < 0.001 && Math.Abs(proj.Length - 9) < 0.2;
                int swapped = MoveClipTo(2, 0.2);
                bool placesChanged = swapped == 1 && proj.Clips[1].Kind == ClipKind.Picture && proj.Clips[2].Kind == ClipKind.Video && Math.Abs(proj.StartOf(1) - 2) < 0.001 && Math.Abs(proj.Length - 9) < 0.2;
                int backTo = MoveClipTo(1, 30);
                MoveClipTo(backTo, 5);
                Changed();
                check("a clip dragged away leaves black where nothing is; near another clip its end holds on to it; pushed past the middle of its neighbour it changes places with it",
                    away && blackThere && touching && placesChanged && backTo == 2 && proj.Clips[2].Kind == ClipKind.Picture && proj.Clips.All(k => k.Gap < 0.001) && Math.Abs(proj.Length - 9) < 0.2,
                    away + " " + blackThere + " " + touching + " " + placesChanged + " " + backTo);

                double fit = Pps;
                ZoomBy(2, 0);
                bool longer = Math.Abs(zoom - 2) < 0.01 && Math.Abs(Pps - 2 * fit) < 0.01 && scroll == 0 && TimelineLegend.Text.Contains(Lang.F("  ·  zoom x{0}  (ctrl+wheel, 0 = all of it)", "2")) && ZoomBar.Visibility == Visibility.Visible && Track.Height == 62
                    && ZoomBar.Children.OfType<Rectangle>().First().Width < TrackWidth * 0.6;
                SeekTo(proj.Length - 0.2);
                bool follows = scroll > 0 && time * Pps - scroll >= 0 && time * Pps - scroll <= TrackWidth;
                ZoomBy(100000, 100);
                bool capped = zoom > 2 && zoom <= MaxZoom + 0.001 && Pps <= 240.5;
                drag = "bar";
                OnZoomBarLost(ZoomBar, null);
                bool letGo = drag == "";
                ZoomBy(0.00001, 100);
                check("the bar under the timeline leaves its drag when the mouse is taken away (alt+tab)", letGo, "");
                check("ctrl+wheel: the timeline gets longer (never higher) around the pointer, the view follows the marker, and shorter stops at 'all of it fits'; the bar under it is always there (the whole width when all fits)",
                    longer && follows && capped && zoom == 1 && scroll == 0 && Math.Abs(Pps - fit) < 0.01
                    && ZoomBar.Visibility == Visibility.Visible && ZoomBar.Children.OfType<Rectangle>().First().Width >= TrackWidth - 4, longer + " " + follows + " " + capped + " zoom " + zoom + " scroll " + scroll);
                SeekTo(0.5);
                sel = 0; selSound = -1;
                Duplicate();
                bool twice = proj.Clips.Count == 4 && sel == 1 && proj.Clips[1].Path == proj.Clips[0].Path && Math.Abs(time - proj.StartOf(1)) < 0.01;
                Undo();
                SeekTo(2.5);
                check("ctrl+d: the selected clip once more, right after itself; up / down: to the cut before / after", twice && proj.Clips.Count == 3 && Math.Abs(CutNear(false) - 2) < 0.01 && Math.Abs(CutNear(true) - 5) < 0.01, CutNear(false) + " / " + CutNear(true));
                proj.Clips[1].Gap = 1;
                SeekTo(2.5);
                double toStart = CutNear(true);
                proj.Clips[1].Gap = 0;
                Changed();
                check("up / down and ctrl+left / ctrl+right also stop at the start of a clip that has black before it", Math.Abs(toStart - 3) < 0.01, toStart.ToString("0.00"));
                sel = 2; selSound = -1;
                Changed();
                Do(() => { proj.Clips[2].Out = 2; proj.Clips[1].Look = "bw"; proj.Clips[1].Speed = 1.5; proj.Clips[0].FadeIn = 0.5; proj.Sounds[0].Volume = 50; proj.Sounds[0].FadeOut = 1; });
                MorePop.Tag = "speed";
                FillMore();
                int speedRows = ((StackPanel)MoreHost.Content).Children.Count;
                MorePop.Tag = "looks";
                FillMore();
                int lookRows = ((StackPanel)MoreHost.Content).Children.Count;
                MorePop.Tag = "effects";
                FillMore();
                var fxPanel = ((StackPanel)MoreHost.Content).Children[0] as WrapPanel;
                MorePop.Tag = "add";
                FillMore();
                int addLines = ((StackPanel)MoreHost.Content).Children.OfType<Border>().Count();
                check("each tool opens a small panel about one thing: 'how long' for a picture (1 row), 'looks' (5 rows), 'effects' (6 switches); '+ add' offers 4 things",
                    speedRows == 1 && lookRows == 5 && fxPanel != null && fxPanel.Children.Count == 6 && addLines == 4, speedRows + " " + lookRows + " " + addLines);
                sel = 1; time = proj.StartOf(1) + 0.8;
                MorePop.Tag = "menu";
                FillMore();
                var menu = (StackPanel)MoreHost.Content;
                check("the right button on a clip: split here, once more, remove", menu.Children.Count == 3 && menu.Children.OfType<Border>().All(b => (bool)b.Tag) && MoreTitle.Text.StartsWith("tall.mp4"),
                    menu.Children.Count + " lines, " + MoreTitle.Text);
                sel = 2; time = 1.5;
                double expect = 2 + 3 / 1.5 + 2;
                namedPath = "";
                bool asks = Original() == "" && !SaveNow() && !saving;        // SAVE would open 'save as' here (no dialog in this test)
                SaveAsTo(P("joined.mp4"));
                await Until(() => !saving, 180);
                MediaInfo r2 = File.Exists(savedPath) ? Prober.Read(savedPath) : new MediaInfo { Error = LastLine.Text };
                check("a film joined from several files has no original to replace, so SAVE asks where; saved: three clips in a row in the size of the first, with sound", asks && r2.Error == "" && Math.Abs(r2.Duration - expect) < 0.3
                    && r2.Width == 640 && r2.Height == 360 && r2.AudioCodec == "aac" && IOPath.GetFileName(savedPath) == "joined.mp4" && proj.Clips.Count == 3, LastLine.Text + " | " + r2.Duration.ToString("0.00") + " vs " + expect.ToString("0.00"));
                selSound = 0;
                RemoveSelected();
                check("a sound under the film can be selected and removed", proj.Sounds.Count == 0 && SoundLane.Visibility == Visibility.Collapsed, "");

                // ---- on top of the film: words and a picture
                SeekTo(1);
                AddWords("hello there");
                bool words = proj.Overs.Count == 1 && selOver == 0 && proj.Overs[0].IsText && Math.Abs(proj.Overs[0].At - 1) < 0.001 && OverLane.Visibility == Visibility.Visible && OverLayer.Visibility == Visibility.Visible
                    && OverView.Children.Count == 1 && ToolBar.Children.Count == 2 && DeleteBtn.IsEnabled;
                AddPictures(new[] { P("photo.png") });
                bool pict = proj.Overs.Count == 2 && selOver == 1 && !proj.Overs[1].IsText && OverLane.Height == 44 && OverView.Children.Count == 2;
                AddPictures(new[] { P("trip.mp4") });
                bool onlyPictures = proj.Overs.Count == 2 && LastLine.Text == Lang.T("that is not a picture (a picture goes on top; a video goes in the row of clips)");
                Over pv = proj.Overs[1];
                os0 = pv.Size; ox0 = pv.X; oy0 = pv.Y;
                DragOverBox("first", -0.25 * Viewport.Width, -0.2 * Viewport.Height, new Point(0, 0));
                bool placed = Math.Abs(pv.X - 0.25) < 0.001 && Math.Abs(pv.Y - 0.3) < 0.001 && Math.Abs(pv.X2 - 0.25) < 0.001;
                SetTravel(true);
                bool travels = pv.Moves && Math.Abs(pv.X2 - 0.55) < 0.001;
                MoveOver(1, 3);
                TrimOver(1, false, 5, 3, 4);
                TrimOver(1, true, 3.5, 3, 2);
                bool timed = Math.Abs(pv.At - 3.5) < 0.001 && Math.Abs(pv.Len - 1.5) < 0.001;
                Changed();
                double filmLong = proj.Length;
                SaveAsTo(P("on top.mp4"));
                await Until(() => !saving, 120);
                MediaInfo rt = File.Exists(P("on top.mp4")) ? Prober.Read(P("on top.mp4")) : new MediaInfo { Error = LastLine.Text };
                check("words and a picture can be laid on top of the film (a lane above it, one row each when they show together); a thing on top is placed in the picture, can travel, and has its own time; the film saves with them",
                    words && pict && onlyPictures && placed && travels && timed && rt.Error == "" && Math.Abs(rt.Duration - filmLong) < 0.3, words + " " + pict + " " + onlyPictures + " " + placed + " " + travels + " " + timed + " | " + LastLine.Text);
                selOver = 1;
                RemoveSelected();
                selOver = 0;
                RemoveSelected();
                check("what lies on top can be removed again", proj.Overs.Count == 0 && selOver == -1 && OverLane.Visibility == Visibility.Collapsed && OverLayer.Visibility == Visibility.Collapsed, "");

                // ---- fast cut, stop
                OpenFiles(new[] { P("trip.mp4") }, true);
                SeekTo(2); StartHere();
                FastBox.IsChecked = true; OnFast(this, null);
                SaveAsTo(P("trip fast.mp4"));
                await Until(() => !saving, 60);
                MediaInfo r3 = File.Exists(savedPath) ? Prober.Read(savedPath) : new MediaInfo { Error = LastLine.Text };
                check("fast cut: offered for a plain cut, saves without re-encoding", proj.Fast && r3.Error == "" && r3.Duration > 3.5 && r3.Duration < 5.2 && r3.VideoCodec == "h264", LastLine.Text + " " + r3.Duration);
                Do(() => proj.Clips[0].Speed = 2);
                check("anything more than a cut and the fast cut is no longer offered", FastBox.Visibility == Visibility.Collapsed && !(proj.Fast && proj.CanBeFast), "");

                // ---- the sound of a clip as a sound of its own
                Do(() => proj.Clips[0].Speed = 1);
                sel = 0; selSound = -1;
                bool apart = CanDetach(Sel) && DetachSound() && proj.Sounds.Count == 1 && proj.Clips[0].Mute && selSound == 0 && Math.Abs(proj.Sounds[0].In - 2) < 0.001 && proj.Sounds[0].At == 0 && !CanDetach(proj.Clips[0])
                    && SoundLane.Visibility == Visibility.Visible;
                Sound det = proj.Sounds[0];
                TrimSoundTo(0, false, 2, det.At, det.In, det.Out);
                TrimSoundTo(0, true, 0.5, det.At, det.In, det.Out);
                bool cutEnds = Math.Abs(det.In - 2.5) < 0.001 && Math.Abs(det.At - 0.5) < 0.001 && Math.Abs(det.Out - 4) < 0.001;
                TrimSoundTo(0, true, -9, 0.5, 2.5, 4);
                TrimSoundTo(0, false, 99, det.At, det.In, det.Out);
                bool held = det.At == 0 && Math.Abs(det.In - 2) < 0.001 && Math.Abs(det.Out - det.Info.Duration) < 0.001;
                TrimSoundTo(0, false, 3, det.At, det.In, det.Out);
                Changed();
                SaveAsTo(P("trip apart.mp4"));
                await Until(() => !saving, 60);
                MediaInfo ra = File.Exists(P("trip apart.mp4")) ? Prober.Read(P("trip apart.mp4")) : new MediaInfo { Error = LastLine.Text };
                check("a clip's sound can be taken off it and laid under the film as a sound of its own; its ends can be dragged (never past what the file holds); the film saves with it",
                    apart && cutEnds && held && ra.Error == "" && ra.AudioCodec == "aac" && Math.Abs(ra.Duration - 4) < 0.3, apart + " " + cutEnds + " " + held + " | " + LastLine.Text);

                // ---- SAVE puts the edited film in the place of the original; the old one goes to the Recycle Bin
                File.Copy(P("trip.mp4"), P("road.mp4"));
                OpenFiles(new[] { P("road.mp4") }, true);
                bool none = !SaveNow() && LastLine.Text == Lang.T("nothing was changed: there is nothing to save");
                SeekTo(1); StartHere(); SeekTo(3); EndHere();
                int before = binned;
                bool asked = !SaveNow() && pendingReplace && !saving, went = SaveNow() && saving;
                await Until(() => !saving, 120);
                MediaInfo rr = Prober.Read(P("road.mp4"));
                string oldOne = Directory.GetFiles(bin, "*road (old).mp4").FirstOrDefault() ?? "";
                check("SAVE (pressed again) puts the cut video in the place of the original; the old one (renamed 'road (old)') is whole in the Recycle Bin; nothing else next to it", none && asked && went && binned == before + 1 && rr.Error == ""
                    && Math.Abs(rr.Duration - 3) < 0.2 && oldOne.Length > 0 && Math.Abs(Prober.Read(oldOne).Duration - 6) < 0.2 && LastLine.Text.StartsWith(Lang.F("saved over the original: {0}", "road.mp4"))
                    && LastLine.Text.Contains(Lang.F("the old version is in the Recycle Bin, as {0}", "road (old).mp4")) && !File.Exists(P("road (edited).mp4")) && !File.Exists(P("road (old).mp4")), LastLine.Text + " | " + rr.Duration);
                check("what is on screen is then the saved file itself: one whole clip, nothing to undo", proj.Clips.Count == 1 && proj.Clips[0].In == 0 && Math.Abs(proj.Clips[0].Out - rr.Duration) < 0.05 && undo.Count == 0 && !dirty
                    && savedPath == P("road.mp4") && ShowBtn.Visibility == Visibility.Visible && mode == "film", proj.Clips[0].In + " - " + proj.Clips[0].Out);
                Do(() => proj.Clips[0].Mirror = true);
                bool noAsk = SaveNow() && saving;
                await Until(() => !saving, 120);
                check("the question comes once: the next SAVE replaces straight away", noAsk && binned == before + 2 && !dirty && LastLine.Text.StartsWith(Lang.F("saved over the original: {0}", "road.mp4")), LastLine.Text);
                recycle = f => "it is in use";
                Do(() => proj.Clips[0].Mirror = true);
                SaveNow();
                await Until(() => !saving, 120);
                check("the old version cannot go to the Recycle Bin: the edit takes the name, the old version stays next to it as 'road (old)', said plainly", savedPath == P("road.mp4") && File.Exists(P("road (old).mp4"))
                    && LastLine.Text.Contains(Lang.F("the old version is kept next to it as {0} (it could not go to the Recycle Bin)", "road (old).mp4")) && binned == before + 2, LastLine.Text);
                File.Move(P("road (old).mp4"), P("road kept aside.mp4"));
                recycle = toBin;
                // made-up numbers: a bin of 1 MB for an old version of 5 MB
                binRoom = (f, n) => Bin.Decide(true, true, 0, 1, 1L << 40, 5L << 20);
                Do(() => proj.Clips[0].Mirror = false);
                int b2 = binned;
                SaveNow();
                await Until(() => !saving, 120);
                bool tooBig = savedPath == P("road.mp4") && File.Exists(P("road (old).mp4")) && binned == b2
                    && LastLine.Text.Contains(Lang.F("the old version is kept next to it as {0} ({1})", "road (old).mp4", Lang.T("it is too big for this drive's Recycle Bin")));
                string tooBigSays = LastLine.Text;
                File.Move(P("road (old).mp4"), P("road kept aside 2.mp4"));
                binRoom = (f, n) => Bin.Decide(true, true, 1, 0, 1L << 40, 10);
                Do(() => proj.Clips[0].Mirror = true);
                SaveNow();
                await Until(() => !saving, 120);
                bool off = savedPath == P("road.mp4") && File.Exists(P("road (old).mp4")) && binned == b2 && LastLine.Text.Contains("(" + Lang.T("the Recycle Bin is switched off for this drive") + ")");
                check("a bin that cannot take the old version (too big, switched off): it is never sent; it stays next to it as 'road (old)', said plainly", tooBig && off, tooBigSays + " | " + LastLine.Text);
                File.Move(P("road (old).mp4"), P("road kept aside 3.mp4"));
                binRoom = null;
                binHas = f => false;
                recycle = f => { File.Move(f, P("gone " + Guid.NewGuid().ToString("N").Substring(0, 4) + ".mp4")); return ""; };
                Do(() => proj.Clips[0].Mirror = false);
                SaveNow();
                await Until(() => !saving, 120);
                check("when the bin has no note of the old version after it was sent, it is never said to be in the Recycle Bin", savedPath == P("road.mp4") && LastLine.Text.Contains(Lang.T("the old version is NOT in the Recycle Bin and may be gone for good"))
                    && !LastLine.Text.Contains(Lang.F("the old version is in the Recycle Bin, as {0}", "")), LastLine.Text);
                binHas = null;
                recycle = toBin;
                File.Copy(P("trip.mp4"), P("kept.mp4"));
                File.SetAttributes(P("kept.mp4"), FileAttributes.ReadOnly);
                OpenFiles(new[] { P("kept.mp4") }, true);
                SeekTo(2); StartHere();
                before = binned;
                SaveNow();
                await Until(() => !saving, 120);
                check("a read-only original is left alone: the result is kept next to it", savedPath == P("kept (edited).mp4") && File.Exists(P("kept.mp4")) && binned == before && LastLine.Text.Contains(Lang.F("{0} is read-only, so it was not replaced: the edit is saved next to it as {1}. the original is untouched", "kept.mp4", "kept (edited).mp4"))
                    && Math.Abs(Prober.Read(P("kept.mp4")).Duration - 6) < 0.2, LastLine.Text);
                File.SetAttributes(P("kept.mp4"), FileAttributes.Normal);
                OpenFiles(new[] { P("trip.mp4") }, true);
                SeekTo(2); StartHere();
                SaveAsTo(P("stopped.mp4"));
                EscWhileSaving();
                bool escAsks = saving && LastLine.Text == Lang.T("press esc again to stop saving (nothing unfinished is left behind)");
                EscWhileSaving();
                await Until(() => !saving, 60);
                check("esc while saving only asks; the second esc stops", escAsks && !saving, LastLine.Text);
                check("a save that is stopped leaves nothing: no file, no unfinished file, the original whole", !File.Exists(P("stopped.mp4")) && Directory.GetFiles(W, "*" + PartMark + "*").Length == 0
                    && Math.Abs(Prober.Read(P("trip.mp4")).Duration - 6) < 0.2 && LastLine.Text == Lang.T("stopped: nothing was saved, the unfinished file is gone"), LastLine.Text);
                Do(() => proj.Clips[0].Mirror = true);
                SaveAsTo(P("kept twice.mp4"));
                await Until(() => !saving, 120);
                Undo();
                testing = false;
                bool warnsAgain = dirty && !MayLeave(Lang.K("close"));
                testing = true;
                check("undo after a save makes the edit 'not saved' again", warnsAgain, "");

                // ---- a gif is cut and stays a gif; a film can be saved as one
                ok = Sample("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=12:duration=4", P("wave.gif"));
                OpenFiles(new[] { P("wave.gif") }, true);
                bool gifOpens = ok && mode == "film" && proj.Clips.Count == 1 && proj.GifOnly && Original() == P("wave.gif") && FastBox.Visibility == Visibility.Collapsed;
                SeekTo(1); StartHere();
                Do(() => { Clip gc = proj.Clips[0]; gc.CropX = 0.25; gc.CropW = 0.5; });
                before = binned;
                SaveNow();
                await Until(() => !saving, 60);
                MediaInfo rg = Prober.Read(P("wave.gif"));
                check("a gif opens on the timeline; cut and cropped, SAVE writes a gif again in its place (the old one in the Recycle Bin)", gifOpens && rg.Error == "" && rg.Ext == "gif" && rg.Width == 160 && rg.Height == 240
                    && Math.Abs(rg.Duration - 3) < 0.3 && binned == before + 1 && savedPath == P("wave.gif"), LastLine.Text + " | " + rg.Width + "x" + rg.Height + " " + rg.Duration);
                OpenFiles(new[] { P("trip.mp4") }, true);
                SeekTo(4); EndHere();
                SaveAsTo(P("trip small.gif"));
                await Until(() => !saving, 60);
                MediaInfo rg2 = File.Exists(P("trip small.gif")) ? Prober.Read(P("trip small.gif")) : new MediaInfo { Error = LastLine.Text };
                check("save as .gif: a film becomes a gif (no sound); the original video is untouched", rg2.Error == "" && rg2.Ext == "gif" && rg2.Width == 640 && rg2.Height == 360 && Math.Abs(rg2.Duration - 4) < 0.3
                    && rg2.AudioStreams == 0 && Math.Abs(Prober.Read(P("trip.mp4")).Duration - 6) < 0.2, LastLine.Text + " | " + rg2.Width + "x" + rg2.Height + " " + rg2.Duration);

                // ---- sound alone
                OpenFiles(new[] { P("voice.wav") }, true);
                SeekTo(1); StartHere();
                OpenFiles(new[] { P("song.mp3") }, false);
                check("a sound alone opens as a sound project; another sound joins the row", mode == "film" && proj.SoundOnly && proj.Clips.Count == 2 && proj.Sounds.Count == 0 && AddBtn.Visibility == Visibility.Visible && OverLane.Visibility == Visibility.Collapsed && StateTag.Text == Lang.T("[ sound ]"), StateTag.Text);
                Do(() => proj.Clips[1].Out = 2);
                SaveAsTo(P("voice joined.wav"));
                await Until(() => !saving, 60);
                MediaInfo r4 = File.Exists(savedPath) ? Prober.Read(savedPath) : new MediaInfo { Error = LastLine.Text };
                check("two sounds cut and joined are saved as one wav of 5 seconds", r4.Error == "" && r4.Kind == Kind.Audio && Math.Abs(r4.Duration - 5) < 0.2 && IOPath.GetFileName(savedPath) == "voice joined.wav", LastLine.Text);

                // ---- one picture
                OpenFiles(new[] { P("photo.png") }, true);
                int pw, ph;
                PictureSize(out pw, out ph);
                check("one picture alone opens the picture editor: no timeline, its own tools", mode == "picture" && TimelinePanel.Visibility == Visibility.Collapsed && pw == 800 && ph == 600 && StateTag.Text == Lang.T("[ picture ]") && Exact.Source != null, pw + "x" + ph);
                Do(() => picEdit.TurnRight());
                PictureSize(out pw, out ph);
                bool turned = pw == 600 && ph == 800;
                cropShape = "1:1";
                SetCrop(true);
                PictureSize(out pw, out ph);
                bool square = cropping && pw == 600 && ph == 600;
                SetCrop(false);
                Do(() => { picW = 300; picH = 300; picEdit.Look = "bw"; });
                PictureSize(out pw, out ph);
                check("turn right, crop to a square, make it 300 wide, black and white", turned && square && pw == 300 && ph == 300 && StageLegend.Text.Contains("300 x 300"), turned + " " + square + " " + StageLegend.Text);
                Undo(); Undo(); Undo();
                PictureSize(out pw, out ph);
                bool walked = pw == 800 && ph == 600 && picEdit.Look == "" && !picEdit.HasCrop && picEdit.Turns == 0 && !UndoBtn.IsEnabled;
                Redo(); Redo(); Redo();
                PictureSize(out pw, out ph);
                check("undo walks back to the picture as it was opened, redo forward again", walked && pw == 300 && ph == 300 && picEdit.Look == "bw" && !RedoBtn.IsEnabled, pw + "x" + ph);
                testing = false;
                bool first = !MayLeave(Lang.K("close")), second = MayLeave(Lang.K("close"));
                string said = LastLine.Text;
                testing = true;
                check("leaving an edit that is not saved takes two tries: the first one only says so", dirty && first && second && said == Lang.F("this edit is not saved: {0} again to leave it, or save first", Lang.T("close")), said);
                before = binned;
                bool savedPic = SaveNow();
                await Until(() => !saving, 30);
                BitmapSource rp = savedPic ? Imaging.Load(P("photo.png")) : null;
                string oldPic = Directory.GetFiles(bin, "*photo (old).png").FirstOrDefault() ?? "";
                PictureSize(out pw, out ph);
                check("SAVE puts the edited picture in the place of the original (300 x 300); the old one (800 x 600) is in the Recycle Bin; no copy is made", savedPic && savedPath == P("photo.png") && rp.PixelWidth == 300
                    && rp.PixelHeight == 300 && binned == before + 1 && oldPic.Length > 0 && Imaging.Load(oldPic).PixelWidth == 800 && !File.Exists(P("photo (edited).png"))
                    && LastLine.Text.StartsWith(Lang.F("saved over the original: {0}", "photo.png")), LastLine.Text);
                check("the picture on screen is then the saved one: nothing to undo, nothing unsaved", pw == 300 && ph == 300 && picEdit.Look == "" && !picEdit.HasCrop && undo.Count == 0 && !dirty && picPath == P("photo.png"), pw + "x" + ph);
                bool asJpg = SaveAsTo(P("photo small.jpg"));
                await Until(() => !saving, 30);
                byte[] head = asJpg ? File.ReadAllBytes(P("photo small.jpg")) : new byte[2];
                check("save as can change the kind of picture: photo small.jpg, next to photo.png", asJpg && head[0] == 0xFF && head[1] == 0xD8 && Imaging.Load(P("photo small.jpg")).PixelWidth == 300 && File.Exists(P("photo.png"))
                    && binned == before + 1, LastLine.Text);
                StartPictureWith(Imaging.Load(P("photo small.jpg")), "");
                bool nowhere = mode == "picture" && picPath == "" && Original() == "" && !SaveNow() && Title.Contains(Lang.T("pasted picture"));
                Do(() => picEdit.Flip());
                BitmapSource toCopy = ResultPicture();
                bool pasted = SaveAsTo(P("pasted.png"));
                await Until(() => !saving, 30);
                pasted = pasted && File.Exists(P("pasted.png")) && Imaging.Load(P("pasted.png")).PixelWidth == 300;
                check("a pasted picture has no file yet: SAVE asks where, then it is saved there", nowhere && toCopy.PixelWidth == 300 && pasted && namedPath == P("pasted.png") && !dirty, LastLine.Text);
                Do(() => picEdit.Flip());
                before = binned;
                bool rewrote = SaveNow();
                await Until(() => !saving, 30);
                check("and SAVE then rewrites that file", rewrote && binned == before + 1 && File.Exists(P("pasted.png")) && !File.Exists(P("pasted (2).png")), LastLine.Text);
                OpenFiles(new[] { P("photo.png") }, true);
                string folderSays = StageLegend.Text;
                int total = siblings.Count, steps = 0;
                while (StepPicture(-1) && steps < 9) steps++;
                var seen = new List<string> { picPath };
                while (StepPicture(1) && seen.Count < 9) seen.Add(picPath);
                check("left / right in the picture editor: the picture before / after in the same folder, in Explorer's order", total == 3 && Enumerable.Range(1, 3).Any(i => folderSays.Contains(Lang.F("  ·  {0} of {1} in this folder (left / right)", i, 3))) && seen.Count == 3 && seen.Distinct().Count() == 3
                    && seen.All(File.Exists) && seen.Contains(P("pasted.png")) && LastLine.Text == Lang.T("that is the last picture of this folder"), folderSays + " | " + string.Join(", ", seen.Select(IOPath.GetFileName)));
                // F4: the window on smaller screens (1080p at 125 %, a laptop at 150 %): all of it inside the usable area, the
                // bottom bar included, with a video open
                OpenFiles(new[] { P("trip.mp4") }, true);
                var fitSays = new List<string>();
                bool fitsAll = true;
                foreach (var wa in new[] { new Rect(-30000, -30000, 1536, 816), new Rect(-30000, -30000, 1280, 672) })
                {
                    Width = 1100; Height = 860;
                    FitToWorkArea(wa);
                    UpdateLayout();
                    double bottom = SaveHint.TranslatePoint(new Point(0, SaveHint.ActualHeight), Root).Y;
                    double saveBottom = SaveBtn.TranslatePoint(new Point(0, SaveBtn.ActualHeight), Root).Y;
                    bool inside = Left >= wa.Left && Top >= wa.Top && Left + ActualWidth <= wa.Right + 0.5 && Top + ActualHeight <= wa.Bottom + 0.5
                                  && bottom <= Root.ActualHeight && saveBottom <= Root.ActualHeight && Stage.ActualHeight > 60 && Track.ActualHeight > 0;
                    fitsAll &= inside;
                    fitSays.Add(wa.Width + "x" + wa.Height + ": window " + ActualWidth.ToString("0") + "x" + ActualHeight.ToString("0") + ", bottom line at " + bottom.ToString("0") + " of " + Root.ActualHeight.ToString("0") + ", picture " + Stage.ActualHeight.ToString("0") + " high");
                }
                Width = defW; Height = defH;
                Left = -30000; Top = -30000;
                check("F4: on a 1536 x 816 and a 1280 x 672 work area the whole window is inside it, bottom bar included, with a video open", fitsAll, string.Join(" | ", fitSays));
                  // the line that says what SAVE does stands whole at the first size, in every language (a French wording once
                // ran eight characters too long and lost its end: the test did not look)
                UpdateLayout();
                await Task.Delay(50);
                var saveLine = new TextBlock { Text = SaveHint.Text, FontFamily = SaveHint.FontFamily, FontSize = SaveHint.FontSize, FontWeight = SaveHint.FontWeight, FontStyle = SaveHint.FontStyle, FontStretch = SaveHint.FontStretch };
                saveLine.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                check("the line that says what SAVE does is not cut at the first size", SaveHint.IsVisible && saveLine.DesiredSize.Width <= SaveHint.ActualWidth + 0.5,
                      "needs " + saveLine.DesiredSize.Width.ToString("0") + ", has " + SaveHint.ActualWidth.ToString("0") + " (window " + ActualWidth.ToString("0") + ")");
                check("nothing unfinished left behind", Directory.GetFiles(W, "*", SearchOption.AllDirectories).All(f => !f.Contains(PartMark)), "");
                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { check("window test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed)");
            try { File.WriteAllLines(resultFile, lines); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }
    }
}
