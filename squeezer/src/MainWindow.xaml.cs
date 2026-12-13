using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Morpher;

namespace Squeezer
{
    // what media of one kind are made smaller with (remembered, offered first the next time)
    public sealed class TagOpt
    {
        public double GoalMB { get; set; }              // 0 = a part of the size (Ratio); else "under this many MB"
        public double Ratio { get; set; } = 0.5;
        public string Way { get; set; } = "auto";
        public string Unit { get; set; } = "MB";
    }

    public sealed class Settings
    {
        public string Format { get; set; } = "7z";      // what a folder is packed into
        public int Level { get; set; } = 2;             // 0 fast, 1 normal, 2 smallest
        public bool Check { get; set; } = true;         // read every archive back before it gets its name
        public bool OneFolder { get; set; }
        public string Folder { get; set; } = "";
        public bool OpenWhenDone { get; set; }
        public List<string> Recent { get; set; } = new List<string>();
        public Dictionary<string, TagOpt> Tags { get; set; } = new Dictionary<string, TagOpt>();
        public double WinLeft { get; set; }                     // where the window was (used again only if it still fits a screen)
        public double WinTop { get; set; }
        public double WinWidth { get; set; }
        public double WinHeight { get; set; }
        public bool WinMax { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;                             // made-up settings (pictures of the window): never written to disk

        static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

        public TagOpt For(string tag)
        {
            TagOpt o;
            if (!Tags.TryGetValue(tag, out o) || o == null) Tags[tag] = o = new TagOpt();
            return o;
        }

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
        public static readonly Brush Text = Make("#F3DCCB"), Bright = Make("#FFF1E6"), Dim = Make("#A38670"), Faint = Make("#5E4B3D"), Accent = Make("#FF8A4C"),
                                     Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Teal = Make("#5EEAD4"), Blue = Make("#6BA8FF"), Pink = Make("#FF7AD9"),
                                     Violet = Make("#B48CFF"), SelBack = Make("#2B1C10");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // One line of the list: a folder, a file, an archive or a media file, what happens to it, and how that is going.
    public sealed class ItemRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Path { get; private set; }
        public string Name { get; private set; }
        public bool IsFolder;
        public string Tag = "FILE";         // FOLDER, FILE, ARCHIVE, VIDEO, PIC, GIF, SOUND
        public long Size = -1;              // -1 while it is being measured
        public int Files, Folders;
        public MediaInfo Media;             // for pictures, gifs, video, sound
        public bool Reading;
        public What What = What.Pack;
        public string Format = "7z";
        public double GoalMB, Ratio = 0.5;  // shrink: under GoalMB, or (GoalMB = 0) down to this part of its size
        public string Group = "";           // pack: lines with the same group go into one archive
        public Work Work;
        public bool Selected;
        public string Problem = "";
        public Brush SegOn;
        string shown = "";

        public ItemRow(string path, bool folder)
        {
            Path = path.TrimEnd('\\');
            IsFolder = folder;
            try { Name = System.IO.Path.GetFileName(Path); } catch { Name = Path; }
            if (string.IsNullOrEmpty(Name)) Name = Path;
        }

        // the one line that explains the two kinds of archive (first-time users picked 7z and sent a file nobody could open)
        public static string SevenZipLine { get { return Lang.T("zip opens everywhere; 7z is smaller and needs 7-Zip to open"); } }

        public bool IsMedia { get { return Tag == "VIDEO" || Tag == "PIC" || Tag == "GIF" || Tag == "SOUND"; } }
        public bool CanShrink { get { return Media != null && Formats.Same(Media) != null; } }
        public bool CanUnpack { get { return !IsFolder && Archives.CanOpen(Path); } }
        public bool Busy { get { return Work != null && (Work.State == WorkState.Running || Work.State == WorkState.Waiting); } }
        public bool IsDone { get { return Work != null && Work.State == WorkState.Done; } }
        public bool Ready { get { return !Reading && Size >= 0 && Problem.Length == 0 && (Work == null || Work.State == WorkState.Failed || Work.State == WorkState.Stopped); } }
        // one way of counting everywhere, Explorer's: 1 MB = 1,048,576 bytes, 1 KB = 1,024
        public const double MB = 1048576;
        public long Target { get { return GoalMB > 0 ? (long)Math.Round(GoalMB * MB) : (long)(Math.Max(0, Size) * (Ratio > 0 && Ratio < 1 ? Ratio : 0.5)); } }

        // an archive Squeezer cannot open (his choice: no extra engine) is packed like any file, and the line says so
        public string Hint
        {
            get
            {
                if (IsFolder || What != What.Pack) return "";
                string k = Archives.KindOf(Path);
                if (k != "rar" && k != "other") return "";
                string ext = System.IO.Path.GetExtension(Path).ToLowerInvariant();
                return Lang.F("a {0} cannot be opened here; it can only be packed like any file", ext);
            }
        }

        // Tag is the id (kept in settings.json); this is its shown word
        public string KindTag
        {
            get
            {
                switch (Tag)
                {
                    case "FOLDER": return Lang.T("FOLDER");
                    case "ARCHIVE": return Lang.T("ARCHIVE");
                    case "VIDEO": return Lang.T("VIDEO");
                    case "SOUND": return Lang.T("SOUND");
                    case "PIC": return Lang.T("PIC");
                    case "GIF": return Lang.T("GIF");
                }
                return Lang.T("FILE");
            }
        }

        public Brush KindBrush
        {
            get
            {
                switch (Tag)
                {
                    case "FOLDER": return Ink.Accent;
                    case "ARCHIVE": return Ink.Blue;
                    case "VIDEO": return Ink.Violet;
                    case "SOUND": return Ink.Teal;
                    case "PIC": return Ink.Amber;
                    case "GIF": return Ink.Pink;
                }
                return Ink.Text;
            }
        }

        public string Details
        {
            get
            {
                if (Reading || Size < 0) return IsFolder ? Lang.T("measuring…") : Lang.T("reading…");
                if (IsFolder && Files == 0 && Folders > 0) return Lang.N(Folders, "no files, {0} empty folder", "no files, {0} empty folders", Lang.Count(Folders));
                if (IsFolder) return Lang.N(Files, "{0} file", "{0} files", Lang.Count(Files)) + " · " + Txt.Size(Size);
                if (Media != null && Media.Error.Length == 0) return Media.Describe();
                return Txt.Size(Size);
            }
        }

        public Brush DetailBrush { get { return Ink.Dim; } }

        public string TargetLabel
        {
            get
            {
                if (What == What.Unpack) return Lang.T("unpack");
                if (What == What.Shrink) return GoalMB > 0 ? "< " + MainWindow.Mb(GoalMB) : Ratio <= 0.3 ? Lang.T("quarter size") : Lang.T("half size");
                return Group.Length > 0 ? Lang.F("{0} (together)", Format) : Format;
            }
        }

        // the tooltip of the button above: how to change it, and in one line what the choice means
        public string PickTip
        {
            get
            {
                string what = What == What.Unpack ? Lang.T("unpack: what is inside lands in a folder next to the archive")
                            : What == What.Shrink ? (GoalMB > 0 ? Lang.F("made smaller in its own format, not bigger than {0}", MainWindow.Mb(GoalMB))
                                                   : Ratio <= 0.3 ? Lang.T("made a quarter of the size it has now, in its own format") : Lang.T("made half of the size it has now, in its own format"))
                            : SevenZipLine;
                return Lang.T("what happens to it: click to change (or select lines, then enter or F2)") + "\n" + what;
            }
        }

        public string Tip { get { return Path + "\n" + Details; } }       // the whole line, for when it is cut

        public bool CanPick { get { return !Busy && !Reading; } }
        public Brush RowBrush { get { return Selected ? Ink.SelBack : Brushes.Transparent; } }
        public Brush MarkBrush { get { return Selected ? Ink.Accent : Brushes.Transparent; } }
        // Hidden (not Collapsed): the button still holds its place, so the buttons stay in one straight column
        public Visibility ShowVisibility { get { return IsDone ? Visibility.Visible : Visibility.Hidden; } }
        public Visibility LineVisibility { get { return Work != null || Problem.Length > 0 || Hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility BarVisibility { get { return Work != null && Work.State == WorkState.Running ? Visibility.Visible : Visibility.Collapsed; } }
        public double Percent { get { return Work == null ? 0 : Work.Progress * 100.0; } }
        public Brush BarBrush { get { return SegOn; } }

        public Brush StateBrush
        {
            get
            {
                if (Work == null) return Ink.Amber;
                switch (Work.State)
                {
                    case WorkState.Done: return Work.Warn.Length > 0 ? Ink.Amber : Ink.Go;
                    case WorkState.Failed: return Ink.Red;
                    case WorkState.Stopped: return Ink.Amber;
                    case WorkState.Running: return Ink.Text;
                }
                return Ink.Dim;
            }
        }

        // the line under the name says the short of it (the size it was is already on the line above; a picture's
        // details only on hover): nothing is cut at the usual window size. The tooltip has all of it.
        public string StateText { get { return State(true); } }
        public string StateTip { get { return State(false); } }

        string State(bool brief)
        {
            {
                Work w = Work;
                if (w == null) return Problem.Length > 0 ? Lang.F("nothing to do: {0}", Problem) : Hint;
                string shownNote = brief && w.State == WorkState.Done && w.What == What.Shrink && w.Note.Contains("·") ? w.Note.Substring(0, w.Note.IndexOf('·')).Trim() : w.Note;
                string note = (shownNote.Length > 0 ? "  ·  " + shownNote : "") + (w.Placed.Length > 0 && w.State != WorkState.Waiting ? "  ·  " + w.Placed : "");
                switch (w.State)
                {
                    case WorkState.Waiting: return Lang.T("waiting");
                    case WorkState.Running: return Txt.Pct((w.Progress * 100).ToString("0", CultureInfo.InvariantCulture)) + note;
                    case WorkState.Failed:
                        // the engines' own words are said as what they are, never alone (Said: the engine's last line,
                        // a field of its own; the sentence is never read back). 7-Zip's: the error already says it.
                        if (w.Said.Length > 0) return w.What == What.Shrink ? Lang.F("could not make it smaller: {0}", w.Said) : w.Error;
                        return Lang.F("failed: {0}", w.Error);
                    case WorkState.Stopped: return Lang.T("stopped") + (w.Error.Length > 0 ? "  ·  " + w.Error : "");
                    case WorkState.Done:
                        string name = "";
                        try { name = System.IO.Path.GetFileName(w.OutPath); } catch { }
                        // made but not whole: the warning comes first, never a plain "done"
                        string head = w.Warn.Length > 0 ? w.Warn : Lang.T("done");
                        if (w.What == What.Unpack) return head + "  ·  " + name + (w.OutBytes > 0 ? "  ·  " + Txt.Size(w.OutBytes) : "") + note;
                        string size = "";
                        if (w.OutBytes > 0)
                        {
                            size = Txt.Size(w.OutBytes);
                            if (Size > 0 && w.Group.Length == 0)
                            {
                                double change = (w.OutBytes - Size) * 100.0 / Size;
                                string pct = Txt.Pct((change <= 0 ? "-" : "+") + Txt.Num(Math.Abs(change), Math.Abs(change) < 10 ? "0.0" : "0"));
                                size += brief ? " (" + pct + ")" : " (" + Lang.F("was {0}, {1}", Txt.Size(Size), pct) + ")";
                            }
                        }
                        return head + "  ·  " + name + (size.Length > 0 ? "  ·  " + size : "") + (w.Seconds > 0 ? "  ·  " + Txt.Time(w.Seconds) : "") + note;
                }
                return "";
            }
        }

        public void Refresh(bool force = false)
        {
            Work w = Work;
            string now = (Selected ? "S" : "") + Reading + Size + "|" + Tag + "|" + What + Format + GoalMB + Ratio + Group + "|" + Problem + "|"
                       + (w == null ? "" : w.State + "|" + (int)(w.Progress * 200) + "|" + w.OutBytes + "|" + w.Note + "|" + w.Error + "|" + w.Warn + "|" + w.Placed);
            if (!force && now == shown) return;
            shown = now;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
        }
    }

    public sealed class KindBtn
    {
        public string Tag;
        public string Label { get; set; }
        public string TargetText { get; set; }
        public Brush Color { get; set; }
    }

    public sealed class LogLine
    {
        public string Text { get; set; }
        public Brush Color { get; set; }
    }

    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        public ObservableCollection<ItemRow> Rows { get; } = new ObservableCollection<ItemRow>();
        public ObservableCollection<KindBtn> KindBtns { get; } = new ObservableCollection<KindBtn>();
        public ObservableCollection<LogLine> LogLines { get; } = new ObservableCollection<LogLine>();
        public bool Idle { get { return !running; } }

        const int MaxRows = 3000;
        static readonly string[] TagOrder = { "FOLDER", "FILE", "ARCHIVE", "VIDEO", "PIC", "GIF", "SOUND" };

        Settings set;
        readonly DispatcherTimer timer;
        readonly SemaphoreSlim readGate = new SemaphoreSlim(4);
        Runner runner;
        bool running, testing, loading, keepTag;
        bool resultsOpen;                   // "change" was clicked: the folded results bar is open again until the next run
        DateTime escAt = DateTime.MinValue; // esc during a run asks once: a second esc within 3 s stops
        int reading, anchor = -1;
        string lastFolder = "";
        double finishIn = -1;
        DateTime closeAsked = DateTime.MinValue;
        List<ItemRow> popRows = new List<ItemRow>();

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            DestBox.ToolTip = Lang.T("the folder for every result: type it, browse, or drop a folder here");      // (a text box's own words are set here)
            FitStateTag();
            DataContext = this;
            set = LoadSettings();
            ShowSettings();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += Tick;
            Buttons();
        }

        // the state tag has a fixed width (F1: the buttons never move): the longest thing it says in this language, at
        // least the 214 the English was made for
        void FitStateTag()
        {
            double most = 0;
            foreach (string t in new[] { Lang.T("[ idle ]"), Lang.T("[ reading ]"), Lang.T("[ working ]"), Lang.T("[ paused ]"), Lang.T("[ stopping ]"),
                                         Lang.T("[ stopped ]"), Lang.T("[ done, with problems ]"), Lang.T("[ done ]") })
                most = Math.Max(most, TextWidth(t, StateTag));
            StateTag.Width = Math.Max(214, Math.Ceiling(most));
        }

        // how wide a text is in the font of a given text block
        static double TextWidth(string text, TextBlock like)
        {
            var t = new TextBlock { Text = text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight };
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return t.DesiredSize.Width;
        }

        // what is remembered from an earlier start that would change a result (the way a size is reached) starts plain
        // again: only offered, never applied by itself (family rule F6)
        static Settings LoadSettings()
        {
            Settings s = Settings.Load();
            foreach (TagOpt o in s.Tags.Values) if (o != null) o.Way = "auto";
            return s;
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
        }

        // ---- the window comes back where it was, if that place still fits a screen

        void RestorePlace()
        {
            try
            {
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (set == null || set.WinWidth < 200 || set.WinHeight < 200
                    || !Native.FitsAScreen((int)(set.WinLeft * m.M11), (int)(set.WinTop * m.M22), (int)((set.WinLeft + set.WinWidth) * m.M11), (int)((set.WinTop + set.WinHeight) * m.M22)))
                {
                    FitTo(SystemParameters.WorkArea);
                    return;
                }
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = set.WinLeft;
                Top = set.WinTop;
                Width = Math.Max(MinWidth, set.WinWidth);
                Height = Math.Max(MinHeight, set.WinHeight);
                if (set.WinMax) WindowState = WindowState.Maximized;
            }
            catch { }
        }

        // The first window is never bigger than the usable part of the screen (taskbar left out, in scaled units),
        // and is centred when it had to shrink (family rule F4: a 1080p laptop at 150 % has 1280 x 672).
        internal Rect FitTo(Rect work)
        {
            double w = Math.Min(double.IsNaN(Width) ? 1060 : Width, work.Width), h = Math.Min(double.IsNaN(Height) ? 760 : Height, work.Height);
            MinWidth = Math.Min(MinWidth, w);
            MinHeight = Math.Min(MinHeight, h);
            Width = w;
            Height = h;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = work.Left + (work.Width - w) / 2;
            Top = work.Top + (work.Height - h) / 2;
            return new Rect(Left, Top, w, h);
        }

        void RememberPlace()
        {
            if (testing || set == null || set.Frozen) return;
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 200 || b.Height < 200) return;
            set.WinLeft = b.Left; set.WinTop = b.Top; set.WinWidth = b.Width; set.WinHeight = b.Height;
            set.WinMax = WindowState == WindowState.Maximized;
        }

