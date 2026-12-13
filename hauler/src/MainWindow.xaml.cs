using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Hauler
{
    internal static class Ui
    {
        public static readonly Brush Text = Make("#B9F5CB"), Bright = Make("#E6FFEE"), Dim = Make("#5C8F6E"), Faint = Make("#35543F"),
            Accent = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), SelBack = Make("#0F2418");

        static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // A list that can take or drop many lines with ONE change notice (the window redraws once, not once per line).
    public sealed class BulkCollection<T> : ObservableCollection<T>
    {
        public void AddRange(IEnumerable<T> items)
        {
            CheckReentrancy();
            foreach (T i in items) Items.Add(i);
            Changed();
        }

        public int RemoveWhere(Func<T, bool> which)
        {
            CheckReentrancy();
            int n = 0;
            for (int i = Items.Count - 1; i >= 0; i--) if (which(Items[i])) { Items.RemoveAt(i); n++; }
            if (n > 0) Changed();
            return n;
        }

        void Changed()
        {
            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    public sealed class LogLine
    {
        public string Time { get; set; }        // "[14:02:11]", in its own column
        public string Text { get; set; }
        public Brush Color { get; set; }
    }

    public abstract class Notifier : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
    }

    public sealed class EtaRow : Notifier
    {
        string name = "", left = "", pace = "", time = "";
        Brush color = Ui.Faint;
        public string Name { get { return name; } set { if (name != value) { name = value; N("Name"); } } }
        public string Left { get { return left; } set { if (left != value) { left = value; N("Left"); } } }
        public string Pace { get { return pace; } set { if (pace != value) { pace = value; N("Pace"); } } }
        public string Time { get { return time; } set { if (time != value) { time = value; N("Time"); } } }
        public Brush Color { get { return color; } set { if (color != value) { color = value; N("Color"); } } }
    }

    public sealed class Settings
    {
        public string LastDest { get; set; } = "";
        public List<string> Recent { get; set; } = new List<string>();
        public bool Move { get; set; }
        public int Exists { get; set; }
        public bool Verify { get; set; }
        public bool Gentle { get; set; }
        public int Threads { get; set; }
        public string Exclude { get; set; } = "";
        public double Width { get; set; }
        public double Height { get; set; }
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public bool Maximized { get; set; }

        static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

        public static Settings Load()
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }

    // One line of the queue, as shown.
    public sealed class JobRow : Notifier
    {
        static int counter;

        public JobRow(string source, bool isFolder)
        {
            Source = source;
            IsFolder = isFolder;
            Group = "row" + (++counter);
            string n = Path.GetFileName(source);
            Name = string.IsNullOrEmpty(n) ? source : n;
        }

        public string Source { get; private set; }
        public bool IsFolder { get; private set; }
        public string Name { get; private set; }
        public string Group { get; private set; }
        // "[DIR] " / "[FILE]": both tags as wide as the longer one, so the names line up in every language
        public string Tag { get { string d = Lang.T("[DIR]"), f = Lang.T("[FILE]"); int w = Math.Max(d.Length, f.Length); return (IsFolder ? d : f).PadRight(w); } }

        public long Bytes = -1;          // measured size, -1 while unknown
        public int Files;
        public HaulItem Item;
        public bool Done;
        public CancellationTokenSource Measuring;

        bool selected;
        public bool Selected { get { return selected; } set { if (selected != value) { selected = value; N("RowBrush"); N("IndexBrush"); } } }
        public Brush RowBrush { get { return selected ? Ui.SelBack : Brushes.Transparent; } }
        public Brush IndexBrush { get { return selected ? Ui.Accent : Ui.Faint; } }

        // a line not started yet shows its (empty) bar and a faint word: every line has the same height, always
        string index = "01", dest = "", sizeText = Lang.T("measuring…"), freeText = "", stateText = Lang.T("not started yet"), stateEn = "not started yet";
        HaulMode mode;
        double percent;
        Brush freeBrush = Ui.Dim, stateBrush = Ui.Faint, barBrush;
        Visibility barVisibility = Visibility.Visible;

        public string Index { get { return index; } set { if (index != value) { index = value; N("Index"); } } }
        public string SizeText { get { return sizeText; } set { if (sizeText != value) { sizeText = value; N("SizeText"); } } }
        public string FreeText { get { return freeText; } set { if (freeText != value) { freeText = value; N("FreeText"); } } }
        public Brush FreeBrush { get { return freeBrush; } set { if (freeBrush != value) { freeBrush = value; N("FreeBrush"); } } }
        public string StateText { get { return stateText; } set { if (stateText != value) { stateText = value; N("StateText"); } } }
        public string StateEn { get { return stateEn; } }          // the same in English, for the log file
        void State(Said s) { stateEn = s.En; StateText = s.Shown; }
        public Brush StateBrush { get { return stateBrush; } set { if (stateBrush != value) { stateBrush = value; N("StateBrush"); } } }
        public Brush BarBrush { get { return barBrush; } set { if (barBrush != value) { barBrush = value; N("BarBrush"); } } }
        public double Percent { get { return percent; } set { if (percent != value) { percent = value; N("Percent"); } } }
        public Visibility BarVisibility { get { return barVisibility; } set { if (barVisibility != value) { barVisibility = value; N("BarVisibility"); } } }

        public string DestFolder
        {
            get { return dest; }
            set { value = value ?? ""; if (dest != value) { dest = value; N("DestFolder"); RefreshFree(); } }
        }

        public HaulMode Mode
        {
            get { return mode; }
            set { mode = value; N("IsCopy"); N("IsMove"); RefreshFree(); }
        }

        public bool IsCopy { get { return mode == HaulMode.Copy; } set { if (value) Mode = HaulMode.Copy; } }
        public bool IsMove { get { return mode == HaulMode.Move; } set { if (value) Mode = HaulMode.Move; } }

        public void SetSize(long bytes, int files)
        {
            Bytes = bytes; Files = files;
            SizeText = IsFolder ? Fmt.Size(bytes) + "  ·  " + Fmt.Files(files) : Fmt.Size(bytes);
            RefreshFree();
        }

        // true when the move stays on one drive: no space needed, and it is instant
        public bool SameDrive
        {
            get
            {
                try { return dest.Trim().Length > 0 && Engine.SameVolume(Source, Engine.Norm(dest)); }
                catch { return false; }
            }
        }

        // what is taken off a typed folder: quotes and spaces in front, never a space or a dot at its end
        public static string CleanDest(string d) { return (d ?? "").TrimStart().Trim('"').TrimStart(); }

        public void RefreshFree()
        {
            string d = CleanDest(dest);
            if (d.Trim().Length == 0) { FreeText = Lang.T("<- choose where it goes"); FreeBrush = Ui.Amber; return; }
            if (Engine.OddPart(d) != null) { FreeText = Lang.T("a name ends with a space or a dot"); FreeBrush = Ui.Red; return; }
            try
            {
                string full = Engine.Norm(d);
                string root = Path.GetPathRoot(full) ?? "";
                if (root.Length == 0) { FreeText = Lang.T("not a full path"); FreeBrush = Ui.Amber; return; }
                if (root.StartsWith(@"\\", StringComparison.Ordinal)) { FreeText = Lang.T("network folder"); FreeBrush = Ui.Dim; return; }
                var drive = new DriveInfo(root);
                if (!drive.IsReady) { FreeText = Lang.F("drive {0} is not there", root); FreeBrush = Ui.Red; return; }
                long free = drive.AvailableFreeSpace;
                bool instant = mode == HaulMode.Move && SameDrive;
                if (!instant && Bytes > 0 && Bytes > free)
                {
                    FreeText = Lang.F("not enough room: needs {0}, {1} free", Fmt.Size(Bytes), Fmt.Size(free));
                    FreeBrush = Ui.Red;
                    return;
                }
                FreeText = Lang.F("{0} free", Fmt.Size(free)) + (instant ? Lang.T("  ·  same drive: instant") : "") + (Directory.Exists(full) ? "" : Lang.T("  ·  new folder"));
                FreeBrush = Ui.Dim;
            }
            catch { FreeText = Lang.T("not a valid folder"); FreeBrush = Ui.Amber; }
        }

        public bool NeedsRoom(out string root, out long bytes)
        {
            root = ""; bytes = 0;
            try
            {
                if (Bytes <= 0 || (mode == HaulMode.Move && SameDrive)) return false;
                root = Path.GetPathRoot(Engine.Norm(dest)) ?? "";
                bytes = Bytes;
                return root.Length > 0 && !root.StartsWith(@"\\", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        public void Update(Brush on, Brush amber, Brush red)
        {
            HaulItem it = Item;
            if (it == null) return;
            long tb = Interlocked.Read(ref it.TotalBytes), db = Interlocked.Read(ref it.DoneBytes);
            int tf = it.TotalFiles, handled = it.DoneFiles + it.Skipped + it.Failed;
            string st = it.State;
            double pct = tb > 0 ? Math.Min(100, db * 100.0 / tb) : tf > 0 ? Math.Min(100, handled * 100.0 / tf) : 0;
            if (!it.Produced && Bytes > 0 && tb < Bytes) pct = Math.Min(100, db * 100.0 / Bytes);     // still listing
            string inv = pct.ToString("0", CultureInfo.InvariantCulture);
            BarVisibility = Visibility.Visible;
            // each state in English (the log file) and in the language on screen
            switch (st)
            {
                case "waiting":
                    Percent = 0; State(Said.Of(Lang.K("waiting"))); StateBrush = Ui.Dim; BarBrush = on;
                    break;
                case "working":
                    Percent = pct; StateBrush = Ui.Text; BarBrush = on;
                    State(Said.N(tf, Lang.K("{0}   {1} of {2} file   {3} of {4}"), Lang.K("{0}   {1} of {2} files   {3} of {4}"),
                                 Val.Pct(inv), Val.Count(handled), Val.Count(tf), Val.Size(db), Val.Size(tb))
                          + (it.Produced ? Said.Empty : Said.Of(Lang.K("   listing…"))));
                    break;
                case "done":
                    Percent = 100; StateBrush = Ui.Accent; BarBrush = on;
                    State(Said.Of(Lang.K("done  ·  {0}"), it.Note.Length > 0 ? it.NoteSaid : Engine.DoneText(it)));
                    break;
                case "problems":
                    Percent = 100; StateBrush = Ui.Red; BarBrush = red;
                    State(it.Mode == HaulMode.Move
                        ? Said.Of(Lang.K("{0} could not be moved (see the log)  ·  {1} ok  ·  press start to retry"), Val.Count(it.Failed), Val.Count(it.DoneFiles))
                        : Said.Of(Lang.K("{0} could not be copied (see the log)  ·  {1} ok  ·  press start to retry"), Val.Count(it.Failed), Val.Count(it.DoneFiles)));
                    break;
                case "failed":
                    Percent = 0; StateBrush = Ui.Red; BarBrush = red;
                    State(Said.Of(Lang.K("not done: {0}"), it.NoteSaid));
                    break;
                default:
                    Percent = pct; StateBrush = Ui.Amber; BarBrush = amber;
                    State(Said.N(tf, Lang.K("stopped at {0}  ·  {1} of {2} file  ·  press start to continue"), Lang.K("stopped at {0}  ·  {1} of {2} files  ·  press start to continue"),
                                 Val.Pct(inv), Val.Count(handled), Val.Count(tf)));
                    break;
            }
        }
    }

    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        public BulkCollection<JobRow> Rows { get; } = new BulkCollection<JobRow>();
        public ObservableCollection<LogLine> LogLines { get; } = new ObservableCollection<LogLine>();
        public ObservableCollection<EtaRow> EtaRows { get; } = new ObservableCollection<EtaRow>();

        public event PropertyChangedEventHandler PropertyChanged;
        void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        readonly Settings settings;
        readonly DispatcherTimer timer;
        readonly Brush segOn, segAmber, segRed;
        static readonly int[] ThreadChoices = { 0, 1, 2, 4, 8, 16, 32 };
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        Engine engine;
        EtaModel eta;
        Task runTask;
        List<JobRow> runRows = new List<JobRow>();
        bool running, demo;
        HaulMode defaultMode;
        int threads;
        JobRow recentTarget;
        string lastLog = "";

        readonly Queue<double[]> recent = new Queue<double[]>();     // time, bytes, files
        readonly List<double> graph = new List<double>();
        double peak, lastEta = -1, lastGraph = -1;
        long precount;

        public bool Idle { get { return !running; } }

        public MainWindow() : this(null) { }

        // preset: pretend settings for a test (that window is never saved and never shown)
        internal MainWindow(Settings preset)
        {
            InitializeComponent();
            Lang.Apply(this);
            FitTagWidth();
            DataContext = this;
            segOn = (Brush)FindResource("SegOn");
            segAmber = (Brush)FindResource("SegAmber");
            segRed = (Brush)FindResource("SegRed");

            if (preset != null) demo = true;
            settings = preset ?? Settings.Load();
            defaultMode = StartMode(settings);
            AllCopy.IsChecked = defaultMode == HaulMode.Copy;
            AllMove.IsChecked = defaultMode == HaulMode.Move;
            (StartPolicy(settings) == ExistsPolicy.KeepBoth ? PolBoth : PolSkip).IsChecked = true;
            VerifyBox.IsChecked = settings.Verify;
            GentleBox.IsChecked = settings.Gentle;
            threads = Array.IndexOf(ThreadChoices, settings.Threads) >= 0 ? settings.Threads : 0;
            ThreadsBtn.Content = ThreadsText();
            ExcludeBox.Text = "";           // never brought back: a forgotten "*.tmp" would quietly leave files behind
            ExcludeBox.ToolTip = Lang.T("files and folders with these names are skipped (they stay where they are). empty at every start");

            foreach (string n in Engine.ClassName) EtaRows.Add(new EtaRow { Name = Lang.T(n) });
            EtaRows.Add(new EtaRow { Name = Lang.T("all") });
            ClearEta();

            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += Tick;
            Rows.CollectionChanged += (s, e) => QueueChanged();
            Graph.SizeChanged += (s, e) => DrawGraph();
            BodyScroll.SizeChanged += (s, e) => SnapLayout();
            QueueCell.SizeChanged += (s, e) => SnapLayout();
            LayoutUpdated += (s, e) => SnapLayout();
            var idleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            idleTimer.Tick += (s, e) => IdleLines();
            idleTimer.Start();
            Say(0, Lang.T("ready. drop files or folders anywhere, or use the buttons."));
            QueueChanged();
            Buttons();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                int on = 1;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));     // dark title bar
            }
            catch { }
            if (!demo) { if (!RestorePlace()) FitFirst(SystemParameters.WorkArea); }
            // a test or picture window: off every screen, never comes to the front, never takes the keyboard from him
            else Native.NeverActive(new WindowInteropHelper(this).Handle);
        }

        // The header's state tag keeps one width (the buttons never move): the layout's width, or more when a tag of
        // the language on screen is longer ("[ terminé, avec des problèmes ]"). English keeps the layout's 218.
        internal static readonly string[] StateTags = { "[ idle ]", "[ running ]", "[ running · listing files ]", "[ paused ]", "[ stopped ]", "[ done ]", "[ done, with problems ]" };

        static double TextWidth(string text, TextBlock like, double size, FontWeight weight)
        {
            var face = new Typeface(like.FontFamily, like.FontStyle, weight, like.FontStretch);
            return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0).WidthIncludingTrailingWhitespace;
        }

        // Fixed widths made for the English words, grown when the language on screen needs more (measured): the state
        // tag, the percent, and the time-left table's pace and time columns (the table then takes that room from the log).
        // English keeps the layout's own numbers.
        void FitTagWidth()
        {
            double widest = 0;
            foreach (string t in StateTags) widest = Math.Max(widest, TextWidth(Lang.T(t), StateTag, StateTag.FontSize, StateTag.FontWeight));
            StateTag.Width = Math.Max(StateTag.Width, Math.Ceiling(widest) + 4);
            PctText.Width = Math.Max(PctText.Width, Math.Ceiling(TextWidth(Lang.Pct(Lang.Num(100, 1)), PctText, PctText.FontSize, PctText.FontWeight)) + 2);
            if (Lang.IsEnglish) return;
            double pace = Math.Max(TextWidth(Lang.F("{0} files/s", Lang.Count(99999)), StateTag, FontSize, FontWeights.Normal),
                                   TextWidth(Fmt.Speed(999L << 20), StateTag, FontSize, FontWeights.Normal)) + 8;
            double time = TextWidth(">" + Fmt.Span(35999), StateTag, FontSize, FontWeights.Normal) + 8;
            double paceCol = Math.Max(124, Math.Ceiling(pace)), timeCol = Math.Max(86, Math.Ceiling(time));
            Resources["PaceCol"] = new GridLength(paceCol);
            Resources["TimeCol"] = new GridLength(timeCol);
            Resources["TableCol"] = new GridLength(530 + (paceCol - 124) + (timeCol - 86));
        }

        // Every start is copy: a move chosen on another day must never apply to files dropped today (a move removes
        // the originals). "everything: move" holds for this session only.
        internal static HaulMode StartMode(Settings s) { return HaulMode.Copy; }

        // "replace" and "newer wins" overwrite files for good: they are never brought back at a start (nor with a
        // hand-off from Sizer, which is a start too). Only the two choices that never overwrite are remembered.
        internal static ExistsPolicy StartPolicy(Settings s) { return s != null && s.Exists == (int)ExistsPolicy.KeepBoth ? ExistsPolicy.KeepBoth : ExistsPolicy.Skip; }
        internal static int SavedPolicy(ExistsPolicy p) { return p == ExistsPolicy.KeepBoth ? (int)ExistsPolicy.KeepBoth : (int)ExistsPolicy.Skip; }

        // the window's last place and size, used again only if it still fits one screen (else Windows places it)
        // true = the remembered place was used (it still fits a screen); false = the first window is fitted instead
        bool RestorePlace()
        {
            try
            {
                if (settings.Width < 200 || settings.Height < 200) return false;
                if (double.IsNaN(settings.Left) || double.IsNaN(settings.Top)) { Width = settings.Width; Height = settings.Height; return false; }
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (!Native.FitsAScreen((int)(settings.Left * m.M11), (int)(settings.Top * m.M22),
                        (int)((settings.Left + settings.Width) * m.M11), (int)((settings.Top + settings.Height) * m.M22))) return false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.Left; Top = settings.Top;
                Width = Math.Max(MinWidth, settings.Width); Height = Math.Max(MinHeight, settings.Height);
                if (settings.Maximized) WindowState = WindowState.Maximized;
                return true;
            }
            catch { return false; }
        }

        void RememberPlace()
        {
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < MinWidth || b.Height < MinHeight) return;
            settings.Left = b.Left; settings.Top = b.Top; settings.Width = b.Width; settings.Height = b.Height;
            settings.Maximized = WindowState == WindowState.Maximized;
        }

        // ------------------------------------------------------------ log

        void Say(int level, string text)
        {
            Brush c = level == 1 ? Ui.Accent : level == 2 ? Ui.Amber : level == 3 ? Ui.Red : Ui.Text;
            LogLines.Add(new LogLine { Time = "[" + DateTime.Now.ToString("HH:mm:ss", Inv) + "]", Text = text, Color = c });
            while (LogLines.Count > 600) LogLines.RemoveAt(0);
            // scrolled to the newest line once, after a burst of lines (scrolling per line forces a layout each time)
            if (!logScrollPending)
            {
                logScrollPending = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    logScrollPending = false;
                    if (LogLines.Count > 0) LogList.ScrollIntoView(LogLines[LogLines.Count - 1]);
                }));
            }
        }

        bool logScrollPending;

        // ------------------------------------------------------------ queue

        // the list's scroller lives inside its template (the list makes only the lines in view)
        ScrollViewer QueueScroll
        {
            get { QueueList.ApplyTemplate(); return (ScrollViewer)QueueList.Template.FindName("QueueScroll", QueueList); }
        }

        void QueueChanged()
        {
            for (int i = 0; i < Rows.Count; i++) Rows[i].Index = (i + 1).ToString("00", Inv);
            EmptyHint.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            QueueLegend.Text = Rows.Count == 0 ? Lang.T("list") : Lang.N(Rows.Count, "list  ·  {0} line", "list  ·  {0} lines");
            ModesChanged();
            if (!running) showingRun = false;          // the list changed: the status says what start will do now
            IdleLines();
            Buttons();
        }

        // exact: the paths come from Windows (drop, dialog, copied files) and are taken as they are, spaces included
        public void AddPaths(IEnumerable<string> paths, string dest = null, HaulMode? mode = null, bool exact = false)
        {
            if (running) { Say(2, Lang.T("wait for the run to end (or stop it) before adding more")); return; }
            bool listFull = false;
            // the lines still to do, by path: one look-up per path instead of a walk through the whole list
            var queued = new HashSet<string>(Rows.Where(r => !r.Done).Select(r => r.Source), StringComparer.OrdinalIgnoreCase);
            var fresh = new List<JobRow>();             // added to the list in one go at the end (one redraw, not one per line)
            foreach (string raw in paths)
            {
                if (Rows.Count + fresh.Count >= MaxRows) { listFull = true; break; }
                // exact (Windows gave it, or the command line): taken as it is, a space at the end included
                string p = exact ? (raw ?? "").Trim('"') : (raw ?? "").Trim().Trim('"');
                if (p.Trim().Length == 0 || p.StartsWith("--", StringComparison.Ordinal)) continue;
                // "x." or "x ": Windows would quietly take it for "x", another file
                if (Engine.OddName(Path.GetFileName(p.TrimEnd('\\', '/'))))
                { Say(2, Lang.F("not added: its name ends with a dot or a space: rename it first ({0})", p)); continue; }
                string full;
                try { full = Engine.Norm(p); }
                catch { Say(2, Lang.F("not a path: {0}", p)); continue; }
                bool dir = Directory.Exists(full);
                if (!dir && !File.Exists(full)) { Say(2, Lang.F("not found: {0}", p)); continue; }
                if (!queued.Add(full)) { Say(0, Lang.F("already in the list: {0}", full)); continue; }
                var row = new JobRow(full, dir) { Mode = mode ?? defaultMode };
                row.DestFolder = dest ?? settings.LastDest ?? "";
                fresh.Add(row);
            }
            int added = fresh.Count;
            if (added > 0)
            {
                // a selection made before is cleared: Enter or Del must never reach lines nobody looked at since
                foreach (JobRow r in Rows) r.Selected = false;
                anchor = -1;
                Rows.AddRange(fresh);
                foreach (JobRow row in fresh) Measure(row);
                ModesChanged();
            }
            if (added > 0)
            {
                Say(0, string.IsNullOrEmpty(dest ?? settings.LastDest)
                    ? Lang.N(added, "added {0} line. now choose where they go.", "added {0} lines. now choose where they go.")
                    : Lang.N(added, "added {0} line", "added {0} lines"));
                QueueScroll.ScrollToEnd();
            }
            if (listFull) Say(2, Lang.F("the list is full ({0} lines): start these, clear, then add the rest", MaxRows));
        }

        // A big selection sent by the right-click menu must fit (5,000, as in Morpher); beyond that the window gets slow.
        // Not a constant: the window test lowers it for its own check.
        internal static int MaxRows = 5000;

        // Hauler.exe [--move | --copy] [--to "<folder>"] "<path>" ...
        // Lines for the queue. "--to" holds for every path after it, until the next "--to". Sizer starts Hauler this way.
        // Returns pairs: path, destination (or null).
        public static List<string[]> ParseCommandLine(string[] args, out HaulMode? mode)
        {
            mode = null;
            var jobs = new List<string[]>();
            string to = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--move") mode = HaulMode.Move;
                else if (a == "--copy") mode = HaulMode.Copy;
                else if (a == "--to" && i + 1 < args.Length) to = args[++i];
                else if (a.StartsWith("--", StringComparison.Ordinal)) continue;
                else jobs.Add(new[] { a, to });
            }
            return jobs;
        }

        public void AddFromCommandLine(string[] args)
        {
            HaulMode? mode;
            // paths from the command line are taken exactly as given ("name " stays "name ", and is then refused).
            // All paths that go to the same place are added in ONE go: one per path made the list redraw and the log
            // scroll for every line (2,000 paths from the right-click menu took 56 s and 2 GB).
            List<string[]> jobs = ParseCommandLine(args, out mode);
            for (int i = 0; i < jobs.Count; )
            {
                string dest = jobs[i][1];
                var group = new List<string>();
                while (i < jobs.Count && jobs[i][1] == dest) group.Add(jobs[i++][0]);
                AddPaths(group, dest, mode, exact: true);
            }
        }

        // Sizes are measured in the background, a few lines at a time (not one thread per line).
        readonly ConcurrentQueue<JobRow> toMeasure = new ConcurrentQueue<JobRow>();
        int measurers;
        const int MaxMeasurers = 3;

        void Measure(JobRow row)
        {
            row.Measuring = new CancellationTokenSource();
            toMeasure.Enqueue(row);
            if (Interlocked.Increment(ref measurers) <= MaxMeasurers) Task.Run(MeasureLoop);
            else Interlocked.Decrement(ref measurers);
        }

        void MeasureLoop()
        {
            while (true)
            {
                JobRow row;
                while (toMeasure.TryDequeue(out row))
                {
                    var cts = row.Measuring;
                    if (cts == null || cts.IsCancellationRequested) continue;
                    long bytes; int files;
                    bool ok = Engine.Measure(row.Source, cts.Token, out bytes, out files);
                    JobRow done = row;          // the loop's own variable changes: keep this line for the window
                    if (ok && !cts.IsCancellationRequested)
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!cts.IsCancellationRequested) done.SetSize(bytes, files); }));
                }
                Interlocked.Decrement(ref measurers);
                // a line queued just as this one was leaving: take it after all
                if (toMeasure.IsEmpty) return;
                if (Interlocked.Increment(ref measurers) > MaxMeasurers) { Interlocked.Decrement(ref measurers); return; }
            }
        }

        internal bool Measuring { get { return Volatile.Read(ref measurers) > 0 || !toMeasure.IsEmpty; } }

        static JobRow RowOf(object sender) { return (sender as FrameworkElement)?.DataContext as JobRow; }

        void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var d = new OpenFileDialog { Multiselect = true, Title = Lang.T("Files to copy or move"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddPaths(d.FileNames, exact: true);
        }

        void OnAddFolder(object sender, RoutedEventArgs e)
        {
            var d = new OpenFolderDialog { Multiselect = true, Title = Lang.T("Folders to copy or move") };
            if (d.ShowDialog(this) == true) AddPaths(d.FolderNames, exact: true);
        }

        void OnPaste(object sender, RoutedEventArgs e) { Paste(); }

        void Paste()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    AddPaths(Clipboard.GetFileDropList().Cast<string>().ToList(), exact: true);
                    return;
                }
                if (Clipboard.ContainsText())
                {
                    var lines = Clipboard.GetText().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length > 0 && lines.Length <= 500) { AddPaths(lines); return; }
                }
                Say(2, Lang.T("nothing to paste: copy files in Explorer, or copy a path, then paste"));
            }
            catch (Exception ex) { Say(2, Lang.F("could not read what was copied: {0}. copy it again, then paste", Engine.Plain(ex).Shown)); }
        }

        void OnClear(object sender, RoutedEventArgs e)
        {
            if (running) return;
            bool anyDone = Rows.Any(r => r.Done);
            Rows.RemoveWhere(r => { bool go = !anyDone || r.Done; if (go) r.Measuring?.Cancel(); return go; });
            anchor = -1;
        }

        void OnRemove(object sender, RoutedEventArgs e)
        {
            JobRow r = RowOf(sender);
            if (r == null || running) return;
            r.Measuring?.Cancel();
            Rows.Remove(r);
        }

        void OnAddKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            string text = AddBox.Text.Trim();
            if (text.Length == 0) return;
            AddPaths(text.Split(new[] { '|', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            AddBox.Text = "";
            e.Handled = true;
        }

        void OnFilesDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !running ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnFilesDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) AddPaths(files, exact: true);
            e.Handled = true;
        }

        // dropping a folder on a destination field sets that line's destination
        void OnDestDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !running ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDestDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            JobRow r = RowOf(sender);
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (r == null || files == null || files.Length == 0 || running) return;
            string p = files[0];
            if (!Directory.Exists(p)) p = Path.GetDirectoryName(p) ?? p;      // a file was dropped: use its folder
            r.DestFolder = p;
            Remember(p);
        }

        void OnOpenSource(object sender, RoutedEventArgs e)
        {
            JobRow r = RowOf(sender);
            if (r == null) return;
            try
            {
                if (Directory.Exists(r.Source) || File.Exists(r.Source)) Process.Start("explorer.exe", "/select,\"" + r.Source + "\"");
                else Say(2, Lang.F("it is not there any more: {0}", r.Source));
            }
            catch (Exception ex) { Say(2, Lang.F("could not show it in Explorer: {0}", Engine.Plain(ex).Shown)); }
        }

        void OnOpenDest(object sender, RoutedEventArgs e)
        {
            JobRow r = RowOf(sender);
            if (r == null) return;
            try
            {
                string d = Engine.Norm(r.DestFolder);
                if (Directory.Exists(d)) Process.Start("explorer.exe", "\"" + d + "\"");
                else Say(2, Lang.F("that folder does not exist yet: {0}", d));
            }
            catch { Say(2, Lang.T("no folder to open yet: choose where it goes first")); }
        }

        // ------------------------------------------------------------ destinations

        string Browse(string start)
        {
            var d = new OpenFolderDialog { Title = Lang.T("Where should it go? (it is placed INSIDE the folder you pick)") };
            try { if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start)) d.InitialDirectory = start; } catch { }
            return d.ShowDialog(this) == true ? d.FolderName : null;
        }

        void Remember(string dest)
        {
            if (string.IsNullOrWhiteSpace(dest) || Engine.OddPart(dest) != null) return;      // a refused folder is never offered again
            settings.LastDest = dest;
            settings.Recent.RemoveAll(x => string.Equals(x, dest, StringComparison.OrdinalIgnoreCase));
            settings.Recent.Insert(0, dest);
            while (settings.Recent.Count > 10) settings.Recent.RemoveAt(settings.Recent.Count - 1);
        }

        void OnPickDest(object sender, RoutedEventArgs e)
        {
            JobRow r = RowOf(sender);
            if (r == null || running) return;
            string p = Browse(r.DestFolder.Length > 0 ? r.DestFolder : settings.LastDest);
            if (p == null) return;
            r.DestFolder = p;
            Remember(p);
        }

        void OnSendAll(object sender, RoutedEventArgs e)
        {
            if (running) return;
            string p = Browse(settings.LastDest);
            if (p == null) return;
            SetAllDest(p);
        }

        void SetAllDest(string p)
        {
            foreach (JobRow r in Rows.Where(r => !r.Done)) r.DestFolder = p;
            Remember(p);
            Say(0, Lang.F("everything goes to {0}", p));
        }

        void ShowRecent(object anchor, JobRow target)
        {
            recentTarget = target;
            RecentTitle.Text = settings.Recent.Count == 0 ? Lang.T("no folder used yet") : target == null ? Lang.T("send everything to:") : Lang.T("send this line to:");
            RecentItems.ItemsSource = settings.Recent.ToList();
            RecentPop.PlacementTarget = anchor as UIElement;
            RecentPop.IsOpen = true;
        }

        void OnRecentRow(object sender, RoutedEventArgs e) { if (!running) ShowRecent(sender, RowOf(sender)); }
        void OnRecentAll(object sender, RoutedEventArgs e) { if (!running) ShowRecent(sender, null); }

        void OnRecentPick(object sender, RoutedEventArgs e)
        {
            string p = (sender as FrameworkElement)?.Tag as string;
            RecentPop.IsOpen = false;
            if (p == null || running) return;
            if (recentTarget == null) SetAllDest(p);
            else { recentTarget.DestFolder = p; Remember(p); }
        }

        // ------------------------------------------------------------ options

        void OnAllMode(object sender, RoutedEventArgs e)
        {
            defaultMode = (sender == AllMove || (sender != AllCopy && AllMove.IsChecked == true)) ? HaulMode.Move : HaulMode.Copy;
            foreach (JobRow r in Rows.Where(r => !r.Done)) r.Mode = defaultMode;
            ModesChanged();
        }

        // The "everything" chips tell the truth: move lit when every line still to do moves, copy lit when every one
        // copies, neither when they differ (then either chip sets them all). With no line, the mode new lines get.
        internal void ModesChanged()
        {
            var todo = Rows.Where(r => !r.Done).ToList();
            bool allMove = todo.Count > 0 ? todo.All(r => r.Mode == HaulMode.Move) : defaultMode == HaulMode.Move;
            bool allCopy = todo.Count > 0 ? todo.All(r => r.Mode == HaulMode.Copy) : defaultMode == HaulMode.Copy;
            AllMove.IsChecked = allMove;
            AllCopy.IsChecked = allCopy;
        }

        // a line's own copy / move chip was clicked
        void OnRowMode(object sender, RoutedEventArgs e) { ModesChanged(); }

        void OnThreads(object sender, RoutedEventArgs e)
        {
            int i = Array.IndexOf(ThreadChoices, threads);
            threads = ThreadChoices[(i + 1) % ThreadChoices.Length];
            ThreadsBtn.Content = ThreadsText();
        }

        string ThreadsText() { return threads == 0 ? Lang.T("files at once: auto") : Lang.F("files at once: {0}", threads.ToString(Inv)); }

        ExistsPolicy Policy()
        {
            return PolNewer.IsChecked == true ? ExistsPolicy.Newer : PolReplace.IsChecked == true ? ExistsPolicy.Replace
                 : PolBoth.IsChecked == true ? ExistsPolicy.KeepBoth : ExistsPolicy.Skip;
        }

        void SaveSettings()
        {
            settings.Move = false;          // no longer used: every start is copy
            settings.Exists = SavedPolicy(Policy());        // replace / newer wins: never kept
            settings.Verify = VerifyBox.IsChecked == true;
            settings.Gentle = GentleBox.IsChecked == true;
            settings.Threads = threads;
            settings.Exclude = "";          // no longer kept: every start has an empty exclude list
            if (!demo) { RememberPlace(); settings.Save(); }
        }

        // ------------------------------------------------------------ run

        void Buttons()
        {
            bool paused = engine != null && engine.Paused;
            StartBtn.IsEnabled = !running && Rows.Any(r => !r.Done);
            PauseBtn.IsEnabled = running;
            PauseBtn.Content = paused ? Lang.T("[ CARRY ON ]") : Lang.T("[ PAUSE ]");
            StopBtn.IsEnabled = running;
            LogBtn.IsEnabled = lastLog.Length > 0;
            KeyHint.Text = KeysNow();
        }

        // only the keys that do something right now
        internal string KeysNow()
        {
            if (running) return (engine != null && engine.Paused ? Lang.T("space carry on") : Lang.T("space pause")) + Lang.T("  ·  esc twice stop");
            var keys = new List<string>();
            if (Rows.Any(r => !r.Done)) keys.Add(Lang.T("F5 start"));
            keys.Add(Lang.T("ctrl+v paste"));
            if (Rows.Any(r => r.Selected)) { keys.Add(Lang.T("del take off")); keys.Add(Lang.T("enter where to")); }
            else if (Rows.Count > 0) keys.Add(Lang.T("ctrl+a select all"));
            return string.Join("  ·  ", keys);
        }

        void OnStart(object sender, RoutedEventArgs e) { StartRun((Keyboard.Modifiers & ModifierKeys.Shift) != 0); }
        void OnPause(object sender, RoutedEventArgs e) { TogglePause(); }
        void OnStop(object sender, RoutedEventArgs e) { if (running && engine != null) engine.Cancel(); }

        void TogglePause()
        {
            if (!running || engine == null) return;
            if (engine.Paused) engine.Resume(); else engine.Pause();
            Buttons();
        }

        bool RoomOk(List<JobRow> todo)
        {
            var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (JobRow r in todo)
            {
                string root; long bytes;
                if (!r.NeedsRoom(out root, out bytes)) continue;
                long have;
                need[root] = (need.TryGetValue(root, out have) ? have : 0) + bytes;
            }
            foreach (var kv in need)
            {
                try
                {
                    long free = new DriveInfo(kv.Key).AvailableFreeSpace;
                    if (kv.Value > free)
                    {
                        Say(3, Lang.F("not enough room on {0}: needs {1}, only {2} free.", kv.Key.TrimEnd('\\', ':'), Fmt.Size(kv.Value), Fmt.Size(free)));
                        Say(2, Lang.T("free some space or pick another folder (shift+start runs it anyway)"));
                        return false;
                    }
                }
                catch { }
            }
            return true;
        }

        public void StartRun(bool force)
        {
            if (running) return;
            var todo = Rows.Where(r => !r.Done).ToList();
            if (todo.Count == 0) { Say(2, Lang.T("nothing to do: add files or folders first")); return; }
            JobRow blank = todo.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.DestFolder));
            if (blank != null) { Say(2, Lang.F("line {0} has no place to go yet: type a folder, browse, or drop one on it", blank.Index)); return; }
            if (!force && !RoomOk(todo)) return;

            var opt = new HaulOptions
            {
                Exists = Policy(),
                FullVerify = VerifyBox.IsChecked == true,
                Gentle = GentleBox.IsChecked == true,
                Threads = threads,
                Exclude = ExcludeBox.Text.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray()
            };

            var items = new List<HaulItem>();
            precount = 0;
            SelectNone();                   // a selection made before never carries over into the run (nor its Enter / Del)
            foreach (JobRow r in todo)
            {
                r.Measuring?.Cancel();
                // only quotes and the spaces in FRONT are taken off: "D:\foo " stays "D:\foo " and is refused by the engine,
                // never trimmed into "D:\foo", another folder
                r.Item = new HaulItem { Source = r.Source, DestFolder = JobRow.CleanDest(r.DestFolder), Mode = r.Mode };
                items.Add(r.Item);
                if (r.Bytes > 0) precount += r.Bytes;
                Remember(r.Item.DestFolder);
                r.Update(segOn, segAmber, segRed);
            }
            SaveSettings();

            runRows = todo;
            engine = new Engine();
            eta = new EtaModel();
            recent.Clear(); graph.Clear();
            peak = 0; lastEta = -1; lastGraph = -1;
            ClearEta();
            ShowRunLines(true);
            escAsked = DateTime.MinValue;
            showAfter = null;
            TimeLine.Cursor = null;
            TimeLine.ToolTip = null;
            running = true;
            N("Idle");
            Engine en = engine;
            runTask = Task.Run(() => en.Run(items, opt));
            timer.Start();
            Buttons();
        }

        // The status box keeps one height in every state, so nothing below it moves when a run starts. While nothing
        // runs it says what start will do (idle lines); after a run it keeps that run's numbers until the list changes.
        bool showingRun;

        void ShowRunLines(bool on) { showingRun = on; }

        void IdleLines()
        {
            if (running || showingRun) return;
            Bar.Value = 0;
            PctText.Text = Lang.Pct("0");
            TimeLine.Text = Lang.T("nothing running");
            TimeLine.Foreground = Ui.Bright;
            TimeLine.Cursor = null; TimeLine.ToolTip = null;
            var todo = Rows.Where(r => !r.Done).ToList();
            if (todo.Count == 0)
            {
                Stat1.Text = Rows.Count == 0 ? Lang.T("the list is empty") : Lang.T("every line on the list is done");
                Stat2.Text = Rows.Count == 0 ? "" : Lang.T("clear takes the finished lines off the list");
                Stat3.Text = ""; Now1.Text = Now2.Text = Now3.Text = "";
                return;
            }
            long bytes = 0, files = 0; bool measuring = false;
            foreach (JobRow r in todo) { if (r.Bytes < 0) measuring = true; else { bytes += r.Bytes; files += r.IsFolder ? r.Files : 1; } }
            Stat1.Text = Lang.N(todo.Count, "ready: {0} line  ·  {1}  ·  {2}", "ready: {0} lines  ·  {1}  ·  {2}", Fmt.N(todo.Count), Fmt.Size(bytes), Fmt.Files(files))
                         + (measuring ? Lang.T("  ·  still measuring…") : "");
            // room on the drives the lines go to
            var roots = new List<string>();
            foreach (JobRow r in todo)
            {
                string d = JobRow.CleanDest(r.DestFolder);
                if (d.Trim().Length == 0 || Engine.OddPart(d) != null) continue;
                try { string root = Path.GetPathRoot(Engine.Norm(d)) ?? ""; if (root.Length > 0 && !roots.Contains(root, StringComparer.OrdinalIgnoreCase)) roots.Add(root); }
                catch { }
                if (roots.Count >= 4) break;
            }
            var room = new List<string>();
            foreach (string root in roots)
            {
                try
                {
                    if (root.StartsWith(@"\\", StringComparison.Ordinal)) { room.Add(Lang.T("network folder")); continue; }
                    var di = new DriveInfo(root);
                    room.Add(di.IsReady ? Lang.F("{0} {1} free", root.TrimEnd('\\'), Fmt.Size(di.AvailableFreeSpace)) : Lang.F("{0} not there", root.TrimEnd('\\')));
                }
                catch { }
            }
            Stat2.Text = room.Count == 0 ? Lang.T("room where they go: choose a folder first") : Lang.F("room where they go:  {0}", string.Join("  ·  ", room));
            JobRow blank = todo.FirstOrDefault(r => JobRow.CleanDest(r.DestFolder).Trim().Length == 0);
            JobRow odd = todo.FirstOrDefault(r => Engine.OddPart(JobRow.CleanDest(r.DestFolder)) != null);
            int blanks = blank == null ? 0 : todo.Count(r => JobRow.CleanDest(r.DestFolder).Trim().Length == 0);
            Stat3.Text = blank != null ? (blanks > 1 ? Lang.F("line {0} has no place to go yet (and {1} more)", blank.Index, blanks - 1) : Lang.F("line {0} has no place to go yet", blank.Index))
                       : odd != null ? Lang.F("line {0}: a folder name ends with a space or a dot", odd.Index)
                       : Lang.T("press start (F5) when you are ready");
            Stat3.Foreground = blank != null || odd != null ? Ui.Amber : Ui.Dim;
            TextBlock[] next = { Now1, Now2, Now3 };
            for (int i = 0; i < 3; i++)
                next[i].Text = i < todo.Count ? Lang.F("> next: {0}  ->  {1}", Shorten(todo[i].Source, 60),
                               JobRow.CleanDest(todo[i].DestFolder).Trim().Length > 0 ? Shorten(JobRow.CleanDest(todo[i].DestFolder), 34) : Lang.T("(no place yet)")) : "";
        }

        // ---- layout: whole lines in the list, and a body that never gets shorter than it needs (then it scrolls)

        double rowHeight;

        double RowHeight()
        {
            var panel = FindChild<VirtualizingStackPanel>(QueueList);
            if (panel != null && panel.Children.Count > 0 && panel.Children[0] is FrameworkElement f && f.ActualHeight > 20) rowHeight = f.ActualHeight;
            return rowHeight;
        }

        internal double BodyNeed;

        void SnapLayout()
        {
            double rowH = RowHeight();
            // the least the body needs: one whole line in the list, then the options, the status and the table at full size
            double listNeed = (rowH > 0 ? rowH : 140) + AddBar.ActualHeight + 8 + 2 + 9 + 6;
            double need = listNeed + OptionsPart.ActualHeight + 6 + StatusPart.ActualHeight + 6 + TablePart.ActualHeight + 6;
            BodyNeed = need;
            double want = Math.Max(need, BodyScroll.ActualHeight);
            if (Math.Abs(Body.Height - want) > 0.5 || double.IsNaN(Body.Height)) Body.Height = want;
            // the list: a whole number of lines, never a half-cut one at the bottom
            double cell = QueueCell.ActualHeight;
            double h = rowH > 0 && Rows.Count > 0 && cell > 0 ? Math.Max(1, Math.Floor((cell + 0.5) / rowH)) * rowH : double.NaN;
            if (h > cell && cell > 0 && rowH > 0) h = rowH;
            if (!(double.IsNaN(h) && double.IsNaN(QueueList.Height)) && !(Math.Abs(h - QueueList.Height) <= 0.5)) QueueList.Height = h;
        }

        // the first window is never bigger than the screen's usable area, and is centred when it had to shrink
        internal static Rect FitInto(double width, double height, Rect work, double minWidth, double minHeight)
        {
            double w = Math.Max(Math.Min(width, work.Width), Math.Min(minWidth, work.Width));
            double h = Math.Max(Math.Min(height, work.Height), Math.Min(minHeight, work.Height));
            return new Rect(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
        }

        void FitFirst(Rect work)
        {
            MinWidth = Math.Min(MinWidth, work.Width);
            MinHeight = Math.Min(MinHeight, work.Height);
            Rect r = FitInto(Width, Height, work, MinWidth, MinHeight);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        }

        void ClearEta()
        {
            foreach (EtaRow r in EtaRows) { r.Left = "-"; r.Pace = "-"; r.Time = "-"; r.Color = Ui.Faint; }
            EtaNote.Text = Lang.T("small files cost time per file, big ones per byte");
        }

        static string Shorten(string path, int max)
        {
            if (path == null) return "";
            if (path.Length <= max) return path;
            int head = max / 3;
            return path.Substring(0, head) + "…" + path.Substring(path.Length - (max - head - 1));
        }

        void Tick(object sender, EventArgs e)
        {
            Engine en = engine;
            if (en == null) return;

            HaulEvent ev;
            int n = 0;
            while (n++ < 200 && en.Events.TryDequeue(out ev)) Say(ev.Level, ev.Text);

            long done = Interlocked.Read(ref en.DoneBytes), total = Interlocked.Read(ref en.TotalBytes);
            int handled = en.DoneFiles + en.Skipped + en.Failed, files = en.TotalFiles;
            bool counting = en.Counting;
            long shownTotal = counting ? Math.Max(total, precount) : total;
            double now = en.ActiveSeconds;
            bool finished = !en.Running && runTask != null && runTask.IsCompleted;

            double pct = shownTotal > 0 ? Math.Min(100, done * 100.0 / shownTotal) : files > 0 ? Math.Min(100, handled * 100.0 / files) : 0;
            if (finished && !en.Cancelled) pct = 100;
            Bar.Value = pct;
            PctText.Text = Lang.Pct(Lang.Num(pct, 1));

            recent.Enqueue(new[] { now, done, handled });
            while (recent.Count > 2 && now - recent.Peek()[0] > 3) recent.Dequeue();
            double[] first = recent.Peek();
            double dt = now - first[0];
            double speed = dt > 0.25 ? (done - first[1]) / dt : 0, fps = dt > 0.25 ? (handled - first[2]) / dt : 0;
            if (now > 1.5 && speed > peak) peak = speed;
            double avg = now > 0.2 ? done / now : 0;

            if (!en.Paused && now - lastGraph >= 0.5)
            {
                lastGraph = now;
                graph.Add(speed);
                while (graph.Count > 120) graph.RemoveAt(0);
                DrawGraph();
            }
            if (!en.Paused && !finished && now - lastEta >= 0.5)
            {
                lastEta = now;
                eta.Update(en);
                ShowEta(en, counting, speed);
            }

            string span = Fmt.Span(eta.Seconds);
            string left = eta.Seconds < 0 ? Lang.T("working it out") : counting ? Lang.F("at least {0}", span) : Lang.F("~{0}", span);
            string at = eta.Seconds < 0 || counting || en.Paused ? "" : Lang.F("  ·  done at {0}", DateTime.Now.AddSeconds(eta.Seconds).ToString("HH:mm:ss", Inv));
            if (!finished) TimeLine.Text = EscWaiting ? Lang.T("press esc again to stop") : Lang.F("left {0}{1}  ·  elapsed {2}", left, at, Fmt.Span(now));
            TimeLine.Foreground = EscWaiting ? Ui.Amber : Ui.Bright;
            string plus = counting ? "+" : "";
            Stat1.Text = files == 1 && !counting
                ? Lang.F("{0} of {1}{2}  ·  {3} of {4}{5} file", Fmt.Size(done), Fmt.Size(shownTotal), plus, Fmt.N(handled), Fmt.N(files), plus)
                : Lang.F("{0} of {1}{2}  ·  {3} of {4}{5} files", Fmt.Size(done), Fmt.Size(shownTotal), plus, Fmt.N(handled), Fmt.N(files), plus);
            Stat2.Text = (en.Paused ? Lang.T("paused") : Lang.F("now {0}", Fmt.Speed(speed))) + (now >= 1 && done > 0 ? Lang.F("  ·  average {0}", Fmt.Speed(avg)) : "")
                         + Lang.F("  ·  peak {0}", Fmt.Speed(peak)) + Lang.F("  ·  {0} files/s", Lang.Num(fps, 0));
            Stat3.Text = Lang.F("done {0}", Fmt.N(en.DoneFiles)) + (en.Replaced > 0 ? Lang.F("  ·  replaced {0}", Fmt.N(en.Replaced)) : "") + Lang.F("  ·  already there {0}", Fmt.N(en.Skipped))
                         + Lang.F("  ·  failed {0}", Fmt.N(en.Failed))
                         + (en.Links > 0 ? Lang.F("  ·  links left alone {0}", Fmt.N(en.Links)) : "") + (en.ExcludedCount > 0 ? Lang.F("  ·  excluded {0}", Fmt.N(en.ExcludedCount)) : "")
                         + "  ·  " + en.PlanShown;
            Stat3.Foreground = en.Failed > 0 ? Ui.Red : Ui.Dim;

            string[] cur = en.Current;
            var shown = new List<string>();
            for (int i = cur.Length - 1; i >= 0 && shown.Count < 3; i--) if (cur[i] != null) shown.Add(cur[i]);     // big files first
            Now1.Text = shown.Count > 0 ? "> " + Shorten(shown[0], 96) : "";
            Now2.Text = shown.Count > 1 ? "> " + Shorten(shown[1], 96) : "";
            Now3.Text = shown.Count > 2 ? "> " + Shorten(shown[2], 96) : "";

            foreach (JobRow r in runRows) r.Update(segOn, segAmber, segRed);

            StateTag.Text = en.Paused ? Lang.T("[ paused ]") : counting ? Lang.T("[ running · listing files ]") : Lang.T("[ running ]");
            StateTag.Foreground = en.Paused ? Ui.Amber : Ui.Accent;
            Taskbar.ProgressState = en.Paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
            Taskbar.ProgressValue = pct / 100;
            Title = Lang.Pct(pct.ToString("0", Inv)) + " · hauler";

            if (finished) FinishRun();
        }

        void ShowEta(Engine en, bool counting, double speed)
        {
            long leftFiles = 0, leftBytes = 0;
            for (int c = 0; c < Engine.Classes; c++)
            {
                EtaRow r = EtaRows[c];
                long lf = eta.ClassLeftFiles[c], lb = eta.ClassLeftBytes[c];
                leftFiles += lf; leftBytes += lb;
                string limit = c == 3 ? ">" + Fmt.Limit(en.ClassLimit[2]) : "<" + Fmt.Limit(en.ClassLimit[c]);
                r.Name = Lang.T(Engine.ClassName[c]).PadRight(7) + limit;
                if (Volatile.Read(ref en.ClsTotalFiles[c]) == 0) { r.Left = "-"; r.Pace = "-"; r.Time = "-"; r.Color = Ui.Faint; continue; }
                r.Color = lf > 0 ? Ui.Text : Ui.Dim;
                r.Left = lf == 0 ? Lang.T("done") : c < 2 ? Fmt.Files(lf) : Fmt.N(lf) + " · " + Fmt.Size(lb);
                r.Pace = c < 2 ? Lang.F("{0} files/s", Lang.Num(eta.ClassRate[c], 0)) : Fmt.Speed(eta.ClassRate[c]);
                r.Time = lf == 0 ? "-" : Fmt.Span(eta.ClassSeconds[c]);
            }
            EtaRow all = EtaRows[Engine.Classes];
            all.Color = Ui.Bright;
            all.Left = Fmt.N(leftFiles) + " · " + Fmt.Size(leftBytes) + (counting ? "+" : "");
            all.Pace = Fmt.Speed(speed);
            all.Time = (counting ? ">" : "") + Fmt.Span(eta.Seconds);
            EtaNote.Text = counting ? Lang.T("still listing files: the totals are growing") : Lang.F("{0} files at once · large files run alongside", Lang.Num(eta.Parallel, 1));
        }

        void DrawGraph()
        {
            double w = Graph.ActualWidth, h = Graph.ActualHeight;
            GraphHint.Visibility = graph.Count < 2 ? Visibility.Visible : Visibility.Collapsed;
            if (w < 4 || h < 4 || graph.Count < 2) { GraphLine.Points = new PointCollection(); GraphFill.Points = new PointCollection(); GraphMax.Text = ""; return; }
            double max = Math.Max(1, graph.Max()) * 1.15;
            var line = new PointCollection(graph.Count);
            var fill = new PointCollection(graph.Count + 2);
            double step = w / 119.0, x0 = w - (graph.Count - 1) * step;
            fill.Add(new Point(x0, h));
            for (int i = 0; i < graph.Count; i++)
            {
                var p = new Point(x0 + i * step, h - 1 - graph[i] / max * (h - 3));
                line.Add(p);
                fill.Add(p);
            }
            fill.Add(new Point(w, h));
            GraphLine.Points = line;
            GraphFill.Points = fill;
            GraphMax.Text = Lang.F("top {0}", Fmt.Speed(max / 1.15));
        }

        void FinishRun()
        {
            timer.Stop();
            Engine en = engine;
            running = false;
            N("Idle");
            double took = en.ActiveSeconds;
            long done = Interlocked.Read(ref en.DoneBytes);
            foreach (JobRow r in runRows)
            {
                r.Update(segOn, segAmber, segRed);
                r.Done = r.Item != null && r.Item.State == "done";
                if (r.Item != null && r.Item.State == "done" && r.Item.Mode == HaulMode.Move) r.SizeText = Lang.T("moved");
                r.RefreshFree();
            }
            ModesChanged();
            Now1.Text = Now2.Text = Now3.Text = "";

            bool clean = !en.Cancelled && en.Failed == 0;
            Said end = EndLine(en.Cancelled, en.Failed, took, done, en.DoneFiles, en.Skipped, en.Links, runRows, en.Replaced, en.ExcludedCount);
            string sum = end.Shown;
            Say(clean ? 1 : en.Cancelled ? 2 : 3, sum);
            WriteLog(en, end.En);

            StateTag.Text = en.Cancelled ? Lang.T("[ stopped ]") : en.Failed > 0 ? Lang.T("[ done, with problems ]") : Lang.T("[ done ]");
            StateTag.Foreground = clean ? Ui.Accent : en.Cancelled ? Ui.Amber : Ui.Red;
            // the end line shows where things went: the first line that has something there now
            JobRow shown = runRows.FirstOrDefault(r => r.Item != null && r.Item.DoneFiles > 0 && !string.IsNullOrEmpty(r.Item.Target))
                        ?? runRows.FirstOrDefault(r => r.Item != null && r.Item.State == "done" && !string.IsNullOrEmpty(r.Item.Target));
            showAfter = shown?.Item.Target;
            TimeLine.Foreground = Ui.Bright;
            TimeLine.Text = showAfter != null ? sum + Lang.T("  ·  click to show") : sum;
            TimeLine.Cursor = showAfter != null ? Cursors.Hand : null;
            TimeLine.ToolTip = showAfter != null ? Lang.F("show {0} in Explorer", showAfter) : null;
            Title = "hauler";
            Taskbar.ProgressState = clean ? TaskbarItemProgressState.None : TaskbarItemProgressState.Error;
            Taskbar.ProgressValue = clean ? 0 : 1;
            if (!demo && !IsActive) Native.Flash(new WindowInteropHelper(this).Handle);
            foreach (EtaRow r in EtaRows) { r.Time = "-"; r.Pace = "-"; if (r.Left != "-") r.Left = en.Cancelled ? r.Left : Lang.T("done"); r.Color = Ui.Dim; }
            EtaNote.Text = "";
            Buttons();
            closeAsked = DateTime.MinValue;
            if (closeWhenDone) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Close));      // the user closed during the run
        }

        // The end line of a run. The average is left out of a run too short to mean anything (under 1 s or 1 MB).
        // A line refused before any work gives its reason here too ("line 02 not done: it is already in that folder").
        // "replaced": files that took the place of another one, which is gone for good (only with "replace" or "newer wins").
        // "excluded": files and folders the exclude list skipped (they stay where they are).
        // English (.En) for the log file, the language on screen (.Shown) for the window.
        internal static Said EndLine(bool cancelled, int failed, double took, long done, int files, int skipped, int links, List<JobRow> rows,
                                     int replaced = 0, int excluded = 0)
        {
            Said dot = Said.As("  ·  ");
            Said s = cancelled ? Said.Of(Lang.K("stopped in {0}"), Val.Span(took))
                   : failed > 0 ? Said.Of(Lang.K("finished with problems in {0}"), Val.Span(took))
                   : Said.Of(Lang.K("all done in {0}"), Val.Span(took));
            s += dot + Said.Of("{0}", Val.Size(done)) + dot + Said.N(files, Lang.K("{0} file"), Lang.K("{0} files"), Val.Count(files));
            if (took >= 1 && done >= (1L << 20)) s += Said.Of(Lang.K("  ·  average {0}/s"), Val.Size((long)(done / took)));
            if (replaced > 0) s += Said.Of(Lang.K("  ·  {0} replaced"), Val.Count(replaced));
            if (skipped > 0) s += Said.Of(Lang.K("  ·  {0} already there"), Val.Count(skipped));
            if (excluded > 0) s += Said.Of(Lang.K("  ·  {0} skipped by your exclude list"), Val.Count(excluded));
            if (failed > 0) s += Said.Of(Lang.K("  ·  {0} failed"), Val.Count(failed));
            if (links > 0) s += dot + Engine.LinksText(links);
            var refused = rows.Where(r => r.Item != null && r.Item.State == "failed" && r.Item.Note.Length > 0).ToList();
            if (refused.Count == 1) s += Said.Of(Lang.K("  ·  line {0} not done: {1}"), refused[0].Index, refused[0].Item.NoteSaid);
            else if (refused.Count > 1) s += Said.Of(Lang.K("  ·  {0} lines not done (the reason is on each line)"), refused.Count);
            return s;
        }

        string showAfter;           // what the end line shows in Explorer when it is clicked

        void OnTimeLineClick(object sender, MouseButtonEventArgs e)
        {
            if (running || showAfter == null) return;
            try
            {
                string folder = Path.GetDirectoryName(showAfter);
                if (File.Exists(showAfter) || Directory.Exists(showAfter)) Process.Start("explorer.exe", "/select,\"" + showAfter + "\"");
                else if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) Process.Start("explorer.exe", "\"" + folder + "\"");
                else Say(2, Lang.F("it is not there any more: {0}", showAfter));
            }
            catch (Exception ex) { Say(2, Lang.F("could not show it in Explorer: {0}", Engine.Plain(ex).Shown)); }
        }

        void WriteLog(Engine en, string summary)
        {
            try
            {
                string dir = Path.Combine(AppPaths.Data, "logs");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "run-" + en.Started.ToString("yyyyMMdd-HHmmss", Inv) + ".txt");
                var sb = new StringBuilder();
                sb.AppendLine("hauler run, started " + en.Started.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                sb.AppendLine(summary);
                sb.AppendLine(en.Plan);
                sb.AppendLine();
                foreach (JobRow r in runRows)
                    sb.AppendLine((r.Mode == HaulMode.Move ? "move  " : "copy  ") + r.Source + "  ->  " + r.DestFolder + "   [" + (r.Item != null ? r.Item.State : "?") + "] " + r.StateEn);
                sb.AppendLine();
                if (en.Problems.IsEmpty) sb.AppendLine("no problem.");
                else { sb.AppendLine("problems and notes:"); foreach (string p in en.Problems) sb.AppendLine(p); }
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                lastLog = file;
            }
            catch (Exception ex) { Say(2, Lang.F("could not write the log file: {0}", Engine.Plain(ex).Shown)); }
        }

        void OnOpenLog(object sender, RoutedEventArgs e)
        {
            try { if (lastLog.Length > 0) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + lastLog + "\"") { UseShellExecute = false }); }
            catch (Exception ex) { Say(2, Lang.F("could not open the log: {0}", Engine.Plain(ex).Shown)); }
        }

        // ------------------------------------------------------------ keys, closing

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.F5) { StartRun(shift); e.Handled = true; }
            else if (e.Key == Key.Escape && running) { EscPressed(); e.Handled = true; }
            else if (e.Key == Key.Space && running && !typing) { TogglePause(); e.Handled = true; }
            else if (ctrl && e.Key == Key.V && !typing) { Paste(); e.Handled = true; }
            else if (ctrl && e.Key == Key.O && !running) { if (shift) OnAddFolder(this, null); else OnAddFiles(this, null); e.Handled = true; }
            else if (ctrl && e.Key == Key.A && !typing) { SelectAll(); e.Handled = true; }
            else if (ctrl && e.Key == Key.C && !typing && Rows.Any(r => r.Selected)) { CopyPaths(Rows.Where(r => r.Selected).ToList()); e.Handled = true; }
            else if (ctrl && e.Key == Key.Enter && !typing)
            {
                JobRow r = anchor >= 0 && anchor < Rows.Count && Rows[anchor].Selected ? Rows[anchor] : Rows.FirstOrDefault(x => x.Selected);
                if (r != null) { ShowInFolder(r); e.Handled = true; }
            }
            else if (e.Key == Key.Escape && !typing && Rows.Any(r => r.Selected)) { SelectNone(); e.Handled = true; }
            else if (e.Key == Key.Delete && !typing)
            {
                if (Rows.Any(r => r.Selected)) { RemoveSelected(); e.Handled = true; return; }
                // nothing selected: the line that holds the keyboard focus (tab to it)
                JobRow r = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as JobRow;
                if (r != null) { RemoveLine(r); e.Handled = true; }
            }
            else if ((e.Key == Key.F2 || (e.Key == Key.Enter && !(Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase))) && !typing && !running)
            {
                List<JobRow> sel = PickTargets();
                if (sel.Count == 0) return;
                e.Handled = true;
                ChangeDest(sel);
            }
        }

        // ---- the first esc only warns: a stray key must not stop a long run
        DateTime escAsked = DateTime.MinValue;

        internal void EscPressed()
        {
            if (!running || engine == null) return;
            if ((DateTime.Now - escAsked).TotalSeconds <= 3)
            {
                escAsked = DateTime.MinValue;
                engine.Cancel();
                return;
            }
            escAsked = DateTime.Now;
            TimeLine.Text = Lang.T("press esc again to stop");
        }

        bool EscWaiting { get { return (DateTime.Now - escAsked).TotalSeconds <= 3; } }

        // ---- selecting lines, the way Explorer does it (Morpher's list is the model)
        int anchor = -1;

        internal void ClickRow(JobRow row, bool ctrl, bool shift)
        {
            int i = Rows.IndexOf(row);
            if (i < 0) return;
            if (shift && anchor >= 0 && anchor < Rows.Count)
            {
                if (!ctrl) foreach (JobRow r in Rows) r.Selected = false;
                for (int k = Math.Min(anchor, i); k <= Math.Max(anchor, i); k++) Rows[k].Selected = true;
            }
            else if (ctrl) { row.Selected = !row.Selected; anchor = i; }
            else
            {
                bool wasAlone = row.Selected && Rows.Count(r => r.Selected) == 1;
                foreach (JobRow r in Rows) r.Selected = false;
                row.Selected = !wasAlone;
                anchor = i;
            }
            Buttons();
        }

        internal void SelectAll() { foreach (JobRow r in Rows) r.Selected = true; Buttons(); }
        void SelectNone() { foreach (JobRow r in Rows) r.Selected = false; anchor = -1; Buttons(); }

        void OnRowClick(object sender, MouseButtonEventArgs e)
        {
            JobRow row = RowOf(sender);
            if (row == null) return;
            if (e.ClickCount == 2) { OpenLine(row); return; }       // double-click opens it (the result once it is done)
            ClickRow(row, (Keyboard.Modifiers & ModifierKeys.Control) != 0, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            Keyboard.Focus(QueueScroll);       // keys (del, enter) now go to the list, not to a field
        }

        // ---- the family's comforts on lines: double-click opens, ctrl+enter shows it in its folder, ctrl+c copies the
        //      paths, right-click: show in folder, copy path, change where it goes, take off the list

        // what a line points at now: the result once it is done and there, else the file or folder it comes from
        internal static string WhereNow(JobRow r)
        {
            string result = r.Done && r.Item != null ? r.Item.Target : null;
            if (!string.IsNullOrEmpty(result) && (File.Exists(result) || Directory.Exists(result))) return result;
            return r.Source;
        }

        // the lines an action on this line is for: the whole selection when the line is part of it, else the line alone
        internal List<JobRow> RowsFor(JobRow row)
        {
            if (row != null && row.Selected) return Rows.Where(r => r.Selected).ToList();
            return row == null ? new List<JobRow>() : new List<JobRow> { row };
        }

        internal static string PathsOf(IEnumerable<JobRow> rows) { return string.Join("\r\n", rows.Select(WhereNow)); }

        void OpenLine(JobRow r)
        {
            string p = WhereNow(r);
            try
            {
                if (Directory.Exists(p)) Process.Start("explorer.exe", "\"" + p + "\"");
                else if (File.Exists(p)) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
                else Say(2, Lang.F("it is not there any more: {0}", p));
            }
            catch (Exception ex) { Say(2, Lang.F("could not open it: {0}", Engine.Plain(ex).Shown)); }
        }

        void ShowInFolder(JobRow r)
        {
            string p = WhereNow(r);
            try
            {
                if (File.Exists(p) || Directory.Exists(p)) Process.Start("explorer.exe", "/select,\"" + p + "\"");
                else Say(2, Lang.F("it is not there any more: {0}", p));
            }
            catch (Exception ex) { Say(2, Lang.F("could not show it in Explorer: {0}", Engine.Plain(ex).Shown)); }
        }

        void CopyPaths(List<JobRow> rows)
        {
            if (rows.Count == 0) return;
            try { Clipboard.SetText(PathsOf(rows)); Say(0, Lang.N(rows.Count, "copied the path of {0} line", "copied the paths of {0} lines")); }
            catch (Exception ex) { Say(2, Lang.F("could not copy the paths: {0}", Engine.Plain(ex).Shown)); }
        }

        void ChangeDest(List<JobRow> rows)
        {
            rows = rows.Where(r => !r.Done).ToList();
            if (rows.Count == 0 || running) return;
            string p = Browse(rows[0].DestFolder.Length > 0 ? rows[0].DestFolder : settings.LastDest);
            if (p == null) return;
            foreach (JobRow r in rows) r.DestFolder = p;
            Remember(p);
            if (rows.Count > 1) Say(0, Lang.F("{0} lines go to {1}", rows.Count, p));
        }

        void TakeOff(List<JobRow> rows)
        {
            if (running || rows.Count == 0) return;
            var gone = new HashSet<JobRow>(rows);
            Rows.RemoveWhere(r => { bool g = gone.Contains(r); if (g) r.Measuring?.Cancel(); return g; });
            anchor = -1;
            Buttons();
        }

        // the right-click menu's lines, for the tests too: (words, key, can it be used now)
        internal List<string[]> MenuLines(List<JobRow> rows)
        {
            bool many = rows.Count > 1, idle = !running;
            return new List<string[]>
            {
                new[] { many ? Lang.T("show the first in its folder") : Lang.T("show in its folder"), "ctrl+enter", "1" },
                new[] { many ? Lang.F("copy the {0} paths", rows.Count) : Lang.T("copy path"), "ctrl+c", "1" },
                new[] { many ? Lang.F("change where these {0} go…", rows.Count) : Lang.T("change where it goes…"), "enter", idle && rows.Any(r => !r.Done) ? "1" : "0" },
                new[] { many ? Lang.F("take these {0} off the list", rows.Count) : Lang.T("take off the list"), "del", idle ? "1" : "0" },
            };
        }

        void OnRowRight(object sender, MouseButtonEventArgs e)
        {
            JobRow row = RowOf(sender);
            if (row == null) return;
            if (!row.Selected) { foreach (JobRow r in Rows) r.Selected = false; row.Selected = true; anchor = Rows.IndexOf(row); Buttons(); }
            List<JobRow> rows = RowsFor(row);
            var menu = new ContextMenu { PlacementTarget = sender as UIElement, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            Action[] acts = { () => ShowInFolder(rows[0]), () => CopyPaths(rows), () => ChangeDest(rows), () => TakeOff(rows) };
            List<string[]> lines = MenuLines(rows);
            int width = lines.Max(l => l[0].Length) + 4;
            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 2) menu.Items.Add(new Separator());
                Action act = acts[i];
                var mi = new MenuItem { Header = lines[i][0].PadRight(width) + lines[i][1], IsEnabled = lines[i][2] == "1" };
                mi.Click += (s, a) => act();
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
            e.Handled = true;
        }

        // del: the selected lines leave the list (never during a run; nothing on disk is touched)
        internal int RemoveSelected()
        {
            if (running) return 0;
            int gone = Rows.RemoveWhere(r => { if (r.Selected) r.Measuring?.Cancel(); return r.Selected; });
            anchor = -1;
            Buttons();
            return gone;
        }

        // enter / F2: the lines the destination picker is for = the selected ones, the line clicked last first
        internal List<JobRow> PickTargets()
        {
            var sel = Rows.Where(r => r.Selected && !r.Done).ToList();
            if (anchor >= 0 && anchor < Rows.Count && sel.Remove(Rows[anchor])) sel.Insert(0, Rows[anchor]);
            return sel;
        }

        // false = refused (a run is going)
        internal bool RemoveLine(JobRow r)
        {
            if (r == null || running || !Rows.Contains(r)) return false;
            r.Measuring?.Cancel();
            Rows.Remove(r);
            return true;
        }

        DateTime closeAsked = DateTime.MinValue;
        bool closeWhenDone;

        // Closing during a run: the first time it only asks, the second time it stops the run cleanly and the window
        // closes by itself once the run has ended. The window never waits (and never freezes) here.
        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (running && engine != null)
            {
                e.Cancel = true;
                if ((DateTime.Now - closeAsked).TotalSeconds > 6)
                {
                    closeAsked = DateTime.Now;          // the question holds for 6 s, like Morpher's
                    Say(2, Lang.T("a copy is running: close again within a few seconds to stop it"));
                    return;
                }
                if (!closeWhenDone)
                {
                    closeWhenDone = true;
                    engine.Cancel();
                    Say(2, Lang.T("stopping, the window closes as soon as the run has ended. nothing is lost."));
                }
                return;
            }
            foreach (JobRow r in Rows) r.Measuring?.Cancel();
            SaveSettings();
        }

        // ------------------------------------------------------------ pictures and self-checks (no screen grab)

        // Hauler.exe --shot <png> [empty|idle|running]  : draws the window into a picture, off screen.
        public void Shot(string png, string state)
        {
            demo = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
            if (state != "empty") LoadDemo(state == "running");
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    DrawGraph();
                    UpdateLayout();
                    const double scale = 1.25;
                    var bmp = new RenderTargetBitmap((int)(Root.ActualWidth * scale), (int)(Root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(Root);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = new FileStream(png, FileMode.CreateNew)) enc.Save(fs);      // never over a file that is there
                    Application.Current.Shutdown(0);
                }
                catch (Exception ex)
                {
                    try { if (!File.Exists(png + ".error.txt")) File.WriteAllText(png + ".error.txt", ex.ToString()); } catch { }
                    Application.Current.Shutdown(1);
                }
            }));
        }

        void LoadDemo(bool busy)
        {
            var a = new JobRow(@"F:\projects\holiday photos 2026", true) { Mode = HaulMode.Copy };
            a.DestFolder = @"G:\backup";
            a.SetSize(13314398618, 3201);
            var b = new JobRow(@"F:\video\render_final_v3.mkv", false) { Mode = HaulMode.Move };
            b.DestFolder = @"G:\archive\video";
            b.SetSize(48318382080, 1);
            var c = new JobRow(@"F:\code\old-builds", true) { Mode = HaulMode.Move };
            c.DestFolder = busy ? @"G:\archive" : "";
            c.SetSize(96636764160, 812331);
            Rows.Add(a); Rows.Add(b); Rows.Add(c);
            if (!busy) { ClickRow(b, false, false); return; }

            running = true; N("Idle");
            ShowRunLines(true);
            a.BarVisibility = b.BarVisibility = c.BarVisibility = Visibility.Visible;
            // pretend numbers, written the way the language on screen writes them
            Func<double, int, string, string> g = (n, d, unit) => Lang.Num(n, d) + " " + Lang.Unit(unit);
            Func<double, int, string, string> sp = (n, d, unit) => Lang.F("{0}/s", g(n, d, unit));
            string copied = Lang.F("{0} copied", Lang.Count(3201)) + "  ·  " + g(12.4, 1, "GB");
            a.Percent = 100; a.BarBrush = segOn; a.StateBrush = Ui.Accent; a.StateText = Lang.F("done  ·  {0}", copied);
            b.Percent = 43; b.BarBrush = segOn; b.StateBrush = Ui.Text;
            b.StateText = Lang.N(1, "{0}   {1} of {2} file   {3} of {4}", "{0}   {1} of {2} files   {3} of {4}", Lang.Pct("43"), "0", "1", g(19.4, 1, "GB"), g(45.0, 1, "GB"));
            c.Percent = 6; c.BarBrush = segOn; c.StateBrush = Ui.Text;
            c.StateText = Lang.N(812331, "{0}   {1} of {2} file   {3} of {4}", "{0}   {1} of {2} files   {3} of {4}", Lang.Pct("6"), Lang.Count(48102), Lang.Count(812331), g(5.4, 1, "GB"), g(90.0, 1, "GB"))
                          + Lang.T("   listing…");
            Bar.Value = 25.2; PctText.Text = Lang.Pct(Lang.Num(25.2, 1));
            TimeLine.Text = Lang.F("left {0}{1}  ·  elapsed {2}", Lang.F("~{0}", Fmt.Span(700)), Lang.F("  ·  done at {0}", "02:14:05"), Fmt.Span(192));
            Stat1.Text = Lang.F("{0} of {1}{2}  ·  {3} of {4}{5} files", g(37.2, 1, "GB"), g(147.4, 1, "GB"), "", Lang.Count(51303), Lang.Count(815533), "");
            Stat2.Text = Lang.F("now {0}", sp(412, 0, "MB")) + Lang.F("  ·  average {0}", sp(198, 0, "MB")) + Lang.F("  ·  peak {0}", sp(640, 0, "MB"))
                         + Lang.F("  ·  {0} files/s", Lang.Count(2140));
            string plan = Lang.F("{0}+{1} at once", 6, 1) + Lang.F("  ·  {0} -> {1}", "ssd", "hdd");
            Stat3.Text = Lang.F("done {0}", Lang.Count(51291)) + Lang.F("  ·  already there {0}", "12") + Lang.F("  ·  failed {0}", "0")
                         + Lang.F("  ·  links left alone {0}", "2") + "  ·  " + plan;
            Now1.Text = @"> F:\video\render_final_v3.mkv";
            Now2.Text = @"> F:\code\old-builds\2025-11\obj\x64\Release\intermediate\module_0417.obj";
            Now3.Text = @"> F:\code\old-builds\2025-11\obj\x64\Release\intermediate\module_0418.pdb";
            StateTag.Text = Lang.T("[ running ]"); StateTag.Foreground = Ui.Accent;
            string[][] t =
            {
                new[] { Lang.T("tiny").PadRight(7) + "<" + Fmt.Limit(64L << 10), Fmt.Files(702118), Lang.F("{0} files/s", Lang.Count(2140)), Fmt.Span(328) },
                new[] { Lang.T("small").PadRight(7) + "<" + Fmt.Limit(1L << 20), Fmt.Files(58204), Lang.F("{0} files/s", Lang.Count(610)), Fmt.Span(95) },
                new[] { Lang.T("medium").PadRight(7) + "<" + Fmt.Limit(128L << 20), Lang.Count(3907) + " · " + g(61.2, 1, "GB"), sp(262, 0, "MB"), Fmt.Span(239) },
                new[] { Lang.T("large").PadRight(7) + ">" + Fmt.Limit(128L << 20), "1 · " + g(25.6, 1, "GB"), sp(148, 0, "MB"), Fmt.Span(177) },
                new[] { Lang.T("all"), Lang.Count(764230) + " · " + g(110.2, 1, "GB"), sp(412, 0, "MB"), Fmt.Span(700) }
            };
            for (int i = 0; i < t.Length; i++) { EtaRows[i].Name = t[i][0]; EtaRows[i].Left = t[i][1]; EtaRows[i].Pace = t[i][2]; EtaRows[i].Time = t[i][3]; EtaRows[i].Color = i == 4 ? Ui.Bright : Ui.Text; }
            EtaNote.Text = Lang.F("{0} files at once · large files run alongside", Lang.Num(5.6, 1));
            var rnd = new Random(7);
            double v = 300;
            for (int i = 0; i < 120; i++) { v = Math.Max(60, Math.Min(640, v + rnd.Next(-70, 75))); graph.Add(v * 1048576); }
            Say(0, Lang.N(3, "{0} line  ·  {1}", "{0} lines  ·  {1}", 3, plan));
            Say(0, Lang.F("copy  {0}  ->  {1}", @"F:\projects\holiday photos 2026", @"G:\backup"));
            Say(1, Lang.F("done  {0}  ({1})", @"F:\projects\holiday photos 2026", copied));
            Say(0, Lang.F("move  {0}  ->  {1}", @"F:\video\render_final_v3.mkv", @"G:\archive\video"));
            Say(0, Lang.F("move  {0}  ->  {1}", @"F:\code\old-builds", @"G:\archive"));
            PauseBtn.IsEnabled = StopBtn.IsEnabled = true;
            StartBtn.IsEnabled = false;
            KeyHint.Text = KeysNow();
        }

        // Hauler.exe --uitest <folderA> <folderB> <resultFile> : drives the real window (off screen) through a copy, a pause
        // and a move, using the same handlers as the buttons. folderA must hold a "src" folder with files in it.
        // Hauler.exe --starttest <list file> <shown file> <result file>: the REAL start (Entry.RealStart: show the window,
        // then the paths of the command line, as the hub passes the right-click menu's list), but off every screen and
        // never active, nothing saved. <shown file> is made the moment the window is shown with its lines and answers
        // (tools\check.ps1 times that from outside); the result file then says how quickly it kept answering and the memory.
        public async void StartTest(string listFile, string shownFile, string resultFile)
        {
            demo = true;
            var lines = new List<string>();
            try
            {
                string[] paths = File.ReadAllLines(listFile).Where(l => l.Trim().Length > 0).ToArray();     // taken exactly, like the hub
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -30000; Top = -30000; ShowActivated = false; ShowInTaskbar = false;
                var sw = Stopwatch.StartNew();
                Entry.RealStart(this, paths);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);      // shown, laid out, and a key would be taken now
                double inside = sw.Elapsed.TotalSeconds;
                double sinceProcess = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
                try { using (new FileStream(shownFile, FileMode.CreateNew)) { } } catch { }
                // it keeps answering while the sizes are measured
                double worst = 0;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 1500 || (Measuring && watch.ElapsedMilliseconds < 20000))
                {
                    var w = Stopwatch.StartNew();
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
                    worst = Math.Max(worst, w.Elapsed.TotalMilliseconds);
                    await Task.Delay(40);
                }
                var me = Process.GetCurrentProcess();
                me.Refresh();
                lines.Add("paths=" + paths.Length);
                lines.Add("lines=" + Rows.Count);
                lines.Add("measured=" + Rows.Count(r => r.Bytes >= 0));
                lines.Add("shown_inside_s=" + inside.ToString("0.00", Inv));
                lines.Add("shown_since_process_start_s=" + sinceProcess.ToString("0.00", Inv));
                lines.Add("worst_answer_ms=" + worst.ToString("0", Inv));
                lines.Add("lines_made=" + CountRowsMade());
                lines.Add("peak_mb=" + (me.PeakWorkingSet64 >> 20));
                lines.Add("now_mb=" + (me.WorkingSet64 >> 20));
                lines.Add("cpu_s=" + me.TotalProcessorTime.TotalSeconds.ToString("0.00", Inv));
            }
            catch (Exception ex) { lines.Add("error=" + ex); }
            Entry.WriteNew(resultFile, lines);
            foreach (JobRow r in Rows) r.Measuring?.Cancel();
            Application.Current.Shutdown(0);
        }

        internal static readonly List<string> ListInfo = new List<string>();

        Button FindButton(string content) { return FindAll<Button>(Root).FirstOrDefault(b => (b.Content as string) == content); }

        // the words of a text up to its first place: what a test looks for in the language on screen
        static string Part(string english)
        {
            string w = Lang.T(english);
            int i = w.IndexOf('{');
            return i < 0 ? w : w.Substring(0, i);
        }

        static IEnumerable<T> FindAll<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t) yield return t;
                foreach (T deeper in FindAll<T>(c)) yield return deeper;
            }
        }

        // how many queue lines really exist as window parts (virtualising: only those in view)
        int CountRowsMade()
        {
            var panel = FindChild<VirtualizingStackPanel>(QueueList);
            return panel == null ? -1 : panel.Children.Count;
        }

        static T FindChild<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t) return t;
                var deeper = FindChild<T>(c);
                if (deeper != null) return deeper;
            }
            return null;
        }

        public async void UiTest(string folderA, string folderB, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            demo = true;
            try
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -30000; Top = -30000; ShowActivated = false; ShowInTaskbar = false;
                Show();
                string src = Path.Combine(folderA, "src");
                int srcFiles = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Count();

                // a move chosen on another day must not apply to today's files: every start is copy
                check("window: every start is copy, even when move was saved", StartMode(new Settings { Move = true }) == HaulMode.Copy
                    && defaultMode == HaulMode.Copy && AllCopy.IsChecked == true && AllMove.IsChecked != true, "");
                check("window: idle key hint shows no run keys", !KeysNow().Contains("space") && !KeysNow().Contains("esc") && !KeysNow().Contains("F5"), KeysNow());

                // ---- round 3, safety: a start never brings back "replace", "newer wins" or an exclude list by itself
                // (one pretend window at a time: unshown windows share their radio groups)
                var pre = new MainWindow(new Settings { Exists = 2, Exclude = "*.tmp;node_modules" });
                bool replaceOff = pre.PolReplace.IsChecked != true && pre.PolSkip.IsChecked == true;
                pre.AddFromCommandLine(new[] { "--move", "--to", folderB, src });           // what Sizer's hand-off sends
                bool handOffOff = pre.Policy() == ExistsPolicy.Skip;
                string preExclude = pre.ExcludeBox.Text;
                foreach (JobRow r in pre.Rows) r.Measuring?.Cancel();
                pre.Close();
                var pre2 = new MainWindow(new Settings { Exists = 1 });
                bool newerOff = pre2.PolNewer.IsChecked != true && pre2.Policy() == ExistsPolicy.Skip;
                pre2.Close();
                check("start: a saved 'replace' or 'newer wins' is not applied by itself", replaceOff && newerOff, replaceOff + " " + newerOff);
                check("start: a hand-off does not bring 'replace' either", handOffOff, "");
                check("start: the exclude box starts empty", preExclude == "", preExclude);
                check("start: 'replace' and 'newer wins' are never saved", SavedPolicy(ExistsPolicy.Replace) == 0 && SavedPolicy(ExistsPolicy.Newer) == 0
                    && SavedPolicy(ExistsPolicy.KeepBoth) == 3, "");
                PolSkip.IsChecked = true;

                // a folder typed with a space at its end is refused, never trimmed into its neighbour (which holds his file)
                string r3 = Path.Combine(folderA, "r3");
                Directory.CreateDirectory(r3);
                File.WriteAllText(Path.Combine(r3, "a.txt"), "new a, longer");
                string neighbour = Path.Combine(folderB, "r3-foo");
                Directory.CreateDirectory(neighbour);
                File.WriteAllText(Path.Combine(neighbour, "a.txt"), "his a");
                AddPaths(new[] { Path.Combine(r3, "a.txt") });
                Rows[0].DestFolder = neighbour + " ";
                PolReplace.IsChecked = true; VerifyBox.IsChecked = false; GentleBox.IsChecked = false; ExcludeBox.Text = "";
                OnStart(this, null);
                for (int i = 0; i < 400 && running; i++) await Task.Delay(25);
                check("safety: a folder ending in a space is refused, the neighbour's file is untouched", File.ReadAllText(Path.Combine(neighbour, "a.txt")) == "his a"
                    && Rows[0].StateText.Contains(Part("the folder it goes to has a name ending in a dot or a space (\"{0}\"): Windows mixes it up with its neighbour. type it without, or pick another folder"))
                    && Rows[0].StateEn.Contains("dot or a space") && !Directory.Exists(Native.Long(neighbour + " ")), Rows[0].StateText);
                Rows.Clear();

                // "replace": the end line says how many files were replaced
                File.WriteAllText(Path.Combine(r3, "b.txt"), "new b, a different size");
                File.WriteAllText(Path.Combine(neighbour, "b.txt"), "his b");
                AddPaths(new[] { Path.Combine(r3, "b.txt") });
                Rows[0].DestFolder = neighbour;
                PolReplace.IsChecked = true;
                OnStart(this, null);
                for (int i = 0; i < 400 && running; i++) await Task.Delay(25);
                check("safety: the end line says how many files were replaced", TimeLine.Text.Contains(Lang.F("  ·  {0} replaced", "1")), TimeLine.Text);
                Rows.Clear();
                PolSkip.IsChecked = true;

                // the selection is cleared when lines are added and when a run starts
                File.WriteAllText(Path.Combine(r3, "c.txt"), "c");
                Directory.CreateDirectory(Path.Combine(r3, "ex"));
                File.WriteAllText(Path.Combine(r3, "ex", "keep.txt"), "keep");
                File.WriteAllText(Path.Combine(r3, "ex", "junk.tmp"), "junk");
                AddPaths(new[] { Path.Combine(r3, "c.txt") });
                SelectAll();
                AddPaths(new[] { Path.Combine(r3, "ex") });
                bool clearedOnAdd = !Rows.Any(r => r.Selected);
                foreach (JobRow r in Rows) r.DestFolder = Path.Combine(folderB, "r3-sel");
                SelectAll();
                ExcludeBox.Text = "*.tmp";
                OnStart(this, null);
                bool clearedOnRun = !Rows.Any(r => r.Selected);
                for (int i = 0; i < 400 && running; i++) await Task.Delay(25);
                check("lines: the selection is cleared on add and on start", clearedOnAdd && clearedOnRun, clearedOnAdd + " " + clearedOnRun);
                check("exclude: the end line says what the exclude list skipped", TimeLine.Text.Contains(Lang.F("  ·  {0} skipped by your exclude list", "1"))
                    && !File.Exists(Path.Combine(folderB, "r3-sel", "ex", "junk.tmp")), TimeLine.Text);
                ExcludeBox.Text = "";
                Rows.Clear();

                // lines that come in as "move" show it on the "everything" chips
                AddFromCommandLine(new[] { "--move", "--to", Path.Combine(folderB, "r3-move"), Path.Combine(r3, "c.txt") });
                check("lines: the 'everything' chip tells the truth after a --move hand-off", AllMove.IsChecked == true && AllCopy.IsChecked != true,
                    "copy " + AllCopy.IsChecked + ", move " + AllMove.IsChecked);
                foreach (JobRow r in Rows) r.Measuring?.Cancel();
                Rows.Clear();
                defaultMode = HaulMode.Copy; AllCopy.IsChecked = true;

                settings.LastDest = "";
                AddPaths(new[] { src, Path.Combine(folderA, "does-not-exist"), src });
                check("window: the same path twice in one go gives one line", Rows.Count == 1 && LogLines.Any(l => l.Text.Contains(Part("already in the list: {0}"))), "rows " + Rows.Count);
                check("window: one line added, the missing path refused", Rows.Count == 1 && LogLines.Any(l => l.Text.Contains(Part("not found: {0}"))), "rows " + Rows.Count);
                StartRun(false);
                check("window: start refused without a destination", !running
                    && LogLines.Any(l => l.Text == Lang.F("line {0} has no place to go yet: type a folder, browse, or drop one on it", Rows[0].Index)), "");

                for (int i = 0; i < 100 && Rows[0].Bytes < 0; i++) await Task.Delay(50);
                check("window: size measured", Rows[0].Bytes > 0 && Rows[0].Files == srcFiles, Rows[0].SizeText);

                Rows[0].DestFolder = Path.Combine(folderB, "copy");
                PolSkip.IsChecked = true; VerifyBox.IsChecked = false; GentleBox.IsChecked = false; ExcludeBox.Text = "";
                // looks, idle: header tag fixed, status panel with its speed box, the list's scrollbar room kept
                UpdateLayout();
                double statusIdle = StatusPart.ActualHeight, tagIdle = StateTag.ActualWidth;
                Point filesIdle = FindButton(Lang.T("+ files")).TranslatePoint(new Point(0, 0), Root);
                bool speedBox = SpeedPanel.IsVisible && GraphHint.IsVisible;
                OnStart(this, null);
                UpdateLayout();
                double statusRun = StatusPart.ActualHeight;
                Point filesRun = FindButton(Lang.T("+ files")).TranslatePoint(new Point(0, 0), Root);
                check("looks: the status panel keeps its height when a run starts, and shows its speed box when idle", Math.Abs(statusIdle - statusRun) < 0.5 && speedBox,
                    statusIdle + " -> " + statusRun + ", speed box " + speedBox);
                check("looks: the header buttons do not move when the state changes", Math.Abs(filesIdle.X - filesRun.X) < 0.5 && Math.Abs(filesIdle.Y - filesRun.Y) < 0.5
                    && Math.Abs(tagIdle - StateTag.ActualWidth) < 0.5, filesIdle + " -> " + filesRun);
                check("window: run started, controls locked", running && !Idle && !StartBtn.IsEnabled && PauseBtn.IsEnabled, "");
                check("window: running key hint", KeysNow().Contains(Lang.T("space pause")) && KeysNow().Contains("esc") && !KeysNow().Contains("F5"), KeysNow());
                await Task.Delay(120);
                OnPause(this, null);
                await Task.Delay(500);
                bool pausedOk = engine.Paused && (string)PauseBtn.Content == Lang.T("[ CARRY ON ]");
                int before = engine.DoneFiles;
                long bytesBefore = Interlocked.Read(ref engine.DoneBytes);
                await Task.Delay(500);
                check("window: pause holds (no file and no byte more)", pausedOk && engine.DoneFiles == before && Interlocked.Read(ref engine.DoneBytes) == bytesBefore && running,
                    "files " + before + " -> " + engine.DoneFiles + ", bytes " + bytesBefore + " -> " + engine.DoneBytes);
                OnPause(this, null);
                for (int i = 0; i < 1200 && running; i++) await Task.Delay(50);
                int copied = Directory.Exists(Path.Combine(folderB, "copy", "src")) ? Directory.EnumerateFiles(Path.Combine(folderB, "copy", "src"), "*", SearchOption.AllDirectories).Count() : 0;
                check("window: copy finished, all files there", !running && copied == srcFiles && Rows[0].Done && Rows[0].StateText.StartsWith(Part("done  ·  {0}")), copied + " of " + srcFiles + " / " + Rows[0].StateText);
                check("window: bar at 100, log written, buttons back", Bar.Value >= 99.9 && lastLog.Length > 0 && File.Exists(lastLog) && !PauseBtn.IsEnabled && StateTag.Text == Lang.T("[ done ]"), StateTag.Text);
                check("window: the end line can show where it went", TimeLine.Text.EndsWith(Lang.T("  ·  click to show")) && showAfter != null && Directory.Exists(showAfter)
                    && string.Equals(showAfter, Path.Combine(folderB, "copy", "src"), StringComparison.OrdinalIgnoreCase), TimeLine.Text + " / " + showAfter);

                AddPaths(new[] { src });
                check("window: same folder can be queued again after it is done", Rows.Count == 2, "rows " + Rows.Count);
                AllMove.IsChecked = true;
                OnAllMode(this, null);
                Rows[1].DestFolder = Path.Combine(folderB, "moved");
                check("window: 'everything: move' reached the new line only", Rows[1].Mode == HaulMode.Move && Rows[0].Mode == HaulMode.Copy, "");
                OnStart(this, null);
                for (int i = 0; i < 1200 && running; i++) await Task.Delay(50);
                int moved = Directory.Exists(Path.Combine(folderB, "moved", "src")) ? Directory.EnumerateFiles(Path.Combine(folderB, "moved", "src"), "*", SearchOption.AllDirectories).Count() : 0;
                check("window: move finished, source gone", !running && moved == srcFiles && !Directory.Exists(src) && Rows[1].Done, moved + " of " + srcFiles);

                OnClear(this, null);
                check("window: clear removes the finished lines", Rows.Count == 0 && EmptyHint.Visibility == Visibility.Visible, "rows " + Rows.Count);

                // what Sizer does: start Hauler with a mode, a destination and a path
                Directory.CreateDirectory(Path.Combine(folderA, "cli one"));
                Directory.CreateDirectory(Path.Combine(folderA, "cli-two"));
                AddFromCommandLine(new[] { "--copy", "--to", Path.Combine(folderB, "cli dest"), Path.Combine(folderA, "cli one"), "--to", Path.Combine(folderB, "other"), Path.Combine(folderA, "cli-two") });
                check("window: lines handed over on the command line", Rows.Count == 2 && Rows[0].Mode == HaulMode.Copy && Rows[0].DestFolder == Path.Combine(folderB, "cli dest")
                    && Rows[1].DestFolder == Path.Combine(folderB, "other") && defaultMode == HaulMode.Move, "rows " + Rows.Count);

                // selecting lines: click, ctrl+click, shift+click, ctrl+a; del takes the selected lines off the list
                JobRow r0 = Rows[0], r1 = Rows[1];
                ClickRow(r0, false, false);
                bool one = r0.Selected && !r1.Selected;
                ClickRow(r1, true, false);
                bool both = r0.Selected && r1.Selected && PickTargets().Count == 2 && PickTargets()[0] == r1;
                ClickRow(r1, false, false);
                bool onlyR1 = !r0.Selected && r1.Selected;
                ClickRow(r0, false, true);
                bool range = r0.Selected && r1.Selected;
                ClickRow(r0, true, false);
                SelectAll();
                bool all = r0.Selected && r1.Selected;
                check("window: lines are selected like in Explorer", one && both && onlyR1 && range && all && KeysNow().Contains("del"),
                    one + " " + both + " " + onlyR1 + " " + range + " " + all);
                // the family's comforts: the right-click menu's lines, ctrl+c's paths, what a line shows / opens
                var menuOne = MenuLines(new List<JobRow> { r0 });
                var menuTwo = MenuLines(RowsFor(r0));
                check("comforts: right-click has show / copy path / change where it goes / take off", menuOne.Count == 4 && menuOne[0][0] == Lang.T("show in its folder")
                    && menuOne[1][0] == Lang.T("copy path") && menuOne[2][0] == Lang.T("change where it goes…") && menuOne[3][0] == Lang.T("take off the list")
                    && menuTwo[1][0] == Lang.F("copy the {0} paths", 2) && menuOne.All(l => l[2] == "1"), string.Join(" | ", menuTwo.Select(l => l[0])));
                check("comforts: ctrl+c copies the paths of the selected lines (one per line)", PathsOf(Rows.Where(r => r.Selected)) == r0.Source + "\r\n" + r1.Source
                    && WhereNow(r0) == r0.Source, PathsOf(Rows.Where(r => r.Selected)));

                // looks: whole lines only (the list's height is a whole number of lines), the scrollbar's room always kept
                UpdateLayout();
                double rh = RowHeight();
                double lh = QueueList.ActualHeight;
                bool whole = rh > 20 && Math.Abs(lh / rh - Math.Round(lh / rh)) < 0.02 && lh <= QueueCell.ActualHeight + 0.5;
                var qs = QueueScroll;
                check("looks: the list shows whole lines only, and keeps the scrollbar's room", whole && qs.VerticalScrollBarVisibility == ScrollBarVisibility.Visible
                    && qs.ComputedVerticalScrollBarVisibility == Visibility.Visible, "line " + rh + ", list " + lh + ", cell " + QueueCell.ActualHeight);
                check("looks: the log keeps the time in its own column", LogLines.All(l => !l.Text.StartsWith("[") && l.Time.StartsWith("[")), "");

                // a small screen: the window fits the usable area and the bottom bar is inside it (1536x816 = 1080p at 125%, 1280x672 = 150%)
                foreach (Rect work in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672) })
                {
                    Rect fit = FitInto(1080, 980, work, MinWidth, MinHeight);
                    double oldW = Width, oldH = Height;
                    Width = fit.Width; Height = fit.Height;
                    UpdateLayout();
                    SnapLayout(); UpdateLayout();
                    Point foot = Footer.TranslatePoint(new Point(0, Footer.ActualHeight), Root);
                    Point go = StartBtn.TranslatePoint(new Point(0, 0), Root);
                    bool inside = work.Contains(fit) && foot.Y <= Root.ActualHeight + 0.5 && go.Y >= 0 && StartBtn.IsVisible && MinHeight <= 600 && MinWidth <= 900;
                    bool body = Body.ActualHeight + 0.5 >= BodyNeed && QueueList.ActualHeight >= RowHeight() - 0.5;
                    check("looks: the first window fits " + (int)work.Width + "x" + (int)work.Height + ", bottom bar inside, nothing cut (the middle scrolls)", inside && body,
                        "window " + fit + ", bottom " + foot.Y.ToString("0", Inv) + " of " + Root.ActualHeight.ToString("0", Inv) + ", body " + Body.ActualHeight.ToString("0", Inv) + " need " + BodyNeed.ToString("0", Inv));
                    Width = oldW; Height = oldH;
                    UpdateLayout();
                }

                r0.Selected = false;
                check("window: del takes only the selected lines off the list", RemoveSelected() == 1 && Rows.Count == 1 && Rows[0] == r0
                    && Directory.Exists(Path.Combine(folderA, "cli-two")), "rows " + Rows.Count);
                check("window: a line can be removed with the Delete key", RemoveLine(Rows[0]) && Rows.Count == 0, "rows " + Rows.Count);
                OnClear(this, null);

                // the list has a limit, said in plain words
                string lots = Path.Combine(folderA, "lots");
                Directory.CreateDirectory(lots);
                var lotPaths = new List<string>();
                int realMax = MaxRows;
                MaxRows = 40;
                for (int i = 0; i < MaxRows + 5; i++) { string f = Path.Combine(lots, "n" + i + ".txt"); File.WriteAllBytes(f, new byte[1]); lotPaths.Add(f); }
                AddPaths(lotPaths);
                check("window: the list stops at " + MaxRows + " lines and says so", Rows.Count == MaxRows && LogLines.Any(l => l.Text.Contains(Part("the list is full ({0} lines): start these, clear, then add the rest"))), "rows " + Rows.Count);
                foreach (JobRow r in Rows) r.Measuring?.Cancel();
                Rows.Clear();
                MaxRows = realMax;

                // many lines: only the lines in view exist, lines go in at once, sizes come a few at a time
                string linesDir = Path.Combine(folderA, "lines");
                Directory.CreateDirectory(linesDir);
                var linePaths = new List<string>();
                for (int i = 0; i < 5000; i++) { string f = Path.Combine(linesDir, "l" + i.ToString("0000", Inv) + ".txt"); File.WriteAllBytes(f, new byte[10]); linePaths.Add(f); }
                foreach (int count in new[] { 2000, 5000 })
                {
                    var t = Stopwatch.StartNew();
                    AddPaths(linePaths.Take(count));
                    UpdateLayout();
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);       // after the layout and the drawing
                    double secs = t.Elapsed.TotalSeconds;
                    int made = CountRowsMade();
                    // the window keeps answering while the sizes are measured: the longest wait for a key press-sized job
                    double worst = 0;
                    var watch = Stopwatch.StartNew();
                    while (watch.ElapsedMilliseconds < 2500)
                    {
                        var w = Stopwatch.StartNew();
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
                        worst = Math.Max(worst, w.Elapsed.TotalMilliseconds);
                        await Task.Delay(50);
                    }
                    for (int i = 0; i < 400 && Measuring; i++) await Task.Delay(25);
                    long mem = Process.GetCurrentProcess().WorkingSet64 >> 20;
                    string info = count + " lines on screen in " + secs.ToString("0.00", Inv) + " s, " + made + " lines made, window answered within "
                                  + worst.ToString("0", Inv) + " ms, " + mem + " MB";
                    ListInfo.Add(info);
                    check("window: " + count + " lines quickly, only those in view made, window answering", Rows.Count == count && secs < count / 1000.0
                        && made > 0 && made < 60 && worst < 300 && Rows.All(r => r.Bytes == 10), info);
                    foreach (JobRow r in Rows) r.Measuring?.Cancel();
                    Rows.Clear();
                }

                // the end line: endDir file is "1 file", no average for a tiny run, and a refused line gives its reason
                string endDir = Path.Combine(folderA, "end-test");
                Directory.CreateDirectory(endDir);
                File.WriteAllText(Path.Combine(endDir, "keep.txt"), "hello");
                File.WriteAllText(Path.Combine(endDir, "self.txt"), "same place");
                AddPaths(new[] { Path.Combine(endDir, "keep.txt"), Path.Combine(endDir, "self.txt") });
                Rows[0].DestFolder = Path.Combine(folderB, "end-dest");
                Rows[1].DestFolder = endDir;                         // its own folder
                Rows[0].Mode = Rows[1].Mode = HaulMode.Copy;
                GentleBox.IsChecked = false;
                OnStart(this, null);
                for (int i = 0; i < 400 && running; i++) await Task.Delay(25);
                string end = TimeLine.Text;
                string oneFile = "  ·  " + Lang.N(1, "{0} file", "{0} files") + "  ·  ";
                check("window: end line says 1 file, no average for a tiny run", end.Contains(oneFile) && !end.Contains(Lang.F("{0} files", "1"))
                    && !end.Contains(Part("  ·  average {0}/s")), end);
                string here = Lang.T("it is already in that folder: pick another one");
                check("window: a line refused (its own folder) gives its reason on the end line, the line and the log",
                    end.Contains(Lang.F("  ·  line {0} not done: {1}", "02", here)) && Rows[1].StateText.Contains(here)
                    && LogLines.Any(l => l.Text.Contains("self.txt") && l.Text.Contains(here)) && File.ReadAllText(Path.Combine(endDir, "self.txt")) == "same place", end);
                check("window: replace and keep both say how copy and move differ", (PolReplace.ToolTip as string) == Lang.T("replace files that differ (the old ones are lost for good). differ = another size or date. a copy takes a file of the same size and date as already there; a move first compares what is inside. for this window only: every start is skip again")
                    && (PolBoth.ToolTip as string) == Lang.T("add yours next to it as name (2). a copy takes a file of the same size and date as already there; a move first compares what is inside")
                    && (PolBoth.ToolTip as string).Length > 0, "");
                Rows.Clear();

                // a command-line path is taken exactly: "name " (space at the end) gets Hauler's own sentence, not "not found"
                string spaced = Path.Combine(folderA, "trail ");
                File.WriteAllText(Native.Long(spaced), "x");
                int before2 = LogLines.Count;
                AddFromCommandLine(new[] { "--copy", spaced });
                var said = LogLines.Skip(before2).Select(l => l.Text).ToList();
                check("window: a command-line name ending in a space is refused in plain words", Rows.Count == 0
                    && said.Any(s => s.Contains(Part("not added: its name ends with a dot or a space: rename it first ({0})"))) && !said.Any(s => s.Contains(Part("not found: {0}"))), string.Join(" | ", said));
                File.Delete(Native.Long(spaced));

                // closing during a run: the first close only asks, the second stops the run, the window closes when it has ended
                string many = Path.Combine(folderA, "close-test");
                Directory.CreateDirectory(many);
                var small = new byte[3000];
                for (int i = 0; i < 1500; i++) File.WriteAllBytes(Path.Combine(many, "f" + i + ".dat"), small);
                using (var fs = File.Create(Path.Combine(many, "big.bin"))) fs.SetLength(300L << 20);
                Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                bool closed = false;
                Closed += (s, ev) => closed = true;
                AddPaths(new[] { many });
                Rows[0].DestFolder = Path.Combine(folderB, "close");
                Rows[0].Mode = HaulMode.Copy;
                GentleBox.IsChecked = true;
                OnStart(this, null);
                for (int i = 0; i < 400 && running && !engine.Running; i++) await Task.Delay(5);
                OnPause(this, null);
                // one stray esc must not stop it; a second one within 3 s does
                EscPressed();
                await Task.Delay(150);
                bool escWarned = running && !engine.Cancelled && TimeLine.Text == Lang.T("press esc again to stop");
                escAsked = DateTime.Now.AddSeconds(-4);          // the 3 s went by
                EscPressed();
                await Task.Delay(150);
                check("window: one esc only warns, also after the warning ran out", escWarned && running && !engine.Cancelled, TimeLine.Text);
                EscPressed();
                for (int i = 0; i < 800 && running; i++) await Task.Delay(25);
                check("window: a second esc stops the run", !running && engine.Cancelled, "");

                OnStart(this, null);                              // carries on with what is left
                for (int i = 0; i < 400 && running && !engine.Running; i++) await Task.Delay(5);
                OnPause(this, null);
                check("window: a run to close on (paused)", running && engine.Paused, "");
                Close();
                await Task.Delay(150);
                check("window: closing during a run only asks first", !closed && running && LogLines.Any(l => l.Text == Lang.T("a copy is running: close again within a few seconds to stop it")), "");
                closeAsked = DateTime.Now.AddSeconds(-7);       // the question ran out: the next close asks again
                Close();
                await Task.Delay(150);
                check("window: the close question runs out after 6 s", !closed && running && !closeWhenDone && !engine.Cancelled, "");
                var sw = Stopwatch.StartNew();
                Close();
                long ms = sw.ElapsedMilliseconds;
                check("window: the second close stops the run without waiting on it", ms < 1000 && !closed, ms + " ms");
                for (int i = 0; i < 800 && !closed; i++) await Task.Delay(25);
                check("window: the window closes once the run has ended", closed && !running && engine.Cancelled && !engine.Running, "closed " + closed);
            }
            catch (Exception ex) { check("window test ran", false, ex.ToString()); }
            // every text the window asked for during the whole test had words in the language on screen
            List<string> misses;
            lock (Lang.Misses) misses = Lang.Misses.ToList();
            check("words: every text shown had words in this language (" + Lang.Current + ")", misses.Count == 0, string.Join(" | ", misses.Take(8)));
            foreach (string s in ListInfo) lines.Add("INFO  " + s);
            lines.Add("");
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed)");
            Entry.WriteNew(resultFile, lines);
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }
    }
}