        // ---- the keyboard on the list: Enter / F2 = the choices of the selected line(s), Ctrl+C = their paths

        // the panel that draws the lines (only those on screen exist: the list is virtualised)
        internal VirtualizingStackPanel RowPanel()
        {
            var todo = new Stack<DependencyObject>();
            todo.Push(RowList);
            while (todo.Count > 0)
            {
                DependencyObject d = todo.Pop();
                if (d is VirtualizingStackPanel p) return p;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) todo.Push(VisualTreeHelper.GetChild(d, i));
            }
            return null;
        }

        // the drawn line of a row, scrolled into view first (a line far down is not drawn until it is on screen)
        FrameworkElement ElementOf(ItemRow row)
        {
            int i = Rows.IndexOf(row);
            if (i < 0) return null;
            var c = RowList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
            if (c == null)
            {
                VirtualizingStackPanel panel = RowPanel();
                if (panel == null) return null;
                panel.BringIndexIntoViewPublic(i);
                RowList.UpdateLayout();
                c = RowList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
            }
            if (c == null) return null;
            return VisualTreeHelper.GetChildrenCount(c) > 0 ? VisualTreeHelper.GetChild(c, 0) as FrameworkElement ?? c : c;
        }

        // true = the picker was opened for the selected line(s)
        internal bool PickForSelected()
        {
            if (running) return false;
            ItemRow row = anchor >= 0 && anchor < Rows.Count && Rows[anchor].Selected ? Rows[anchor] : Rows.FirstOrDefault(r => r.Selected);
            if (row == null || !row.CanPick) return false;
            FrameworkElement at = ElementOf(row);
            at?.BringIntoView();
            OpenPicker((UIElement)at ?? RowList, RowsFor(row), false);
            return TargetPop.IsOpen;
        }

        internal string SelectedPaths() { return string.Join("\r\n", Rows.Where(r => r.Selected).Select(r => r.Path)); }

        void CopySelected()
        {
            string text = SelectedPaths();
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); int n = Rows.Count(r => r.Selected); Say(0, Lang.N(n, "copied the path of {0} line", "copied the paths of {0} lines")); }
            catch (Exception ex) { Say(2, Lang.F("could not copy ({0}): try again", Runner.PlainWords(ex))); }
        }

        void Say(int level, string text)
        {
            LogLines.Add(new LogLine { Text = DateTime.Now.ToString("HH:mm:ss") + "  " + text, Color = level == 1 ? Ink.Go : level == 2 ? Ink.Amber : level == 3 ? Ink.Red : Ink.Dim });
            while (LogLines.Count > 400) LogLines.RemoveAt(0);
            LastLine.Text = text;
            LastLine.ToolTip = text;                // the line is cut when it is long: the whole of it on hover
            LastLine.Foreground = LogLines[LogLines.Count - 1].Color;
            try { if (LogPop.IsOpen) LogList.ScrollIntoView(LogLines[LogLines.Count - 1]); } catch { }
        }

        // sizes the way Explorer counts them (1 MB = 1,024 KB), like Fmt.Size everywhere else on the window
        internal static string Mb(double mb) { return mb >= 1 ? Txt.Num(mb, "0.##") + " " + Lang.Unit("MB") : Txt.Num(mb * 1024, "0") + " " + Lang.Unit("KB"); }
        internal const double KB = 1 / 1024.0;          // one KB, in MB

        // ------------------------------------------------------------------------------------------------ adding

        static string TagOf(string path, bool folder)
        {
            if (folder) return "FOLDER";
            if (Archives.KindOf(path).Length > 0) return "ARCHIVE";
            switch (Formats.GuessKind(path))
            {
                case Kind.Video: return "VIDEO";
                case Kind.Audio: return "SOUND";
                case Kind.Picture: return "PIC";
                case Kind.Animation: return "GIF";
            }
            return "FILE";
        }

        // a folder is ONE line (it becomes one archive); a file is a line of its own
        // Paths that come from Windows (command line, drop, file dialog, copied files) are taken EXACTLY as they are;
        // only text typed or pasted as text (typed = true) is trimmed. A name ending in a dot or a space is real on the
        // disk but most programs (and .NET's normal path handling) drop that ending: it is looked at through "\\?\".
        public void AddPaths(IEnumerable<string> paths, bool typed = false)
        {
            keepTag = false;
            int added = 0, twice = 0, missing = 0;
            foreach (string raw in paths ?? new string[0])
            {
                string p = raw ?? "";
                if (typed) p = p.Trim().Trim('"');
                if (p.Length == 0) continue;
                bool odd = OddName(p);
                if (odd) { if (!Path.IsPathFullyQualified(p)) { missing++; continue; } }
                else { try { p = Path.GetFullPath(p); } catch { missing++; continue; } }
                string look = odd ? Exact(p) : p;
                bool folder = Directory.Exists(look);
                if (!folder && !File.Exists(look)) { missing++; continue; }
                if (p.Contains(Runner.PartMark)) continue;
                if (Rows.Count >= MaxRows) { Say(2, Lang.F("the list is full ({0} lines)", MaxRows)); break; }
                if (Rows.Any(r => !r.IsDone && string.Equals(r.Path, p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) { twice++; continue; }
                if (folder && Path.GetPathRoot(p) == p) { Say(2, Lang.T("a whole drive cannot be packed from here: pick the folders you want")); continue; }
                var row = new ItemRow(p, folder) { Tag = TagOf(p, folder), Reading = true, SegOn = (Brush)FindResource("SegOn") };
                DefaultAction(row);
                Rows.Add(row);
                StartRead(row);
                added++;
            }
            if (added > 0) Say(0, Lang.N(added, "added {0} line", "added {0} lines"));
            if (twice > 0) Say(0, Lang.N(twice, "{0} line was already in the list", "{0} lines were already in the list"));
            if (missing > 0) Say(2, Lang.N(missing, "{0} path was not found", "{0} paths were not found"));
            RebuildKinds();
            Buttons();
        }

        // its own name (not the folder above) ends in a dot or a space
        internal static bool OddName(string path)
        {
            string n = (path ?? "").TrimEnd('\\');
            int cut = n.LastIndexOf('\\');
            string last = cut >= 0 ? n.Substring(cut + 1) : n;
            return last.Length > 0 && !last.EndsWith(":") && (last.EndsWith(".") || last.EndsWith(" ")) && last != "." && last != "..";
        }

        // the form Windows takes literally (no dot or space dropped)
        internal static string Exact(string path)
        {
            string p = path.TrimEnd('\\');
            if (p.StartsWith(@"\\?\")) return p;
            return p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;
        }

        // Such a name is not packed: 7-Zip would keep the dot or space, but opened again Windows' usual way drops it (or
        // makes a folder that Explorer cannot even delete), so the result would not come back the same. Said on the line.
        internal static string OddWhy { get { return Lang.T("its name ends with a dot or a space: rename it first"); } }

        // what a new line starts with: an archive is opened, media are made smaller, the rest is packed
        void DefaultAction(ItemRow row)
        {
            row.Format = set.Format == "zip" ? "zip" : "7z";
            if (row.Tag == "ARCHIVE" && row.CanUnpack) row.What = What.Unpack;
            else if (row.IsMedia && row.CanShrink)
            {
                row.What = What.Shrink;
                Goal(row);
            }
            else row.What = What.Pack;
        }

        // A size chosen in an EARLIER start is only offered (in the size box), never applied by itself (family rule
        // F6): a new line starts at half size. A size chosen in THIS start is used for the next lines of that kind.
        readonly Dictionary<string, double[]> chosenNow = new Dictionary<string, double[]>();
        void Goal(ItemRow row)
        {
            double[] now;
            if (!chosenNow.TryGetValue(row.Tag, out now)) now = new[] { 0, 0.5 };
            row.GoalMB = now[0];
            row.Ratio = now[1];
        }

        void StartRead(ItemRow row)
        {
            reading++;
            string path = row.Path;
            bool folder = row.IsFolder, media = row.IsMedia;
            Task.Run(() =>
            {
                readGate.Wait();
                try
                {
                    long bytes = 0;
                    int files = 1, folders = 0;
                    MediaInfo info = null;
                    if (OddName(path)) return Tuple.Create(0L, 0, (MediaInfo)null, 0);        // not done (the line says why): nothing to read
                    if (folder) Runner.Measure(path, out bytes, out files, out folders);
                    else
                    {
                        bytes = new FileInfo(path).Length;
                        if (media) info = Prober.Read(path);
                    }
                    return Tuple.Create(bytes, files, info, folders);
                }
                catch { return Tuple.Create(0L, 0, (MediaInfo)null, 0); }
                finally { readGate.Release(); }
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                reading--;
                if (!Rows.Contains(row)) { Buttons(); return; }
                row.Size = t.Result.Item1;
                row.Files = t.Result.Item2;
                row.Folders = t.Result.Item4;
                row.Reading = false;
                if (media)
                {
                    row.Media = t.Result.Item3 != null && t.Result.Item3.Error.Length == 0 ? t.Result.Item3 : null;
                    // what the file really is decides (a .gif that is one picture, a renamed file...)
                    if (row.Media == null) row.Tag = "FILE";
                    else row.Tag = row.Media.Kind == Kind.Video ? "VIDEO" : row.Media.Kind == Kind.Audio ? "SOUND" : row.Media.Kind == Kind.Animation ? "GIF" : row.Media.Kind == Kind.Picture ? "PIC" : "FILE";
                    DefaultAction(row);
                }
                Recheck(row);
                row.Refresh(true);
                RebuildKinds();
                Buttons();
            })));
        }

        public void AddFromCommandLine(string[] args)
        {
            var paths = (args ?? new string[0]).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
            if (paths.Count > 0) AddPaths(paths);
        }

        // said on the line before anything runs
        void Recheck(ItemRow row)
        {
            row.Problem = "";
            if (OddName(row.Path)) { row.Problem = OddWhy; return; }
            if (row.Reading || row.Size < 0) return;
            if (row.What == What.Shrink && row.GoalMB > 0 && row.Size <= row.Target) row.Problem = Lang.F("it is already under {0}", Mb(row.GoalMB));
            else if (row.What == What.Pack && row.IsFolder && row.Files == 0 && row.Folders == 0) row.Problem = Lang.T("the folder is empty");
        }

        // ------------------------------------------------------------------------------------------------ the strip, selecting

        static string Count(string tag, int n)
        {
            switch (tag)
            {
                case "FOLDER": return Lang.N(n, "{0} folder", "{0} folders");
                case "ARCHIVE": return Lang.N(n, "{0} archive", "{0} archives");
                case "VIDEO": return Lang.N(n, "{0} video", "{0} videos");
                case "PIC": return Lang.N(n, "{0} picture", "{0} pictures");
                case "GIF": return Lang.N(n, "{0} gif", "{0} gifs");
                case "SOUND": return Lang.N(n, "{0} sound", "{0} sounds");
            }
            return Lang.N(n, "{0} file", "{0} files");
        }

        void RebuildKinds()
        {
            KindBtns.Clear();
            if (Rows.Count > 1)
                foreach (string tag in TagOrder)
                {
                    var mine = Rows.Where(r => r.Tag == tag).ToList();
                    if (mine.Count == 0) continue;
                    string first = mine[0].TargetLabel;
                    KindBtns.Add(new KindBtn { Tag = tag, Label = Count(tag, mine.Count), TargetText = mine.All(r => r.TargetLabel == first) ? first : Lang.T("mixed"), Color = mine[0].KindBrush });
                }
            int n = Rows.Count(r => r.Selected);
            SelStrip.Visibility = Rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            SelBtn.Visibility = n >= 2 ? Visibility.Visible : Visibility.Collapsed;
            SelBtn.Content = Lang.F("{0} selected -> …", n);
            KindFits();
        }

        // the strip is one line: when it does not fit, it ends in "…" and its tooltip says all of it
        void KindFits()
        {
            bool over = KindScroll.ExtentWidth > KindScroll.ViewportWidth + 0.5;
            KindMore.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
            KindScroll.ToolTip = over ? string.Join("\n", KindBtns.Select(b => b.Label + " -> " + b.TargetText)) : null;
        }

        void OnKindScroll(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) KindFits();
        }

        internal void ClickRow(ItemRow row, bool ctrl, bool shift)
        {
            int i = Rows.IndexOf(row);
            if (i < 0) return;
            if (shift && anchor >= 0 && anchor < Rows.Count)
            {
                if (!ctrl) foreach (ItemRow r in Rows) r.Selected = false;
                for (int k = Math.Min(anchor, i); k <= Math.Max(anchor, i); k++) Rows[k].Selected = true;
            }
            else if (ctrl) { row.Selected = !row.Selected; anchor = i; }
            else
            {
                bool wasAlone = row.Selected && Rows.Count(r => r.Selected) == 1;
                foreach (ItemRow r in Rows) r.Selected = false;
                row.Selected = !wasAlone;
                anchor = i;
            }
            AfterSelect();
        }

        internal void SelectWhere(Func<ItemRow, bool> which)
        {
            foreach (ItemRow r in Rows) r.Selected = which(r);
            AfterSelect();
        }

        void AfterSelect()
        {
            foreach (ItemRow r in Rows) r.Refresh();
            RebuildKinds();
        }

        static ItemRow RowOf(object sender) { return (sender as FrameworkElement)?.DataContext as ItemRow; }

        void OnRowClick(object sender, MouseButtonEventArgs e)
        {
            ItemRow row = RowOf(sender);
            if (row == null) return;
            if (e.ClickCount == 2)
            {
                string path = row.IsDone && (File.Exists(row.Work.OutPath) || Directory.Exists(row.Work.OutPath)) ? row.Work.OutPath : row.Path;
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception ex) { Say(2, Lang.F("could not open it ({0}): Windows may have no program for this kind of file", Runner.PlainWords(ex))); }
                return;
            }
            ClickRow(row, (Keyboard.Modifiers & ModifierKeys.Control) != 0, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }

        void OnRowRight(object sender, MouseButtonEventArgs e)
        {
            ItemRow row = RowOf(sender);
            if (row == null) return;
            if (!row.Selected) { foreach (ItemRow r in Rows) r.Selected = false; row.Selected = true; anchor = Rows.IndexOf(row); AfterSelect(); }
            var at = sender as UIElement;
            LineMenu(row, at).IsOpen = true;
            e.Handled = true;
        }

        // the family's right-click: show in folder, copy path, remove, then the tool's own line
        internal ContextMenu LineMenu(ItemRow row, UIElement at)
        {
            var m = new ContextMenu { Background = Ink.Make("#14100C"), Foreground = Ink.Text, BorderBrush = (Brush)FindResource("LineHi"), PlacementTarget = at, Placement = PlacementMode.MousePoint };
            Func<string, string, bool, Action, MenuItem> item = (text, key, on, act) =>
            {
                var mi = new MenuItem { Header = text, InputGestureText = key, IsEnabled = on, Foreground = Ink.Text };
                mi.Click += (s, e) => act();
                m.Items.Add(mi);
                return mi;
            };
            item(Lang.T("show in folder"), "ctrl+enter", true, () => ShowInFolder(row));
            item(Lang.T("copy path"), "ctrl+c", true, CopySelected);
            item(Lang.T("remove from the list"), "del", !running, RemoveSelected);
            m.Items.Add(new Separator());
            item(Lang.T("what happens to it…"), "F2", !running && row.CanPick, () => OpenPicker(at, RowsFor(row), true));
            return m;
        }

        internal void ShowInFolder(ItemRow row)
        {
            if (row == null) return;
            string path = row.IsDone ? row.Work.OutPath : row.Path;
            try
            {
                if (File.Exists(path) || Directory.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else Say(2, Lang.F("it is not there any more: {0}", path));
            }
            catch (Exception ex) { Say(2, Lang.F("could not show it ({0}): try again", Runner.PlainWords(ex))); }
        }

        void OnKindBtn(object sender, RoutedEventArgs e)
        {
            var b = (sender as FrameworkElement)?.DataContext as KindBtn;
            if (b != null) OpenPicker(sender as UIElement, Rows.Where(r => r.Tag == b.Tag).ToList(), false);
        }

        void OnSelBtn(object sender, RoutedEventArgs e) { OpenPicker(sender as UIElement, Rows.Where(r => r.Selected).ToList(), false); }

        void OnRowTarget(object sender, RoutedEventArgs e)
        {
            ItemRow row = RowOf(sender);
            if (row != null) OpenPicker(sender as UIElement, RowsFor(row), false);
        }

        internal List<ItemRow> RowsFor(ItemRow row)
        {
            if (row.Selected && Rows.Count(r => r.Selected) > 1) return Rows.Where(r => r.Selected).ToList();
            return new List<ItemRow> { row };
        }

        internal void RemoveSelected()
        {
            if (running) return;
            var gone = Rows.Where(r => r.Selected).ToList();
            if (gone.Count == 0) return;
            keepTag = false;
            foreach (ItemRow r in gone) Rows.Remove(r);
            anchor = -1;
            Ungroup();
            RebuildKinds();
            Buttons();
        }

        // a group of one is no group
        void Ungroup()
        {
            foreach (var g in Rows.Where(r => r.Group.Length > 0).GroupBy(r => r.Group).Where(g => g.Count() < 2).ToList())
                foreach (ItemRow r in g) { r.Group = ""; r.Refresh(true); }
        }

        // ------------------------------------------------------------------------------------------------ what happens to a line

        // these lines are packed (7z or zip) / opened / made smaller; lines it makes no sense for are left as they are
        internal void SetAction(IEnumerable<ItemRow> rows, What what, string format = null)
        {
            if (running) return;
            keepTag = false;
            foreach (ItemRow r in rows.ToList())
            {
                if (r.Busy) continue;
                if (what == What.Unpack && !r.CanUnpack) continue;
                if (what == What.Shrink && !r.CanShrink) continue;
                r.What = what;
                if (what == What.Pack && format != null) r.Format = format == "zip" ? "zip" : "7z";
                if (what != What.Pack) r.Group = "";
                if (what == What.Shrink) Goal(r);
                r.Work = null;
                Recheck(r);
                r.Refresh(true);
            }
            if (what == What.Pack && format != null) { set.Format = format == "zip" ? "zip" : "7z"; set.Save(); }
            Ungroup();
            RebuildKinds();
            Buttons();
        }

        // how small these media get: under 'mb', or (mb = 0) down to 'ratio' of their size
        internal void SetGoal(IEnumerable<ItemRow> rows, double mb, double ratio)
        {
            if (running) return;
            keepTag = false;
            foreach (ItemRow r in rows.ToList())
            {
                if (r.Busy || r.What != What.Shrink) continue;
                r.GoalMB = Math.Max(0, mb);
                if (mb <= 0) r.Ratio = ratio;
                chosenNow[r.Tag] = new[] { r.GoalMB, r.Ratio };
                TagOpt o = set.For(r.Tag);
                if (r.GoalMB > 0) o.GoalMB = r.GoalMB;      // remembered only to be OFFERED next time (the size box)
                r.Work = null;
                Recheck(r);
                r.Refresh(true);
            }
            set.Save();
            RebuildKinds();
            Buttons();
        }

        internal void ApplyCustom(string tag, IEnumerable<ItemRow> rows, string text, string unit)
        {
            TagOpt o = set.For(tag);
            o.Unit = unit == "KB" ? "KB" : "MB";
            double v;
            string typedUnit;
            if (ReadSize(text, out v, out typedUnit) && v > 0 && v < 1000000)
            {
                // a unit typed with the number ("8 mo", "500 KB") wins over the unit button
                double inMb = v * (typedUnit == null ? (o.Unit == "KB" ? KB : 1) : typedUnit == "B" ? KB / 1024 : typedUnit == "KB" ? KB : typedUnit == "GB" ? 1024 : typedUnit == "TB" ? 1048576 : 1);
                if (typedUnit == "KB" || typedUnit == "MB") o.Unit = typedUnit;
                SetGoal(rows, inMb, 0.5);
            }
            else
            {
                set.Save();
                if ((text ?? "").Trim().Length > 0) Say(2, Lang.F("\"{0}\" is not a size: type a number above 0, like 1.5 or 500", text.Trim()));
            }
        }

        // a typed size, in either language: "1.5", "1,5", "1,000" (English), "1 000", "8 mo", "8,5 MB", "500kb".
        // unit = null when none was typed; a word that is no unit makes it no size.
        internal static bool ReadSize(string text, out double v, out string unit)
        {
            v = 0;
            unit = null;
            string t = (text ?? "").Trim();
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(t, @"^(.*?)\s*(\p{L}+)$");
            if (m.Success)
            {
                unit = Lang.ReadUnit(m.Groups[2].Value);
                if (unit == null) return false;
                t = m.Groups[1].Value;
            }
            return Lang.TryNumber(t, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
        }

        // several packed lines into ONE archive (or each its own again)
        internal void SetTogether(IEnumerable<ItemRow> rows, bool together)
        {
            if (running) return;
            keepTag = false;
            var packs = rows.Where(r => r.What == What.Pack && !r.Busy).ToList();
            string id = together && packs.Count > 1 ? Guid.NewGuid().ToString("N").Substring(0, 8) : "";
            string format = packs.Count > 0 ? packs[0].Format : "7z";
            foreach (ItemRow r in packs)
            {
                r.Group = id;
                if (id.Length > 0) r.Format = format;       // one archive has one format
                r.Work = null;
                r.Refresh(true);
            }
            Ungroup();
            RebuildKinds();
            Buttons();
        }

        internal void SetOpt(Action<Settings> change)
        {
            change(set);
            set.Save();
        }

        void OpenPicker(UIElement at, List<ItemRow> rows, bool atMouse)
        {
            if (running) return;
            rows = rows.Where(r => r.CanPick).ToList();
            if (rows.Count == 0) return;
            popRows = rows;
            TargetPopTitle.Text = rows.Count == 1 ? rows[0].Name + ":" : Lang.F("{0} lines:", rows.Count);
            FillPicker();
            TargetPop.PlacementTarget = at;
            TargetPop.Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom;
            TargetPop.IsOpen = true;
        }

        ToggleButton MakeChip(string text, bool on, string tip, Thickness gap, Action click)
        {
            var b = new ToggleButton { Content = text, IsChecked = on, Style = (Style)FindResource("Chip"), Margin = gap, ToolTip = tip };
            // it reacts to being CHOSEN, whatever chose it (mouse, keyboard, a screen reader): a click on an unchosen
            // chip checks it, a click on a chosen one unchecks it; either way "set to this" is done once
            b.Checked += (s, e) => { chipRuns++; click(); };
            b.Unchecked += (s, e) => { chipRuns++; click(); };
            return b;
        }

        int chipRuns;           // tests: how many times a chip did its work
        internal readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Action> TypedSize = new System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Action>();     // the size box's "enter"

        static T FindDown<T>(DependencyObject root) where T : DependencyObject
        {
            var todo = new Queue<DependencyObject>();
            todo.Enqueue(root);
            while (todo.Count > 0)
            {
                DependencyObject d = todo.Dequeue();
                if (d is T t) return t;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) todo.Enqueue(VisualTreeHelper.GetChild(d, i));
            }
            return null;
        }

        static IEnumerable<DependencyObject> Logical(DependencyObject root)
        {
            if (root == null) yield break;
            var todo = new Queue<DependencyObject>();           // in the order they are shown
            todo.Enqueue(root);
            while (todo.Count > 0)
            {
                DependencyObject d = todo.Dequeue();
                yield return d;
                foreach (object c in LogicalTreeHelper.GetChildren(d)) if (c is DependencyObject dc) todo.Enqueue(dc);
            }
        }

        FrameworkElement MakePills(string[] labels, string[] tips, int on, Action<int> pick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            string group = "g" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < labels.Length; i++)
            {
                int n = i;
                var b = new RadioButton { Content = labels[i], IsChecked = i == on, GroupName = group, Style = (Style)FindResource("Pill"), ToolTip = tips == null ? null : tips[i] };
                b.Checked += (s, e) => pick(n);         // chosen by anything, not only a mouse click
                row.Children.Add(b);
            }
            return new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
        }

        // the labels of the picker's option rows share one column: 96 wide (the English), wider when this language's
        // longest label needs it
        double labelWidth;
        double LabelWidth()
        {
            if (labelWidth > 0) return labelWidth;
            if (Lang.IsEnglish) return labelWidth = 96;
            var like = new TextBlock { FontFamily = FontFamily, FontSize = FontSize };
            double most = new[] { Lang.T("down to"), Lang.T("to get there"), Lang.T("effort") }.Max(t => TextWidth(t, like));
            return labelWidth = Math.Max(96, Math.Ceiling(most + 12));
        }

        void OptionRow(Panel root, string label, FrameworkElement what)
        {
            var d = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var l = new TextBlock { Text = label, Foreground = Ink.Dim, Width = LabelWidth(), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(l, Dock.Left);
            d.Children.Add(l);
            what.HorizontalAlignment = HorizontalAlignment.Left;
            d.Children.Add(what);
            root.Children.Add(d);
        }

        // which choices and options concern these lines (used by the picker, and checked by the tests)
        internal List<string> ChoiceNames(List<ItemRow> mine)
        {
            var names = new List<string>();
            if (mine.Any(r => r.CanShrink)) names.Add("smaller");
            if (mine.Any(r => r.CanUnpack)) names.Add("unpack");
            names.Add("7z");
            names.Add("zip");
            if (mine.Any(r => r.What == What.Shrink))
            {
                names.Add("down to");
                if (mine.Any(r => r.What == What.Shrink && r.Tag != "SOUND")) names.Add("to fit");
            }
            return names;
        }

        // The picker: per kind of line, what can happen to it and, under that, only the options of what was picked.
        void FillPicker()
        {
            var root = new StackPanel();
            Thickness gap = new Thickness(0, 0, 5, 5);
            var tags = TagOrder.Where(t => popRows.Any(r => r.Tag == t && r.CanPick)).ToList();
            for (int i = 0; i < tags.Count; i++)
            {
                string tag = tags[i];
                var mine = popRows.Where(r => r.Tag == tag && r.CanPick).ToList();
                List<string> names = ChoiceNames(mine);
                if (tags.Count > 1)
                {
                    if (i > 0) root.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(0, 13, 0, 11) });
                    root.Children.Add(new TextBlock { Text = Count(tag, mine.Count), Foreground = mine[0].KindBrush, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 7) });
                }
                var chips = new WrapPanel();
                if (names.Contains("smaller"))
                    chips.Children.Add(MakeChip(Lang.T("make smaller"), mine.All(r => r.What == What.Shrink), Lang.T("the same kind of file, smaller: down to a size you choose, with as much quality as that size allows"),
                        new Thickness(0, 0, 14, 5), () => { SetAction(mine, What.Shrink); FillPicker(); }));
                if (names.Contains("unpack"))
                    chips.Children.Add(MakeChip(Lang.T("unpack"), mine.All(r => r.What == What.Unpack), Lang.T("open the archive: its content lands in a folder next to it"), new Thickness(0, 0, 14, 5), () => { SetAction(mine, What.Unpack); FillPicker(); }));
                chips.Children.Add(MakeChip(Lang.T("pack: 7z"), mine.All(r => r.What == What.Pack && r.Format == "7z"), Lang.T("into a .7z archive: the smallest. Windows 11, 7-Zip and WinRAR open it"), gap, () => { SetAction(mine, What.Pack, "7z"); FillPicker(); }));
                chips.Children.Add(MakeChip(Lang.T("pack: zip"), mine.All(r => r.What == What.Pack && r.Format == "zip"), Lang.T("into a .zip archive: a bit bigger, but every PC, Mac and phone opens it"), gap, () => { SetAction(mine, What.Pack, "zip"); FillPicker(); }));
                root.Children.Add(chips);
                if (i == 0) root.Children.Add(new TextBlock { Text = ItemRow.SevenZipLine, Foreground = Ink.Dim, Margin = new Thickness(0, 0, 0, 4) });

                if (names.Contains("down to"))
                {
                    var shr = mine.Where(r => r.What == What.Shrink).ToList();
                    TagOpt o = set.For(tag);
                    bool sameGoal = shr.Select(r => r.GoalMB + "/" + (r.GoalMB > 0 ? 0 : r.Ratio)).Distinct().Count() == 1;
                    double goal = sameGoal ? shr[0].GoalMB : -1, ratio = sameGoal && shr[0].GoalMB <= 0 ? shr[0].Ratio : -1;
                    double[] presets = tag == "PIC" ? new[] { 100 * KB, 250 * KB, 500 * KB, 1, 2, 5, 8 } : tag == "SOUND" ? new[] { 1.0, 5, 10, 20, 50 }
                                     : tag == "GIF" ? new[] { 250 * KB, 500 * KB, 1, 2, 5, 8, 10, 25 } : new[] { 8.0, 10, 20, 25, 50, 100, 500 };
                    var row = new WrapPanel();
                    row.Children.Add(MakeChip(Lang.T("half"), ratio > 0.3, Lang.T("half the size it has now"), gap, () => { SetGoal(shr, 0, 0.5); FillPicker(); }));
                    row.Children.Add(MakeChip(Lang.T("a quarter"), ratio > 0 && ratio <= 0.3, Lang.T("a quarter of the size it has now"), new Thickness(0, 0, 14, 5), () => { SetGoal(shr, 0, 0.25); FillPicker(); }));
                    foreach (double p in presets)
                    {
                        double v = p;
                        row.Children.Add(MakeChip(Mb(v), Math.Abs(goal - v) < 1e-9, Lang.F("not bigger than {0}", Mb(v)), gap, () => { SetGoal(shr, v, 0.5); FillPicker(); }));
                    }
                    bool custom = goal > 0 && !presets.Any(p => Math.Abs(p - goal) < 1e-9);
                    string unit = o.Unit == "KB" ? "KB" : "MB";
                    // the size used last time is OFFERED here (grey), never applied by itself: enter uses it
                    bool offer = !custom && o.GoalMB > 0 && Math.Abs(goal - o.GoalMB) > 1e-9;
                    if (offer) unit = o.GoalMB < 1 ? "KB" : "MB";          // offered in the unit it reads best in
                    double shown = custom ? goal : offer ? o.GoalMB : 0;
                    var box = new TextBox { Style = (Style)FindResource("Field"), Width = 78, Tag = Lang.T("other"), Text = shown > 0 ? Txt.Num(shown / (unit == "KB" ? KB : 1), "0.###") : "",
                                            ToolTip = offer ? Lang.F("last time: {0}. press enter to use it again, or type another size", Mb(o.GoalMB)) : Lang.T("another size: type the number, then enter (click the unit to switch between MB and KB)"),
                                            Margin = new Thickness(6, 0, 5, 5) };
                    if (offer) box.Foreground = Ink.Dim;
                    System.Windows.Automation.AutomationProperties.SetName(box, Lang.T("another size"));
                    Action typed = () => { ApplyCustom(tag, shr, box.Text, unit); FillPicker(); };
                    TypedSize.AddOrUpdate(box, typed);
                    box.KeyDown += (s, e) =>
                    {
                        if (e.Key != Key.Enter) return;
                        typed();
                        e.Handled = true;
                    };
                    row.Children.Add(box);
                    var unitBtn = new Button { Style = (Style)FindResource("Link"), Foreground = custom ? Ink.Accent : Ink.Text, Margin = new Thickness(0, 0, 0, 5), VerticalAlignment = VerticalAlignment.Center,
                                               Content = new TextBlock { Text = Lang.Unit(unit), TextDecorations = TextDecorations.Underline, FontWeight = FontWeights.Bold }, ToolTip = Lang.T("click to switch between MB and KB") };
                    System.Windows.Automation.AutomationProperties.SetName(unitBtn, Lang.F("unit: {0}", Lang.Unit(unit)));
                    unitBtn.Click += (s, e) => { ApplyCustom(tag, shr, box.Text, unit == "KB" ? "MB" : "KB"); FillPicker(); };
                    row.Children.Add(unitBtn);
                    OptionRow(root, Lang.T("down to"), row);
                    if (names.Contains("to fit"))
                    {
                        string[] ways = { "auto", "quality", "picture" };
                        OptionRow(root, Lang.T("to get there"), MakePills(new[] { Lang.T("best mix"), Lang.T("lower the quality"), Lang.T("smaller picture") },
                            new[] { Lang.T("the best mix: quality first, then a smaller picture or fewer pictures a second, only as far as needed"),
                                    Lang.T("the picture keeps its size: only the quality (or the pace of a gif) comes down"),
                                    Lang.T("a smaller but clean picture, rather than a big blurry one") },
                            Math.Max(0, Array.IndexOf(ways, o.Way ?? "auto")), n => { o.Way = ways[n]; set.Save(); FillPicker(); }));
                    }
                }
            }

            // packing: the same options for every archive, and "all in one"
            var packs = popRows.Where(r => r.What == What.Pack && r.CanPick).ToList();
            if (packs.Count > 0)
            {
                root.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(0, 13, 0, 4) });
                OptionRow(root, Lang.T("effort"), MakePills(new[] { Lang.T("fast"), Lang.T("normal"), Lang.T("smallest") },
                    new[] { Lang.T("quick, a bit bigger"), Lang.T("a good middle"), Lang.T("the smallest archive: slower, worth it for things you keep or send") },
                    Math.Max(0, Math.Min(2, set.Level)), n => { set.Level = n; set.Save(); FillPicker(); }));
                var checks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
                var c = new CheckBox { Content = Lang.T("check each archive after"), IsChecked = set.Check, Style = (Style)FindResource("Check"), Margin = new Thickness(0, 0, 22, 0),
                                       ToolTip = Lang.T("the whole archive is read back and unpacked in memory before it gets its name: a bit longer, and you know it opens") };
                RoutedEventHandler checkChanged = (s, e) => { set.Check = c.IsChecked == true; set.Save(); };
                c.Checked += checkChanged;
                c.Unchecked += checkChanged;
                checks.Children.Add(c);
                if (packs.Count > 1)
                {
                    bool together = packs[0].Group.Length > 0 && packs.All(r => r.Group == packs[0].Group);
                    var t = new CheckBox { Content = Lang.F("these {0} in one archive", packs.Count), IsChecked = together, Style = (Style)FindResource("Check"),
                                           ToolTip = Lang.T("one archive holding all of them, instead of one archive each") };
                    RoutedEventHandler togetherChanged = (s, e) => { SetTogether(packs, t.IsChecked == true); FillPicker(); };
                    t.Checked += togetherChanged;
                    t.Unchecked += togetherChanged;
                    checks.Children.Add(t);
                }
                root.Children.Add(checks);
            }
            PickHost.Content = root;
        }

        // ------------------------------------------------------------------------------------------------ list buttons

        void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("files to make smaller, to pack, or archives to open"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddPaths(d.FileNames);
        }

        void OnAddFolder(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = Lang.T("folders to pack") };
            if (d.ShowDialog(this) == true) AddPaths(d.FolderNames);
        }

        void OnPaste(object sender, RoutedEventArgs e) { Paste(); }

        void Paste()
        {
            if (running) return;
            try
            {
                if (Clipboard.ContainsFileDropList()) { AddPaths(Clipboard.GetFileDropList().Cast<string>().ToList()); return; }
                if (Clipboard.ContainsText())
                {
                    var paths = Clipboard.GetText().Split('\n').Select(l => l.Trim().Trim('"')).Where(l => l.Length > 2 && (File.Exists(l) || Directory.Exists(l))).ToList();
                    if (paths.Count > 0) { AddPaths(paths, true); return; }
                }
                Say(0, Lang.T("nothing to paste: copy files or folders in Explorer first, or copy a path"));
            }
            catch (Exception ex) { Say(2, Lang.F("could not read the clipboard ({0}): copy again, then paste", Runner.PlainWords(ex))); }
        }

        void OnClear(object sender, RoutedEventArgs e) { Clear(); }

        internal void Clear()
        {
            if (running) return;
            keepTag = false;
            var done = Rows.Where(r => r.IsDone).ToList();
            if (done.Count > 0) foreach (ItemRow r in done) Rows.Remove(r);
            else Rows.Clear();
            Ungroup();
            RebuildKinds();
            Buttons();
        }

        void OnRemove(object sender, RoutedEventArgs e)
        {
            ItemRow row = RowOf(sender);
            if (row == null || running) return;
            keepTag = false;
            Rows.Remove(row);
            Ungroup();
            RebuildKinds();
            Buttons();
        }

        void OnShowRow(object sender, RoutedEventArgs e) { ShowInFolder(RowOf(sender)); }

        void OnAddKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            string p = AddBox.Text.Trim().Trim('"');
            if (p.Length == 0) return;
            AddPaths(new[] { p }, true);
            AddBox.Text = "";
            e.Handled = true;
        }

        void OnFilesDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnFilesDrop(object sender, DragEventArgs e)
        {
            if (running) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) AddPaths(paths);
            e.Handled = true;
        }

        // ------------------------------------------------------------------------------------------------ where results go

        void ShowSettings()
        {
            loading = true;
            (set.OneFolder ? OutOne : OutNext).IsChecked = true;
            DestBox.Text = set.Folder ?? "";
            OpenBox.IsChecked = set.OpenWhenDone;
            loading = false;
            FolderState();
        }

        void FolderState()
        {
            bool one = OutOne.IsChecked == true;
            DestBox.IsEnabled = one;
            RecentBtn.IsEnabled = one && set.Recent.Count > 0;
            DestBox.Opacity = one ? 1 : 0.45;
        }

        void OnOption(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            set.OneFolder = OutOne.IsChecked == true;
            set.OpenWhenDone = OpenBox.IsChecked == true;
            set.Save();
            FolderState();
        }

        void OnDestTyped(object sender, TextChangedEventArgs e)
        {
            if (!loading && set != null) set.Folder = DestBox.Text;
        }

        void Remember(string folder)
        {
            set.Recent.RemoveAll(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase));
            set.Recent.Insert(0, folder);
            while (set.Recent.Count > 8) set.Recent.RemoveAt(set.Recent.Count - 1);
            set.Folder = folder;
            set.Save();
        }

        internal void UseFolder(string folder)
        {
            loading = true;
            DestBox.Text = folder;
            OutOne.IsChecked = true;
            loading = false;
            set.Folder = folder;
            set.OneFolder = true;
            set.Save();
            FolderState();
        }

        void OnBrowse(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("the folder the results go into") };
            try { if (Directory.Exists(DestBox.Text.Trim())) d.InitialDirectory = DestBox.Text.Trim(); } catch { }
            if (d.ShowDialog(this) == true) UseFolder(d.FolderName);
        }

        void OnRecent(object sender, RoutedEventArgs e)
        {
            if (running || set.Recent.Count == 0) return;
            RecentItems.ItemsSource = set.Recent.ToList();
            RecentPop.PlacementTarget = sender as UIElement;
            RecentPop.IsOpen = true;
        }

        void OnRecentPick(object sender, RoutedEventArgs e)
        {
            RecentPop.IsOpen = false;
            string p = (sender as FrameworkElement)?.Tag as string;
            if (!string.IsNullOrEmpty(p)) UseFolder(p);
        }

        void OnDestDragOver(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effects = paths != null && paths.Length == 1 && Directory.Exists(paths[0]) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDestDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length == 1 && Directory.Exists(paths[0])) UseFolder(paths[0]);
            e.Handled = true;
        }

        void OnLog(object sender, RoutedEventArgs e)
        {
            LogPop.PlacementTarget = sender as UIElement;
            LogPop.IsOpen = true;
            try { if (LogLines.Count > 0) LogList.ScrollIntoView(LogLines[LogLines.Count - 1]); } catch { }
        }

        // ------------------------------------------------------------------------------------------------ running

        void OnResultsChange(object sender, RoutedEventArgs e) { resultsOpen = true; Buttons(); }

        void Buttons()
        {
            // while it works, and once it is done, "results" folds to one line (unless "change" opened it again)
            bool fold = Rows.Count > 0 && (running || keepTag) && !resultsOpen;
            OptionsPanel.Visibility = Rows.Count > 0 && !fold ? Visibility.Visible : Visibility.Collapsed;
            ResultsLine.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
            if (fold)
            {
                string dest = DestBox.Text.Trim().Trim('"');
                ResultsText.Text = (OutOne.IsChecked == true && dest.Length > 0 ? Lang.F("results go into {0}", dest) : Lang.T("results go next to each original")) + (OpenBox.IsChecked == true ? "  ·  " + Lang.T("opened when done") : "");
                ResultsText.ToolTip = ResultsText.Text;
                ResultsChange.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            }
            StatusPanel.Visibility = running || Rows.Any(r => r.Work != null) ? Visibility.Visible : Visibility.Collapsed;
            int ready = Rows.Count(r => r.Ready);
            int blocked = Rows.Count(r => !r.Reading && r.Size >= 0 && !r.Ready && !r.IsDone && !r.Busy);      // lines that cannot be done (the reason is on them)
            StartBtn.IsEnabled = !running && (ready > 0 || reading > 0);
            StartBtn.Content = running ? Lang.T("[ WORKING ]") : reading > 0 && ready == 0 ? Lang.T("[ READING… ]")
                             : ready > 0 ? (blocked > 0 ? Lang.F("[ SQUEEZE {0} of {1} ]", ready, ready + blocked) : Lang.F("[ SQUEEZE {0} ]", ready)) : Lang.T("[ SQUEEZE ]");
            PauseBtn.IsEnabled = running;
            StopBtn.IsEnabled = running;
            PauseBtn.Content = running && runner != null && runner.Paused ? Lang.T("[ RESUME ]") : Lang.T("[ PAUSE ]");
            FolderBtn.IsEnabled = lastFolder.Length > 0;
            EmptyHint.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ListLegend.Text = Rows.Count == 0 ? Lang.T("files and folders") : Lang.F("files and folders ({0})", Rows.Count);
            if (!running && !keepTag)
            {
                StateTag.Text = reading > 0 ? Lang.T("[ reading ]") : Lang.T("[ idle ]");
                StateTag.Foreground = Ink.Dim;
            }
        }

        void OnStart(object sender, RoutedEventArgs e) { StartRun(); }
        void OnPause(object sender, RoutedEventArgs e) { TogglePause(); }
        void OnStop(object sender, RoutedEventArgs e) { StopRun(); }

        internal void TogglePause()
        {
            if (!running || runner == null) return;
            if (runner.Paused) { runner.Resume(); Say(0, Lang.T("carrying on")); }
            else { runner.Pause(); Say(0, Lang.T("paused")); }
            Buttons();
        }

        internal void StopRun()
        {
            if (running && runner != null) { runner.Cancel(); Say(2, Lang.T("stopping: unfinished results are removed, originals are untouched")); }
        }

        // esc while it works: the first press only asks, a second one within 3 s stops (true = it stopped)
        internal bool EscDuringRun()
        {
            if (!running) return false;
            if ((DateTime.Now - escAt).TotalSeconds <= 3)
            {
                escAt = DateTime.MinValue;
                StopRun();
                return true;
            }
            escAt = DateTime.Now;
            Say(2, Lang.T("press esc again to stop"));
            return false;
        }

        internal bool StartRun()
        {
            if (running) return false;
            if (reading > 0) { Say(2, Lang.N(reading, "still reading {0} line: one moment, then press again", "still reading {0} lines: one moment, then press again")); return false; }
            var todo = Rows.Where(r => r.Ready).ToList();
            if (todo.Count == 0)
            {
                Say(0, Rows.Count == 0 ? Lang.T("nothing to do: add files or folders first")
                     : Rows.Any(r => r.Problem.Length > 0 && r.Work == null) ? Lang.T("nothing to do: the reason is on each line") : Lang.T("nothing left to do: every line is done"));
                return false;
            }
            string folder = "";
            if (OutOne.IsChecked == true)
            {
                folder = DestBox.Text.Trim().Trim('"');
                if (folder.Length == 0)
                {
                    Say(2, Lang.T("pick the folder the results go into (or switch to 'next to the original')"));
                    DestBox.Focus();
                    return false;
                }
                // "out" alone would land in the program's own working folder: only a whole place is taken
                bool whole;
                try { whole = Path.IsPathFullyQualified(folder); } catch { whole = false; }
                if (!whole)
                {
                    Say(2, Lang.F("\"{0}\" is not a full path: type it in full, like D:\\backups", folder));
                    DestBox.Focus();
                    return false;
                }
                try { folder = Path.GetFullPath(folder); Directory.CreateDirectory(folder); }
                catch (Exception ex) { Say(3, Lang.F("cannot use that folder ({0}): pick another one", Runner.PlainWords(ex))); return false; }
                Remember(folder);
            }
            // a group is only a group if all its lines are in this run
            foreach (ItemRow r in todo)
            {
                bool grouped = r.What == What.Pack && r.Group.Length > 0 && todo.Count(x => x.What == What.Pack && x.Group == r.Group) > 1;
                r.Work = new Work
                {
                    Path = r.Path, IsFolder = r.IsFolder, Size = Math.Max(0, r.Size), What = r.What, Format = r.Format, Level = set.Level, Check = set.Check,
                    Group = grouped ? r.Group : "", Media = r.Media, MaxBytes = r.Target, Way = set.For(r.Tag).Way ?? "auto", OutDir = folder
                };
                r.Refresh(true);
            }
            runner = new Runner(todo.Select(r => r.Work));
            runner.Finished += () => Dispatcher.BeginInvoke(new Action(FinishRun));
            lastFolder = folder.Length > 0 ? folder : (Path.GetDirectoryName(todo[0].Path) ?? "");
            running = true;
            resultsOpen = false;
            escAt = DateTime.MinValue;
            N("Idle");
            finishIn = -1;
            Native.KeepAwake(true);
            StateTag.Text = Lang.T("[ working ]");
            StateTag.Foreground = Ink.Accent;
            Say(0, folder.Length > 0 ? Lang.N(todo.Count, "working on {0} line, results into {1}", "working on {0} lines, results into {1}", todo.Count, folder)
                                     : Lang.N(todo.Count, "working on {0} line, each result next to its original", "working on {0} lines, each result next to its original"));
            runner.Start();
            timer.Start();
            Buttons();
            return true;
        }

        void Tick(object sender, EventArgs e)
        {
            if (runner == null) return;
            KeyValuePair<int, string> ev;
            while (runner.Events.TryDequeue(out ev)) Say(ev.Key, ev.Value);
            foreach (ItemRow r in Rows) if (r.Work != null) r.Refresh();
            ShowStatus(runner.Look(), runner.Paused, running);
        }

        void ShowStatus(Snapshot s, bool paused, bool live)
        {
            Bar.Value = s.Percent;
            PctText.Text = Txt.Pct(Txt.Num(s.Percent, "0.0"));
            if (live)
            {
                if (s.SecondsLeft >= 0) finishIn = finishIn < 0 ? s.SecondsLeft : finishIn + 0.15 * (s.SecondsLeft - finishIn);
                if (paused) TimeLine.Text = Lang.T("paused") + (finishIn >= 0 ? "  ·  " + Lang.F("about {0} of work left", Txt.Time(finishIn)) : "");
                else TimeLine.Text = (finishIn >= 0 ? Lang.F("time left about {0}", Txt.Time(finishIn)) + "  ·  " + Lang.F("done around {0}", DateTime.Now.AddSeconds(finishIn).ToString("HH:mm:ss", CultureInfo.InvariantCulture)) + "  ·  " : "")
                                     + Lang.F("running for {0}", Txt.Time(s.Elapsed));
                StateTag.Text = paused ? Lang.T("[ paused ]") : runner != null && runner.Stopping ? Lang.T("[ stopping ]") : Lang.T("[ working ]");
                StateTag.Foreground = paused ? Ink.Amber : Ink.Accent;
                Title = Txt.Pct(Math.Floor(Math.Max(0, Math.Min(100, s.Percent))).ToString("0", CultureInfo.InvariantCulture)) + " · squeezer";       // seen on the taskbar, like Hauler
            }
            string sizes = "";
            if (s.BytesIn > 0 && s.BytesOut > 0)
            {
                double change = (s.BytesOut - s.BytesIn) * 100.0 / s.BytesIn;
                sizes = "  ·  " + Lang.F("{0} from {1}", Txt.Size(s.BytesOut), Txt.Size(s.BytesIn)) + " (" + Txt.Pct((change <= 0 ? "-" : "+") + Math.Abs(change).ToString("0", CultureInfo.InvariantCulture)) + ")";
            }
            Stat1.Text = Lang.F("{0} of {1} done", s.Done, s.Total) + (s.RunningNow > 0 ? "  ·  " + Lang.F("{0} at work now", s.RunningNow) : "") + (s.Failed > 0 ? "  ·  " + Lang.F("{0} failed", s.Failed) : "") + sizes;
            Stat1.Foreground = s.Failed > 0 ? Ink.Amber : Ink.Text;
            Stat2.Text = "";
            Stat2.Visibility = Visibility.Collapsed;        // no third line here: the list keeps the room
            TimeLine.ToolTip = TimeLine.Text.Length > 0 ? TimeLine.Text : null;       // a cut line shows all of it on hover
            Stat1.ToolTip = Stat1.Text.Length > 0 ? Stat1.Text : null;
            try
            {
                Taskbar.ProgressState = !live ? TaskbarItemProgressState.None : paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
                Taskbar.ProgressValue = Math.Max(0, Math.Min(1, s.Percent / 100.0));
            }
            catch { }
        }

        void FinishRun()
        {
            if (!running) return;
            timer.Stop();
            running = false;
            Title = "squeezer";
            N("Idle");
            Native.KeepAwake(false);
            KeyValuePair<int, string> ev;
            while (runner.Events.TryDequeue(out ev)) Say(ev.Key, ev.Value);
            foreach (ItemRow r in Rows) if (r.Work != null) r.Refresh(true);
            Snapshot s = runner.Look();
            ShowStatus(s, false, false);
            int stopped = runner.Works.Count(w => w.State == WorkState.Stopped), warned = runner.Works.Count(w => w.State == WorkState.Done && w.Warn.Length > 0);
            string took = Txt.Time(s.Elapsed);
            if (stopped > 0)
            {
                TimeLine.Text = Lang.F("stopped after {0}: {1} done, {2} not done", took, s.Done, stopped);
                Say(2, s.Failed > 0 ? Lang.F("stopped: {0} done, {1} not done, {2} failed", s.Done, stopped, s.Failed) : Lang.F("stopped: {0} done, {1} not done", s.Done, stopped));
            }
            else
            {
                TimeLine.Text = (s.Failed == 0 ? Lang.F("all done in {0}", took) : Lang.F("{0} done, {1} failed, in {2}", s.Done, s.Failed, took)) + (warned > 0 ? "  ·  " + Lang.F("{0} with a warning", warned) : "");
                string said = s.Failed > 0 && warned > 0 ? Lang.F("{0} done, {1} failed (the reason is on each line), {2} with a warning (read its line) in {3}", s.Done, s.Failed, warned, took)
                            : s.Failed > 0 ? Lang.F("{0} done, {1} failed (the reason is on each line) in {2}", s.Done, s.Failed, took)
                            : warned > 0 ? Lang.F("{0} done, {1} with a warning (read its line) in {2}", s.Done, warned, took)
                            : Lang.F("{0} done in {1}", s.Done, took);
                Say(s.Failed == 0 && warned == 0 ? 1 : 2, said);
            }
            StateTag.Text = stopped > 0 ? Lang.T("[ stopped ]") : s.Failed > 0 || warned > 0 ? Lang.T("[ done, with problems ]") : Lang.T("[ done ]");
            StateTag.Foreground = stopped > 0 || s.Failed > 0 || warned > 0 ? Ink.Amber : Ink.Go;
            keepTag = true;
            Buttons();
            if (quitting)
            {
                // closed during the run: everything unfinished is gone now, the window may go. If something could not
                // be removed, the window stays and says where it is (the next close closes).
                quitting = false;
                if (runner.LeftBehind.Count > 0)
                {
                    Say(3, Lang.F("could not remove everything unfinished: delete it by hand in {0}. close again to quit", string.Join(", ", runner.LeftBehind)));
                    return;
                }
                if (testing) { ClosedAfterStop = true; return; }
                Close();
                return;
            }
            if (testing) return;
            try { if (!IsActive) Native.FlashUntilFront(new WindowInteropHelper(this).Handle); } catch { }      // blinks until the window is looked at
            if (set.OpenWhenDone && stopped == 0 && s.Done > 0) OpenResults();
        }

        void OnOpenResults(object sender, RoutedEventArgs e) { OpenResults(); }

        void OpenResults()
        {
            try
            {
                var done = Rows.Where(r => r.IsDone && (File.Exists(r.Work.OutPath) || Directory.Exists(r.Work.OutPath))).Select(r => r.Work.OutPath).Distinct().ToList();
                if (done.Count == 1) Process.Start("explorer.exe", "/select,\"" + done[0] + "\"");
                else if (Directory.Exists(lastFolder)) Process.Start("explorer.exe", "\"" + lastFolder + "\"");
            }
            catch (Exception ex) { Say(2, Lang.F("could not show it ({0}): try again", Runner.PlainWords(ex))); }
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.F5) { StartRun(); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                if (TargetPop.IsOpen || RecentPop.IsOpen || LogPop.IsOpen) { TargetPop.IsOpen = false; RecentPop.IsOpen = false; LogPop.IsOpen = false; }
                else if (running) EscDuringRun();
                else SelectWhere(r => false);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && !typing && running) { TogglePause(); e.Handled = true; }
            else if (e.Key == Key.V && ctrl && !typing) { Paste(); e.Handled = true; }
            else if (e.Key == Key.C && ctrl && !typing && Rows.Any(r => r.Selected)) { CopySelected(); e.Handled = true; }
            else if (e.Key == Key.Enter && ctrl && !typing && Rows.Any(r => r.Selected))
            {
                ShowInFolder(anchor >= 0 && anchor < Rows.Count && Rows[anchor].Selected ? Rows[anchor] : Rows.First(r => r.Selected));
                e.Handled = true;
            }
            else if ((e.Key == Key.F2 || (e.Key == Key.Enter && !(Keyboard.FocusedElement is ButtonBase))) && !typing && !TargetPop.IsOpen && PickForSelected()) e.Handled = true;
            else if (e.Key == Key.A && ctrl && !typing) { SelectWhere(r => true); e.Handled = true; }
            else if (e.Key == Key.Delete && !typing && !running) { RemoveSelected(); e.Handled = true; }
            else if (e.Key == Key.O && ctrl && !running) { if (shift) OnAddFolder(this, null); else OnAddFiles(this, null); e.Handled = true; }
        }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            RememberPlace();
            set.Save();
            if (!running) return;
            // while it works the window never goes at once: the engine is ended, the unfinished things are removed,
            // and only then the window closes (FinishRun)
            e.Cancel = true;
            if (quitting) return;
            if ((DateTime.Now - closeAsked).TotalSeconds > 6)
            {
                closeAsked = DateTime.Now;
                Say(2, Lang.T("still working. close again within a few seconds to stop and quit (finished results stay, originals are untouched)"));
                return;
            }
            quitting = true;
            runner.Cancel();
            Say(2, Lang.T("stopping: removing what was unfinished, then the window closes"));
            Buttons();
        }

        bool quitting;                      // closed twice during a run: the window goes once the run has cleaned up
        internal bool ClosedAfterStop;      // tests: the window would have closed here

        // ------------------------------------------------------------------------------------------------ pictures and self-checks (off screen)

        void OffScreen()
        {
            testing = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
        }

        ItemRow Demo(string name, string tag, bool folder, long size, int files, Action<ItemRow> more = null)
        {
            var row = new ItemRow(@"D:\stuff\" + name, folder) { Tag = tag, Size = size, Files = files, SegOn = (Brush)FindResource("SegOn") };
            more?.Invoke(row);
            Rows.Add(row);
            return row;
        }

        // made-up lines: a picture of the window must not show anything from this PC
        void LoadDemo(string state)
        {
            bool run = state == "running", done = state == "done";
            set = new Settings { Frozen = true };
            Func<WorkState, float, string, long, double, string, Work> work = (st, pr, outPath, outBytes, secs, note) => new Work { State = st, Progress = pr, OutPath = outPath, OutBytes = outBytes, Seconds = secs, Note = note };
            Demo("project backup", "FOLDER", true, 13421772800, 48213, r => { r.What = What.Pack; r.Format = "7z";
                if (run) r.Work = work(WorkState.Running, 0.37f, "", 0, 0, ""); if (done) r.Work = work(WorkState.Done, 1, @"D:\stuff\project backup.7z", 4187593113, 412, Lang.T("checked")); });
            Demo("screenshots 2026", "FOLDER", true, 2254857830, 1930, r => { r.What = What.Pack; r.Format = "7z";
                if (run) r.Work = work(WorkState.Waiting, 0, "", 0, 0, ""); if (done) r.Work = work(WorkState.Done, 1, @"D:\stuff\screenshots 2026.7z", 1986422374, 66, Lang.T("checked")); });
            Demo("mods-pack.zip", "ARCHIVE", false, 734003200, 1, r => { r.What = What.Unpack;
                if (run) r.Work = work(WorkState.Waiting, 0, "", 0, 0, ""); if (done) r.Work = work(WorkState.Done, 1, @"D:\stuff\mods-pack", 1503238553, 9, Lang.N(2114, "{0} file", "{0} files", Lang.Count(2114))); });
            Demo("raid highlight.mp4", "VIDEO", false, 209715200, 1, r => { r.What = What.Shrink; r.GoalMB = 10; r.Media = new MediaInfo { Path = r.Path, Kind = Kind.Video, Width = 2560, Height = 1440, Duration = 94, VideoCodec = "h264", AudioCodec = "aac", AudioStreams = 1, Size = 209715200 };
                if (run || done) r.Work = work(WorkState.Done, 1, @"D:\stuff\raid highlight (smaller).mp4", 9856000, 38, Lang.F("made to fit under {0}", "10 " + Lang.Unit("MB")) + " · " + Lang.F("picture {0}x{1}", 1100, 618) + " · " + Lang.F("{0} pictures a second", 30) + " · 806 kb/s"); });
            Demo("profile.gif", "GIF", false, 31457280, 1, r => { r.What = What.Shrink; r.GoalMB = 8; r.Media = new MediaInfo { Path = r.Path, Kind = Kind.Animation, Width = 640, Height = 640, Duration = 5, VideoCodec = "gif", Size = 31457280 };
                if (run || done) r.Work = work(WorkState.Done, 1, @"D:\stuff\profile (smaller).gif", 7812000, 9, Lang.F("made to fit under {0}", "8 " + Lang.Unit("MB")) + " · " + Lang.F("{0} wide", 362) + " · " + Lang.F("{0} pictures a second", 12)); });
            Demo("avatar.png", "PIC", false, 6501171, 1, r => { r.What = What.Shrink; r.GoalMB = 0; r.Ratio = 0.5; r.Media = new MediaInfo { Path = r.Path, Kind = Kind.Picture, Width = 2048, Height = 2048, VideoCodec = "png", HasAlpha = true, Size = 6501171 };
                if (run || done) r.Work = work(WorkState.Done, 1, @"D:\stuff\avatar (smaller).png", 1650000, 0.6, Lang.F("made to fit under {0}", Txt.Num(3.25, "0.##") + " " + Lang.Unit("MB")) + " · " + Lang.F("{0} colours", 256)); });
            Demo("notes.docx", "FILE", false, 882130, 1, r => { r.What = What.Pack; r.Format = "zip";
                if (run) r.Work = work(WorkState.Waiting, 0, "", 0, 0, ""); if (done) r.Work = work(WorkState.Done, 1, @"D:\stuff\notes.zip", 801222, 0.2, Lang.T("checked")); });
            if (!run && !done) { Rows[0].Selected = true; Rows[1].Selected = true; }
            foreach (ItemRow r in Rows) if (r.Work != null) r.Work.What = r.What;
            foreach (ItemRow r in Rows) r.Refresh(true);
            ShowSettings();
            RebuildKinds();
            if (run)
            {
                running = true;
                N("Idle");
                Bar.Value = 41.2; PctText.Text = Txt.Pct(Txt.Num(41.2, "0.0"));
                TimeLine.Text = Lang.F("time left about {0}", Txt.Time(410)) + "  ·  " + Lang.F("done around {0}", "05:58:12") + "  ·  " + Lang.F("running for {0}", Txt.Time(288));
                Stat1.Text = Lang.F("{0} of {1} done", 3, 7) + "  ·  " + Lang.F("{0} at work now", 1) + "  ·  " + Lang.F("{0} from {1}", Txt.Num(18.4, "0.0") + " " + Lang.Unit("MB"), "236 " + Lang.Unit("MB")) + " (" + Txt.Pct("-92") + ")";
                StateTag.Text = Lang.T("[ working ]"); StateTag.Foreground = Ink.Accent;
                Say(0, Lang.N(7, "working on {0} line, each result next to its original", "working on {0} lines, each result next to its original"));
            }
            else if (done)
            {
                Bar.Value = 100; PctText.Text = Txt.Pct(Txt.Num(100, "0.0"));
                TimeLine.Text = Lang.F("all done in {0}", Txt.Time(526));
                Stat1.Text = Lang.F("{0} of {1} done", 7, 7) + "  ·  " + Lang.F("{0} from {1}", Txt.Num(7.61, "0.00") + " " + Lang.Unit("GB"), Txt.Num(15.5, "0.0") + " " + Lang.Unit("GB")) + " (" + Txt.Pct("-51") + ")";
                StateTag.Text = Lang.T("[ done ]"); StateTag.Foreground = Ink.Go;
                keepTag = true;
                Say(1, Lang.F("{0} done in {1}", 7, Txt.Time(526)));
            }
            else Say(0, Lang.N(7, "added {0} line", "added {0} lines"));
            Buttons();
        }

        // Squeezer.exe --shot <png> empty | ready | running | done | picker
        public void Shot(string png, string state)
        {
            OffScreen();
            if (state != "empty") LoadDemo(state == "picker" ? "ready" : state);
            FrameworkElement what = Root;
            if (state == "picker")
            {
                popRows = Rows.Where(r => r.Tag == "FOLDER" || r.Tag == "GIF").ToList();
                SetTogether(popRows, false);
                FillPicker();
                var panel = (UIElement)PickHost.Content;
                PickHost.Content = null;
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = Lang.F("{0} lines:", 3), Foreground = Ink.Dim, Margin = new Thickness(0, 0, 0, 8) });
                stack.Children.Add(panel);
                var frame = new Border { Background = Ink.Make("#14100C"), BorderBrush = (Brush)FindResource("LineHi"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 8, 8), Width = 820, Child = stack };
                TextElement.SetFontFamily(frame, FontFamily);
                TextElement.SetFontSize(frame, FontSize);
                TextElement.SetForeground(frame, Foreground);
                frame.Measure(new Size(820, double.PositiveInfinity));
                frame.Arrange(new Rect(frame.DesiredSize));
                what = frame;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 0;
                try
                {
                    UpdateLayout();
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
                Application.Current.Shutdown(code);
            }));
        }

        async Task<bool> Until(Func<bool> what, int seconds)
        {
            var t = Stopwatch.StartNew();
            while (!what() && t.Elapsed.TotalSeconds < seconds) await Task.Delay(40);
            return what();
        }

        // Squeezer.exe --uitest <folder> <resultFile> : the real window, off screen, with real folders and files
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            // a log line is "HH:mm:ss  words": true when it says exactly these words
            Func<string, string, bool> Said = (line, words) => line.EndsWith("  " + words, StringComparison.Ordinal);
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                string W = Path.GetFullPath(folder);
                if (!W.Contains("squeezer", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'squeezer' in its path (it gets wiped)");
                SelfTest.FreshTestFolder(W);            // wiped only if a test made it (it holds the test mark)
                Func<string, string> P = n => Path.Combine(W, n);
                Directory.CreateDirectory(P(@"docs\sub"));
                Directory.CreateDirectory(P("saves"));
                Directory.CreateDirectory(P("nothing"));
                AppPaths.Use(P("data"));
                set = LoadSettings();
                ShowSettings();
                File.WriteAllText(P(@"docs\a.txt"), string.Join("\n", Enumerable.Range(0, 5000).Select(i => "a line of text " + i)));
                File.WriteAllText(P(@"docs\sub\b.txt"), "second file");
                File.WriteAllText(P(@"saves\slot1.sav"), string.Join("\n", Enumerable.Range(0, 3000).Select(i => "save data " + i)));
                File.WriteAllText(P("readme.txt"), string.Join("\n", Enumerable.Range(0, 800).Select(i => "read me " + i)));
                Func<string[], bool> make = args =>
                {
                    var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                    full.AddRange(args);
                    return Ffmpeg.Capture(full, 120000).ExitCode == 0;
                };
                bool ok = make(new[] { "-f", "lavfi", "-i", "testsrc2=size=1280x720", "-frames:v", "1", "-q:v", "2", P("photo.jpg") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc=size=320x240:rate=12:duration=2", P("loop.gif") });
                ok &= make(new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=2", P("tone.wav") });
                SevenZip.Run(new[] { "a", "-bso0", "-bsp0", P("old.7z"), P("saves") });
                check("test files made", ok && File.Exists(P("old.7z")), "");

                OffScreen();
                await Task.Delay(50);
                check("starts empty: only the drop zone", EmptyHint.Visibility == Visibility.Visible && !StartBtn.IsEnabled && OptionsPanel.Visibility == Visibility.Collapsed
                    && StatusPanel.Visibility == Visibility.Collapsed && SelStrip.Visibility == Visibility.Collapsed && !StartRun() && Said(LogLines.Last().Text, Lang.T("nothing to do: add files or folders first")), LogLines.Last().Text);

                AddPaths(new[] { P("docs"), P("saves"), P("readme.txt"), P("old.7z"), P("photo.jpg"), P("loop.gif"), P("tone.wav"), P("nothing"), P("gone.txt"), W.Substring(0, 3) });
                check("adding: a folder is ONE line; a missing path and a whole drive are refused with a word", Rows.Count == 8 && Rows[0].Tag == "FOLDER" && Rows[0].Details == Lang.T("measuring…")
                    && LogLines.Any(l => Said(l.Text, Lang.N(1, "{0} path was not found", "{0} paths were not found"))) && LogLines.Any(l => Said(l.Text, Lang.T("a whole drive cannot be packed from here: pick the folders you want"))), Rows.Count + " lines / " + string.Join(" / ", LogLines.Select(l => l.Text.Substring(10))));
                await Until(() => reading == 0, 60);
                Func<string, ItemRow> row = n => Rows.First(r => r.Name == n);
                check("each line is recognised and starts with the obvious thing to do", row("docs").Tag == "FOLDER" && row("docs").TargetLabel == "7z" && row("docs").Details.StartsWith(Lang.N(2, "{0} file", "{0} files") + " · ")
                    && row("readme.txt").Tag == "FILE" && row("readme.txt").What == What.Pack && row("old.7z").Tag == "ARCHIVE" && row("old.7z").TargetLabel == Lang.T("unpack")
                    && row("photo.jpg").Tag == "PIC" && row("photo.jpg").TargetLabel == Lang.T("half size") && row("loop.gif").Tag == "GIF" && row("loop.gif").What == What.Shrink
                    && row("tone.wav").Tag == "SOUND" && row("tone.wav").What == What.Pack, string.Join(" | ", Rows.Select(r => r.Name + ":" + r.Tag + ">" + r.TargetLabel)));
                check("an empty folder says so and is left out", row("nothing").Problem == Lang.T("the folder is empty") && !row("nothing").Ready && row("nothing").StateText == Lang.F("nothing to do: {0}", Lang.T("the folder is empty")) && (string)StartBtn.Content == Lang.F("[ SQUEEZE {0} of {1} ]", 7, 8), (string)StartBtn.Content);
                check("above the list: one button per kind of line", SelStrip.Visibility == Visibility.Visible && KindBtns.Count == 6 && KindBtns[0].Label == Lang.N(3, "{0} folder", "{0} folders") && KindBtns[0].TargetText == "7z"
                    && KindBtns.First(b => b.Tag == "ARCHIVE").TargetText == Lang.T("unpack"), string.Join(" | ", KindBtns.Select(b => b.Label + " -> " + b.TargetText)));
                check("the choices follow the line: a picture can be made smaller, an archive opened, a wav only packed", string.Join(",", ChoiceNames(new List<ItemRow> { row("photo.jpg") })) == "smaller,7z,zip,down to,to fit"
                    && string.Join(",", ChoiceNames(new List<ItemRow> { row("old.7z") })) == "unpack,7z,zip" && string.Join(",", ChoiceNames(new List<ItemRow> { row("tone.wav") })) == "7z,zip"
                    && string.Join(",", ChoiceNames(new List<ItemRow> { row("docs") })) == "7z,zip", string.Join(",", ChoiceNames(new List<ItemRow> { row("photo.jpg") })));

                // choices
                SetAction(new[] { row("readme.txt") }, What.Pack, "zip");
                SetAction(new[] { row("tone.wav") }, What.Shrink);
                SetAction(new[] { row("docs") }, What.Unpack);
                check("a choice that makes no sense for a line leaves it alone (a wav cannot be made smaller, a folder cannot be unpacked)", row("readme.txt").TargetLabel == "zip" && row("tone.wav").What == What.Pack
                    && row("docs").What == What.Pack && Settings.Load().Format == "zip", "");
                SetOpt(s => s.Format = "7z");
                SetGoal(new[] { row("loop.gif") }, 20 * KB, 0.5);
                check("a size for one line: the gif goes under 20 KB, the picture stays at half", row("loop.gif").TargetLabel == "< " + Mb(20 * KB) && row("loop.gif").Target == 20480 && row("photo.jpg").TargetLabel == Lang.T("half size")
                    && row("photo.jpg").Target == row("photo.jpg").Size / 2 && Settings.Load().For("GIF").GoalMB == 20 * KB, row("loop.gif").TargetLabel);
                ApplyCustom("PIC", new[] { row("photo.jpg") }, "30", "KB");
                bool kb = row("photo.jpg").Target == 30720 && set.For("PIC").Unit == "KB";
                SetGoal(new[] { row("photo.jpg") }, 500, 0.5);
                check("a hand-typed size in KB or MB; a size the file is already under says so before anything runs", kb && row("photo.jpg").Problem == Lang.F("it is already under {0}", Mb(500)) && !row("photo.jpg").Ready, row("photo.jpg").StateText);
                SetGoal(new[] { row("photo.jpg") }, 0, 0.25);
                check("a quarter", row("photo.jpg").TargetLabel == Lang.T("quarter size") && row("photo.jpg").Ready && row("photo.jpg").Target == row("photo.jpg").Size / 4, row("photo.jpg").TargetLabel);

                // selecting, and several folders into one archive
                ClickRow(row("docs"), false, false);
                ClickRow(row("saves"), true, false);
                check("click and ctrl+click select; a pick on one of them goes to both", Rows.Count(r => r.Selected) == 2 && RowsFor(row("docs")).Count == 2 && (string)SelBtn.Content == Lang.F("{0} selected -> …", 2), (string)SelBtn.Content);
                string copied = SelectedPaths();
                bool picked = PickForSelected() && popRows.Count == 2;
                TargetPop.IsOpen = false;
                check("keyboard: Enter / F2 opens the choices of the selected lines; Ctrl+C copies their paths", picked && copied == P("docs") + "\r\n" + P("saves"), picked + " / " + copied);
                ApplyCustom("PIC", new[] { row("photo.jpg") }, Lang.IsEnglish ? "1,000" : "1 000", "KB");      // a thousand, the way the language writes it
                bool thousand = row("photo.jpg").Target == 1024000;
                SetGoal(new[] { row("photo.jpg") }, 0, 0.25);
                check("a typed '1,000' is a thousand (not one); the window's place is used again only if it fits a screen", thousand && Native.FitsAScreen(100, 100, 700, 600)
                    && !Native.FitsAScreen(-40000, -40000, -39000, -39000), row("photo.jpg").TargetLabel);
                SetTogether(RowsFor(row("docs")), true);
                check("two folders set to go into ONE archive", row("docs").Group.Length > 0 && row("docs").Group == row("saves").Group && row("docs").TargetLabel == Lang.F("{0} (together)", "7z") && row("readme.txt").Group == "", row("docs").TargetLabel);
                SelectWhere(r => false);

                // run it all into one folder
                OutOne.IsChecked = true; OnOption(this, null);
                DestBox.Text = "";
                check("'one folder' without a folder: refuses to start and says what to do", !StartRun() && !running && Said(LogLines.Last().Text, Lang.T("pick the folder the results go into (or switch to 'next to the original')")), LogLines.Last().Text);
                UseFolder(P("results"));
                check("starts, the window locks while it works, the status shows up, 'results' folds to one line", StartRun() && running && !Idle && !StartBtn.IsEnabled && StopBtn.IsEnabled && StatusPanel.Visibility == Visibility.Visible
                    && OptionsPanel.Visibility == Visibility.Collapsed && ResultsLine.Visibility == Visibility.Visible && ResultsText.Text.StartsWith(Lang.F("results go into {0}", P("results"))) && ResultsChange.Visibility == Visibility.Collapsed, ResultsText.Text);
                await Until(() => !running, 180);
                bool folded = ResultsLine.Visibility == Visibility.Visible && OptionsPanel.Visibility == Visibility.Collapsed && ResultsChange.Visibility == Visibility.Visible && Title == "squeezer";
                OnResultsChange(this, null);
                check("done: 'results' stays folded until 'change' opens it; the title is plain again", folded && OptionsPanel.Visibility == Visibility.Visible && ResultsLine.Visibility == Visibility.Collapsed, folded + " / " + Title);
                string res = P("results");
                check("everything was done as asked", !running && Rows.Where(r => r.Name != "nothing").All(r => r.IsDone) && File.Exists(Path.Combine(res, "readme.zip")) && File.Exists(Path.Combine(res, "tone.7z"))
                    && Directory.Exists(Path.Combine(res, "old")) && File.Exists(Path.Combine(res, "photo (smaller).jpg")) && File.Exists(Path.Combine(res, "loop (smaller).gif"))
                    && Directory.GetFiles(res, "*.7z").Length == 2, string.Join(", ", Directory.Exists(res) ? Directory.GetFileSystemEntries(res).Select(Path.GetFileName) : new string[0]) + " | " + string.Join(" / ", Rows.Select(r => r.Name + ":" + r.StateText)));
                string together = Directory.GetFiles(res, "*.7z").FirstOrDefault(f => !f.EndsWith("tone.7z")) ?? "";
                check("the two folders are in one archive, named after the folder they sit in; each line says so", Path.GetFileName(together) == Path.GetFileName(W) + ".7z" && row("docs").Work.OutPath == together
                    && row("saves").Work.OutPath == together && row("saves").StateText.Contains(Lang.F("in {0} with {1} more", Path.GetFileName(together), 1)), together + " | " + row("saves").StateText);
                check("the picture is a quarter of its size or less, the gif under 20 KB, and the lines say how", new FileInfo(Path.Combine(res, "photo (smaller).jpg")).Length <= row("photo.jpg").Size / 4
                    && new FileInfo(Path.Combine(res, "loop (smaller).gif")).Length <= 20480 && row("loop.gif").StateText.Contains(Lang.F("made to fit under {0}", Txt.Size(20480))) && row("photo.jpg").StateTip.Contains(" (" + Lang.F("was {0}, {1}", Txt.Size(row("photo.jpg").Size), "")), row("loop.gif").StateText + " | " + row("photo.jpg").StateText);
                // Morpher's fields (Fitted, FitFps), not its words, start the closer search: the same in English and French
                long gifBytes = new FileInfo(Path.Combine(res, "loop (smaller).gif")).Length;
                check("the gif made to fit is searched closer to its limit from Morpher's fields, never its words (80 % or more of 20 KB, in every language)", gifBytes >= 20480 * 0.8 && gifBytes <= 20480,
                    gifBytes + " bytes · " + row("loop.gif").StateTip);
                check("the opened archive gives back its folder, named after the archive; status and log sum it up", File.Exists(Path.Combine(res, @"old\slot1.sav")) && row("old.7z").StateText.StartsWith(Lang.T("done") + "  ·  old  ·") && StateTag.Text == Lang.T("[ done ]")
                    && PctText.Text == Txt.Pct(Txt.Num(100, "0.0")) && TimeLine.Text.StartsWith(Lang.F("all done in {0}", "")) && Stat1.Text.StartsWith(Lang.F("{0} of {1} done", 7, 7)) && LastLine.Text.StartsWith(Lang.F("{0} done in {1}", 7, "")) && FolderBtn.IsEnabled, row("old.7z").StateText + " | " + TimeLine.Text + " | " + Stat1.Text);
                check("the originals are all still there, untouched", File.Exists(P(@"docs\a.txt")) && File.Exists(P(@"docs\sub\b.txt")) && File.Exists(P(@"saves\slot1.sav")) && File.Exists(P("readme.txt")) && File.Exists(P("old.7z"))
                    && File.Exists(P("photo.jpg")) && File.Exists(P("loop.gif")) && File.Exists(P("tone.wav")), "");
                check("again with nothing new: says so", !StartRun() && Said(LogLines.Last().Text, Lang.T("nothing to do: the reason is on each line")) && (string)StartBtn.Content == Lang.T("[ SQUEEZE ]"), LogLines.Last().Text);

                // change one line and run again, next to the original
                SetAction(new[] { row("readme.txt") }, What.Pack, "7z");
                OutNext.IsChecked = true; OnOption(this, null);
                check("another choice for a finished line makes it ready again (the empty folder counts as one that cannot be done)", row("readme.txt").Ready && (string)StartBtn.Content == Lang.F("[ SQUEEZE {0} of {1} ]", 1, 2), (string)StartBtn.Content);
                StartRun();
                await Until(() => !running, 60);
                check("'next to the original': the archive lands beside its file", row("readme.txt").IsDone && row("readme.txt").Work.OutPath == P("readme.7z") && File.Exists(P("readme.7z")), row("readme.txt").StateText);

                Clear();
                check("clear takes the finished lines off; the one that had nothing to do stays to be seen", Rows.Count == 1 && Rows[0].Name == "nothing", Rows.Count + " left");
                SelectWhere(r => true);
                RemoveSelected();
                check("delete takes the selected lines off the list (the folders and files stay)", Rows.Count == 0 && Directory.Exists(P("nothing")) && EmptyHint.Visibility == Visibility.Visible, "");

                // ---- the real-use test (2026-12-12)
                Directory.CreateDirectory(P(@"hollow\a\b"));
                Directory.CreateDirectory(P(@"hollow\c"));
                File.WriteAllText(P("old.rar"), "Rar! not really");
                AddPaths(new[] { P("hollow"), P("old.rar"), P("docs"), P("saves"), P("photo.jpg") });
                await Until(() => reading == 0, 60);
                check("G. a folder of empty folders is not 'empty': it can be packed; a .rar says it can only be packed", row("hollow").Ready && row("hollow").Problem == "" && row("hollow").Details == Lang.N(3, "no files, {0} empty folder", "no files, {0} empty folders")
                    && row("old.rar").What == What.Pack && row("old.rar").StateText == Lang.F("a {0} cannot be opened here; it can only be packed like any file", ".rar") && row("old.rar").LineVisibility == Visibility.Visible,
                    row("hollow").Details + " / " + row("old.rar").StateText);
                // a name ending in a dot or a space, given the way the right-click menu does (exactly as Windows has it)
                Directory.CreateDirectory(Exact(P("dotted.")));
                File.WriteAllText(Exact(P("spaced.txt ")), "a file whose name ends in a space");
                int logBefore = LogLines.Count;
                AddFromCommandLine(new[] { P("dotted."), P("spaced.txt ") });
                await Until(() => reading == 0, 30);
                bool noNotFound = LogLines.Skip(logBefore).All(l => !Said(l.Text, Lang.N(1, "{0} path was not found", "{0} paths were not found")) && !Said(l.Text, Lang.N(2, "{0} path was not found", "{0} paths were not found")));
                ItemRow dotted = Rows.FirstOrDefault(r => r.Name == "dotted."), spaced = Rows.FirstOrDefault(r => r.Name == "spaced.txt ");
                check("a name ending in a dot or a space, from the command line: taken exactly, never 'not found'; the line says to rename it", noNotFound && dotted != null && spaced != null
                    && dotted.IsFolder && !spaced.IsFolder && !dotted.Ready && !spaced.Ready && dotted.StateText == Lang.F("nothing to do: {0}", OddWhy) && spaced.StateText == Lang.F("nothing to do: {0}", OddWhy)
                    && Directory.Exists(Exact(P("dotted."))) && File.Exists(Exact(P("spaced.txt "))),
                    string.Join(" / ", LogLines.Skip(logBefore).Select(l => l.Text)) + " | " + (dotted == null ? "no dotted line" : dotted.StateText) + " | " + (spaced == null ? "no spaced line" : spaced.StateText));
                foreach (ItemRow r in Rows) r.Selected = r == dotted || r == spaced;
                RemoveSelected();
                AddPaths(new[] { "  \"" + P("readme.txt") + "\"  " }, true);
                await Until(() => reading == 0, 30);
                check("typed or pasted text is still trimmed", Rows.Any(r => r.Path == P("readme.txt")), "");
                SelectWhere(r => r.Path == P("readme.txt"));
                RemoveSelected();
                try { Directory.Delete(Exact(P("dotted."))); File.Delete(Exact(P("spaced.txt "))); } catch { }

                OutOne.IsChecked = true;
                DestBox.Text = "out";
                bool refusedPart = !StartRun() && !running && Said(LogLines.Last().Text, Lang.F("\"{0}\" is not a full path: type it in full, like D:\\backups", "out")) && !Directory.Exists(Path.Combine(Environment.CurrentDirectory, "out"));
                check("G. a destination without a drive is refused: 'give the whole place'", refusedPart, LogLines.Last().Text);

                // H. every choice reacts to being CHOSEN (UI Automation, keyboard, screen reader), not only to a mouse click
                ItemRow hd = row("docs"), hs = row("saves"), hp = row("photo.jpg");
                SetAction(new[] { hd, hs }, What.Pack, "7z");
                popRows = new List<ItemRow> { hd, hs, hp };
                FillPicker();
                Func<string, FrameworkElement> el = text => Logical(PickHost.Content as DependencyObject).OfType<FrameworkElement>().FirstOrDefault(x =>
                    (x is ContentControl cc && cc.Content as string == text) || (x is Button bt && bt.Content is TextBlock tb && tb.Text == text));
                Action<string> toggle = text => ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer((ToggleButton)el(text))).Toggle();
                Action<string> choose = text => ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer((RadioButton)el(text))).Select();
                var got = new List<string>();
                toggle(Lang.T("pack: zip"));
                got.Add("zip " + (hd.Format == "zip" && hs.Format == "zip"));
                choose(Lang.T("fast"));
                got.Add("fast " + (set.Level == 0));
                choose(Lang.T("smallest"));
                got.Add("smallest " + (set.Level == 2));
                bool checkWas = set.Check;
                toggle(Lang.T("check each archive after"));
                got.Add("check " + (set.Check == !checkWas));
                toggle(Lang.F("these {0} in one archive", 2));
                got.Add("one " + (hd.Group.Length > 0 && hd.Group == hs.Group));
                toggle(Mb(250 * KB));
                got.Add("250 KB " + (hp.GoalMB == 250 * KB));
                string unitWas = set.For("PIC").Unit;
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer((Button)el(Lang.Unit(unitWas)))).Invoke();
                await Until(() => set.For("PIC").Unit != unitWas, 5);
                got.Add("unit " + (set.For("PIC").Unit != unitWas));
                toggle(Lang.T("half"));
                got.Add("half " + (hp.GoalMB == 0 && hp.Ratio == 0.5));
                OutOne.IsChecked = false; OutNext.IsChecked = false;
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(OutOne)).Select();
                got.Add("one folder " + (set.OneFolder && Settings.Load().OneFolder));
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(OutNext)).Select();
                got.Add("next to " + (!set.OneFolder));
                bool openWas = set.OpenWhenDone;
                ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(OpenBox)).Toggle();
                got.Add("open " + (set.OpenWhenDone == !openWas));
                ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(OpenBox)).Toggle();
                // a real mouse click (OnClick: the chip toggles, then Click is raised): the work is done once, not twice
                int before = chipRuns;
                typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(el(Lang.T("pack: 7z")), null);
                got.Add("click once " + (chipRuns - before == 1 && hd.Format == "7z"));
                check("H. each choice applies when chosen through its automation peer (chips, effort, check boxes, ONE archive, sizes, unit, one folder); a real click does it once",
                    got.All(g => g.EndsWith("True")), string.Join(", ", got));

                // ---- round 3 (2026-12-12)
                // the size box: reachable by name (UI Automation), "10 KB", "1.5 MB", "0" and letters
                SetAction(new[] { hp }, What.Shrink);
                popRows = new List<ItemRow> { hp };
                FillPicker();
                Func<TextBox> sizeBox = () => Logical(PickHost.Content as DependencyObject).OfType<TextBox>().FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == Lang.T("another size"));
                Func<string, string, bool> typeSize = (text, unit) =>
                {
                    if (set.For("PIC").Unit != unit) ApplyCustom("PIC", new[] { hp }, "", unit);
                    FillPicker();
                    TextBox b = sizeBox();
                    if (b == null) return false;
                    ((System.Windows.Automation.Provider.IValueProvider)new System.Windows.Automation.Peers.TextBoxAutomationPeer(b)).SetValue(text);
                    Action enter;
                    if (!TypedSize.TryGetValue(b, out enter)) return false;
                    enter();
                    return true;
                };
                var sz = new List<string>();
                sz.Add("found " + (sizeBox() != null));
                sz.Add("10 KB " + (typeSize("10", "KB") && hp.Target == 10240 && hp.TargetLabel == "< " + Mb(10 * KB)));
                sz.Add("1.5 MB " + (typeSize("1.5", "MB") && hp.Target == (long)Math.Round(1.5 * ItemRow.MB) && hp.TargetLabel == "< " + Mb(1.5)));
                sz.Add("0 " + (typeSize("0", "MB") && hp.Target == (long)Math.Round(1.5 * ItemRow.MB) && Said(LogLines.Last().Text, Lang.F("\"{0}\" is not a size: type a number above 0, like 1.5 or 500", "0"))));
                sz.Add("letters " + (typeSize("abc", "MB") && hp.Target == (long)Math.Round(1.5 * ItemRow.MB) && Said(LogLines.Last().Text, Lang.F("\"{0}\" is not a size: type a number above 0, like 1.5 or 500", "abc"))));
                check("round 3, the size box has a name for UI Automation; '10 KB' and '1.5 MB' apply, '0' and letters are refused with a word", sz.All(x => x.EndsWith("True")), string.Join(", ", sz));

                // F6: a size (and the way to it) from an EARLIER start is offered, never applied by itself
                set.For("PIC").GoalMB = 250 * KB;
                set.For("PIC").Way = "picture";
                set.Save();
                set = LoadSettings();
                chosenNow.Clear();
                SelectWhere(r => r == hp);
                RemoveSelected();
                AddPaths(new[] { P("photo.jpg") });
                await Until(() => reading == 0, 30);
                ItemRow fresh = row("photo.jpg");
                popRows = new List<ItemRow> { fresh };
                FillPicker();
                TextBox offered = sizeBox();
                check("round 3, F6: last start's 250 KB is only offered in the size box (grey), the new line starts at half size; the way to it starts plain", fresh.TargetLabel == Lang.T("half size")
                    && fresh.GoalMB == 0 && set.For("PIC").Way == "auto" && offered != null && offered.Text == "250" && offered.Foreground == Ink.Dim && (string)offered.ToolTip == Lang.F("last time: {0}. press enter to use it again, or type another size", Mb(250 * KB)),
                    fresh.TargetLabel + " / " + (offered == null ? "no box" : offered.Text + " " + offered.ToolTip));

                // the picker says what 7z and zip are; "one archive" in plain letters
                popRows = new List<ItemRow> { hd, hs };
                FillPicker();
                var pickWords = Logical(PickHost.Content as DependencyObject).OfType<FrameworkElement>().Select(x => x is TextBlock tb ? tb.Text : x is ContentControl cc ? cc.Content as string : null).Where(x => x != null).ToList();
                check("round 3, the picker says 'zip opens everywhere; 7z is smaller and needs 7-Zip to open'; 'these 2 in one archive' without capitals", pickWords.Contains(ItemRow.SevenZipLine)
                    && pickWords.Contains(Lang.F("these {0} in one archive", 2)) && !pickWords.Any(x => x.Contains("ONE")), string.Join(" | ", pickWords));

                // F7: right-click on a line = show in folder, copy path, remove, then the tool's own line
                ContextMenu menu = LineMenu(hd, RowList);
                var heads = menu.Items.OfType<MenuItem>().Select(mi => (string)mi.Header + "|" + mi.InputGestureText).ToList();
                check("round 3, F7: right-click on a line offers show in folder (ctrl+enter), copy path (ctrl+c), remove (del), then what happens to it (F2)",
                    string.Join(", ", heads) == Lang.T("show in folder") + "|ctrl+enter, " + Lang.T("copy path") + "|ctrl+c, " + Lang.T("remove from the list") + "|del, " + Lang.T("what happens to it…") + "|F2", string.Join(", ", heads));

                // F1 + F2: the header buttons never move when the state tag changes; the list keeps its scrollbar's room
                UpdateLayout();
                Button addFiles = (Button)LogicalTreeHelper.FindLogicalNode(Root, "AddFilesBtn");
                Func<double> addAt = () => { UpdateLayout(); return addFiles.TranslatePoint(new Point(0, 0), Root).X; };
                string tagWas = StateTag.Text;
                StateTag.Text = Lang.T("[ idle ]"); double x1 = addAt();
                StateTag.Text = Lang.T("[ done, with problems ]"); double x2 = addAt();
                StateTag.Text = Lang.T("[ working ]"); double x3 = addAt();
                StateTag.Text = tagWas;
                bool fits = StateTag.DesiredSize.Width <= StateTag.Width + 0.5;
                var sv = FindDown<ScrollViewer>(RowList);
                check("round 3, F1/F2: '+ files' stays at the same place whatever the state tag says; the list's scrollbar room is always there", Math.Abs(x1 - x2) < 0.5 && Math.Abs(x1 - x3) < 0.5
                    && sv != null && sv.ComputedVerticalScrollBarVisibility == Visibility.Visible, x1 + " / " + x2 + " / " + x3 + " | scrollbar " + (sv == null ? "?" : sv.ComputedVerticalScrollBarVisibility.ToString()));

                // F4: the first window fits a pretend work area (1536 x 816 and 1280 x 672), bottom bar included
                var fit = new List<string>();
                double wasW = Width, wasH = Height, wasL = Left, wasT = Top, wasMinH = MinHeight, wasMinW = MinWidth;
                foreach (Size area in new[] { new Size(1536, 816), new Size(1280, 672) })
                {
                    Width = 1060; Height = 760;
                    var work = new Rect(-30000, -30000, area.Width, area.Height);
                    Rect r = FitTo(work);
                    UpdateLayout();
                    double bottom = StartBtn.TranslatePoint(new Point(0, StartBtn.ActualHeight), Root).Y;
                    bool inside = work.Contains(r) && ActualHeight <= area.Height + 0.5 && bottom <= Root.ActualHeight + 0.5 && Root.ActualHeight <= ActualHeight && MinHeight <= 600 && MinWidth <= 900;
                    fit.Add(area.Width + "x" + area.Height + " " + inside + " (" + ActualWidth + "x" + ActualHeight + ", bottom bar at " + bottom.ToString("0") + ")");
                }
                Width = wasW; Height = wasH; MinWidth = wasMinW; MinHeight = wasMinH; Left = wasL; Top = wasT;
                check("round 3, F4: on 1536 x 816 and 1280 x 672 the whole window, bottom bar included, is inside the usable area", fit.All(x => x.Contains(" True ")), string.Join(" | ", fit));
                SelectWhere(r => true);
                RemoveSelected();

                // thousands of lines: only the lines on screen are drawn; enter on a line far down brings it into view
                var many = Enumerable.Range(0, 3000).Select(i => new ItemRow(P("many " + i + ".txt"), false) { Tag = "FILE", Size = 100, Files = 1, SegOn = (Brush)FindResource("SegOn") }).ToList();
                foreach (ItemRow r in many) Rows.Add(r);
                RebuildKinds();
                Buttons();
                UpdateLayout();
                VirtualizingStackPanel vp = RowPanel();
                int drawn = vp == null ? -1 : vp.Children.Count;
                ClickRow(many[2900], false, false);
                bool far = PickForSelected() && popRows.Count == 1 && popRows[0] == many[2900] && RowList.ItemContainerGenerator.ContainerFromIndex(2900) != null;
                TargetPop.IsOpen = false;
                bool hidden = many[0].ShowVisibility == Visibility.Hidden && many[0].PickTip.Contains(ItemRow.SevenZipLine);
                // the engines' last line is kept in its own field (Said); the window never reads the sentence back
                var failed7 = new Runner.EngineFailed("ERROR: something 7-Zip said", "pack");
                many[1].Work = new Work { What = What.Pack, State = WorkState.Failed, Error = failed7.Message, Said = failed7.Said };
                many[2].Work = new Work { What = What.Shrink, State = WorkState.Failed, Error = Lang.F("could not convert it: {0}", "Error while opening encoder"), Said = "Error while opening encoder" };
                many[3].Work = new Work { What = What.Pack, State = WorkState.Failed, Error = Lang.T("the drive is full") };
                bool words = many[1].StateText == Lang.F("could not pack it: {0}", "ERROR: something 7-Zip said") && many[2].StateText == Lang.F("could not make it smaller: {0}", "Error while opening encoder")
                    && many[3].StateText == Lang.F("failed: {0}", Lang.T("the drive is full")) && Runner.Reason("x\nboom", "open") == Lang.F("could not open it: {0}", "boom");
                Rows.Clear();
                anchor = -1;
                RebuildKinds();
                Buttons();
                check("3000 lines: only those on screen are drawn, enter on a line far down scrolls to it; the engines' words are never shown alone", vp != null && VirtualizingPanel.GetIsVirtualizing(RowList)
                    && drawn > 0 && drawn < 60 && far && hidden && words, "drawn " + drawn + ", far " + far + ", hidden " + hidden + ", words " + words + " " + many[1].StateText);

                // pause and stop, through the window
                Directory.CreateDirectory(P("big"));
                var rnd = new Random(3);
                byte[] chunk = new byte[24 * 1024 * 1024];
                for (int i = 0; i < 5; i++) { rnd.NextBytes(chunk); File.WriteAllBytes(P(@"big\part" + i + ".bin"), chunk); }
                AddPaths(new[] { P("big") });
                await Until(() => reading == 0, 30);
                UseFolder(P("stop"));
                StartRun();
                await Until(() => Rows[0].Work.Progress > 0.02f, 60);
                Tick(this, null);
                bool shows = Rows[0].BarVisibility == Visibility.Visible && Rows[0].StateText.Contains("%") && Bar.Value > 0 && Title.EndsWith("% · squeezer");
                TogglePause();
                await Task.Delay(700);
                float at = Rows[0].Work.Progress;
                await Task.Delay(1200);
                Tick(this, null);
                check("while it runs the line shows its bar; pause freezes it", shows && runner.Paused && Rows[0].Work.Progress == at && (string)PauseBtn.Content == Lang.T("[ RESUME ]") && StateTag.Text == Lang.T("[ paused ]"), Rows[0].StateText + " / " + StateTag.Text);
                TogglePause();
                bool asked = !EscDuringRun() && running && !runner.Stopping && LogLines.Last().Text.EndsWith(Lang.T("press esc again to stop"));
                bool second = EscDuringRun();
                check("esc while it works only asks; a second esc within 3 s stops", asked && second, asked + " / " + second);
                await Until(() => !running, 30);
                check("stop: the line says stopped, nothing unfinished is left, it can be started again", Rows[0].Work.State == WorkState.Stopped && Rows[0].StateText == Lang.T("stopped") && Rows[0].Ready
                    && (!Directory.Exists(P("stop")) || Directory.GetFileSystemEntries(P("stop")).Length == 0) && StateTag.Text == Lang.T("[ stopped ]") && (string)StartBtn.Content == Lang.F("[ SQUEEZE {0} ]", 1), Rows[0].StateText + " / " + StateTag.Text);
                check("no engine left running", Process.GetProcessesByName("7zr").Concat(Process.GetProcessesByName("ffmpeg")).All(p => { try { return !p.MainModule.FileName.StartsWith(Morpher.AppPaths.Engines, StringComparison.OrdinalIgnoreCase); } catch { return true; } }), "");

                // A. the window closed twice while an archive of many entries is opened: 7-Zip is ended, the unfinished
                // folder is removed completely, and only then the window goes
                Directory.CreateDirectory(P(@"many\in"));
                Parallel.For(0, 30000, i => File.WriteAllText(P(@"many\in\f" + i + ".txt"), "entry number " + i));
                SevenZip.Run(new[] { "a", "-mx=1", "-bso0", "-bsp0", P(@"many\many.7z"), P(@"many\in") });
                SelectWhere(r => true);
                RemoveSelected();
                AddPaths(new[] { P(@"many\many.7z") });
                await Until(() => reading == 0, 30);
                UseFolder(P("opened"));
                StartRun();
                Func<string> part = () => Directory.Exists(P("opened")) ? Directory.GetDirectories(P("opened")).FirstOrDefault(d => d.Contains(Runner.PartMark)) : null;
                await Until(() => { string d = part(); return d != null && Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Skip(500).Any(); }, 60);
                string half = part();
                bool midway = running && half != null && Directory.EnumerateFiles(half, "*", SearchOption.AllDirectories).Skip(500).Any();
                Close();
                bool askedClose = running && !ClosedAfterStop && Said(LogLines.Last().Text, Lang.T("still working. close again within a few seconds to stop and quit (finished results stay, originals are untouched)"));
                Close();
                bool held = running || ClosedAfterStop;
                await Until(() => ClosedAfterStop, 120);
                bool z7gone = Process.GetProcessesByName("7zr").All(p => { try { return !p.MainModule.FileName.StartsWith(Morpher.AppPaths.Engines, StringComparison.OrdinalIgnoreCase); } catch { return true; } });
                bool clean = Directory.GetFileSystemEntries(P("opened")).Length == 0;
                check("A. closed twice while 30,000 entries are opened: 7-Zip ends, the unfinished folder is removed completely, then the window goes", midway && askedClose && held && ClosedAfterStop
                    && z7gone && clean && !running && Rows[0].Work.State == WorkState.Stopped, "midway " + midway + ", asked " + askedClose + ", held " + held + ", closed " + ClosedAfterStop + ", 7zr gone " + z7gone + ", clean " + clean);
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
