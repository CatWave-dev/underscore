using System;
using System.Collections.Generic;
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
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Finder
{
    public sealed class Settings
    {
        public string Place { get; set; } = "*";                // "*" = everywhere (all fixed drives), else a drive or a folder
        public List<string> Recent { get; set; } = new List<string>();
        public string Sort { get; set; } = "";                  // "" best matches first, else name / folder / size / changed
        public bool SortDown { get; set; }
        public int Kind { get; set; }                           // 0 anything .. 7 programs (Finder.Kind)
        public int Size { get; set; }                           // 0 any, 1 over 1 MB, 2 over 100 MB, 3 over 1 GB
        public int Changed { get; set; }                        // 0 any time, 1 today, 2 this week, 3 this month, 4 this year
        public bool SystemToo { get; set; }
        public bool DupSeen { get; set; }                       // the duplicates view was opened once (it set the size filter then)
        public double WinLeft { get; set; }                     // where the window was (used again only if it still fits a screen)
        public double WinTop { get; set; }
        public double WinWidth { get; set; }
        public double WinHeight { get; set; }
        public bool WinMax { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;                                     // made-up settings (pictures of the window): never written to disk

        public static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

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
        public static readonly Brush Text = Make("#CDF5EE"), Bright = Make("#ECFFFB"), Dim = Make("#6FA39B"), Faint = Make("#3A5A55"), Accent = Make("#5EEAD4"),
                                     Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Panel = Make("#0A1413");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // a piece of a name: the parts that matched are brighter
    public sealed class Piece
    {
        public string Text;
        public Brush Brush;
        public bool Bold;
    }

    // TextBlock.Inlines cannot be bound: this attached property fills them from a list of pieces
    public static class Hl
    {
        public static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached("Parts", typeof(object), typeof(Hl), new PropertyMetadata(null, Changed));

        public static void SetParts(DependencyObject d, object value) { d.SetValue(PartsProperty, value); }
        public static object GetParts(DependencyObject d) { return d.GetValue(PartsProperty); }

        static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tb = d as TextBlock;
            if (tb == null) return;
            tb.Inlines.Clear();
            var list = e.NewValue as IList<Piece>;
            if (list == null) return;
            foreach (Piece p in list)
            {
                var r = new Run(p.Text) { Foreground = p.Brush };
                if (p.Bold) r.FontWeight = FontWeights.Bold;
                tb.Inlines.Add(r);
            }
        }
    }

    // one line of the list
    public sealed class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        public int Id;
        public Store From;
        public string Name { get; set; }
        public string Folder { get; set; }
        public string Path { get; set; }
        string nameTip;
        public string NameTip { get { return nameTip ?? Path; } set { nameTip = value; } }
        public long Size;
        public bool IsFolder, IsLink;
        public DupCopy Copy;            // the duplicates view: the very copy this row shows
        public string FolderSuffix = "";    // the duplicates view: the copy's "changed" date, grey after its folder (round 3)
        public void ShowFolder(int chars) { FolderShown = FolderSuffix.Length == 0 ? Fmt.Middle(Folder, chars) : Fmt.Middle(Folder, Math.Max(8, chars - FolderSuffix.Length)) + FolderSuffix; }
        public Kind Kind;
        public DateTime Changed;
        public List<Piece> Pieces { get; set; }
        public string SizeText { get; set; }
        public Brush SizeBrush { get; set; }
        public string ChangedText { get; set; }

        string folderShown = "";
        public string FolderShown { get { return folderShown; } set { if (value != folderShown) { folderShown = value; N("FolderShown"); } } }

        bool gone;
        public bool Gone { get { return gone; } set { if (value != gone) { gone = value; N("Gone"); N("RowOpacity"); } } }
        public double RowOpacity { get { return gone || OfflinePlace != null ? 0.35 : 1.0; } }

        // the duplicates view: a header line per group, then one line per copy (indented)
        public bool IsHead { get; set; }
        public DupGroup Group;
        public List<Piece> HeadPieces { get; set; }      // the name (or "3 names")
        public string HeadCopies { get; set; }            // the columns of a header line: numbers only (the words are in the column head row)
        public string HeadSize { get; set; }
        public string HeadFreed { get; set; }
        public string HeadTip { get; set; }
        public string HeadLikely { get; set; } = "";     // "not proven yet" on a likely group
        public double HeadFade { get; set; } = 1.0;       // a likely group's header is dimmer
        public Thickness HeadMargin { get; set; }
        public Thickness NameMargin { get; set; } = new Thickness(14, 0, 12, 0);
        public bool Open;                   // a header line: its copies are shown under it
        public string Triangle { get { return Open ? "▼" : "▽"; } }       // filled = open, outlined = closed
        public Visibility HeadVis { get { return IsHead ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility ItemVis { get { return IsHead ? Visibility.Collapsed : Visibility.Visible; } }
        public string OfflinePlace;         // its drive is not plugged in (the row comes from the saved reading)
    }

    // a line of a small menu
    public sealed class MenuLine
    {
        public string Text = "", Note = "";
        public bool On, Header, Line, Enabled = true;
        public Action Do;
    }

    public partial class MainWindow : Window
    {
        Settings set;
        List<Part> parts = new List<Part>();             // one per drive of the place (or the one folder)
        bool opening;                                   // the saved readings are being loaded
        int placeSession, batch;
        DateTime readStart = DateTime.Now;
        readonly List<Task> saves = new List<Task>();
        CancellationTokenSource searchCts;
        readonly DispatcherTimer debounce, ticker;
        bool testing, sweeping;
        int applied;
        bool searchPending;
        long lastSearchCount;
        DateTime lastSearchAt = DateTime.MinValue;
        Query lastQuery;
        Result lastResult;
        List<Row> rows = new List<Row>();
        double charWidth = 7.8;
        internal List<MenuLine> lastMenu = new List<MenuLine>();
        string testWindowsDir;
        Func<List<MenuLine>> drivesForMenu;             // the drives of the place menu (the pictures use made-up ones)

        // drag out
        bool draggingOut;
        Point dragFrom;
        Row dragRow, pendingSingle;

        // pictures: made-up numbers
        long demoCount = -1;
        bool demoReading;

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            Box.Tag = Lang.T("type a part of a name");        // the box's grey hint (its Tag: Apply does not reach a Tag)
            FitWords();
            set = Settings.Load();
            set.Kind = 0; set.Size = 0; set.Changed = 0;        // filters are not kept between runs: a forgotten filter hides things
            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            debounce.Tick += (s, e) => { debounce.Stop(); RunSearch(); };
            ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            ticker.Tick += (s, e) => Tick();
            drivesForMenu = RealDrives;
            ShowSettings();
            Loaded += (s, e) => { MeasureChars(); FocusBox(); };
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
            if (!testing && !RestorePlace()) FirstPlace();
        }

        // F4 (round 3): the first window is never bigger than the usable part of the screen it opens on (a 1080p laptop
        // at 150% has 1280 x 672), and is centred there when it had to shrink
        internal static Func<Rect> WorkArea = () => SystemParameters.WorkArea;

        internal static Rect FitInto(Size wanted, Size least, Rect area)
        {
            double w = Math.Max(Math.Min(wanted.Width, area.Width), Math.Min(least.Width, area.Width));
            double h = Math.Max(Math.Min(wanted.Height, area.Height), Math.Min(least.Height, area.Height));
            return new Rect(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
        }

        void FirstPlace()
        {
            try
            {
                Rect area = WorkArea();
                if (area.Width < 100 || area.Height < 100) return;
                Rect r = FitInto(new Size(Width, Height), new Size(MinWidth, MinHeight), area);
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
            }
            catch { }
        }

        bool RestorePlace()
        {
            try
            {
                if (set == null || set.WinWidth < 200 || set.WinHeight < 200) return false;
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (!Native.FitsAScreen((int)(set.WinLeft * m.M11), (int)(set.WinTop * m.M22), (int)((set.WinLeft + set.WinWidth) * m.M11), (int)((set.WinTop + set.WinHeight) * m.M22))) return false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = set.WinLeft;
                Top = set.WinTop;
                Width = Math.Max(MinWidth, set.WinWidth);
                Height = Math.Max(MinHeight, set.WinHeight);
                if (set.WinMax) WindowState = WindowState.Maximized;
                return true;
            }
            catch { return false; }
        }

        void RememberPlace()
        {
            if (testing || set == null || set.Frozen) return;
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 200 || b.Height < 200) return;
            set.WinLeft = b.Left; set.WinTop = b.Top; set.WinWidth = b.Width; set.WinHeight = b.Height;
            set.WinMax = WindowState == WindowState.Maximized;
        }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            StopAll(false);                 // a reading that is not complete is never kept
            StopDupes();
            HashBook.Save();                // what was proven so far is kept
            try { searchCts?.Cancel(); } catch { }
            RememberPlace();
            set.Save();
            try { Task.WaitAll(saves.ToArray(), 20000); } catch { }        // a reading being kept is finished first
        }

        // the widths sized for the English words hold the longest words of the language too (measured; never narrower
        // than before, so the English window stays exactly as it was): the three filter buttons one width (F1: nothing
        // moves when a filter's words change), "update" / "stop" one width
        void FitWords()
        {
            try
            {
                double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var bold = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                Func<string, double> width = s => new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold, FontSize, Brushes.White, dip).WidthIncludingTrailingWhitespace;
                var filters = new List<string> { Lang.T("any kind") };
                filters.AddRange(Kinds.Words.Select(Lang.T));
                filters.AddRange(Query.SizeWords.Select(Lang.T));
                filters.AddRange(Query.ChangedWords.Select(Lang.T));
                double f = Math.Ceiling(filters.Max(s => width(s + "  ▾")) + 22);
                foreach (Button b in new[] { KindBtn, SizeBtn, TimeBtn }) b.Width = Math.Max(b.Width, f);
                double u = Math.Ceiling(Math.Max(width(Lang.T("update")), width(Lang.T("stop"))) + 26);
                UpdateBtn.MinWidth = Math.Max(UpdateBtn.MinWidth, u);
            }
            catch { }
        }

        void MeasureChars()
        {
            try
            {
                double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var ft = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), FontSize, Brushes.White, dip);
                if (ft.WidthIncludingTrailingWhitespace > 10) charWidth = ft.WidthIncludingTrailingWhitespace / 10;
            }
            catch { }
        }

        // ------------------------------------------------------------------------------------------------ the place

        // normal start: read the remembered place (or the folder given on the command line)
        public void Begin(string folder)
        {
            if (!string.IsNullOrEmpty(folder))
            {
                try { SetPlace(Reader.NormRoot(folder)); return; } catch { }
            }
            StartPlace();
            FocusBox();
        }

        // a start with what was given on the command line (Explorer's "open with", a shortcut, the hub):
        // a folder = look in it; a file = look in its folder, its name in the box (selected); several = the first, said;
        // something that is not there = said, and nothing is read (a command line never starts "everywhere" by itself)
        internal void BeginWith(IList<string> given)
        {
            // taken exactly as given (round 3): a name may end in a space or a dot, as the right-click helper passes it; only
            // quotes round the whole are taken off
            var args = (given ?? new string[0]).Select(x => x ?? "").Select(x => x.Length >= 2 && x[0] == '"' && x[x.Length - 1] == '"' ? x.Substring(1, x.Length - 2) : x)
                                               .Where(x => x.Length > 0).ToList();
            if (args.Count == 0) { Begin(null); return; }
            var folders = new List<string>();
            string fileName = null, missing = null;
            foreach (string x in args)
            {
                string full;
                try { full = Path.IsPathFullyQualified(x) ? x : Path.GetFullPath(x); } catch { missing = missing ?? x; continue; }      // a full path stays exact
                if (Directory.Exists(Store.Long(full))) folders.Add(full);
                else if (File.Exists(Store.Long(full)))
                {
                    string dir = Path.GetDirectoryName(full);
                    if (string.IsNullOrEmpty(dir)) { missing = missing ?? x; continue; }
                    folders.Add(dir);
                    if (fileName == null && folders.Count == 1) fileName = Path.GetFileName(full);
                }
                else missing = missing ?? x;
            }
            if (folders.Count == 0)
            {
                noPlace = true;                     // the button says there is no place (nothing was read)
                StopAll(false);
                parts = new List<Part>();
                ShowSettings();
                RunSearch();
                FocusBox();
                Say(Lang.F("\"{0}\" is not a file or folder that is there: nothing was read. pick a place above", Fmt.Middle(missing ?? args[0], 60)), true);
                return;
            }
            string first = folders[0];
            try { SetPlace(Reader.NormRoot(first)); }
            catch { Say(Lang.F("\"{0}\" could not be opened: nothing was read", Fmt.Middle(first, 60)), true); FocusBox(); return; }
            if (fileName != null)
            {
                Box.Text = fileName.Contains(' ') ? "\"" + fileName + "\"" : fileName;
                Box.SelectAll();
            }
            FocusBox();
            if (fileName != null) Box.SelectAll();
            int distinct = folders.Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (distinct > 1) Say(Lang.F("{0} folders were given: showing the first", Fmt.N(distinct)), true);
            else if (missing != null) Say(Lang.F("\"{0}\" is not there: left out", Fmt.Middle(missing, 60)), true);
        }

        void ShowSettings()
        {
            if (noPlace)
            {
                PlaceText.Text = Lang.T("no place: pick one");
                PlaceBtn.ToolTip = Lang.T("nothing was read: pick a place here, or drop a folder on the window");
            }
            else
            {
                PlaceText.Text = set.Place == "*" ? Lang.T("everywhere") : Fmt.Middle(set.Place, 34);
                PlaceBtn.ToolTip = set.Place == "*" ? Lang.T("looking in every drive. click to pick another place, or drop a folder on the window")
                                                    : Lang.F("looking in {0}. click to pick another place, or drop a folder on the window", set.Place);
            }
            ShowFilter(KindBtn, set.Kind > 0, Lang.T(set.Kind > 0 && set.Kind < Kinds.Words.Length ? Kinds.Words[set.Kind] : Lang.K("any kind")));
            ShowFilter(SizeBtn, set.Size > 0, Lang.T(Query.SizeWords[Math.Max(0, Math.Min(3, set.Size))]));
            ShowFilter(TimeBtn, set.Changed > 0, Lang.T(Query.ChangedWords[Math.Max(0, Math.Min(4, set.Changed))]));
        }

        static void ShowFilter(Button b, bool on, string words)
        {
            b.Content = words + "  ▾";
            if (on) { b.Foreground = Ink.Accent; b.BorderBrush = Ink.Accent; b.FontWeight = FontWeights.Bold; }
            else { b.ClearValue(ForegroundProperty); b.ClearValue(BorderBrushProperty); b.ClearValue(FontWeightProperty); }
        }

        bool noPlace;          // started with something that is not there: no place until he picks one

        internal void SetPlace(string place)
        {
            if (string.IsNullOrEmpty(place)) return;
            noPlace = false;
            if (!goingBack && !string.IsNullOrEmpty(set.Place) && set.Place != place)
            {
                placesBefore.Push(set.Place);
                if (!goingForward) placesAfter.Clear();          // a new place: the way forward is gone, as in a browser
            }
            set.Place = place;
            if (place != "*")
            {
                set.Recent.RemoveAll(r => string.Equals(r, place, StringComparison.OrdinalIgnoreCase));
                set.Recent.Insert(0, place);
                if (set.Recent.Count > 6) set.Recent.RemoveRange(6, set.Recent.Count - 6);
            }
            set.Save();
            ShowSettings();
            Say("");
            StartPlace();
            FocusBox();
        }

        // ---- the parts of the place: each saved reading is loaded; a drive never read is read now (once); nothing
        //      is ever read again by itself: only "update" renews a reading

        List<string> RootsOf(string place)
        {
            if (place != "*") return new List<string> { place };
            var roots = new List<string>();
            try { roots.AddRange(Drives.Everywhere()); } catch { }
            // drives read before that are not here now (unplugged): their saved reading is kept and shown dimmed
            foreach (Store.SavedInfo info in Store.SavedPlaces())
                if (info.Place.Length == 3 && info.SystemToo == set.SystemToo && !roots.Contains(info.Place, StringComparer.OrdinalIgnoreCase)) roots.Add(info.Place);
            roots.Sort(StringComparer.OrdinalIgnoreCase);
            return roots;
        }

        static Part OpenPart(string place, bool systemToo)
        {
            var p = new Part { Place = place };
            p.Offline = !Directory.Exists(Store.Long(place));
            p.Hdd = Drives.IsHdd(place);
            try { p.Disk = Drives.DiskOf(place); } catch { }
            try { p.Serial = p.Offline ? 0 : Drives.SerialOf(place); } catch { }
            DateTime at;
            string why;
            bool never;
            Store s = Store.Load(Store.FileFor(place), place, p.Serial, systemToo, out at, out why, out never);
            if (s != null) { p.Store = s; p.ReadAt = at.ToLocalTime(); }
            else { p.Note = why; p.NeverRead = never; }
            return p;
        }

        internal async void StartPlace()
        {
            StopAll(false);
            int session = ++placeSession;
            demoCount = -1;
            bool sys = set.SystemToo;
            List<string> roots = RootsOf(set.Place);
            opening = true;
            parts = roots.Select(r => new Part { Place = r }).ToList();
            ticker.Start();
            UpdateWorking();
            RunSearch();
            List<Part> loaded;
            try { loaded = await Task.Run(() => roots.AsParallel().AsOrdered().Select(r => OpenPart(r, sys)).ToList()); }
            catch (Exception ex) { loaded = roots.Select(r => new Part { Place = r, Note = Native.PlainError(ex) }).ToList(); }
            if (session != placeSession) return;            // another place was chosen meanwhile
            parts = loaded;
            opening = false;
            foreach (Part p in parts)
            {
                if (p.Offline || p.ReadAt != DateTime.MinValue) continue;
                p.Waiting = true;                           // never read (or its saved reading was not usable): read it now
                if (p.Note.Length > 0 && !p.NeverRead) Say(Lang.F("{0}: {1}, so it is read again", p.Place, p.Note), true);
            }
            Schedule();
            UpdateWorking();
            RunSearch();
        }

        bool AnyReading { get { return parts.Any(p => p.Reader != null || p.Waiting); } }

        // start what waits: different drives side by side (each with its own workers, SSDs first); two parts of one
        // hard disk one after the other (together they would only make it seek)
        void Schedule()
        {
            batch++;
            var running = parts.Where(p => p.Reader != null).ToList();
            if (running.Count == 0) readStart = DateTime.Now;
            foreach (Part p in parts.Where(x => x.Waiting).OrderBy(x => x.Hdd).ToList())
            {
                if (p.Hdd && p.Disk >= 0 && running.Any(r => r.Hdd && r.Disk == p.Disk)) continue;
                var r = new Reader(new[] { p.Place }, set.SystemToo) { Threads = p.Hdd ? Drives.HddWorkers : Drives.SsdWorkers };
                if (testWindowsDir != null) r.WindowsDir = testWindowsDir;
                p.Reader = r;
                p.Waiting = false;
                p.Batch = batch;
                if (!p.Replace) p.Store = r.Store;          // never read before: results come while it reads
                r.Start();
                running.Add(p);
            }
            ticker.Start();
        }

        // "update": the parts given are read afresh; what was read before stays searchable until the new one is complete
        internal void UpdateParts(IEnumerable<Part> which)
        {
            // a delete and an update never overlap (the delete marks files in the reading it came from)
            if (deleting || provingForDelete) { Say(Lang.T("wait until the delete is done, then update"), true); return; }
            HideConfirm();
            Say("");
            var gone = new List<string>();
            foreach (Part p in which.ToList())
            {
                if (p.Reader != null || p.Waiting) continue;
                if (!Directory.Exists(Store.Long(p.Place))) { p.Offline = true; gone.Add(p.Place); continue; }
                p.Offline = false;
                p.Replace = p.ReadAt != DateTime.MinValue;
                p.Waiting = true;
            }
            if (gone.Count > 0) Say(Lang.N(gone.Count, "{0} is not plugged in: nothing to read there", "{0} are not plugged in: nothing to read there", string.Join(" ", gone)), true);
            Schedule();
            UpdateWorking();
        }

        internal void ScanAgain() { if (!AnyReading) UpdateParts(parts); }

        // stop every reading now: an update keeps the old reading as it was; a first reading is not kept (it is read again next time)
        internal void StopAll(bool say)
        {
            bool any = false;
            foreach (Part p in parts)
            {
                if (p.Reader != null) { try { p.Reader.Cancel(); } catch { } any = true; }
                p.Reader = null;
                p.Waiting = false;
                p.Replace = false;
            }
            if (say && any) Say(Lang.T("stopped: what was read before is kept as it was"));
            if (say) { UpdateWorking(); RunSearch(); }
        }

        void OnUpdateBtn(object sender, RoutedEventArgs e)
        {
            if (rechecking) { try { deleteCts?.Cancel(); } catch { } Say(Lang.T("stopping: nothing more is deleted")); }
            else if (Checking || verifyRunning) StopDupes(true);
            else if (AnyReading) StopAll(true);
            else UpdateParts(parts);
        }

        // the small list beside "update": everything, or one drive (a 40-minute hard disk need not hold up the others)
        internal List<MenuLine> UpdateMenuLines()
        {
            DateTime now = DateTime.Now;
            var items = new List<MenuLine> { new MenuLine { Header = true, Text = Lang.T("update") } };
            items.Add(new MenuLine { Text = Lang.T("everything"), Note = "F5", Enabled = !AnyReading, Do = () => UpdateParts(parts) });
            items.Add(new MenuLine { Line = true });
            foreach (Part p in parts)
            {
                Part part = p;
                string what = p.Offline ? Lang.T("not plugged in") : p.Reader != null ? Lang.T("reading now") : p.Waiting ? Lang.T("waiting") : Words.Age(p.ReadAt, now);
                items.Add(new MenuLine { Text = p.Hdd ? Lang.F("{0}  a slow drive", p.Place) : p.Place, Note = what, Enabled = !p.Offline && p.Reader == null && !p.Waiting, Do = () => UpdateParts(new[] { part }) });
            }
            return items;
        }

        void OnUpdateMore(object sender, RoutedEventArgs e)
        {
            ShowMenu(UpdateMore, UpdateMenuLines(), 330);
            MenuPop.Placement = PlacementMode.Top;          // the button is at the bottom: the list opens upwards, whole
            MenuPop.VerticalOffset = -3;
        }

        void ToggleSystem()
        {
            set.SystemToo = !set.SystemToo;
            set.Save();
            if (!noPlace) StartPlace();               // the readings kept with the other choice are not used: read again
        }

        long Things()
        {
            long n = 0;
            foreach (Part p in parts) n += Math.Max(0, p.Store.Count - 1 - p.Store.Deleted);      // the place itself and deleted files do not count
            return n;
        }

        void Tick()
        {
            bool finished = false;
            foreach (Part p in parts.ToList())
            {
                Reader r = p.Reader;
                if (r == null || !r.Done) continue;
                p.Reader = null;
                finished = true;
                p.Denied = r.Denied;
                if (r.Complete)
                {
                    p.Store = r.Store;          // swapped in only now: the old reading was searched until here
                    p.ReadAt = r.FinishedAt;
                    p.Fresh = true;
                    p.Offline = false;
                    p.Note = "";
                    Keep(p, r);
                }
                else
                {
                    if (r.Error.Length > 0) Say(r.Error, true);
                    if (!Directory.Exists(Store.Long(p.Place))) p.Offline = true;
                }
                p.Replace = false;
            }
            if (finished)
            {
                Schedule();
                RunSearch();
            }
            else if (parts.Any(p => p.Reader != null))
            {
                // results appear while it is still reading
                // (not while rows are selected: the list must not jump under the user's hand; it refreshes once at the end)
                if (!dupMode && lastQuery != null && !lastQuery.Nothing && !searchPending && List.SelectedItems.Count == 0 && Things() != lastSearchCount && (DateTime.Now - lastSearchAt).TotalMilliseconds > 700)
                    RunSearch();
            }
            // duplicates: a group is shown the moment it is proven
            DupChecker c = checker;
            if (dupMode && c != null && (Volatile.Read(ref c.Version) != dupShown || c.Done && dupDoneShown != c))
            {
                dupShown = Volatile.Read(ref c.Version);
                if (c.Done) dupDoneShown = c;
                ShowDupes(c.Groups(), c.Done, c.Stopped);
            }
            if (!AnyReading && !opening && !finished && !Checking && !provingForDelete && !rechecking && !verifyRunning && (c == null || dupDoneShown == c || !dupMode)) ticker.Stop();
            UpdateWorking();
        }

        // a complete reading is kept in the data folder (in the background; the window stays free)
        void Keep(Part p, Reader r)
        {
            Store st = r.Store;
            string place = p.Place;
            uint serial = p.Serial != 0 ? p.Serial : SafeSerial(place);
            p.Serial = serial;
            bool sys = r.SystemToo;
            DateTime at = r.FinishedAt.ToUniversalTime();
            SaveInTurn(p, st, at, serial, sys, Lang.T("it will be read again next time"));
        }

        // One save at a time per drive (two deletes in a row, or a delete and an update, would write the same .part file
        // at once and one of them would fail): each save waits for the one before. A failed save is said in the bottom line.
        void SaveInTurn(Part p, Store st, DateTime atUtc, uint serial, bool sys, string ifFailed)
        {
            string place = p.Place;
            p.Saving = true;
            Task<string> t = p.SaveChain.ContinueWith(_ =>
            {
                try { st.Save(Store.FileFor(place), place, atUtc, serial, sys); return ""; }
                catch (Exception ex) { return ex.Message; }
            }, TaskScheduler.Default);
            p.SaveChain = t;
            saves.Add(t);
            t.ContinueWith(x =>
            {
                if (p.SaveChain == t) p.Saving = false;
                if (x.Result.Length > 0) Say(Lang.F("could not keep the reading of {0} ({1}): {2}", place, x.Result, ifFailed), true);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static uint SafeSerial(string place) { try { return Drives.SerialOf(place); } catch { return 0; } }

        bool Working { get { return demoReading || opening || parts.Any(p => p.Reader != null) || Checking || provingForDelete || rechecking || verifyRunning || demoChecking != null; } }

        void UpdateWorking()
        {
            bool working = Working;
            // its slot stays: the list never jumps. In the duplicates view the band always speaks (its first line says
            // once what "not proven yet" means); the moving line shows only while something runs
            WorkLine.Visibility = working || dupMode ? Visibility.Visible : Visibility.Hidden;
            Sweep.Visibility = working ? Visibility.Visible : Visibility.Hidden;
            if (working && !sweeping && !testing)
            {
                sweeping = true;
                SweepMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-180, Math.Max(800, ActualWidth), TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            else if (!working && sweeping)
            {
                sweeping = false;
                SweepMove.BeginAnimation(TranslateTransform.XProperty, null);
            }
            bool reading = demoReading || parts.Any(p => p.Reader != null);
            bool checking = Checking || provingForDelete || rechecking || verifyRunning || demoChecking != null;
            if (!demoReading)
                WorkText.Text = opening ? Lang.T("opening what was read before…") : reading ? Words.Work(parts, Things(), DateTime.Now - readStart)
                    : rechecking ? RecheckWords() : checking ? DupWork(demoChecking ?? checker, DateTime.Now) : dupMode ? DupIdleWords() : "";
            DupChecker wc = demoChecking ?? checker;
            string note = !reading && !opening && (checking || dupMode) ? DupWords.Explain(wc) : "";
            WorkNote.Text = note;
            // a long job: the tip about the size filter is in the tooltip (amber is for warnings only, round 3)
            WorkNote.ToolTip = note.Length > 0 ? DupWords.ExplainLong(wc) + (dupMode && DupWords.LongJob(wc, set.Size) ? "\n\n" + Lang.F("tip: {0}", Lang.T(DupWords.LongJobHint)) : "") : null;
            ShowProgress(working, reading, checking);
            bool problem = !working && parts.Count > 0 && parts.All(p => p.Offline && p.Store.Count == 0);
            StateTag.Text = opening ? Lang.T("[ opening ]") : reading ? Lang.T("[ reading ]") : checking ? Lang.T("[ checking ]") : problem ? Lang.T("[ problem ]") : Lang.T("[ ready ]");
            StateTag.Foreground = working ? Ink.Accent : problem ? Ink.Red : Ink.Dim;
            UpdateBtn.Content = reading || checking || parts.Any(p => p.Waiting) ? Lang.T("stop") : Lang.T("update");
            UpdateBtn.ToolTip = checking ? Lang.T("stop checking now (what is proven so far stays)") : reading ? Lang.T("stop reading now (what was read before is kept as it was)")
                : Lang.T("update: read the place again (F5). what was read before stays searchable until the new reading is complete");
            UpdateMore.Visibility = parts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            UpdateStatus();
        }

        void UpdateStatus()
        {
            var bits = new List<string>();
            if (!dupMode && lastQuery != null && !lastQuery.Nothing && lastResult != null)
            {
                if (lastResult.Total == 0) bits.Add(Lang.T("nothing found"));
                else if (lastResult.Ids.Length < lastResult.Total) bits.Add(Lang.F("{0} shown of {1}: type more", Fmt.N(lastResult.Ids.Length), Fmt.N(lastResult.Total)));
                else bits.Add(Fmt.Pl(lastResult.Total, Lang.T("{0} found", "one"), Lang.T("{0} found"), Fmt.N(lastResult.Total)));
            }
            long things = demoCount >= 0 ? demoCount : Things();
            bits.Add(set.Place == "*" ? Fmt.Pl(things, Lang.T("{0} things everywhere", "one"), Lang.T("{0} things everywhere"), Fmt.N(things))
                                      : Fmt.Pl(things, Lang.T("{0} things in {1}", "one"), Lang.T("{0} things in {1}"), Fmt.N(things), set.Place));
            if (parts.Any(p => p.Reader != null && !p.Replace)) bits.Add(Lang.T("still reading"));
            // in the duplicates view the bottom line is about the check (round 3: it was cut); how old the readings are
            // is said in the search view and in the update list
            string age = dupMode ? "" : Words.Status(parts, DateTime.Now);
            if (age.Length > 0) bits.Add(age);
            long denied = parts.Sum(p => p.Denied);
            if (denied > 0) bits.Add(Lang.N(denied, "{0} folder Windows keeps closed", "{0} folders Windows keeps closed", Fmt.N(denied)));
            DupChecker c = demoChecking ?? checker;
            if (dupMode && c != null)
            {
                if (c.NotSame > 0) bits.Add(Fmt.Pl(c.NotSame, Lang.T("{0} looked alike but were not", "one"), Lang.T("{0} looked alike but were not"), Fmt.N(c.NotSame)));
                if (c.Unchecked > 0) bits.Add(Fmt.Pl(c.Unchecked, Lang.T("{0} could not be checked (changed or in use)", "one"), Lang.T("{0} could not be checked (changed or in use)"), Fmt.N(c.Unchecked)));
                if (c.Done && c.Stopped && c.Listed && c.SetsLeft > 0) bits.Add(Lang.N(c.SetsLeft, "stopped: {0} set not checked", "stopped: {0} sets not checked", Fmt.N(c.SetsLeft)));
            }
            StatusText.Text = string.Join("  ·  ", bits);
            StatusLine.ToolTip = StatusText.Text;
        }

        void Say(string text, bool warn = false)
        {
            SayText.Text = string.IsNullOrEmpty(text) ? "" : "  ·  " + text;
            SayText.Foreground = warn ? Ink.Red : Ink.Amber;
        }

        // ------------------------------------------------------------------------------------------------ searching

        void OnBoxChanged(object sender, TextChangedEventArgs e)
        {
            ClearBtn.Visibility = Box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!recalling) recallAt = -1;
            Say("");
            searchPending = true;
            debounce.Stop();
            debounce.Start();
        }

        void OnClearBox(object sender, RoutedEventArgs e) { Box.Text = ""; FocusBox(); }

        static SortBy SortOf(string s)
        {
            switch (s)
            {
                case "name": return SortBy.Name;
                case "folder": return SortBy.Folder;
                case "size": return SortBy.Size;
                case "changed": return SortBy.Changed;
                default: return SortBy.Best;
            }
        }

        internal async void RunSearch()
        {
            debounce.Stop();
            if (dupMode) { RunDupes(); return; }
            try { searchCts?.Cancel(); } catch { }
            var cts = new CancellationTokenSource();
            searchCts = cts;
            Query q = Query.Parse(Box.Text, set.Kind, set.Size, set.Changed);
            string text = Box.Text;
            lastSearchAt = DateTime.Now;
            Store[] st = parts.Select(p => p.Store).ToArray();
            string[] offline = parts.Select(p => p.Offline ? p.Place : null).ToArray();
            lastSearchCount = Things();
            if (q.Nothing)
            {
                searchPending = false;
                lastQuery = q;
                lastResult = null;
                Apply(new List<Row>(), q, null);
                return;
            }
            searchPending = true;
            SortBy by = SortOf(set.Sort);
            bool down = set.SortDown;
            DateTime now = DateTime.Now;
            Tuple<Result, List<Row>> got = null;
            try
            {
                got = await Task.Run(() =>
                {
                    Result r = Search.Run(st, q, by, down, cts.Token);
                    if (r.Cancelled) return null;
                    // filters on and little found: how many would the same words find without them?
                    if (q.HasFilter && q.HasText && r.Total < 5) r.WithoutFilters = Search.Run(st, Query.Parse(text), by, down, cts.Token, 1).Total;
                    return Tuple.Create(r, MakeRows(st, offline, r, q, now));
                });
            }
            catch (Exception ex) { if (cts == searchCts) Say(Lang.F("the search stopped: {0}. type again", Native.PlainError(ex)), true); }
            if (cts != searchCts) return;               // a newer search is on its way
            searchPending = false;
            if (got == null) return;
            lastQuery = q;
            lastResult = got.Item1;
            Apply(got.Item2, q, got.Item1);
        }

        static List<Row> MakeRows(Store[] stores, string[] offline, Result r, Query q, DateTime now)
        {
            var list = new List<Row>(r.Ids.Length);
            var folders = new Dictionary<long, string>();
            for (int i = 0; i < r.Ids.Length; i++)
            {
                int id = r.Ids[i], part = r.Parts.Length > i ? r.Parts[i] : 0;
                Store st = stores[part];
                int p = st.Parent(id);
                string folder;
                long key = ((long)part << 32) | (uint)p;
                if (p < 0) folder = "";
                else if (!folders.TryGetValue(key, out folder)) folders[key] = folder = st.FullPath(p);
                string name = st.Name(id).ToString();
                byte f = st.Flags(id);
                var row = new Row
                {
                    Id = id, From = st, Name = name, Folder = folder, Path = Store.Join(folder, name), Size = st.Size(id),
                    IsFolder = (f & Store.FFolder) != 0, IsLink = (f & Store.FLink) != 0, Kind = (Kind)(f >> 4),
                    Changed = Store.FromSecs(st.Time(id)).ToLocalTime()
                };
                row.Gone = (f & Store.FGone) != 0;
                row.OfflinePlace = offline != null && part < offline.Length ? offline[part] : null;
                // a file marked as a link is most often a file that is only in the cloud (OneDrive): said as such
                bool cloud = row.IsLink && !row.IsFolder && Native.InCloud(row.Path);
                row.SizeText = cloud ? Lang.T("in the cloud") : row.IsLink ? Lang.T("link") : row.IsFolder ? "" : Fmt.Size(row.Size);
                row.SizeBrush = row.IsLink ? Ink.Faint : Ink.Text;          // amber is for warnings only (round 3)
                row.ChangedText = Fmt.When(row.Changed, now);
                row.Pieces = MakePieces(name, q, row.IsFolder, row.IsLink);
                list.Add(row);
            }
            return list;
        }

        static List<Piece> MakePieces(string name, Query q, bool folder, bool link)
        {
            var pieces = new List<Piece>();
            int at = 0;
            foreach (var m in Search.Marks(name, q))
            {
                if (m.Key > at) pieces.Add(new Piece { Text = name.Substring(at, m.Key - at), Brush = Ink.Text });
                pieces.Add(new Piece { Text = name.Substring(m.Key, m.Value), Brush = Ink.Accent, Bold = true });
                at = m.Key + m.Value;
            }
            if (at < name.Length) pieces.Add(new Piece { Text = name.Substring(at), Brush = Ink.Text });
            if (folder) pieces.Add(new Piece { Text = "\\", Brush = Ink.Dim });
            if (link) pieces.Add(new Piece { Text = Lang.T("  (link, not entered)"), Brush = Ink.Faint });
            return pieces;
        }

        void Apply(List<Row> newRows, Query q, Result r)
        {
            var keep = new HashSet<string>(List.SelectedItems.Cast<Row>().Select(x => x.Path), StringComparer.Ordinal);
            rows = newRows;
            int chars = FolderChars();
            foreach (Row row in rows) row.ShowFolder(chars);
            List.ItemsSource = rows;
            if (keep.Count > 0) foreach (Row row in rows) if (keep.Contains(row.Path)) List.SelectedItems.Add(row);

            if (q.Nothing)
            {
                List.Visibility = Visibility.Collapsed;
                HeadRow.Visibility = Visibility.Collapsed;
                EmptyHint.Visibility = Visibility.Visible;
                EmptyTitle.Text = Lang.T("type a part of a name");
                EmptyLine2.Text = Lang.T("drop a folder here to look only inside it");
                EmptyTips.Visibility = Visibility.Visible;
            }
            else if (rows.Count == 0)
            {
                List.Visibility = Visibility.Collapsed;
                HeadRow.Visibility = Visibility.Collapsed;
                EmptyHint.Visibility = Visibility.Visible;
                EmptyTitle.Text = Working ? Lang.T("nothing found yet") : Lang.T("nothing found");
                bool here = set.Place != "*";
                // whole sentences (the place is "everywhere" or a folder; filters on or off)
                EmptyLine2.Text = Working ? (here ? Lang.F("still reading {0}: more may come", set.Place) : Lang.T("still reading everywhere: more may come"))
                    : here ? (q.HasFilter ? Lang.F("looked in {0}  ·  try fewer words, or turn the filters off, or look everywhere", set.Place)
                                          : Lang.F("looked in {0}  ·  try fewer words, or look everywhere", set.Place))
                           : (q.HasFilter ? Lang.T("looked in everywhere  ·  try fewer words, or turn the filters off")
                                          : Lang.T("looked in everywhere  ·  try fewer words"));
                EmptyTips.Visibility = Visibility.Collapsed;
            }
            else
            {
                List.Visibility = Visibility.Visible;
                HeadRow.Visibility = Visibility.Visible;
                EmptyHint.Visibility = Visibility.Collapsed;
            }
            ShowHeads(r);
            ShowClearFilters(r, q);
            applied++;
            UpdateStatus();
        }

        // the column head row: over search results name / folder / size / changed; over groups of duplicates
        // name / copies / size / could be freed, placed over the numbers of the header lines (right-aligned)
        void HeadsFor(bool dup)
        {
            HeadName.Content = Lang.T("name");
            // the duplicates view: the folder column holds the folder and date of each copy (left) and, on a group's line,
            // how many copies (right): both headings stand over it (round 3)
            if (dup)
            {
                var two = new DockPanel { LastChildFill = true };
                var right = new TextBlock { Text = Lang.T("copies") };
                DockPanel.SetDock(right, Dock.Right);
                two.Children.Add(right);
                two.Children.Add(new TextBlock { Text = Lang.T("folder  ·  changed") });
                HeadFolder.Content = two;
            }
            else HeadFolder.Content = Lang.T("folder");
            HeadFolder.HorizontalContentAlignment = dup ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            HeadSize.Content = Lang.T("size");
            HeadTime.Content = dup ? Lang.T("could be freed") : Lang.T("changed");
            HeadTime.HorizontalContentAlignment = dup ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            HeadTime.Margin = dup ? new Thickness(0, 0, 36, 0) : new Thickness(0);
            HeadFolder.ToolTip = dup ? Lang.T("where each copy is and when it was changed; on a group's line, how many really different copies (a second name for the same file does not count)") : Lang.T("sort by folder");
            HeadTime.ToolTip = dup ? Lang.T("what deleting all copies but one would free") : Lang.T("sort by when it was changed, newest first");
            if (dup) foreach (Button b in new[] { HeadName, HeadFolder, HeadSize, HeadTime }) b.Foreground = Ink.Dim;
        }

        void ShowHeads(Result r)
        {
            HeadsFor(false);
            SortBy by = r != null ? r.By : SortOf(set.Sort);
            bool down = r != null ? r.Down : set.SortDown;
            Action<Button, string, SortBy> head = (b, word, mine) =>
            {
                bool on = by == mine;
                b.Content = on ? word + (down ? "  ▼" : "  ▲") : word;
                b.Foreground = on ? Ink.Accent : Ink.Dim;
            };
            head(HeadName, Lang.T("name"), SortBy.Name);
            head(HeadFolder, Lang.T("folder"), SortBy.Folder);
            head(HeadSize, Lang.T("size"), SortBy.Size);
            head(HeadTime, Lang.T("changed"), SortBy.Changed);
            string how;
            switch (by)
            {
                case SortBy.Name: how = down ? Lang.T("by name, z to a") : Lang.T("by name, a to z"); break;
                case SortBy.Folder: how = down ? Lang.T("by folder, z to a") : Lang.T("by folder"); break;
                case SortBy.Size: how = down ? Lang.T("biggest first") : Lang.T("smallest first"); break;
                case SortBy.Changed: how = down ? Lang.T("newest first") : Lang.T("oldest first"); break;
                default: how = Lang.T("best matches first"); break;
            }
            ListLegend.Text = r == null ? Lang.T("results") : Lang.F("results  ·  {0}", how);
        }

        int FolderChars()
        {
            double w = FolderCol.ActualWidth;
            if (w <= 1)
            {
                double all = (Root.ActualWidth > 0 ? Root.ActualWidth : Width) - 32 - 10 - 250;
                w = Math.Max(100, all * 4 / 9);
            }
            return Math.Max(8, (int)((w - 14) / charWidth));
        }

        void OnHeadSized(object sender, SizeChangedEventArgs e)
        {
            int chars = FolderChars();
            foreach (Row row in rows) row.ShowFolder(chars);
        }

        // a header click: sort by it; again: the other way round; a third time: best matches first again
        void OnHead(object sender, RoutedEventArgs e)
        {
            if (dupMode) { Say(Lang.T("duplicates are shown biggest waste first")); return; }
            string col = (string)((Button)sender).Tag;
            bool natural = col == "size" || col == "changed";       // biggest / newest first is what people want first
            if (set.Sort != col) { set.Sort = col; set.SortDown = natural; }
            else if (set.SortDown == natural) set.SortDown = !natural;
            else { set.Sort = ""; set.SortDown = false; }
            set.Save();
            RunSearch();
        }

        // ------------------------------------------------------------------------------------------------ the filters and the menus

        void OnKindBtn(object sender, RoutedEventArgs e)
        {
            var items = new List<MenuLine>();
            for (int i = 0; i < Kinds.Words.Length; i++)
            {
                int k = i;
                items.Add(new MenuLine { Text = Lang.T(Kinds.Words[i]), On = set.Kind == i, Do = () => SetFilter(k, -1, -1) });
            }
            ShowMenu(KindBtn, items, 170);
        }

        void OnSizeBtn(object sender, RoutedEventArgs e)
        {
            var items = new List<MenuLine>();
            for (int i = 0; i < Query.SizeWords.Length; i++)
            {
                int k = i;
                items.Add(new MenuLine { Text = Lang.T(Query.SizeWords[i]), On = set.Size == i, Do = () => SetFilter(-1, k, -1) });
            }
            ShowMenu(SizeBtn, items, 170);
        }

        void OnTimeBtn(object sender, RoutedEventArgs e)
        {
            var items = new List<MenuLine>();
            for (int i = 0; i < Query.ChangedWords.Length; i++)
            {
                int k = i;
                items.Add(new MenuLine { Text = Lang.T(Query.ChangedWords[i]), On = set.Changed == i, Do = () => SetFilter(-1, -1, k) });
            }
            ShowMenu(TimeBtn, items, 170);
        }

        void SetFilter(int kind, int size, int changed)
        {
            if (kind >= 0) set.Kind = kind;
            if (size >= 0) set.Size = size;
            if (changed >= 0) set.Changed = changed;
            set.Save();
            ShowSettings();
            RunSearch();
        }

        List<MenuLine> RealDrives()
        {
            var list = new List<MenuLine>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                        string root = d.RootDirectory.FullName;
                        string label = d.VolumeLabel;
                        list.Add(new MenuLine
                        {
                            Text = root + (string.IsNullOrEmpty(label) ? "" : "  " + label), Note = Lang.F("{0} free", Fmt.Size(d.AvailableFreeSpace)),
                            On = string.Equals(set.Place, root, StringComparison.OrdinalIgnoreCase), Do = () => SetPlace(root)
                        });
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        List<MenuLine> PlaceMenu()
        {
            var items = new List<MenuLine> { new MenuLine { Header = true, Text = Lang.T("look in") } };
            items.AddRange(drivesForMenu());
            items.Add(new MenuLine { Text = Lang.T("a folder…"), Do = PickFolder });
            var recent = set.Recent.Where(r => r.Length > 3 && (set.Frozen || Directory.Exists(Store.Long(r)))).Take(5).ToList();
            if (recent.Count > 0)
            {
                items.Add(new MenuLine { Line = true });
                items.Add(new MenuLine { Header = true, Text = Lang.T("last places") });
                foreach (string r in recent)
                {
                    string place = r;
                    items.Add(new MenuLine { Text = Fmt.Middle(r, 52), On = string.Equals(set.Place, r, StringComparison.OrdinalIgnoreCase), Do = () => SetPlace(place) });
                }
            }
            items.Add(new MenuLine { Line = true });
            items.Add(new MenuLine { Text = Lang.T("everywhere"), Note = Lang.T("every drive"), On = set.Place == "*", Do = () => SetPlace("*") });
            items.Add(new MenuLine { Line = true });
            items.Add(new MenuLine { Text = Lang.T("system things too"), Note = set.SystemToo ? Lang.T("on") : Lang.T("off  (bin, Windows)"), On = set.SystemToo, Do = ToggleSystem });
            return items;
        }

        void OnPlaceBtn(object sender, RoutedEventArgs e) { ShowMenu(PlaceBtn, PlaceMenu(), 300); }

        void PickFolder()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("the folder to look in") };
                if (set.Place != "*" && Directory.Exists(set.Place)) dlg.InitialDirectory = set.Place;
                if (dlg.ShowDialog(this) == true) SetPlace(Reader.NormRoot(dlg.FolderName));
            }
            catch (Exception ex) { Say(Lang.F("could not open the folder picker: {0}. drop a folder on the window instead", Native.PlainError(ex)), true); }
        }

        Border BuildMenu(List<MenuLine> items, double minWidth)
        {
            var stack = new StackPanel();
            Button first = null;
            foreach (MenuLine it in items)
            {
                if (it.Line) { stack.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(8, 5, 8, 5) }); continue; }
                if (it.Header) { stack.Children.Add(new TextBlock { Text = it.Text, Foreground = Ink.Dim, Margin = new Thickness(12, 2, 12, 5) }); continue; }
                var dock = new DockPanel { LastChildFill = true };
                var mark = new TextBlock { Text = it.On ? "> " : "  ", Foreground = Ink.Accent, FontWeight = FontWeights.Bold };
                DockPanel.SetDock(mark, Dock.Left);
                dock.Children.Add(mark);
                if (!string.IsNullOrEmpty(it.Note))
                {
                    var note = new TextBlock { Text = it.Note, Foreground = Ink.Dim, Margin = new Thickness(28, 0, 2, 0) };
                    DockPanel.SetDock(note, Dock.Right);
                    dock.Children.Add(note);
                }
                var text = new TextBlock { Text = it.Text, TextTrimming = TextTrimming.CharacterEllipsis };
                if (it.On) { text.Foreground = Ink.Accent; text.FontWeight = FontWeights.Bold; }
                dock.Children.Add(text);
                var b = new Button { Style = (Style)FindResource("MenuBtn"), Content = dock, IsEnabled = it.Enabled, Tag = it };
                MenuLine line = it;
                b.Click += (s, e) => { MenuPop.IsOpen = false; line.Do?.Invoke(); };
                stack.Children.Add(b);
                if (first == null && it.Enabled) first = b;
            }
            var frame = new Border
            {
                Background = Ink.Panel, BorderBrush = (Brush)FindResource("LineHi"), BorderThickness = new Thickness(1), Padding = new Thickness(3, 7, 3, 7),
                MinWidth = minWidth, MaxWidth = 640, Child = stack, Tag = first
            };
            frame.PreviewKeyDown += OnMenuKey;
            return frame;
        }

        void ShowMenu(FrameworkElement target, List<MenuLine> items, double minWidth, bool atMouse = false)
        {
            lastMenu = items;
            Border frame = BuildMenu(items, Math.Max(minWidth, atMouse ? 0 : target.ActualWidth));
            if (testing) return;            // an off-screen window never opens a popup: Windows would pull it onto a screen
            MenuHost.Content = frame;
            MenuPop.PlacementTarget = target;
            MenuPop.Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom;
            MenuPop.HorizontalOffset = 0;
            MenuPop.VerticalOffset = atMouse ? 0 : 3;
            MenuPop.IsOpen = true;
            var first = frame.Tag as Button;
            if (first != null) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => first.Focus()));
        }

        void OnMenuKey(object sender, KeyEventArgs e)
        {
            var at = Keyboard.FocusedElement as UIElement;
            if (e.Key == Key.Escape) { MenuPop.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.Down && at != null) { at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); e.Handled = true; }
            else if (e.Key == Key.Up && at != null) { at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)); e.Handled = true; }
        }

        void OnMenuClosed(object sender, EventArgs e)
        {
            if (!List.IsKeyboardFocusWithin) FocusBox();
        }

        // the test picks a line of the last menu, exactly as a click does
        internal bool Pick(string text)
        {
            MenuLine it = lastMenu.FirstOrDefault(m => !m.Header && !m.Line && m.Text == text);
            if (it == null || !it.Enabled) return false;
            MenuPop.IsOpen = false;
            it.Do?.Invoke();
            return true;
        }

        // ------------------------------------------------------------------------------------------------ the keyboard

        void FocusBox()
        {
            Box.Focus();
            Box.CaretIndex = Box.Text.Length;
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (MenuPop.IsOpen) return;                     // the menu has its own keys
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HandleKey(key, Keyboard.Modifiers, Box.IsKeyboardFocusWithin)) e.Handled = true;
        }

        // every key the window reacts to comes through here (the window test calls it the same way)
        internal bool HandleKey(Key key, ModifierKeys mods, bool inBox)
        {
            bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
            if (key == Key.Left && (mods & ModifierKeys.Alt) != 0) { GoBack(); return true; }        // alt+left: the place before
            if (key == Key.Right && (mods & ModifierKeys.Alt) != 0) { GoForward(); return true; }    // alt+right: forward again
            switch (key)
            {
                case Key.Delete:
                    if (!dupMode || inBox) return false;                // plain search results: nothing is deleted
                    AskDelete(shift);                                   // shift + del = for good, as in Explorer
                    return true;
                case Key.Escape:
                    if (ConfirmBar.Visibility == Visibility.Visible) { HideConfirm(); Say(Lang.T("nothing deleted")); return true; }
                    RememberSearch();
                    if (Box.Text.Length > 0) Box.Text = "";
                    FocusBox();
                    return true;
                case Key.F5:
                    ScanAgain();
                    return true;
                case Key.F3:
                    FocusBox(); Box.SelectAll();
                    return true;
                case Key.F:
                case Key.L:
                    if (!ctrl) return false;
                    FocusBox(); Box.SelectAll();
                    return true;
                case Key.Enter:
                    if (searchPending && inBox) RunSearchNow();
                    RememberSearch();
                    // ctrl+enter on a group's line: verify it; on a copy it is "show in its folder", as everywhere (round 3: never two things)
                    if (!inBox && ctrl && dupMode && SelectedRows().Count == 0 && SelectedLikely().Count > 0) { StartVerify(SelectedLikely()); return true; }
                    if (!inBox && List.SelectedItem is Row eh && eh.IsHead) { SetOpen(eh.Group, !eh.Open); return true; }      // a group: Enter opens (again: closes)
                    if (SelectedRows().Count == 0 && rows.Count > 0)
                    {
                        Row firstHead = rows[0].IsHead ? rows[0] : null;
                        if (firstHead != null && !rows.Any(r => !r.IsHead)) { SetOpen(firstHead.Group, true); return true; }   // only closed groups: open the first
                        List.SelectedItem = rows.FirstOrDefault(r => !r.IsHead);
                    }
                    if (ctrl) ShowSelected(); else OpenSelected();
                    return true;
                case Key.Right:
                    if (inBox || !(List.SelectedItem is Row rh) || !rh.IsHead) return false;
                    SetOpen(rh.Group, true);
                    return true;
                case Key.Left:
                    if (inBox || !(List.SelectedItem is Row lh)) return false;
                    if (lh.IsHead) { SetOpen(lh.Group, false); return true; }
                    if (lh.Group == null) return false;
                    Row its = rows.FirstOrDefault(r => r.IsHead && r.Group == lh.Group);     // a copy: up to its header line
                    if (its == null) return false;
                    List.SelectedItems.Clear();
                    List.SelectedItem = its;
                    List.ScrollIntoView(its);
                    FocusRow(its);
                    return true;
                case Key.Down:
                    if (!inBox || rows.Count == 0) return false;
                    IntoList();
                    return true;
                case Key.Up:
                    if (inBox) return (Box.Text.Length == 0 || recallAt >= 0) && RecallSearch();           // the last searches
                    if (List.SelectedIndex > 0) return false;
                    FocusBox();
                    return true;
                case Key.C:
                    if (!ctrl || inBox && Box.SelectionLength > 0 || List.SelectedItems.Count == 0) return false;
                    CopySelected();
                    return true;
                case Key.Apps:
                    if (List.SelectedItem is Row ah && ah.IsHead) { ShowMenu((FrameworkElement)List.ItemContainerGenerator.ContainerFromItem(ah) ?? List, HeadMenuLines(ah), 260); return true; }
                    RowMenu(false);
                    return true;
                case Key.F10:
                    if (!shift) return false;
                    RowMenu(false);
                    return true;
            }
            return false;
        }

        // Enter right after typing: the last letters must count
        void RunSearchNow()
        {
            if (!debounce.IsEnabled) return;
            debounce.Stop();
            RunSearch();
        }

        void IntoList()
        {
            if (List.SelectedItems.Count == 0) List.SelectedItem = rows.FirstOrDefault();       // a header line or a thing
            if (List.SelectedIndex < 0) return;
            List.ScrollIntoView(List.SelectedItem);
            List.UpdateLayout();
            (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListBoxItem)?.Focus();
        }

        void OnTyped(object sender, TextCompositionEventArgs e)
        {
            if (MenuPop.IsOpen || Box.IsKeyboardFocusWithin) return;
            if (HandleTyped(e.Text)) e.Handled = true;
        }

        // typing anywhere goes back to the box
        internal bool HandleTyped(string text)
        {
            if (string.IsNullOrEmpty(text) || char.IsControl(text[0])) return false;
            Box.Focus();
            Box.Text += text;
            Box.CaretIndex = Box.Text.Length;
            return true;
        }

        // ------------------------------------------------------------------------------------------------ what can be done with a row

        internal List<Row> SelectedRows()
        {
            var sel = new HashSet<Row>(List.SelectedItems.OfType<Row>().Where(r => !r.IsHead));
            return rows.Where(sel.Contains).ToList();
        }

        bool StillThere(Row r)
        {
            if (Store.Exists(r.Path)) return true;
            if (r.OfflinePlace != null && !Directory.Exists(Store.Long(r.OfflinePlace))) return false;     // its drive is unplugged: not "gone"
            r.Gone = true;
            if (r.From != null) r.From.MarkGone(r.Id);
            return false;
        }

        // the selected rows that are still on the disk; the others are dimmed and the status line says so
        List<Row> Present(List<Row> sel)
        {
            var ok = sel.Where(StillThere).ToList();
            var unplugged = sel.Where(r => !ok.Contains(r) && !r.Gone && r.OfflinePlace != null).Select(r => r.OfflinePlace).Distinct().ToList();
            int gone = sel.Count(r => r.Gone && !ok.Contains(r));
            if (unplugged.Count > 0)
                Say(unplugged.All(u => u.Length == 3) ? Lang.N(unplugged.Count, "{0} is not plugged in: plug it in to open what is on it", "{0} are not plugged in: plug it in to open what is on it", string.Join(" ", unplugged))
                    : Lang.F("{0} is not there any more", string.Join(" ", unplugged)), true);
            else if (gone > 0)
                Say(sel.Count == 1 ? Lang.F("\"{0}\" is not there any more: it was moved or deleted (\"update\" reads the place again)", sel[0].Name)
                    : Fmt.Pl(gone, Lang.T("{0} of them are not there any more: moved or deleted (\"update\" reads the place again)", "one"),
                             Lang.T("{0} of them are not there any more: moved or deleted (\"update\" reads the place again)"), Fmt.N(gone)), true);
            return ok;
        }

        internal void OpenSelected()
        {
            var sel = SelectedRows();
            if (sel.Count == 0) return;
            if (sel.Count > 12) { Say(Lang.T("that is a lot to open at once: select 12 or fewer"), true); return; }
            var ok = Present(sel);
            int opened = 0;
            foreach (Row r in ok)
            {
                try { Hooks.Open(r.Path); opened++; }
                catch (Exception ex) { Say(Lang.F("could not open \"{0}\": {1}. try again, or show it in its folder (ctrl+enter)", r.Name, Native.PlainError(ex)), true); }
            }
            if (opened > 0 && ok.Count == sel.Count) Say(opened == 1 ? Lang.F("opened {0}", ok[0].Name) : Lang.F("opened {0} things", opened));
        }

        internal void ShowSelected()
        {
            var ok = Present(SelectedRows());
            if (ok.Count == 0) return;
            try { Hooks.ShowInFolder(ok.Select(r => r.Path).ToList()); }
            catch (Exception ex) { Say(Lang.F("could not open Explorer: {0}. try again", Native.PlainError(ex)), true); }
        }

        internal void CopySelected()
        {
            var sel = SelectedRows();
            if (sel.Count == 0) return;
            try
            {
                Hooks.SetClipboard(string.Join("\r\n", sel.Select(r => r.Path)));
                Say(Lang.N(sel.Count, "path copied", "{0} paths copied", Fmt.N(sel.Count)));
            }
            catch { Say(Lang.T("the clipboard is busy: try again"), true); }
        }

        void SendTo(string tool)
        {
            var ok = Present(SelectedRows());
            if (ok.Count == 0) return;
            try
            {
                HubLink.Send(tool, ok.Select(r => r.Path));
                Say(ok.Count == 1 ? Lang.F("{0} handed to {1}", ok[0].Name, tool) : Lang.F("{0} things handed to {1}", Fmt.N(ok.Count), tool));
            }
            catch (Exception ex) { Say(Lang.F("could not start {0}: {1}. try again", tool, Native.PlainError(ex)), true); }
        }

        internal List<MenuLine> RowMenuLines()
        {
            var sel = SelectedRows();
            var items = new List<MenuLine>();
            if (sel.Count == 0) return items;
            items.Add(new MenuLine { Text = sel.Count == 1 ? Lang.T("open") : Lang.T("open them"), Note = "enter", Do = OpenSelected });
            items.Add(new MenuLine { Text = Lang.T("show in its folder"), Note = "ctrl+enter", Do = ShowSelected });
            items.Add(new MenuLine { Text = sel.Count == 1 ? Lang.T("copy the path") : Lang.T("copy the paths"), Note = "ctrl+c", Do = CopySelected });
            if (HubLink.Inside)
            {
                var folders = sel.Select(r => r.IsFolder).ToList();
                var kinds = sel.Select(r => r.Kind).ToList();
                var tools = HubLink.Tools.Where(t => HubLink.Fits(t[0], folders, kinds)).ToList();
                if (tools.Count > 0)
                {
                    items.Add(new MenuLine { Line = true });
                    foreach (string[] t in tools)
                    {
                        string id = t[0];
                        items.Add(new MenuLine { Text = Lang.T(t[1]), Do = () => SendTo(id) });
                    }
                }
            }
            // the duplicates view only: delete copies (asked first; one copy of each file always stays)
            if (dupMode && sel.All(r => r.Group != null))
            {
                items.Add(new MenuLine { Line = true });
                items.Add(new MenuLine { Text = Lang.T("delete…"), Note = "del", Do = () => AskDelete(false) });
                items.Add(new MenuLine { Text = Lang.T("delete for good…"), Note = "shift+del", Do = () => AskDelete(true) });
            }
            return items;
        }

        // ------------------------------------------------------------------------------------------------ deleting copies
        // The one exception to "the Finder changes nothing": copies in the duplicates view, on his click, asked first.

        List<KeyValuePair<DupGroup, DupCopy>> pendingDelete;
        bool pendingForGood, deleting;

        List<KeyValuePair<DupGroup, DupCopy>> ChosenCopies()
        {
            var list = new List<KeyValuePair<DupGroup, DupCopy>>();
            foreach (Row r in SelectedRows())
            {
                if (r.Group == null) continue;
                // the row holds its own copy: never found again by a path that ignores case (README.md and Readme.md can
                // be two files in a folder where case counts)
                DupCopy c = r.Copy;
                if (c != null && r.Group.Copies.Contains(c)) list.Add(new KeyValuePair<DupGroup, DupCopy>(r.Group, c));
            }
            return list;
        }

        // what deleting these would free: a second name of a file that keeps another name frees nothing
        static long Frees(IList<KeyValuePair<DupGroup, DupCopy>> chosen)
        {
            var doomed = new HashSet<DupCopy>(chosen.Select(x => x.Value));
            long bytes = 0;
            foreach (var g in chosen.GroupBy(x => x.Key))
                foreach (var id in g.Select(x => (x.Value.Volume, x.Value.Index)).Distinct())
                    if (!g.Key.Copies.Any(k => !doomed.Contains(k) && k.Volume == id.Item1 && k.Index == id.Item2)) bytes += g.Key.Size;
            return bytes;
        }

        bool provingForDelete;
        internal bool ProvingForDelete { get { return provingForDelete; } }

        // Delete is for PROVEN copies only. Copies of a likely group: that group is proven first (its files only, now),
        // then asked as usual; when the proof shows they are not the same, nothing is deleted.
        internal async void AskDelete(bool forGood)
        {
            if (!dupMode || deleting || provingForDelete) return;
            if (AnyReading || opening) { Say(Lang.T("wait until the reading is done, then delete"), true); return; }
            var chosen = ChosenCopies();
            string extra = "";
            var likely = chosen.Select(x => x.Key).Distinct().Where(g => !g.Proven).ToList();
            if (likely.Count > 0)
            {
                DupChecker c = checker;
                if (c == null) return;
                HideConfirm();
                provingForDelete = true;
                Say(Lang.F("checking this one first: \"{0}\" is not proven yet, its whole content is read now (nothing is deleted before)", System.IO.Path.GetFileName(likely[0].Copies[0].Path)));
                ticker.Start();
                bool[] answers;
                try { answers = await Task.WhenAll(likely.Select(g => c.ProveSoon(g))); }
                finally { provingForDelete = false; }
                if (c != checker || !dupMode) return;
                List<DupGroup> now = c.Groups();
                var again = new List<KeyValuePair<DupGroup, DupCopy>>();
                var notSame = new List<string>();
                foreach (var x in chosen)
                {
                    DupGroup g = now.FirstOrDefault(y => y.Proven && y.Copies.Contains(x.Value));
                    if (g != null) again.Add(new KeyValuePair<DupGroup, DupCopy>(g, x.Value));
                    else notSame.Add(System.IO.Path.GetFileName(x.Value.Path));
                }
                ShowDupes(now, dupDoneFlag, dupStoppedFlag);
                if (again.Count == 0)
                {
                    bool stoppedFirst = answers.Any(a => !a) && likely.Any(g => !g.Proven && now.Contains(g));
                    Say(stoppedFirst ? Lang.T("the check stopped before it was proven: nothing deleted")
                                     : Lang.F("not the same after all: \"{0}\" differs inside from its other copies. nothing deleted", notSame.FirstOrDefault()), true);
                    return;
                }
                chosen = again;
                if (notSame.Count > 0) extra = Fmt.Pl(notSame.Count, Lang.T("{0} not the same after all (not offered)", "one"), Lang.T("{0} not the same after all (not offered)"), Fmt.N(notSame.Count));
                List.SelectedItems.Clear();
                foreach (Row r in rows) if (!r.IsHead && r.Copy != null && again.Any(x => x.Value == r.Copy)) List.SelectedItems.Add(r);
                Say("");
            }
            AskChosen(chosen, forGood, extra);
        }

        void AskChosen(List<KeyValuePair<DupGroup, DupCopy>> chosen, bool forGood, string extraNote)
        {
            string why = DupDelete.WhyNotSelection(chosen);
            if (why.Length > 0) { HideConfirm(); Say(why, true); return; }
            var refused = chosen.Select(x => new KeyValuePair<DupCopy, string>(x.Value, DupDelete.WhyNotPlace(x.Value.Path, forGood))).Where(z => z.Value.Length > 0).ToList();
            var ok = chosen.Where(x => !refused.Any(z => z.Key == x.Value)).ToList();
            if (ok.Count == 0) { HideConfirm(); Say(Lang.F("not deleting \"{0}\": {1}", System.IO.Path.GetFileName(refused[0].Key.Path), refused[0].Value), true); return; }
            pendingDelete = ok;
            pendingForGood = forGood;
            string more = refused.Count > 0 ? Fmt.Pl(refused.Count, Lang.T("{0} of the selected not offered ({1})", "one"), Lang.T("{0} of the selected not offered ({1})"), Fmt.N(refused.Count), refused[0].Value) : "";
            if (extraNote.Length > 0) more = more.Length > 0 ? extraNote + "   ·   " + more : extraNote;
            ShowQuestion(ok, forGood, more);
        }

        void ShowQuestion(List<KeyValuePair<DupGroup, DupCopy>> ok, bool forGood, string extra)
        {
            int files = ok.Select(x => x.Key).Distinct().Count();
            // the question is whole sentences in both languages: the same safety words, nothing glued
            string q;
            if (ok.Count == 1)
            {
                DupCopy c = ok[0].Value;
                string name = System.IO.Path.GetFileName(c.Path), folder = Fmt.Middle(System.IO.Path.GetDirectoryName(c.Path) ?? "", 56), size = Fmt.Size(ok[0].Key.Size);
                q = forGood ? Lang.F("DELETE FOR GOOD   \"{0}\"   in   {1}   ({2})?", name, folder, size) : Lang.F("DELETE   \"{0}\"   in   {1}   ({2})?", name, folder, size);
            }
            else
            {
                string copies = Fmt.N(ok.Count), n = Fmt.N(files), size = Fmt.Size(Frees(ok));
                q = forGood ? Lang.N(files, "DELETE FOR GOOD   {0} copies of {1} file, {2}?", "DELETE FOR GOOD   {0} copies of {1} files, {2}?", copies, n, size)
                            : Lang.N(files, "DELETE   {0} copies of {1} file, {2}?", "DELETE   {0} copies of {1} files, {2}?", copies, n, size);
            }
            ConfirmText.Text = q;
            long whole = WholeReadFor(ok);
            double speed = lastFullSpeed;
            // two short sentences each (round 3, the words review): what happens, then how it is checked
            ConfirmNote.Text = forGood
                ? Lang.T("this does NOT go to the Recycle Bin: there is no way back. one copy of each file stays.") + "\n"
                  + (speed > 0 ? Lang.F("first each copy and the copy that stays are read once more, whole, and compared ({0}, {1}): only the same content goes", Fmt.Size(whole), DupWords.About(whole / speed))
                               : Lang.F("first each copy and the copy that stays are read once more, whole, and compared ({0}): only the same content goes", Fmt.Size(whole)))
                : Lang.T("to the Recycle Bin: it can be put back from the bin. one copy of each file stays.") + "\n"
                  + Lang.T("checked by a quick look (start, middle, end) right before");
            ConfirmWarn.Text = Lang.T(DupDelete.Warning) + (extra.Length > 0 ? "   ·   " + extra : "");
            DeleteYes.Content = forGood ? Lang.T("[ YES, FOR GOOD: NO WAY BACK ]") : Lang.T("[ YES, TO THE RECYCLE BIN ]");
            ConfirmBar.Visibility = Visibility.Visible;
        }

        void HideConfirm()
        {
            ConfirmBar.Visibility = Visibility.Collapsed;
            pendingDelete = null;
        }

        internal void OnDeleteNo(object sender, RoutedEventArgs e) { HideConfirm(); Say(Lang.T("nothing deleted")); }

        internal void OnDeleteYes(object sender, RoutedEventArgs e)
        {
            var chosen = pendingDelete;
            bool forGood = pendingForGood;
            HideConfirm();
            if (chosen == null || deleting) return;
            if (AnyReading || opening) { Say(Lang.T("a reading started: nothing deleted. delete again when it is done"), true); return; }
            deleting = true;
            Say(forGood ? Lang.T("deleting for good…") : Lang.T("sending to the Recycle Bin…"));
            IntPtr owner = new WindowInteropHelper(this).Handle;
            Func<string, IntPtr, string> recycler = DupDelete.Recycler;
            Func<string, string> eraser = DupDelete.Eraser;
            var stopCts = new CancellationTokenSource();
            deleteCts = stopCts;
            CancellationToken stopToken = stopCts.Token;
            if (forGood)
            {
                // what the whole re-read will be: each copy, and each copy that stays (once)
                recheckTotal = WholeReadFor(chosen);
                recheckRead = 0;
                recheckStart = DateTime.UtcNow;
                rechecking = true;
                ticker.Start();
                UpdateWorking();
            }
            DupChecker chk = checker;
            var th = new Thread(() =>
            {
                var keeperHashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                var doomed = new HashSet<DupCopy>(chosen.Select(x => x.Value));
                var gone = new HashSet<DupCopy>();
                var done = new List<KeyValuePair<DupGroup, DupCopy>>();
                var skipped = new List<string>();
                var dropBack = new HashSet<DupGroup>();
                // who every copy of this round is, read fresh now: a keeper must be none of them
                var doomedIds = new HashSet<(uint, ulong)>();
                foreach (var x in chosen) { var id = DupDelete.FreshIdentity(x.Value.Path); if (id != null) doomedIds.Add(id.Value); doomedIds.Add((x.Value.Volume, x.Value.Index)); }
                foreach (var x in chosen)
                {
                    // never on a quick look alone: the group must be proven by the whole content
                    if (!x.Key.Proven) { skipped.Add(Lang.F("\"{0}\" (not proven yet: nothing is deleted on a quick look alone)", System.IO.Path.GetFileName(x.Value.Path))); continue; }
                    // checked again right before: still the proven file, and another proven copy stays
                    if (stopToken.IsCancellationRequested) { skipped.Add(Lang.F("\"{0}\" (stopped before it was checked: not deleted)", System.IO.Path.GetFileName(x.Value.Path))); continue; }
                    bool lookChanged;
                    DupCopy keeper;
                    string why = DupDelete.WhyNotNow(x.Key, x.Value, doomed, gone, doomedIds, forGood, out lookChanged, out keeper);
                    if (lookChanged) dropBack.Add(x.Key);
                    // for good: no way back, so the WHOLE of this copy and of the copy that stays is read once more and
                    // compared; only the same content goes (the bin keeps the quick look: a mistake there can be undone)
                    if (why.Length == 0 && forGood)
                    {
                        try
                        {
                            Action<long> counted = n => Interlocked.Add(ref recheckRead, n);
                            byte[] mine = DupDelete.WholeHash(x.Value.Path, x.Key.Size, stopToken, counted);
                            byte[] theirs;
                            if (!keeperHashes.TryGetValue(keeper.Path, out theirs)) keeperHashes[keeper.Path] = theirs = DupDelete.WholeHash(keeper.Path, x.Key.Size, stopToken, counted);
                            if (mine == null || theirs == null) why = Lang.T("it could not be read whole once more: nothing of it deleted");
                            else if (!mine.AsSpan().SequenceEqual(theirs)) { why = Lang.T("its whole content is not the same as the copy that stays: not deleted"); dropBack.Add(x.Key); }
                            else if (!DupDelete.StillProven(x.Value, x.Key.Size) || !DupDelete.StillProven(keeper, x.Key.Size)) { why = Lang.T("changed while it was read: not deleted"); dropBack.Add(x.Key); }
                        }
                        catch (OperationCanceledException) { why = Lang.T("stopped before it was checked: not deleted"); }
                    }
                    if (why.Length == 0)
                    {
                        string err;
                        try { err = forGood ? eraser(x.Value.Path) : recycler(x.Value.Path, owner); } catch (Exception ex) { err = Native.PlainError(ex); }
                        if (err.Length == 0 && !Store.Exists(x.Value.Path)) { done.Add(x); gone.Add(x.Value); continue; }
                        why = err.Length > 0 ? err : Lang.T("Windows did not let it go: close programs that use it");
                    }
                    skipped.Add("\"" + System.IO.Path.GetFileName(x.Value.Path) + "\" (" + why + ")");
                }
                // a group found changed gets a fresh start, so "verify" can prove it again
                if (chk != null) foreach (DupGroup g in dropBack) { try { chk.Reopen(g); } catch { } }
                Dispatcher.BeginInvoke(new Action(() => { rechecking = false; DeleteDone(done, skipped, forGood, dropBack); UpdateWorking(); }));
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        internal bool Deleting { get { return deleting; } }

        // "delete for good": the whole re-read at the yes (its progress, its stop)
        CancellationTokenSource deleteCts;
        internal volatile bool rechecking;
        long recheckTotal, recheckRead;
        DateTime recheckStart;

        static long WholeReadFor(IList<KeyValuePair<DupGroup, DupCopy>> chosen)
        {
            long bytes = 0;
            foreach (var g in chosen.GroupBy(x => x.Key)) bytes += g.Key.Size * (g.Count() + 1);       // each copy, and one copy that stays
            return bytes;
        }

        string RecheckWords()
        {
            long read = Interlocked.Read(ref recheckRead);
            double secs = (DateTime.UtcNow - recheckStart).TotalSeconds;
            string s = Lang.F("checking the copies once more before deleting for good: {0} to read", Fmt.Size(recheckTotal))
                     + "  \u00b7  " + Lang.Pct((recheckTotal > 0 ? (int)Math.Min(100, read * 100 / recheckTotal) : 0).ToString(CultureInfo.InvariantCulture));
            if (secs >= 3 && read > 0) s += "  \u00b7  " + Fmt.Put(Lang.T("{0} left", "time"), DupWords.About((recheckTotal - read) / (read / secs)));
            return s + "  \u00b7  " + Lang.T("\"stop\" deletes nothing more");
        }

        void DeleteDone(List<KeyValuePair<DupGroup, DupCopy>> done, List<string> skipped, bool forGood, HashSet<DupGroup> dropBack = null)
        {
            // a group whose content is not what was proven any more goes back to "not proven yet"
            if (dropBack != null) foreach (DupGroup g in dropBack) g.Proven = false;
            long freed = 0;
            foreach (var x in done)
                if (!x.Key.Copies.Any(k => k != x.Value && !done.Any(d => d.Value == k) && k.Volume == x.Value.Volume && k.Index == x.Value.Index)) freed += x.Key.Size;
            var touched = new HashSet<int>();
            foreach (var x in done)
            {
                if (checker != null) checker.Remove(x.Value);
                else { x.Key.Copies.Remove(x.Value); DupChecker.Recount(x.Key); }
                // the Finder's memory of the place forgets it, but only in the very reading the copy came from (after an
                // update the numbers belong to other files)
                if (x.Value.Part < parts.Count && x.Value.From != null && parts[x.Value.Part].Store == x.Value.From)
                {
                    x.Value.From.MarkDeleted(x.Value.Id);
                    touched.Add(x.Value.Part);
                }
                HashBook.Remove(x.Value.Volume, x.Value.Index);                 // and so do the kept proofs
            }
            HashBook.Save();
            foreach (int p in touched) KeepAgain(parts[p]);
            deleting = false;
            dupGroups = checker != null ? checker.Groups() : dupGroups.Where(g => g.Distinct >= 2).ToList();
            ShowDupes(dupGroups, dupDoneFlag, dupStoppedFlag);
            string msg = done.Count == 0 ? Lang.T("nothing deleted")
                : forGood ? Lang.N(done.Count, "{0} copy deleted for good  ·  {1} freed", "{0} copies deleted for good  ·  {1} freed", Fmt.N(done.Count), Fmt.Size(freed))
                : Lang.N(done.Count, "{0} copy deleted (in the Recycle Bin)  ·  {1} freed", "{0} copies deleted (in the Recycle Bin)  ·  {1} freed", Fmt.N(done.Count), Fmt.Size(freed));
            if (skipped.Count > 0) msg += "  ·  " + Fmt.Pl(skipped.Count, Lang.T("{0} skipped: {1}", "one"), Lang.T("{0} skipped: {1}"), Fmt.N(skipped.Count), string.Join(", ", skipped.Take(3)) + (skipped.Count > 3 ? ", …" : ""));
            Say(msg, done.Count == 0);
        }

        // the kept reading of a place is written again after a delete, so deleted files do not come back at the next start
        void KeepAgain(Part p)
        {
            if (p.ReadAt == DateTime.MinValue || p.Reader != null && !p.Replace) return;
            Store st = p.Store;
            string place = p.Place;
            uint serial = p.Serial != 0 ? p.Serial : SafeSerial(place);
            bool sys = set.SystemToo;
            DateTime at = p.ReadAt.ToUniversalTime();
            SaveInTurn(p, st, at, serial, sys, Lang.T("the deleted files may show again after a restart (\"update\" reads the place again)"));
        }

        void RowMenu(bool atMouse)
        {
            var items = RowMenuLines();
            if (items.Count == 0) return;
            FrameworkElement target = List;
            if (!atMouse && List.SelectedItem != null)
                target = List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) as FrameworkElement ?? List;
            ShowMenu(target, items, 220, atMouse);
            if (!atMouse && target != List) MenuPop.HorizontalOffset = 40;
        }

        static Row RowOf(object source)
        {
            Row r = RawRowOf(source);
            return r != null && r.IsHead ? null : r;        // a group's header line is not a thing
        }

        static Row RawRowOf(object source)
        {
            return (source as FrameworkElement)?.DataContext as Row ?? (source as FrameworkContentElement)?.DataContext as Row;
        }

        void OnListMouseDown(object sender, MouseButtonEventArgs e)
        {
            Row head = RawRowOf(e.OriginalSource);
            if (head != null && head.IsHead)
            {
                // a click anywhere on a group's header line (or its triangle) opens it; again closes it
                dragRow = null;
                pendingSingle = null;
                ClickHead(head);
                e.Handled = true;
                return;
            }
            Row r = RowOf(e.OriginalSource);
            dragRow = r;
            dragFrom = e.GetPosition(List);
            pendingSingle = null;
            if (r == null) return;
            if (e.ClickCount == 2)
            {
                List.SelectedItem = r;
                OpenSelected();
                e.Handled = true;
                return;
            }
            // pressing on a row that is already part of a selection keeps the selection, so all of them can be dragged out
            if (List.SelectedItems.Contains(r) && List.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                pendingSingle = r;
                e.Handled = true;
            }
        }

        void OnListMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (pendingSingle != null) { List.SelectedItem = pendingSingle; pendingSingle = null; }
            dragRow = null;
        }

        void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (dragRow == null || e.LeftButton != MouseButtonState.Pressed) return;
            Vector moved = e.GetPosition(List) - dragFrom;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            Row start = dragRow;
            dragRow = null;
            pendingSingle = null;
            var sel = SelectedRows();
            if (!sel.Contains(start)) sel = new List<Row> { start };
            var ok = Present(sel);
            if (ok.Count == 0) return;
            draggingOut = true;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, ok.Select(r => r.Path).ToArray());
                DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Link);       // never "move": the Finder only reads
            }
            catch (Exception ex) { Say(Lang.F("could not drag: {0}. try again, or copy the path (ctrl+c)", Native.PlainError(ex)), true); }
            finally { draggingOut = false; }
        }

        void OnListRightDown(object sender, MouseButtonEventArgs e)
        {
            Row r = RawRowOf(e.OriginalSource);
            if (r != null && !List.SelectedItems.Contains(r)) List.SelectedItem = r;
        }

        void OnListRightUp(object sender, MouseButtonEventArgs e)
        {
            Row head = RawRowOf(e.OriginalSource);
            if (head != null && head.IsHead) { ShowMenu(List, HeadMenuLines(head), 260, true); e.Handled = true; return; }
            if (RowOf(e.OriginalSource) == null) return;
            RowMenu(true);
            e.Handled = true;
        }

        void OnSelection(object sender, SelectionChangedEventArgs e)
        {
            int n = List.SelectedItems.Count;
            if (n > 1) Say(Lang.F("{0} selected", Fmt.N(n)));
            if (dupMode) ShowVerifyButtons();
        }


        // ------------------------------------------------------------------------------------------------ dropping a folder on the window

        void OnWindowDragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.None;
            if (!draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Link;
            e.Handled = true;
        }

        void OnWindowDrop(object sender, DragEventArgs e)
        {
            if (draggingOut) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) DropPaths(paths);
            e.Handled = true;
        }

        // a folder dropped = look only inside it; a file dropped = look in its folder
        internal void DropPaths(string[] paths)
        {
            string first = paths?.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            if (first == null) return;
            try
            {
                if (Directory.Exists(Store.Long(first))) { SetPlace(Reader.NormRoot(first)); return; }
                if (File.Exists(Store.Long(first)))
                {
                    SetPlace(Reader.NormRoot(Path.GetDirectoryName(first)));
                    Say(Lang.T("a file was dropped: looking in its folder"));
                    return;
                }
            }
            catch { }
            Say(Lang.T("that cannot be read as a place"), true);
        }

        // ------------------------------------------------------------------------------------------------ duplicates
        // Files proven to be the same (see Dupes.cs), in groups, biggest waste first. The box and the filters narrow what
        // is checked. The Finder still deletes nothing: a copy offers what a search result offers.

        bool dupMode;
        DupChecker checker, dupDoneShown, demoChecking;
        CancellationTokenSource dupCts;
        int dupShown = -1;
        List<DupGroup> dupGroups = new List<DupGroup>();

        bool Checking { get { DupChecker c = checker; return dupMode && c != null && (!c.Done || c.Verifying || verifyRunning); } }
        internal volatile bool verifyRunning;          // from the click to the end of a verify (the worker may not have begun yet)
        string verifySay = "";

        void OnDupBtn(object sender, RoutedEventArgs e) { SetDupMode(!dupMode); }

        internal void SetDupMode(bool on)
        {
            if (on == dupMode) return;
            dupMode = on;
            ShowDupBtn();
            if (on && !set.DupSeen)
            {
                set.DupSeen = true;
                if (set.Size == 0)
                {
                    set.Size = 1;
                    ShowSettings();
                    Say(Lang.T("duplicates: the size filter is now \"over 1 MB\" (millions of small files would take hours to prove); set \"any size\" to check them all"));
                }
                set.Save();
            }
            if (!on) { StopDupes(); checker = null; dupGroups = new List<DupGroup>(); DupBar.Visibility = Visibility.Collapsed; HideConfirm(); }
            RunSearch();
        }

        void ShowDupBtn()
        {
            if (dupMode) { DupBtn.Foreground = Ink.Accent; DupBtn.BorderBrush = Ink.Accent; DupBtn.FontWeight = FontWeights.Bold; }
            else { DupBtn.ClearValue(ForegroundProperty); DupBtn.ClearValue(BorderBrushProperty); DupBtn.ClearValue(FontWeightProperty); }
        }

        internal void StopDupes(bool say = false)
        {
            bool was = Checking || provingForDelete;
            try { dupCts?.Cancel(); } catch { }
            try { checker?.StopSolo(); } catch { }
            try { verifyCts.Cancel(); } catch { }
            verifyCts = new CancellationTokenSource();
            if (say && was) Say(Lang.T("stopped: what is proven so far stays"));
        }

        void RunDupes()
        {
            HideConfirm();                  // a new list: the question was about the old one
            StopDupes();
            searchPending = false;
            Query q = Query.Parse(Box.Text, set.Kind, set.Size, set.Changed);
            lastQuery = q;
            lastResult = null;
            lastSearchAt = DateTime.Now;
            if (opening) { ShowDupes(new List<DupGroup>(), false, false); return; }      // the place is loaded first; then this runs again
            var c = new DupChecker(parts.Select(p => p.Store).ToArray(), parts.Select(p => p.Hdd).ToArray(), q);
            var cts = new CancellationTokenSource();
            dupCts = cts;
            checker = c;
            dupShown = -1;
            dupDoneShown = null;
            Task.Run(() => { try { c.Run(cts.Token); } catch { } });
            ticker.Start();
            ShowDupes(new List<DupGroup>(), false, false);
            UpdateWorking();
        }

        static string DupWork(DupChecker c, DateTime now) { return DupWords.Work(c); }

        // which groups are open: kept while the window is open (a new start begins with all of them closed)
        readonly HashSet<string> openGroups = new HashSet<string>(StringComparer.Ordinal);
        bool dupDoneFlag, dupStoppedFlag;

        // a group is the same group again when its content (the hash) and size are the same
        static string GroupKey(DupGroup g)
        {
            // the quick look the copies share: the same before and after the proof, and the same in the next check
            return g.Size + "|" + (g.Quick != null ? Convert.ToHexString(g.Quick) : g.Hash != null ? Convert.ToHexString(g.Hash) : g.Copies.Select(c => c.Path).FirstOrDefault() ?? "");
        }

        static List<Row> MakeDupRows(List<DupGroup> groups, Store[] stores, string[] offline, Query q, DateTime now, HashSet<string> open)
        {
            var list = new List<Row>();
            bool first = true, prevOpen = false;
            foreach (DupGroup g in groups)
            {
                bool isOpen = open != null && open.Contains(GroupKey(g));
                var names = g.Copies.Where(c => !c.SameFile).Select(c => System.IO.Path.GetFileName(c.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // a table row: the name takes the room left, then the numbers in fixed columns (right-aligned)
                var head = new List<Piece> { new Piece { Text = names.Count == 1 ? names[0] : Lang.F("{0} names", names.Count), Brush = Ink.Bright, Bold = true } };
                list.Add(new Row
                {
                    IsHead = true, Open = isOpen, Group = g, HeadPieces = head, HeadMargin = new Thickness(0, first ? 2 : (isOpen || prevOpen ? 14 : 4), 0, 0),
                    HeadCopies = Fmt.N(g.Distinct), HeadSize = Fmt.Size(g.Size), HeadFreed = Fmt.Size(g.Waste), HeadTip = string.Join("\n", names.Take(20)) + (names.Count > 20 ? "\n…" : "")
                        + (g.Proven ? "" : "\n\n" + Lang.T("not proven yet: alike at a quick look (start, middle, end). \"verify\" reads them whole. nothing is deleted from a group before it is proven")),
                    HeadLikely = g.Proven ? "" : Lang.T("not proven yet"), HeadFade = g.Proven ? 1.0 : 0.62,
                    Name = "", Path = "", Folder = "", Pieces = new List<Piece>()
                });
                first = false;
                prevOpen = isOpen;
                if (!isOpen) continue;          // closed: one line for the whole group
                uint oldest = g.Copies.Where(c => !c.SameFile).Select(c => c.Time).DefaultIfEmpty(0u).Min();
                bool marked = false;
                foreach (DupCopy c in g.Copies)
                {
                    string name = System.IO.Path.GetFileName(c.Path), folder = System.IO.Path.GetDirectoryName(c.Path) ?? "";
                    var row = new Row
                    {
                        Id = c.Id, From = c.Part < stores.Length ? stores[c.Part] : null, Name = name, Folder = folder, Path = c.Path, Size = g.Size, Kind = c.Kind,
                        Changed = Store.FromSecs(c.Time).ToLocalTime(), Group = g, Copy = c, NameMargin = new Thickness(30, 0, 12, 0)
                    };
                    row.OfflinePlace = offline != null && c.Part < offline.Length ? offline[c.Part] : null;
                    row.SizeText = Fmt.Size(g.Size);
                    row.SizeBrush = c.SameFile ? Ink.Faint : Ink.Text;
                    // the date sits in the folder cell, under the heading "folder  ·  changed" (round 3: before it stood
                    // under "could be freed")
                    row.ChangedText = "";
                    row.FolderSuffix = "  ·  " + Fmt.When(row.Changed, now);
                    row.Pieces = MakePieces(name, q, false, false);
                    if (c.SameFile) row.Pieces.Add(new Piece { Text = Lang.T("   same file as above"), Brush = Ink.Faint });
                    else if (!marked && c.Time == oldest)
                    {
                        row.Pieces.Add(new Piece { Text = Lang.T("   oldest"), Brush = Ink.Dim });          // a hint, not a warning: not amber
                        row.NameTip = c.Path + "\n\n" + Lang.T("oldest: of these copies, this one has the earliest \"changed\" date (the date its content was last written).\nonly a hint: it does not mean the others can go.");
                        marked = true;
                    }
                    list.Add(row);
                }
            }
            return list;
        }

        void ShowDupes(List<DupGroup> groups, bool done, bool stopped)
        {
            dupGroups = groups;
            dupDoneFlag = done;
            dupStoppedFlag = stopped;
            var keep = new HashSet<string>(SelectedRows().Select(x => x.Path), StringComparer.Ordinal);       // exact: two names may differ in case only
            var keepHeads = new HashSet<string>(List.SelectedItems.OfType<Row>().Where(r => r.IsHead && r.Group != null).Select(r => GroupKey(r.Group)));
            DupChecker c = demoChecking ?? checker;
            Store[] st = parts.Select(p => p.Store).ToArray();
            string[] offline = parts.Select(p => p.Offline ? p.Place : null).ToArray();
            ScrollViewer sv = ListScroller();
            double at = sv != null && List.ItemsSource == rows && rows.Any(r => r.IsHead) ? sv.VerticalOffset : 0;
            rows = MakeDupRows(groups, st, offline, lastQuery ?? Query.Parse(""), DateTime.Now, openGroups);
            int chars = FolderChars();
            foreach (Row row in rows) row.ShowFolder(chars);
            List.ItemsSource = rows;
            foreach (Row row in rows)
                if (row.IsHead ? row.Group != null && keepHeads.Contains(GroupKey(row.Group)) : keep.Contains(row.Path)) List.SelectedItems.Add(row);
            if (sv != null && at > 0) { List.UpdateLayout(); sv.ScrollToVerticalOffset(at); }      // the list stays where he was
            OpenAllBtn.IsEnabled = groups.Count > 0;
            OpenAllBtn.Content = groups.Count > 0 && groups.All(g => openGroups.Contains(GroupKey(g))) ? Lang.T("close all") : Lang.T("open all");
            ShowVerifyButtons();
            if (groups.Count == 0)
            {
                List.Visibility = Visibility.Collapsed;
                HeadRow.Visibility = Visibility.Collapsed;
                EmptyHint.Visibility = Visibility.Visible;
                EmptyTitle.Text = done ? (stopped ? Lang.T("nothing proven before the stop") : Lang.T("no duplicates here")) : Lang.T("nothing proven yet");
                EmptyLine2.Text = done ? (set.Size > 0 && set.Size < Query.SizeWords.Length
                                            ? Lang.F("duplicates are files the same to the last byte  ·  only files {0} were looked at", Lang.T(Query.SizeWords[set.Size]))
                                            : Lang.T("duplicates are files the same to the last byte"))
                    : c != null && c.Listed ? Lang.T("the biggest files come first: the first group can take a few minutes. a group shows here once it is proven")
                    : Lang.T("looking for files of the same size");
                EmptyTips.Visibility = Visibility.Collapsed;
            }
            else
            {
                List.Visibility = Visibility.Visible;
                HeadRow.Visibility = Visibility.Visible;
                EmptyHint.Visibility = Visibility.Collapsed;
            }
            HeadsFor(true);
            // one figure (round 3); "not proven yet" is beside the buttons
            ListLegend.Text = groups.Count == 0 ? (done ? Lang.T("duplicates  ·  none") : Lang.T("duplicates  ·  nothing found yet: the biggest files come first, the first group can take a few minutes"))
                : DupWords.Title(groups);
            applied++;
            UpdateStatus();
        }

        ScrollViewer ListScroller()
        {
            DependencyObject d = List;
            while (d != null && !(d is ScrollViewer)) d = VisualTreeHelper.GetChildrenCount(d) > 0 ? VisualTreeHelper.GetChild(d, 0) : null;
            return d as ScrollViewer;
        }

        // open or close one group (a click on its header line, its triangle, Enter / Right / Left, or its menu)
        internal void SetOpen(DupGroup g, bool open)
        {
            if (g == null) return;

            string key = GroupKey(g);
            if (open == openGroups.Contains(key)) return;
            if (open) openGroups.Add(key); else openGroups.Remove(key);
            ShowDupes(dupGroups, dupDoneFlag, dupStoppedFlag);
            Row head = rows.FirstOrDefault(r => r.IsHead && r.Group == g);
            if (head != null) { List.SelectedItems.Clear(); List.SelectedItem = head; FocusRow(head); }
        }

        internal void ClickHead(Row head)
        {
            if (head == null || !head.IsHead) return;
            SetOpen(head.Group, !head.Open);
        }

        void FocusRow(Row r)
        {
            List.UpdateLayout();
            (List.ItemContainerGenerator.ContainerFromItem(r) as ListBoxItem)?.Focus();
        }

        // one quiet control for all of them: "open all" while any is closed, else "close all"
        void OnOpenAll(object sender, RoutedEventArgs e)
        {
            bool open = dupGroups.Any(g => !openGroups.Contains(GroupKey(g)));
            if (open) foreach (DupGroup g in dupGroups) openGroups.Add(GroupKey(g));
            else foreach (DupGroup g in dupGroups) openGroups.Remove(GroupKey(g));
            ShowDupes(dupGroups, dupDoneFlag, dupStoppedFlag);
        }

        // ---- the taskbar while a long job runs: its progress, the title "62% · finder", a blink at the end if behind

        bool wasWorking;
        internal int EndedBehind;              // the window test: how often a job ended while the window was not in front
        internal Func<bool> InFront;           // is the window in front (the window test answers "no" here)

        void ShowProgress(bool working, bool reading, bool checking)
        {
            double? part = null;
            DupChecker c = demoChecking ?? checker;
            if (!reading && checking && c != null)
            {
                if (c.Verifying && c.VerifyToRead > 0) part = Math.Min(1.0, Math.Max(0, (Interlocked.Read(ref c.BytesRead) - c.VerifyStartBytes) / (double)c.VerifyToRead));
                else if (!c.Done && c.Listed && c.SetsTotal > 0) part = Math.Min(1.0, c.SetsLooked / (double)c.SetsTotal);
            }
            try
            {
                Taskbar.ProgressState = !working ? System.Windows.Shell.TaskbarItemProgressState.None
                                      : part == null ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate : System.Windows.Shell.TaskbarItemProgressState.Normal;
                if (part != null) Taskbar.ProgressValue = part.Value;
            }
            catch { }
            Title = working && part != null ? Lang.Pct(((int)(part.Value * 100)).ToString(CultureInfo.InvariantCulture)) + " · finder" : "finder";
            if (wasWorking && !working && !(InFront != null ? InFront() : IsActive))
            {
                EndedBehind++;
                if (!testing) { try { Native.FlashUntilFront(new WindowInteropHelper(this).Handle); } catch { } }
            }
            wasWorking = working;
        }

        // ---- a filter that hides what he looks for: the status line offers to clear the filters

        void ShowClearFilters(Result r, Query q)
        {
            bool show = !dupMode && r != null && q != null && q.HasFilter && r.WithoutFilters > r.Total;
            ClearFiltersBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) ClearFiltersBtn.Content = Lang.F("clear filters ({0} without them)", Fmt.N(r.WithoutFilters));
        }

        void OnClearFilters(object sender, RoutedEventArgs e) { SetFilter(0, 0, 0); }

        // ---- Alt+Left: back through the last places of this run

        readonly Stack<string> placesBefore = new Stack<string>();
        readonly Stack<string> placesAfter = new Stack<string>();
        bool goingBack, goingForward;

        // the mouse's back and forward buttons (round 3): the same as alt+left and alt+right
        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1) { MouseSide(true); e.Handled = true; return; }
            if (e.ChangedButton == MouseButton.XButton2) { MouseSide(false); e.Handled = true; return; }
            base.OnPreviewMouseDown(e);
        }

        internal void MouseSide(bool back) { if (back) GoBack(); else GoForward(); }

        internal void GoForward()
        {
            while (placesAfter.Count > 0)
            {
                string p = placesAfter.Pop();
                if (p == set.Place) continue;
                goingForward = true;
                try { SetPlace(p); } finally { goingForward = false; }
                Say(set.Place == "*" ? Lang.T("forward to everywhere") : Lang.F("forward to {0}", set.Place));
                return;
            }
            Say(Lang.T("no place after this one"));
        }

        internal void GoBack()
        {
            while (placesBefore.Count > 0)
            {
                string p = placesBefore.Pop();
                if (p == set.Place) continue;
                placesAfter.Push(set.Place);
                goingBack = true;
                try { SetPlace(p); } finally { goingBack = false; }
                string where = set.Place == "*" ? Lang.T("back to everywhere") : Lang.F("back to {0}", set.Place);
                Say(placesBefore.Count > 0 ? Lang.F("{0}  (alt+left again: further back)", where) : where);
                return;
            }
            Say(Lang.T("no place before this one"));
        }

        // ---- Up in an empty box: the last searches of this run (kept in memory only, never written)

        readonly List<string> pastSearches = new List<string>();
        int recallAt = -1;
        bool recalling;

        internal void RememberSearch()
        {
            string s = Box.Text.Trim();
            if (s.Length == 0) return;
            pastSearches.Remove(s);
            pastSearches.Insert(0, s);
            if (pastSearches.Count > 30) pastSearches.RemoveAt(30);
        }

        bool RecallSearch()
        {
            if (recallAt + 1 >= pastSearches.Count) return false;
            recallAt++;
            recalling = true;
            Box.Text = pastSearches[recallAt];
            Box.CaretIndex = Box.Text.Length;
            recalling = false;
            return true;
        }

        // ---- verifying: only what he picks (user 2026-12-12: "let you pick which you wannt verify")

        CancellationTokenSource verifyCts = new CancellationTokenSource();
        double lastFullSpeed;                   // whole-file reading speed measured by earlier verifies (for "about 30 minutes")

        // the band's first line in the duplicates view when nothing runs: what the words mean, said once (round 3)
        string DupIdleWords()
        {
            if (dupGroups.Count == 0) return "";
            return dupGroups.Any(g => !g.Proven)
                ? Lang.T("not proven yet = alike at a quick look  ·  \"verify\" reads them whole  ·  only proven copies can be deleted")
                : Lang.T("proven = the same to the last byte  ·  choose copies, then \"delete…\"  ·  one copy of each file always stays");
        }

        internal List<DupGroup> SelectedLikely()
        {
            return List.SelectedItems.OfType<Row>().Select(r => r.Group).Where(g => g != null && !g.Proven).Distinct().ToList();
        }

        internal void ShowVerifyButtons()
        {
            DupChecker c = demoChecking ?? checker;
            bool busy = c != null && c.Verifying || provingForDelete || deleting;
            var likely = dupGroups.Where(g => !g.Proven).ToList();
            var sel = SelectedLikely();
            // a real row of buttons (round 3): always there in the duplicates view, greyed while they cannot act
            DupBar.Visibility = dupMode ? Visibility.Visible : Visibility.Collapsed;
            VerifySelBtn.IsEnabled = dupMode && sel.Count > 0 && !busy;
            VerifySelBtn.Content = sel.Count > 1 ? Lang.F("verify {0}", Fmt.N(sel.Count)) : Lang.T("verify");
            int copies = dupMode ? SelectedRows().Count(r => r.Group != null) : 0;
            DeleteSelBtn.IsEnabled = copies > 0 && !busy;
            DeleteSelBtn.Content = copies > 1 ? Lang.F("delete {0}…", Fmt.N(copies)) : Lang.T("delete…");
            VerifyAllBtn.IsEnabled = dupMode && likely.Count > 0 && !busy && c != null && c.Done;
            LikelyNote.Text = likely.Count > 0 ? Fmt.Pl(likely.Count, Lang.T("{0} not proven yet  ·  about {1}", "one"), Lang.T("{0} not proven yet  ·  about {1}"), Fmt.N(likely.Count), Fmt.Size(likely.Sum(g => g.Waste))) : "";
            long bytes = DupChecker.ToRead(likely);
            double speed = c != null && c.FullSpeed > 0 ? c.FullSpeed : lastFullSpeed;
            VerifyAllBtn.Content = likely.Count == 0 ? Lang.T("verify all")
                : speed > 0 ? Lang.F("verify all ({0}, {1})", Fmt.Size(bytes), DupWords.About(bytes / speed)) : Lang.F("verify all ({0})", Fmt.Size(bytes));
            VerifyAllBtn.ToolTip = Lang.F("read the whole content of every group that is not proven yet (at most {0}), biggest first. stop keeps what was proven", Fmt.Size(bytes));
        }

        void OnVerifySelected(object sender, RoutedEventArgs e) { StartVerify(SelectedLikely()); }
        void OnDeleteSelected(object sender, RoutedEventArgs e) { DeleteSelClick((Keyboard.Modifiers & ModifierKeys.Shift) != 0); }
        internal void DeleteSelClick(bool shift) { AskDelete(shift); }          // shift + click = for good, as in Explorer and Sizer

        internal List<MenuLine> DeleteSelMenuLines()
        {
            return new List<MenuLine>
            {
                new MenuLine { Text = Lang.T("delete…"), Note = Lang.T("to the Recycle Bin"), Do = () => AskDelete(false) },
                new MenuLine { Text = Lang.T("delete for good…"), Note = Lang.T("no way back"), Do = () => AskDelete(true) },
            };
        }

        void OnDeleteSelRight(object sender, MouseButtonEventArgs e) { ShowMenu(DeleteSelBtn, DeleteSelMenuLines(), 220); e.Handled = true; }
        void OnVerifyAll(object sender, RoutedEventArgs e) { StartVerify(dupGroups.Where(g => !g.Proven).ToList()); }

        internal void StartVerify(List<DupGroup> groups)
        {
            DupChecker c = checker;
            if (!dupMode || c == null || groups.Count == 0 || c.Verifying) return;
            CancellationToken ct = verifyCts.Token;
            verifySay = Lang.N(groups.Count, "verifying {0} group: {1} to read at most", "verifying {0} groups: {1} to read at most", Fmt.N(groups.Count), Fmt.Size(DupChecker.ToRead(groups)));
            Say(verifySay);
            verifyRunning = true;
            Task.Run(() =>
            {
                try { c.Verify(groups, ct); } catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    verifyRunning = false;
                    if (SayText.Text == "  \u00b7  " + verifySay) Say("");          // the line about it goes when it ends
                    if (c.FullSpeed > 0) lastFullSpeed = c.FullSpeed;
                    ShowVerifyButtons();
                    UpdateWorking();
                }));
            });
            ticker.Start();
            ShowVerifyButtons();
            UpdateWorking();
        }

        // right-click on a header line: what makes sense for the whole group
        internal List<MenuLine> HeadMenuLines(Row head)
        {
            var items = new List<MenuLine>();
            if (head == null || head.Group == null) return items;
            DupGroup g = head.Group;
            var selLikely = SelectedLikely();
            if (!g.Proven || selLikely.Count > 0)
            {
                var which = selLikely.Count > 1 && selLikely.Contains(g) ? selLikely : g.Proven ? selLikely : new List<DupGroup> { g };
                if (which.Count > 0)
                {
                    items.Add(new MenuLine { Text = which.Count == 1 ? Lang.T("verify this one") : Lang.F("verify the {0} selected", Fmt.N(which.Count)), Note = "ctrl+enter", Do = () => StartVerify(which) });
                    items.Add(new MenuLine { Line = true });
                }
            }
            // "left" is the arrow key: its word in the language (FRENCH.md: gauche); "enter" stays as printed on the key
            items.Add(new MenuLine { Text = head.Open ? Lang.T("close") : Lang.T("open"), Note = head.Open ? Lang.T("left", "key") : "enter", Do = () => SetOpen(g, !head.Open) });
            bool allOpen = dupGroups.All(x => openGroups.Contains(GroupKey(x)));
            items.Add(new MenuLine { Text = allOpen ? Lang.T("close all") : Lang.T("open all"), Do = () => OnOpenAll(null, null) });
            DupCopy oldest = g.Copies.Where(c => !c.SameFile).OrderBy(c => c.Time).FirstOrDefault();
            if (oldest != null)
            {
                items.Add(new MenuLine { Line = true });
                items.Add(new MenuLine { Text = Lang.T("show the oldest copy in its folder"), Do = () =>
                {
                    if (!Store.Exists(oldest.Path)) { Say(Lang.F("\"{0}\" is not there any more", System.IO.Path.GetFileName(oldest.Path)), true); return; }
                    try { Hooks.ShowInFolder(new List<string> { oldest.Path }); } catch (Exception ex) { Say(Lang.F("could not open Explorer: {0}. try again", Native.PlainError(ex)), true); }
                } });
            }
            return items;
        }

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

        // a made-up drive: a picture of the window must not show anything from this PC
        internal static Store DemoStore()
        {
            var s = new Store();
            DateTime now = DateTime.UtcNow;
            Func<double, uint> ago = days => Store.Secs(now.AddDays(-days));
            int root = s.Add(@"D:\", -1, 0, ago(1), Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4));
            var dirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Func<string, int> dir = null;
            dir = path =>
            {
                int id;
                if (dirs.TryGetValue(path, out id)) return id;
                int cut = path.LastIndexOf('\\');
                int parent = cut < 0 ? root : dir(path.Substring(0, cut));
                string name = cut < 0 ? path : path.Substring(cut + 1);
                id = s.Add(name, parent, 0, ago(30), Store.FlagsFor(name, true, false));
                dirs[path] = id;
                return id;
            };
            Action<string, long, double> file = (path, size, days) =>
            {
                int cut = path.LastIndexOf('\\');
                string name = path.Substring(cut + 1);
                s.Add(name, dir(path.Substring(0, cut)), size, ago(days), Store.FlagsFor(name, false, false));
            };
            file(@"Videos\beach.mp4", 193_000_000, 3.2);
            file(@"Photos\2024 summer\Beach party.png", 6_500_000, 41);
            file(@"Documents\house\BeachHouse plans.pdf", 2_210_000, 120);
            file(@"Photos\2024 summer\holiday beach 001.jpg", 4_830_000, 160.3);
            file(@"Photos\2024 summer\holiday beach 002.jpg", 5_120_000, 160.3);
            file(@"Photos\2024 summer\holiday beach 003.jpg", 4_990_000, 160.2);
            dir(@"Photos\2024 summer\beach");
            file(@"Music\waves on the beach.mp3", 8_800_000, 75);
            file(@"Documents\notes about the beach trip.txt", 3_100, 0.1);
            file(@"Downloads\beach-towel-order.pdf", 182_000, 12);
            file(@"Videos\sunset on the beach (4k).mov", 2_040_000_000, 64);
            dir(@"Games\Sunbeach Tycoon");
            file(@"Downloads\sunbeach-tycoon-setup.exe", 412_000_000, 9);
            file(@"Projects\website\img\beach_header_wide.webp", 310_000, 22);
            var rnd = new Random(11);
            string[] w = { "report", "invoice", "photo", "song", "notes", "draft", "map", "save", "clip", "scan", "budget", "letter", "chart", "mod", "level" };
            string[] ext = { ".txt", ".jpg", ".png", ".docx", ".pdf", ".mp3", ".zip", ".mp4", ".xlsx" };
            string[] places = { "Documents", "Photos", "Music", "Downloads", "Games", "Projects", @"Documents\house", @"Photos\2024 summer" };
            for (int i = 0; i < 3000; i++)
                file(places[rnd.Next(places.Length)] + "\\" + w[rnd.Next(w.Length)] + " " + rnd.Next(1, 999) + ext[rnd.Next(ext.Length)], rnd.Next(1000, 90_000_000), rnd.Next(1, 300));
            return s;
        }

        void LoadDemo(string state)
        {
            set = new Settings { Frozen = true, Place = "*", Changed = state == "empty" ? 0 : 4, Recent = new List<string> { @"D:\Photos\2024 summer", @"D:\Projects\website" } };
            DateTime now = DateTime.Now;
            Func<string, Store> bare = root => { var s = new Store(); s.Add(root, -1, 0, 0, Store.FFolder | Store.FRoot | ((int)Kind.Folder << 4)); return s; };
            demoReading = state == "reading";
            DateTime morning = now.Date.AddHours(9).AddMinutes(12);
            if (morning > now) morning = now.AddMinutes(-5);
            if (!demoReading)
                parts = new List<Part>
                {
                    new Part { Place = @"C:\", Store = bare(@"C:\"), ReadAt = morning },
                    new Part { Place = @"D:\", Store = DemoStore(), ReadAt = now.AddDays(-2), Hdd = true },
                    new Part { Place = @"E:\", Store = bare(@"E:\"), ReadAt = morning },
                };
            else
                parts = new List<Part>
                {
                    new Part { Place = @"C:\", Store = bare(@"C:\"), ReadAt = morning, Fresh = true },
                    new Part { Place = @"D:\", Store = DemoStore(), Hdd = true, Reader = new Reader(new string[0], false) },
                    new Part { Place = @"E:\", Store = bare(@"E:\"), ReadAt = morning, Fresh = true },
                    new Part { Place = @"F:\", Store = bare(@"F:\"), ReadAt = morning, Fresh = true },
                    new Part { Place = @"G:\", Store = bare(@"G:\"), Hdd = true, Waiting = true },
                };
            demoCount = demoReading ? 16_204_113 : 2_405_113;
            drivesForMenu = () => new List<MenuLine>
            {
                new MenuLine { Text = @"C:\  system", Note = Lang.F("{0} free", Fmt.Size(112L << 30)) },
                new MenuLine { Text = @"D:\  data", Note = Lang.F("{0} free", Fmt.Size(1_561_327_000_000)) },
                new MenuLine { Text = @"E:\  games", Note = Lang.F("{0} free", Fmt.Size(640L << 30)) },
            };
            ShowSettings();
            if (demoReading)
            {
                WorkText.Text = Words.Work(parts, demoCount, TimeSpan.FromMinutes(41));
                SweepMove.X = 260;
            }
            UpdateWorking();
            if (state != "empty")
            {
                Box.Text = "beach";
                debounce.Stop();
                Query q = Query.Parse(Box.Text, set.Kind, set.Size, set.Changed);
                Store[] st = parts.Select(p => p.Store).ToArray();
                Result r = Search.Run(st, q, SortOf(set.Sort), set.SortDown, CancellationToken.None);
                lastQuery = q;
                lastResult = r;
                Apply(MakeRows(st, new string[st.Length], r, q, DateTime.Now), q, r);
                if (rows.Count > 2) List.SelectedItem = rows[1];
                searchPending = false;
            }
            else Apply(new List<Row>(), Query.Parse(""), null);
            Say("");
        }

        // the duplicates view with made-up groups (nothing is read from this PC)
        void LoadDupDemo()
        {
            dupMode = true;
            ShowDupBtn();
            set.Size = 1;
            set.Changed = 0;
            ShowSettings();
            Box.Text = "";
            debounce.Stop();
            searchPending = false;
            lastQuery = Query.Parse("", 0, 1, 0);
            DateTime now = DateTime.UtcNow;
            Func<double, uint> ago = d => Store.Secs(now.AddDays(-d));
            Func<string, double, Kind, bool, DupCopy> copy = (path, days, kind, same) => new DupCopy { Part = 1, Path = path, Time = ago(days), Kind = kind, SameFile = same };
            var groups = new List<DupGroup>
            {
                new DupGroup { Proven = true, Size = 2_040_000_000, Distinct = 3, Copies = { copy(@"D:\Videos\sunset on the beach (4k).mov", 64, Kind.Video, false),
                    copy(@"D:\Backup\phone 2024\sunset on the beach (4k).mov", 120, Kind.Video, false), copy(@"D:\Downloads\old\sunset on the beach (4k).mov", 30, Kind.Video, false) } },
                new DupGroup { Proven = true, Size = 412_000_000, Distinct = 2, Copies = { copy(@"D:\Downloads\sunbeach-tycoon-setup.exe", 9, Kind.Program, false),
                    copy(@"D:\Games\installers\sunbeach-tycoon-setup.exe", 40, Kind.Program, false) } },
                new DupGroup { Proven = true, Size = 126_000_000, Distinct = 2, Copies = { copy(@"D:\Games\Sunbeach Tycoon\saves\level 3.sav", 2, Kind.Other, false),
                    copy(@"D:\Games\Sunbeach Tycoon\saves\level 3 (hard link).sav", 2, Kind.Other, true), copy(@"D:\Backup\saves\level 3.sav", 15, Kind.Other, false) } },
                new DupGroup { Proven = true, Size = 4_830_000, Distinct = 2, Copies = { copy(@"D:\Photos\2024 summer\holiday beach 001.jpg", 160, Kind.Picture, false),
                    copy(@"D:\Phone import\IMG_4410.jpg", 161, Kind.Picture, false) } },
            };
            var odd = AlignGroups();
            foreach (DupGroup g in odd.Skip(1)) g.Proven = false;           // some groups only likely yet ("not proven yet")
            groups.AddRange(odd);
            set.Size = 0;                                   // he chose "any size": the long-job hint shows
            ShowSettings();
            demoChecking = new DupChecker(new Store[0], new bool[0], lastQuery)
            {
                FilesDone = 1_204_331, FilesTotal = 13_578_084, FilesInPlace = 17_191_034, UniqueFiles = 3_612_950, BytesRead = 6_765_000_000, BytesTotal = 10_560_000_000_000, BytesSettled = 812_000_000_000,
                SetsTotal = 423_047, SetsDone = 61_280, Refused = 12, Started = DateTime.Now.AddSeconds(-44), FirstReadTicks = DateTime.UtcNow.AddSeconds(-41).Ticks,
                Now = new DupNow { Name = "film night.mkv", Copies = 3, Size = 45_097_156_608, Read = 16_686_000_000, Drive = @"D:\", Asked = true },
                VerifyTotal = 3, VerifyDone = 1, NotSame = 3, VerifyToRead = 9_600_000_000_000, VerifyStartBytes = 0, VerifyStartTicks = DateTime.UtcNow.AddSeconds(-41).Ticks
            };
            demoChecking.Done = true;
            demoChecking.DemoVerifying();
            demoChecking.Listed = true;
            var sorted = groups.OrderByDescending(g => g.Waste).ToList();
            openGroups.Add(GroupKey(sorted[0]));            // like his drawing: the first group open, the others closed
            ShowDupes(sorted, false, false);
            Say("");
            UpdateWorking();
        }

        // made-up groups for the alignment: names of very different lengths (5 letters, about 60, wide characters) and
        // numbers of different widths (9 and 1,240 copies; 4 KB and 1.90 GB). Closed: nothing of them is read.
        internal static List<DupGroup> AlignGroups()
        {
            uint t = Store.Secs(DateTime.UtcNow.AddDays(-30));
            Func<string, int, long, Kind, DupGroup> make = (name, copies, size, kind) =>
            {
                var g = new DupGroup { Proven = true, Size = size, Distinct = copies };
                for (int i = 0; i < copies; i++)
                    g.Copies.Add(new DupCopy { Part = 1, Path = @"D:\made up\" + (i % 2 == 0 ? "mods\\mod " + i : "backup " + i) + "\\" + name, Time = t, Kind = kind, Index = (ulong)i + 1 });
                return g;
            };
            return new List<DupGroup>
            {
                make("a.mkv", 9, 4_096, Kind.Video),
                make("the long name of a holiday video from the summer of 2024 v2.mp4", 2, 2_040_000_000, Kind.Video),
                make("夏の思い出 ビデオ 🎆.mp4", 3, 734_003_200, Kind.Video),
                make("texture_rock_02.dds", 1240, 122_880, Kind.Picture),
            };
        }

        // Finder.exe --shot <png> empty | results | reading | menu | update | duplicates | delete
        public void Shot(string png, string state)
        {
            OffScreen();
            LoadDemo(state == "menu" || state == "update" || state == "duplicates" || state == "delete" ? "results" : state);
            if (state == "duplicates" || state == "delete") LoadDupDemo();
            if (state == "delete")
            {
                // the question, as it shows for one copy of the open group (made up: nothing on this PC is asked about)
                demoChecking = null;
                checker = new DupChecker(new Store[0], new bool[0], lastQuery);       // made up: the quick looks are done, nothing verifying
                checker.Done = true;
                lastFullSpeed = 160.0 * 1024 * 1024;
                ShowVerifyButtons();
                Row copy = rows.Where(r => !r.IsHead).Skip(1).FirstOrDefault();
                if (copy != null)
                {
                    List.SelectedItems.Clear();
                    List.SelectedItem = copy;
                    DupCopy c = copy.Group.Copies.First(x => x.Path == copy.Path);
                    ShowQuestion(new List<KeyValuePair<DupGroup, DupCopy>> { new KeyValuePair<DupGroup, DupCopy>(copy.Group, c) }, false, "");
                }
                UpdateWorking();
                UpdateStatus();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 0;
                try
                {
                    UpdateLayout();
                    OnHeadSized(null, null);
                    UpdateLayout();
                    const double scale = 1.25;
                    int w = (int)(Root.ActualWidth * scale), h = (int)(Root.ActualHeight * scale);
                    var bmp = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(Root);
                    BitmapSource final = bmp;
                    if (state == "menu" || state == "update")
                    {
                        // the place menu, drawn where it opens (under the place button, its right edge on the button's);
                        // the update list, drawn above the button beside "update"
                        bool up = state == "update";
                        lastMenu = up ? UpdateMenuLines() : PlaceMenu();
                        Border menu = BuildMenu(lastMenu, up ? 330 : 300);
                        TextElement.SetFontFamily(menu, FontFamily);
                        TextElement.SetFontSize(menu, FontSize);
                        TextElement.SetForeground(menu, Foreground);
                        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        menu.Arrange(new Rect(menu.DesiredSize));
                        menu.UpdateLayout();
                        var mb = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * scale) + 1, (int)Math.Ceiling(menu.ActualHeight * scale) + 1, 96 * scale, 96 * scale, PixelFormats.Pbgra32);      // never a pixel short (round 3: its bottom edge was cut)
                        mb.Render(menu);
                        Point at = up ? UpdateMore.TranslatePoint(new Point(UpdateMore.ActualWidth, -8 - menu.ActualHeight), Root)
                                      : PlaceBtn.TranslatePoint(new Point(PlaceBtn.ActualWidth, PlaceBtn.ActualHeight + 3), Root);
                        var dv = new DrawingVisual();
                        using (DrawingContext dc = dv.RenderOpen())
                        {
                            dc.DrawImage(bmp, new Rect(0, 0, Root.ActualWidth, Root.ActualHeight));
                            dc.DrawImage(mb, new Rect(at.X - menu.ActualWidth, at.Y, menu.ActualWidth, menu.ActualHeight));
                        }
                        var all = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                        all.Render(dv);
                        final = all;
                    }
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(final));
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
            while (!what() && t.Elapsed.TotalSeconds < seconds) await Task.Delay(30);
            return what();
        }

        // wait until what was typed has been searched and shown
        async Task<bool> Settled(int before)
        {
            return await Until(() => applied > before && !searchPending && !debounce.IsEnabled, 20);
        }

        async Task<bool> ReadDone()
        {
            bool ok = await Until(() => !opening && !AnyReading && parts.All(p => !p.Saving) && !searchPending && !debounce.IsEnabled, 60);
            await Task.Delay(50);
            return ok && !searchPending;
        }

        string Names() { return string.Join(" | ", rows.Select(r => r.Name)); }

        // the window test: "verify all", and wait until it is done and drawn
        async Task VerifyEverything()
        {
            StartVerify(dupGroups.Where(g => !g.Proven).ToList());
            await Until(() => checker != null && !checker.Verifying && dupGroups.All(g => g.Proven), 30);
            await Until(() => checker != null && dupShown == Volatile.Read(ref checker.Version), 10);
        }

        // Finder.exe --uitest <folder> <resultFile> : the real window, off screen, with real folders and files the test makes
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            // what the window says is expected through Lang, so the same steps prove the English and the French window.
            // X fills a place whose value is not known; Cut = the words before it, Tail = the words after it
            const string X = "\u0001";
            Func<string, string> Cut = s => { int i = s.IndexOf('\u0001'); return i < 0 ? s : s.Substring(0, i); };
            Func<string, string> Tail = s => { int i = s.LastIndexOf('\u0001'); return i < 0 ? s : s.Substring(i + 1); };
            Func<string, string> Mid = s => { int a = s.IndexOf('\u0001') + 1, b = s.LastIndexOf('\u0001'); return b > a ? s.Substring(a, b - a) : s; };
            Func<string[], string> L = ws => string.Join(",", ws.Select(x => Lang.T(x)));
            Func<long, string> things = n => Fmt.Pl(n, Lang.T("{0} things in {1}", "one"), Lang.T("{0} things in {1}"), Fmt.N(n), X);
            var clock = Stopwatch.StartNew();
            try
            {
                string W = Path.GetFullPath(folder);
                if (!W.Contains("finder", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'finder' in its path (it gets wiped)");
                SelfTest.FreshTestFolder(W);
                Func<string, string> P = n => Path.Combine(W, n);
                string place = P("place");
                foreach (string d in new[] { @"place\photos", @"place\videos", @"place\music", @"place\docs", @"place\gone-soon", @"place\Windows", "data" }) Directory.CreateDirectory(P(d));
                File.WriteAllText(P(@"place\photos\holiday beach.jpg"), "picture");
                File.WriteAllText(P(@"place\photos\Beach party.png"), "picture 2");
                File.WriteAllBytes(P(@"place\videos\beach.mp4"), new byte[2 * 1024 * 1024 + 10]);
                File.WriteAllText(P(@"place\videos\clip.mp4"), "small video");
                File.WriteAllText(P(@"place\music\waves on the beach.mp3"), "sound");
                File.WriteAllText(P(@"place\docs\notes about beach.txt"), "notes");
                File.WriteAllText(P(@"place\docs\sunbeach.txt"), "sun");
                File.WriteAllText(P(@"place\docs\report.docx"), "report");
                File.WriteAllText(P(@"place\gone-soon\beach gone.txt"), "deleted during the test");
                File.WriteAllText(P(@"place\Windows\win.txt"), "left out");

                AppPaths.Use(P("data"));
                set = Settings.Load();
                ShowSettings();
                testWindowsDir = P(@"place\Windows");
                string clip = null;
                var opened = new List<string>();
                var shown = new List<string>();
                var started = new List<string>();
                Hooks.SetClipboard = t => clip = t;
                Hooks.Open = p => opened.Add(p);
                Hooks.ShowInFolder = ps => shown.AddRange(ps);
                HubLink.Starter = (exe, args) => started.Add(exe + " " + string.Join(" ", args.Select(a => "<" + a + ">")));
                HubLink.Exe = "";
                Drives.Seeks = p => true;               // every test place is "a hard disk" unless a check says otherwise
                Drives.DiskOf = p => -1;
                Drives.SerialOf = p => 7;
                Drives.Everywhere = () => new List<string>();

                OffScreen();
                await Task.Delay(50);
                check("starts empty: a clear empty state, nothing is read yet", EmptyHint.Visibility == Visibility.Visible && List.Visibility == Visibility.Collapsed
                    && EmptyTitle.Text == Lang.T("type a part of a name") && EmptyLine2.Text == Lang.T("drop a folder here to look only inside it") && parts.Count == 0
                    && (string)Box.Tag == Lang.T("type a part of a name"), EmptyTitle.Text);

                // 1. choose a place (the same call the menu's "a folder..." and a drop end in)
                SetPlace(place);
                int startedBefore = Reader.Started;
                check("a place is chosen: the button shows it and it is opening / reading", PlaceText.Text == Fmt.Middle(place, 34) && (opening || AnyReading), PlaceText.Text);
                bool read = await ReadDone();
                int expected = 1 + 5 + 9;          // the place itself, 5 folders (Windows left out), 9 files
                int count0 = parts.Count == 1 ? parts[0].Store.Count : -1;
                check("a place never read is read once; the system drive's Windows folder is left out", read && count0 == expected && StateTag.Text == Lang.T("[ ready ]") && Reader.Started == startedBefore + 1
                    && StatusText.Text.Contains(Lang.F("{0} things in {1}", Fmt.N(14), place)), count0 + " / " + StatusText.Text);
                check("the reading is kept: one file in the data folder; the status line says how old it is and that update renews it",
                    File.Exists(Store.FileFor(place)) && Directory.GetFiles(Store.IndexDir).Length == 1
                    && StatusText.Text.Contains(Lang.F("read today {0}", "")) && !StatusText.Text.Contains("renews"), StatusText.Text);

                // 2. typing finds, best first
                int before = applied;
                Box.Text = "beach";
                bool settled = await Settled(before);
                string want = "beach.mp4 | beach gone.txt | Beach party.png | holiday beach.jpg | notes about beach.txt | waves on the beach.mp3 | sunbeach.txt";
                check("typing finds: best matches first (the name itself, begins with, a word begins with, anywhere; shorter first)", settled && Names() == want, Names());
                check("the matched part of the name is brighter", rows.Count > 3 && rows[3].Pieces.Any(p => p.Brush == Ink.Accent && p.Text.Equals("beach", StringComparison.OrdinalIgnoreCase))
                    && rows[3].Pieces.Any(p => p.Brush == Ink.Text), rows.Count > 3 ? string.Join("/", rows[3].Pieces.Select(p => p.Text)) : "");
                check("the status line says how many", StatusText.Text.StartsWith(Lang.F("{0} found", Fmt.N(7)) + "  ·  " + Cut(things(14))), StatusText.Text);
                check("the list shows, the empty state hides", List.Visibility == Visibility.Visible && EmptyHint.Visibility == Visibility.Collapsed && HeadRow.Visibility == Visibility.Visible, "");

                // 3. a filter narrows them (through its menu, as a click does)
                before = applied;
                OnKindBtn(KindBtn, null);
                bool picked = Pick(Lang.T("pictures"));
                await Settled(before);
                check("the kind filter narrows to pictures, and its button lights up", picked && Names() == "Beach party.png | holiday beach.jpg" && (string)KindBtn.Content == Lang.T("pictures") + "  ▾"
                    && KindBtn.Foreground == Ink.Accent, Names() + " / " + KindBtn.Content);
                before = applied;
                OnKindBtn(KindBtn, null);
                Pick(Lang.T("anything"));
                await Settled(before);
                before = applied;
                Box.Text = "";
                await Settled(before);
                before = applied;
                OnSizeBtn(SizeBtn, null);
                Pick(Lang.T("over 1 MB"));
                await Settled(before);
                check("nothing typed, a filter on: the filter alone gives results", Names() == "beach.mp4" && StatusText.Text.StartsWith(Fmt.Pl(1, Lang.T("{0} found", "one"), Lang.T("{0} found"), Fmt.N(1))), Names());
                before = applied;
                OnSizeBtn(SizeBtn, null);
                Pick(Lang.T("any size"));
                await Settled(before);
                check("filters off and nothing typed: the empty state again", EmptyHint.Visibility == Visibility.Visible && EmptyTitle.Text == Lang.T("type a part of a name"), EmptyTitle.Text);

                // 4. sort by a column: click, again (turned round), a third time (best first again)
                before = applied;
                Box.Text = "beach";
                await Settled(before);
                before = applied;
                HeadSize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                bool bigFirst = rows.Count == 7 && rows[0].Name == "beach.mp4" && rows.Zip(rows.Skip(1), (a, b) => a.Size >= b.Size).All(x => x) && ((string)HeadSize.Content).Contains("▼");
                before = applied;
                HeadSize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                bool smallFirst = rows.Count == 7 && rows.Zip(rows.Skip(1), (a, b) => a.Size <= b.Size).All(x => x) && rows[6].Name == "beach.mp4";
                before = applied;
                HeadSize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                check("a size header click sorts biggest first, again smallest first, a third time best first", bigFirst && smallFirst && Names() == want && set.Sort == "", Names());
                before = applied;
                HeadName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                var byName = rows.Select(r => r.Name).ToList();
                check("sort by name: a to z, upper/lower case mixed", byName.SequenceEqual(byName.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) && ListLegend.Text == Lang.F("results  ·  {0}", Lang.T("by name, a to z")), string.Join(" | ", byName));
                before = applied;
                HeadName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                before = applied;
                HeadName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);

                // 5. select rows, copy their paths through the hook
                Func<string, Row> row = n => rows.First(r => r.Name == n);
                List.SelectedItems.Clear();
                List.SelectedItems.Add(row("beach.mp4"));
                List.SelectedItems.Add(row("holiday beach.jpg"));
                bool handled = HandleKey(Key.C, ModifierKeys.Control, false);
                check("several rows selected, ctrl+c copies their paths (list order, one per line)", handled && clip == P(@"place\videos\beach.mp4") + "\r\n" + P(@"place\photos\holiday beach.jpg")
                    && SayText.Text.Contains(Lang.F("{0} paths copied", Fmt.N(2))), clip ?? "(nothing)");

                // 6. open and show in its folder, through the hooks
                List.SelectedItems.Clear();
                List.SelectedItem = row("notes about beach.txt");
                HandleKey(Key.Enter, ModifierKeys.None, false);
                HandleKey(Key.Enter, ModifierKeys.Control, false);
                check("enter opens it, ctrl+enter shows it in its folder", opened.Count == 1 && opened[0] == P(@"place\docs\notes about beach.txt") && shown.Count == 1 && shown[0] == opened[0],
                    string.Join(",", opened) + " / " + string.Join(",", shown));
                List.SelectedItems.Clear();
                opened.Clear();
                HandleKey(Key.Enter, ModifierKeys.None, true);
                check("enter in the box opens the first result", opened.Count == 1 && opened[0] == P(@"place\videos\beach.mp4"), string.Join(",", opened));
                List.SelectedItems.Clear();
                List.SelectedItem = row("notes about beach.txt");
                var menu = RowMenuLines();
                check("right-click menu outside the hub: open, show, copy, and no send-to lines", string.Join(",", menu.Select(m => m.Text)) == L(new[] { "open", "show in its folder", "copy the path" }), string.Join(",", menu.Select(m => m.Text)));

                // 7. inside the hub: send to the other tools (the start is hooked: nothing runs)
                string fake = P(@"hub\Underscore.exe");
                HubLink.Exe = fake;
                List.SelectedItems.Clear();
                List.SelectedItem = row("beach.mp4");
                menu = RowMenuLines();
                string one = string.Join(",", menu.Where(m => !m.Line).Select(m => m.Text));
                bool sent = Pick2(menu, Lang.T("convert…"));
                check("inside the hub, one video: rename, copy or move, compress, convert, edit (no folder size)", one == L(new[] { "open", "show in its folder", "copy the path", "rename…", "copy or move…", "pack…", "convert…", "edit…" }), one);
                check("convert… starts the hub with --tool morpher and the path", sent && started.Count == 1 && started[0] == fake + " <--tool> <morpher> <" + P(@"place\videos\beach.mp4") + ">", started.FirstOrDefault() ?? "");
                List.SelectedItems.Add(row("holiday beach.jpg"));
                string two = string.Join(",", RowMenuLines().Where(m => !m.Line).Select(m => m.Text));
                List.SelectedItems.Clear();
                List.SelectedItem = row("notes about beach.txt");
                string doc = string.Join(",", RowMenuLines().Where(m => !m.Line).Select(m => m.Text));
                check("two pictures/videos: no edit (one at a time); a document: no convert, no edit", two == L(new[] { "open them", "show in its folder", "copy the paths", "rename…", "copy or move…", "pack…", "convert…" })
                    && doc == L(new[] { "open", "show in its folder", "copy the path", "rename…", "copy or move…", "pack…" }), two + " / " + doc);
                before = applied;
                Box.Text = "videos";
                await Settled(before);
                List.SelectedItem = rows.FirstOrDefault(r => r.Name == "videos");
                menu = RowMenuLines();
                string fold = string.Join(",", menu.Where(m => !m.Line).Select(m => m.Text));
                started.Clear();
                bool sized = Pick2(menu, Lang.T("size of this folder…"));
                check("a folder: size of this folder… hands it to sizer", fold == L(new[] { "open", "show in its folder", "copy the path", "rename…", "copy or move…", "pack…", "size of this folder…" })
                    && sized && started.Count == 1 && started[0] == fake + " <--tool> <sizer> <" + P(@"place\videos") + ">", fold + " / " + started.FirstOrDefault());
                HubLink.Exe = "";

                // 8. a file deleted behind its back
                before = applied;
                Box.Text = "beach gone";
                await Settled(before);
                File.Delete(P(@"place\gone-soon\beach gone.txt"));
                opened.Clear();
                List.SelectedItem = rows.FirstOrDefault();
                HandleKey(Key.Enter, ModifierKeys.None, false);
                check("a thing deleted behind its back: not opened, the row is dimmed, the status line says so", rows.Count == 1 && opened.Count == 0 && rows[0].Gone && rows[0].RowOpacity < 1
                    && SayText.Text.Contains(Lang.F("\"{0}\" is not there any more: it was moved or deleted (\"update\" reads the place again)", "beach gone.txt")) && (rows[0].From.Flags(rows[0].Id) & Store.FGone) != 0, SayText.Text);

                // 9. keyboard basics
                before = applied;
                Box.Text = "beach";
                await Settled(before);
                List.SelectedItems.Clear();
                HandleKey(Key.Down, ModifierKeys.None, true);
                check("down from the box goes into the list (first row)", List.SelectedIndex == 0, List.SelectedIndex.ToString());
                before = applied;
                bool typed = HandleTyped("x");
                await Settled(before);
                check("typing while the list has the keyboard goes back to the box", typed && Box.Text == "beachx", Box.Text);
                before = applied;
                HandleKey(Key.Escape, ModifierKeys.None, true);
                await Settled(before);
                bool second = HandleKey(Key.Escape, ModifierKeys.None, true);
                check("esc empties the box; a second esc does nothing harmful", Box.Text == "" && second && EmptyHint.Visibility == Visibility.Visible, Box.Text);
                before = applied;
                Box.Text = "zzqqxx";
                await Settled(before);
                check("nothing found says so, with what to try", EmptyHint.Visibility == Visibility.Visible && EmptyTitle.Text == Lang.T("nothing found")
                    && EmptyLine2.Text == Lang.F("looked in {0}  ·  try fewer words, or look everywhere", place), EmptyTitle.Text + " / " + EmptyLine2.Text);

                // 10. dropping a folder: look only inside it
                DropPaths(new[] { P(@"place\photos") });
                read = await ReadDone();
                before = applied;
                Box.Text = "beach";
                await Settled(before);
                check("a dropped folder becomes the place; only what is inside it is found", read && set.Place == P(@"place\photos") && Names() == "Beach party.png | holiday beach.jpg", Names());

                // 11. settings written and read back
                before = applied;
                HeadTime.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settled(before);
                before = applied;
                OnTimeBtn(TimeBtn, null);
                Pick(Lang.T("this year"));
                await Settled(before);
                Settings back = Settings.Load();
                check("settings are written: the place, the last places, the sort and the filters", back.Place == P(@"place\photos") && back.Recent.Count >= 2 && back.Recent[0] == P(@"place\photos")
                    && back.Recent.Contains(place) && back.Sort == "changed" && back.SortDown && back.Changed == 4 && File.Exists(Settings.FilePath), File.ReadAllText(Settings.FilePath).Replace("\r\n", " "));
                var other = new MainWindow();
                string otherTime = (string)other.TimeBtn.Content, otherPlace = other.PlaceText.Text;
                other.Close();
                check("and read back by a new window (the place; the filters start off at every start: a forgotten filter hides things)", otherTime == Lang.T("any time") + "  ▾" && otherPlace == Fmt.Middle(P(@"place\photos"), 34), otherTime + " / " + otherPlace);
                var menuLines = PlaceMenu();
                check("the place menu: drives, a folder…, the last places, everywhere", menuLines.Any(m => m.Text == Lang.T("a folder…")) && menuLines.Any(m => m.Text == Lang.T("everywhere"))
                    && menuLines.Any(m => m.Header && m.Text == Lang.T("last places")) && menuLines.Any(m => m.On && m.Text == Fmt.Middle(P(@"place\photos"), 52)), string.Join(",", menuLines.Select(m => m.Text)));

                // ---------------------------------------------------------------- read once, kept, renewed only by "update"
                var click = new RoutedEventArgs(Button.ClickEvent);
                set.Sort = "";
                SetFilter(0, 0, 0);
                SetPlace(place);
                await ReadDone();
                before = applied;
                Box.Text = "beach";
                await Settled(before);
                var mine = rows.Select(r => r.Name).OrderBy(n => n).ToList();
                int s0 = Reader.Started;
                var win2 = new MainWindow();
                win2.OffScreen();
                win2.Begin(null);
                await win2.Until(() => !win2.opening && win2.parts.Count == 1 && !win2.searchPending, 20);
                int b2 = win2.applied;
                win2.Box.Text = "beach";
                await win2.Settled(b2);
                var theirs = win2.rows.Select(r => r.Name).OrderBy(n => n).ToList();
                check("a second window loads the kept reading and finds at once: nothing is read", Reader.Started == s0 && mine.Count > 0 && theirs.SequenceEqual(mine)
                    && win2.parts[0].ReadAt.Date == DateTime.Today && win2.StatusText.Text.Contains(Lang.F("read today {0}", "")), string.Join(" | ", theirs) + " / readings started: " + (Reader.Started - s0));
                win2.Close();

                Drives.Seeks = p => false;
                s0 = Reader.Started;
                SetPlace(place);
                await ReadDone();
                await Task.Delay(400);
                check("nothing is read again by itself, not even on an SSD: the kept reading is used until \"update\"", Reader.Started == s0 && !parts[0].Fresh && parts[0].ReadAt.Date == DateTime.Today
                    && StatusText.Text.Contains(Lang.F("read today {0}", "")) && !StatusText.Text.Contains("hard disk") && !StatusText.Text.Contains("renews"), StatusText.Text);
                Drives.Seeks = p => true;

                // update: the old reading is searched until the new one is complete; then swapped in and kept
                File.WriteAllText(P(@"place\docs\beach new.txt"), "new");
                File.Delete(P(@"place\docs\notes about beach.txt"));
                Reader.Hold = new ManualResetEventSlim(false);           // the new reading waits here until the old one was searched
                s0 = Reader.Started;
                UpdateBtn.RaiseEvent(click);
                bool stopShown = (string)UpdateBtn.Content == Lang.T("stop") && parts[0].Replace;
                before = applied;
                RunSearch();
                await Settled(before);
                bool oldStill = rows.Any(r => r.Name == "notes about beach.txt") && !rows.Any(r => r.Name == "beach new.txt");
                Reader.Hold.Set();
                Reader.Hold = null;
                await ReadDone();
                before = applied;
                RunSearch();
                await Settled(before);
                DateTime at;
                string why;
                Store kept = Store.Load(Store.FileFor(place), place, 7, false, out at, out why);
                var keptNames = kept == null ? new List<string>() : Enumerable.Range(0, kept.Count).Select(i => kept.Name(i).ToString()).ToList();
                check("update: the button says stop while it reads, and the old reading is searched meanwhile", stopShown && oldStill && Reader.Started == s0 + 1, Names());
                check("then the new reading is swapped in and replaces the kept one", rows.Any(r => r.Name == "beach new.txt") && !rows.Any(r => r.Name == "notes about beach.txt")
                    && keptNames.Contains("beach new.txt") && !keptNames.Contains("notes about beach.txt") && (string)UpdateBtn.Content == Lang.T("update") && parts[0].Fresh, why + " / " + Names());

                // stop: the old reading is kept as it was
                long fileTime = File.GetLastWriteTimeUtc(Store.FileFor(place)).Ticks;
                Reader.Hold = new ManualResetEventSlim(false);           // the reading is held: the stop surely comes in the middle
                UpdateBtn.RaiseEvent(click);
                Reader held = parts[0].Reader;
                UpdateBtn.RaiseEvent(click);
                await Until(() => held == null || held.Ended, 15);
                Reader.Hold = null;
                await Until(() => !AnyReading, 15);
                check("stop: the reading ends at once and what was read before is kept as it was", held != null && held.Ended && !held.Complete && !AnyReading
                    && File.GetLastWriteTimeUtc(Store.FileFor(place)).Ticks == fileTime
                    && SayText.Text.Contains(Lang.T("stopped: what was read before is kept as it was")) && rows.Any(r => r.Name == "beach new.txt") && (string)UpdateBtn.Content == Lang.T("update"), SayText.Text);

                // a first reading that was stopped is not kept as if it were complete
                Directory.CreateDirectory(P(@"fresh\a"));
                File.WriteAllText(P(@"fresh\a\x.txt"), "x");
                Reader.Hold = new ManualResetEventSlim(false);
                SetPlace(P("fresh"));
                await Until(() => !opening && parts.Count == 1 && parts[0].Reader != null, 15);
                Reader first = parts.Count == 1 ? parts[0].Reader : null;
                UpdateBtn.RaiseEvent(click);
                await Until(() => first == null || first.Ended, 15);
                Reader.Hold = null;
                await Until(() => !AnyReading, 15);
                check("a first reading that was stopped is not kept (it is read again the next time)", !File.Exists(Store.FileFor(P("fresh"))) && !AnyReading, "");

                // everywhere = the drives' kept readings together; different drives side by side; one hard disk one part at a time
                string d1 = P(@"drives\one"), d2 = P(@"drives\two");
                Directory.CreateDirectory(Path.Combine(d1, "alpha"));
                Directory.CreateDirectory(Path.Combine(d2, "bravo"));
                File.WriteAllText(Path.Combine(d1, @"alpha\shared.txt"), "1");
                File.WriteAllText(Path.Combine(d1, @"alpha\alpha one.txt"), "1");
                File.WriteAllText(Path.Combine(d2, @"bravo\shared.txt"), "2");
                File.WriteAllText(Path.Combine(d2, @"bravo\bravo two.txt"), "2");
                Drives.Everywhere = () => new List<string> { d1, d2 };
                Drives.DiskOf = p => p.StartsWith(d1, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
                Reader.SlowDownMs = 150;
                SetPlace("*");
                await Until(() => !opening, 10);
                bool together = parts.Count == 2 && parts.All(p => p.Reader != null && p.Reader.Threads == Drives.HddWorkers) && parts[0].Batch == parts[1].Batch;
                string work = WorkText.Text;
                Reader.SlowDownMs = 0;
                await ReadDone();
                before = applied;
                Box.Text = "shared";
                await Settled(before);
                check("everywhere: two drives read side by side (each with its own 2 workers), kept as one file each, searched as one", together && File.Exists(Store.FileFor(d1))
                    && File.Exists(Store.FileFor(d2)) && rows.Count == 2 && rows.Select(r => r.Folder).Distinct().Count() == 2 && StatusText.Text.Contains(Fmt.Pl(Things(), Lang.T("{0} things everywhere", "one"), Lang.T("{0} things everywhere"), Fmt.N(Things()))), Names() + " / " + StatusText.Text);
                check("while reading, the line says which drives are read now, and the time so far", work.StartsWith(Cut(Lang.F("reading {0}", X))) && work.Contains(Lang.F("{0} (a slow drive)", Fmt.Middle(d1, 40)))
                    && work.Contains(Lang.F("{0} (a slow drive)", Fmt.Middle(d2, 40))) && work.EndsWith(" s"), work);
                Drives.DiskOf = p => 5;
                SetPlace("*");
                await ReadDone();
                Reader.SlowDownMs = 150;
                UpdateParts(parts);
                bool oneAtATime = parts.Count(p => p.Reader != null) == 1 && parts.Count(p => p.Waiting) == 1;
                string work2 = WorkText.Text;
                Reader.SlowDownMs = 0;
                await ReadDone();
                check("two parts of ONE hard disk are read one after the other (the line says 1 left)", oneAtATime && work2.Contains(Fmt.Pl(1, Lang.T("{0} left", "one"), Lang.T("{0} left"), 1)) && parts.All(p => p.Fresh && p.Reader == null), work2);

                // the small list beside "update": one drive alone
                OnUpdateMore(UpdateMore, null);
                var ul = lastMenu;
                bool listOk = UpdateMore.Visibility == Visibility.Visible && ul.Any(m => m.Text == Lang.T("everything")) && ul.Any(m => m.Text == Lang.F("{0}  a slow drive", d1) && m.Note.StartsWith(Lang.F("read today {0}", "")));
                Reader.SlowDownMs = 150;
                bool pickedOne = Pick(Lang.F("{0}  a slow drive", d2));
                bool justOne = parts.First(p => p.Place == d2).Reader != null && parts.First(p => p.Place == d1).Reader == null;
                Reader.SlowDownMs = 0;
                await ReadDone();
                check("the list beside update: everything, or one drive with how old its reading is; one drive is read alone", listOk && pickedOne && justOne,
                    string.Join(", ", ul.Where(m => !m.Line).Select(m => m.Text + "=" + m.Note)));

                // a drive not plugged in keeps its kept reading, dimmed
                Directory.Move(d2, P(@"drives\two-away"));
                s0 = Reader.Started;
                SetPlace("*");
                await ReadDone();
                before = applied;
                Box.Text = "bravo two";
                await Settled(before);
                Row off = rows.FirstOrDefault();
                opened.Clear();
                if (off != null) { List.SelectedItem = off; HandleKey(Key.Enter, ModifierKeys.None, false); }
                check("a drive not plugged in: its kept reading is still searched, its rows dimmed, opening and the status line say so", Reader.Started == s0 && off != null
                    && off.OfflinePlace == d2 && off.RowOpacity < 1 && !off.Gone && opened.Count == 0 && SayText.Text.Contains(Lang.F("{0} is not there any more", d2))
                    && StatusText.Text.Contains(Lang.F("{0} is not there", Fmt.Middle(d2, 40)) + " (" + Lang.F("read today {0}", "")), StatusText.Text + " / " + SayText.Text);
                Directory.Move(P(@"drives\two-away"), d2);

                // a damaged kept reading is never trusted: that drive is read afresh
                string f1 = Store.FileFor(d1);
                byte[] whole = File.ReadAllBytes(f1);
                File.WriteAllBytes(f1, whole.Take(whole.Length - 40).ToArray());
                s0 = Reader.Started;
                SetPlace("*");
                await ReadDone();
                check("a kept reading cut short is not trusted: that drive alone is read again and kept again", Reader.Started == s0 + 1 && parts.First(p => p.Place == d1).Fresh
                    && !parts.First(p => p.Place == d2).Fresh && Store.Load(f1, d1, 7, false, out at, out why) != null, why);

                // ---------------------------------------------------------------- duplicates (2026-12-12)
                string dp = P("dupplace");
                Func<string, string> DP = n => { string f = Path.Combine(dp, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
                var rnd = new Random(77);
                byte[] vid = new byte[1_500_000], pic = new byte[1_200_000], otherBytes = new byte[1_500_000], small = new byte[10_000];
                rnd.NextBytes(vid); rnd.NextBytes(pic); rnd.NextBytes(otherBytes); rnd.NextBytes(small);
                File.WriteAllBytes(DP(@"docs\holiday video.mp4"), vid);
                File.WriteAllBytes(DP(@"backup\holiday video (copy).mp4"), vid);
                File.WriteAllBytes(DP(@"old\clip.mp4"), vid);
                File.SetLastWriteTime(DP(@"old\clip.mp4"), DateTime.Now.AddDays(-10));
                File.WriteAllBytes(DP(@"pics\big photo.jpg"), pic);
                File.WriteAllBytes(DP(@"phone\IMG_0001.jpg"), pic);
                File.WriteAllBytes(DP(@"docs\other.bin"), otherBytes);
                File.WriteAllBytes(DP(@"docs\small a.txt"), small);
                File.WriteAllBytes(DP(@"docs\small b.txt"), small);
                Drives.Seeks = p => true;
                SetPlace(dp);
                await ReadDone();
                before = applied;
                Box.Text = "";
                await Settled(before);
                DupChecker.SlowDownMs = 150;
                DupBtn.RaiseEvent(click);
                bool firstTime = dupMode && set.Size == 1 && (string)SizeBtn.Content == Lang.T("over 1 MB") + "  ▾" && SayText.Text.Contains(Lang.T("over 1 MB")) && DupBtn.Foreground == Ink.Accent && set.DupSeen;
                string checkingAt = Cut(Lang.F("checking {0}  ({1} copies, {2} each)", X, "", "")), quickAt = Cut(Lang.F("a quick look at {0}  ({1} copies, {2} each)", X, "", ""));
                string copiesEach = Mid(Lang.F("checking {0}  ({1} copies, {2} each)", "", X, X));
                await Until(() => WorkText.Text.StartsWith(checkingAt) || WorkText.Text.StartsWith(quickAt), 15);
                string dupWork = WorkText.Text, dupNote = WorkNote.Text;
                string tagWhile = StateTag.Text, btnWhile = (string)UpdateBtn.Content;
                DupChecker.SlowDownMs = 0;
                await Until(() => checker != null && checker.Done && dupDoneShown == checker, 60);
                await VerifyEverything();
                check("duplicates on: the first time it sets \"over 1 MB\" and says so; the switch lights up", firstTime, SayText.Text);
                check("while it proves: the line names the file it is on and its drive, the note says what the numbers are, the state says checking, the button stops it",
                    (dupWork.StartsWith(checkingAt) || dupWork.StartsWith(quickAt)) && dupWork.Contains(copiesEach) && dupWork.Contains(Tail(Lang.F("{0} read", X)) + "  ·  ") && dupWork.Contains(Path.GetPathRoot(dp))
                    && dupNote.StartsWith(Cut(Lang.F("{0} of {1} files share their size with another  ·  at most {2} to read", Fmt.N(6), Fmt.N(6), X))) && tagWhile == Lang.T("[ checking ]") && btnWhile == Lang.T("stop"),
                    dupWork + " / " + dupNote + " / " + tagWhile + " / " + btnWhile);
                var heads = rows.Where(r => r.IsHead).ToList();
                Func<Row, string> text = r => string.Concat((r.IsHead ? r.HeadPieces : r.Pieces).Select(x => x.Text));
                string head1 = heads.Count > 0 ? text(heads[0]) : "";
                check("the groups: biggest waste first, a header line with the names, the size, the copies and what could be freed",
                    heads.Count == 2 && head1 == Lang.F("{0} names", 3) && heads[0].HeadCopies == "3" && heads[0].HeadSize == Fmt.Size(1_500_000) && heads[0].HeadFreed == Fmt.Size(3_000_000)
                    && text(heads[1]) == Lang.F("{0} names", 2) && heads[1].HeadCopies == "2" && heads[1].HeadSize == Fmt.Size(1_200_000) && heads[1].HeadFreed == Fmt.Size(1_200_000),
                    head1 + " | " + (heads.Count > 1 ? text(heads[1]) : ""));
                // closed at first: only the header lines (one per duplicated file); a click opens exactly that group
                string legendClosed = ListLegend.Text;
                bool allClosed = rows.Count == 2 && rows.All(r => r.IsHead && r.Triangle == "▽") && OpenAllBtn.IsEnabled && (string)OpenAllBtn.Content == Lang.T("open all");
                ClickHead(rows[0]);
                string afterOne = string.Join(",", rows.Select(r => r.IsHead ? (r.Open ? "[open]" : "[closed]") : r.Name));
                bool oneOpen = rows.Count == 5 && rows[0].IsHead && rows[0].Open && rows[0].Triangle == "▼" && rows.Skip(1).Take(3).All(r => !r.IsHead && r.Group == rows[0].Group)
                    && rows[4].IsHead && !rows[4].Open && rows[4].Triangle == "▽" && List.SelectedItem == rows[0];
                ClickHead(rows[0]);
                bool closedAgain = rows.Count == 2 && rows.All(r => r.IsHead && !r.Open);
                check("every group starts closed (only its header line, an outlined triangle); a click opens exactly that group (filled triangle), a second click closes it",
                    allClosed && oneOpen && closedAgain, afterOne);
                ClickHead(rows[0]);
                ClickHead(rows.Last(r => r.IsHead));
                bool twoOpen = rows.Count == 7 && rows.Count(r => r.IsHead && r.Open) == 2 && (string)OpenAllBtn.Content == Lang.T("close all");
                OpenAllBtn.RaiseEvent(click);
                bool allShut = rows.Count == 2 && (string)OpenAllBtn.Content == Lang.T("open all");
                OpenAllBtn.RaiseEvent(click);
                bool allOpen = rows.Count == 7 && rows.Where(r => r.IsHead).All(r => r.Open);
                check("two groups open at once; \"close all\" / \"open all\" flips them all; the sums on top never change", twoOpen && allShut && allOpen && ListLegend.Text == legendClosed, ListLegend.Text);
                OpenAllBtn.RaiseEvent(click);
                int openedBefore = opened.Count;
                List.SelectedItem = rows[0];
                HandleKey(Key.Right, ModifierKeys.None, false);
                bool rightOpens = rows[0].Open && rows.Count == 5;
                List.SelectedItem = rows[2];
                HandleKey(Key.Left, ModifierKeys.None, false);
                bool leftUp = List.SelectedItem == rows[0];
                HandleKey(Key.Left, ModifierKeys.None, false);
                bool leftCloses = !rows[0].Open && rows.Count == 2;
                HandleKey(Key.Enter, ModifierKeys.None, false);
                bool enterOpens = rows[0].Open && rows.Count == 5 && opened.Count == openedBefore;
                check("keys: Right opens a group, Left on a copy goes up to its header line, Left there closes it, Enter opens it", rightOpens && leftUp && leftCloses && enterOpens,
                    rightOpens + " " + leftUp + " " + leftCloses + " " + enterOpens);
                var hm = HeadMenuLines(rows[0]);
                string hmText = string.Join(",", hm.Where(m => !m.Line).Select(m => m.Text));
                shown.Clear();
                bool showOldest = Pick2(hm, Lang.T("show the oldest copy in its folder")) && shown.Count == 1 && shown[0] == DP(@"old\clip.mp4");
                check("right-click on a header line: close, open all, show the oldest copy in its folder", hmText == L(new[] { "close", "open all", "show the oldest copy in its folder" }) && showOldest
                    && hm.Any(m => m.Note == Lang.T("left", "key")), hmText);
                OpenAllBtn.RaiseEvent(click);
                var copies = rows.Where(r => !r.IsHead).ToList();
                check("one line per copy; the oldest one marked; a different file of the same size and the small files are not there", copies.Count == 5
                    && copies.Count(r => text(r).EndsWith(Lang.T("   oldest"))) == 2 && text(copies.First(r => r.Name == "clip.mp4")).EndsWith(Lang.T("   oldest"))
                    && !rows.Any(r => r.Name == "other.bin" || r.Name.StartsWith("small")), string.Join(" | ", copies.Select(text)));
                check("on top: how many groups are proven and how much could be freed", ListLegend.Text == Lang.N(2, "{0} group proven  ·  {1} could be freed", "{0} groups proven  ·  {1} could be freed", Fmt.N(2), Fmt.Size(4_200_000))
                    && List.Visibility == Visibility.Visible && StateTag.Text == Lang.T("[ ready ]") && (string)UpdateBtn.Content == Lang.T("update"), ListLegend.Text);
                List.SelectedItems.Clear();
                List.SelectedItem = rows.First(r => r.IsHead);
                bool headNotAThing = SelectedRows().Count == 0 && List.SelectedItem is Row sh && sh.IsHead;
                List.SelectedItem = copies.First(r => r.Name == "clip.mp4");
                opened.Clear();
                clip = null;
                HandleKey(Key.Enter, ModifierKeys.None, false);
                HandleKey(Key.C, ModifierKeys.Control, false);
                check("a header line can be selected but is not a thing; a copy opens and copies its path like a search result (nothing is deleted)", headNotAThing && opened.Count == 1
                    && opened[0] == DP(@"old\clip.mp4") && clip == opened[0] && File.Exists(DP(@"old\clip.mp4")), string.Join(",", opened));
                before = applied;
                Box.Text = ".jpg";
                await Settled(before);
                await Until(() => checker != null && checker.Done && dupDoneShown == checker, 30);
                check("the box narrows what is checked (.jpg: only the pictures; that group stays open); proven before, so nothing is read", rows.Count(r => r.IsHead) == 1 && rows.Count(r => !r.IsHead) == 2
                    && checker.BytesRead == 0, ListLegend.Text);
                before = applied;
                Box.Text = "";
                await Settled(before);
                await Until(() => checker != null && checker.Done && dupDoneShown == checker, 30);

                // a stop keeps what is proven: a new pair (read with update), checked slowly, stopped
                byte[] more = new byte[1_100_000];
                rnd.NextBytes(more);
                File.WriteAllBytes(DP(@"more\a.bin"), more);
                File.WriteAllBytes(DP(@"more\b.bin"), more);
                DupChecker.SlowDownMs = 400;
                UpdateParts(parts);
                await Until(() => checker != null && !checker.Done && checker.Listed && checker.SetsTotal == 3 && checker.SetsDone >= 2, 30);
                UpdateBtn.RaiseEvent(click);
                DupChecker.SlowDownMs = 0;
                await Until(() => checker.Done && dupDoneShown == checker, 30);
                check("stop while proving: what was proven stays, the rest is not shown, the status line says how many sets were not checked",
                    checker.Stopped && rows.Count(r => r.IsHead) == 2 && !rows.Any(r => r.Name == "a.bin") && StatusText.Text.Contains(Lang.N(1, "stopped: {0} set not checked", "stopped: {0} sets not checked", Fmt.N(1)))
                    && rows.Count(r => !r.IsHead) == 5 && rows.Where(r => r.IsHead).All(r => r.Open)          // what was open stays open while the list is made again
                    && SayText.Text.Contains(Lang.T("stopped: what is proven so far stays")), StatusText.Text);

                // off: back to searching; on again: the size filter he chose stays as it is
                DupBtn.RaiseEvent(click);
                before = applied;
                Box.Text = "holiday";
                await Settled(before);
                bool backToSearch = !dupMode && rows.Count == 2 && !rows.Any(r => r.IsHead) && ListLegend.Text.StartsWith(Lang.T("results"));
                SetFilter(-1, 0, -1);
                Say("");
                DupBtn.RaiseEvent(click);
                await Until(() => checker != null && checker.Done && dupDoneShown == checker, 30);
                check("off: the search results are back; on again: the size filter stays \"any size\" (only the first time sets it)", backToSearch && dupMode && set.Size == 0
                    && !SayText.Text.Contains(Lang.T("over 1 MB")) && Settings.Load().DupSeen && rows.Any(r => r.IsHead), ListLegend.Text);

                // ---------------------------------------------------------------- the header lines are a table (2026-12-12)
                StopDupes();
                await Until(() => checker == null || checker.Done, 10);
                openGroups.Clear();
                ShowDupes(AlignGroups(), true, false);
                List.UpdateLayout();
                var cols = new List<double[]>();
                foreach (Row h in rows.Where(r => r.IsHead))
                {
                    var item = List.ItemContainerGenerator.ContainerFromItem(h) as ListBoxItem;
                    if (item == null) continue;
                    var x = new double[5];
                    var todo = new Stack<DependencyObject>();
                    todo.Push(item);
                    while (todo.Count > 0)
                    {
                        DependencyObject d = todo.Pop();
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) todo.Push(VisualTreeHelper.GetChild(d, i));
                        var tb = d as TextBlock;
                        int k = tb == null ? -1 : Array.IndexOf(new[] { "hn", "hc", "hs", "hf", "ht" }, tb.Tag as string);
                        if (k >= 0) x[k] = tb.TranslatePoint(new Point(k == 0 ? 0 : tb.ActualWidth, 0), List).X;
                    }
                    cols.Add(x);
                }
                bool aligned = cols.Count == 4 && Enumerable.Range(0, 5).All(k => cols.Max(c => c[k]) - cols.Min(c => c[k]) < 0.6 && cols.Min(c => c[k]) > 0);
                check("the header lines are a table: the name starts, and copies / size / could be freed / the triangle end, at the same place on every line (5 to 60 letters, wide characters; 9 and 1,240 copies; 4 KB and 1.90 GB)",
                    aligned && HeadFolder.Content is Panel hp && string.Join("|", hp.Children.OfType<TextBlock>().Select(z => z.Text)) == Lang.T("copies") + "|" + Lang.T("folder  ·  changed")
                    && (string)HeadSize.Content == Lang.T("size") && (string)HeadTime.Content == Lang.T("could be freed") && rows.All(r => r.IsHead)
                    && rows.Any(r => r.HeadCopies == Fmt.N(1240)) && rows.Any(r => r.HeadSize == Fmt.Size(4_096)), string.Join(" | ", cols.Select(c => string.Join(",", c.Select(v => v.ToString("0"))))));

                // ---------------------------------------------------------------- deleting copies (2026-12-12): only here, asked first, one copy always stays
                string dq = P("delplace");
                Func<string, string> DQ = n => { string f = Path.Combine(dq, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
                Func<string, string> Q = n => Path.Combine(dq, n);
                Func<int, int, byte[]> noise = (size, seed) => { var b = new byte[size]; new Random(seed).NextBytes(b); return b; };
                byte[] song = noise(1_100_000, 1), pic2 = noise(1_200_000, 2), rob = noise(1_300_000, 3), heldb = noise(1_400_000, 4), chg = noise(1_500_000, 5), keepb = noise(1_600_000, 6), hl = noise(1_700_000, 7);
                foreach (string n in new[] { @"a\song.mp3", @"b\song.mp3", @"c\song (2).mp3" }) File.WriteAllBytes(DQ(n), song);
                foreach (string n in new[] { @"x\pic.jpg", @"y\pic.jpg" }) File.WriteAllBytes(DQ(n), pic2);
                foreach (string n in new[] { @"ro\data.bin", @"ro2\data.bin" }) File.WriteAllBytes(DQ(n), rob);
                File.SetAttributes(Q(@"ro2\data.bin"), FileAttributes.ReadOnly);              // read-only before the proof (a later change of it moves the change time)
                foreach (string n in new[] { @"held\clip.mov", @"held2\clip.mov" }) File.WriteAllBytes(DQ(n), heldb);
                foreach (string n in new[] { @"chg\doc.pdf", @"chg2\doc.pdf" }) File.WriteAllBytes(DQ(n), chg);
                foreach (string n in new[] { @"keep\vid.mp4", @"keep2\vid.mp4" }) File.WriteAllBytes(DQ(n), keepb);
                File.WriteAllBytes(DQ(@"hl\orig.dat"), hl);
                File.WriteAllBytes(DQ(@"hl2\copy.dat"), hl);
                bool hardLinked = Native.HardLink(Q(@"hl\second name.dat"), Q(@"hl\orig.dat"));
                var recycled = new List<string>();
                DupDelete.Recycler = (p, o) => { recycled.Add(p); return DupDelete.EraseFile(p); };      // the bin through a hook (the self-test makes one real trip)
                SetDupMode(false);
                SetPlace(dq);
                await ReadDone();
                Func<Task> settle = async () => { await Until(() => checker != null && checker.Done && dupDoneShown == checker, 60); };
                Func<Task> deleted = async () => { await Until(() => !deleting, 30); await Task.Delay(30); };
                Action openAll = () => { foreach (DupGroup g in dupGroups) openGroups.Add(GroupKey(g)); ShowDupes(dupGroups, dupDoneFlag, dupStoppedFlag); };
                Action<string[]> pick = names =>
                {
                    List.SelectedItems.Clear();
                    foreach (string n in names) { Row r = rows.FirstOrDefault(x => !x.IsHead && string.Equals(x.Path, Q(n), StringComparison.OrdinalIgnoreCase)); if (r != null) List.SelectedItems.Add(r); }
                };

                before = applied;
                Box.Text = "song";
                await Settled(before);
                List.SelectedItem = rows.FirstOrDefault();
                bool plainNoDelete = !RowMenuLines().Any(m => m.Text.StartsWith(Lang.T("delete…").TrimEnd('…'))) && !HandleKey(Key.Delete, ModifierKeys.None, false) && ConfirmBar.Visibility == Visibility.Collapsed;
                check("plain search results offer no delete (menu and Del)", plainNoDelete && rows.Count == 3, string.Join(",", RowMenuLines().Select(m => m.Text)));
                before = applied;
                Box.Text = "";
                await Settled(before);
                SetDupMode(true);
                await settle();
                await VerifyEverything();
                openAll();
                int groupsAtStart = dupGroups.Count;

                pick(new[] { @"a\song.mp3", @"b\song.mp3", @"c\song (2).mp3" });
                bool copyMenu = RowMenuLines().Any(m => m.Text == Lang.T("delete…")) && RowMenuLines().Any(m => m.Text == Lang.T("delete for good…"));
                AskDelete(false);
                check("every copy of a file selected: refused in plain words, nothing touched; the copies' menu has delete… and delete for good…",
                    copyMenu && ConfirmBar.Visibility == Visibility.Collapsed && SayText.Text.Contains(Cut(Lang.F("that would delete every copy of \"{0}\": unselect the one to keep", X)) + "song")
                    && File.Exists(Q(@"c\song (2).mp3")) && recycled.Count == 0, SayText.Text);

                string legendBefore = ListLegend.Text;
                pick(new[] { @"c\song (2).mp3" });
                AskDelete(false);
                string ask1 = ConfirmText.Text, note1 = ConfirmNote.Text, warn1 = ConfirmWarn.Text, yes1 = (string)DeleteYes.Content;
                OnDeleteNo(null, null);
                bool noKeeps = ConfirmBar.Visibility == Visibility.Collapsed && File.Exists(Q(@"c\song (2).mp3"));
                pick(new[] { @"c\song (2).mp3" });
                AskDelete(false);
                HandleKey(Key.Escape, ModifierKeys.None, false);
                bool escKeeps = ConfirmBar.Visibility == Visibility.Collapsed && File.Exists(Q(@"c\song (2).mp3")) && recycled.Count == 0;
                check("the question for the bin: what goes (name and folder), how, a word about mods; \"no\" and Esc keep everything",
                    ask1 == Lang.F("DELETE   \"{0}\"   in   {1}   ({2})?", "song (2).mp3", Fmt.Middle(Q("c"), 56), Fmt.Size(1_100_000))
                    && note1.StartsWith(Lang.T("to the Recycle Bin: it can be put back from the bin. one copy of each file stays."))
                    && warn1 == Lang.T(DupDelete.Warning) && yes1 == Lang.T("[ YES, TO THE RECYCLE BIN ]") && noKeeps && escKeeps, ask1 + " | " + note1);
                pick(new[] { @"c\song (2).mp3" });
                AskDelete(false);
                OnDeleteYes(null, null);
                await deleted();
                Row songHead = rows.FirstOrDefault(r => r.IsHead && r.Group != null && r.Group.Size == 1_100_000);
                check("one copy to the Recycle Bin: gone, its group has one copy less, the sums follow, the status line says so",
                    recycled.SequenceEqual(new[] { Q(@"c\song (2).mp3") }) && !File.Exists(Q(@"c\song (2).mp3")) && songHead != null && songHead.HeadCopies == "2"
                    && ListLegend.Text != legendBefore && SayText.Text.Contains(Lang.N(1, "{0} copy deleted (in the Recycle Bin)  ·  {1} freed", "{0} copies deleted (in the Recycle Bin)  ·  {1} freed", Fmt.N(1), Fmt.Size(1_100_000))),
                    SayText.Text + " / " + ListLegend.Text);

                pick(new[] { @"b\song.mp3", @"y\pic.jpg" });
                HandleKey(Key.Delete, ModifierKeys.None, false);
                string ask2 = ConfirmText.Text;
                OnDeleteYes(null, null);
                await deleted();
                check("several at once with Del: \"2 copies of 2 files\"; a group left with one copy disappears",
                    ask2 == Lang.N(2, "DELETE   {0} copies of {1} file, {2}?", "DELETE   {0} copies of {1} files, {2}?", Fmt.N(2), Fmt.N(2), Fmt.Size(2_300_000))
                    && !rows.Any(r => r.Group != null && (r.Group.Size == 1_100_000 || r.Group.Size == 1_200_000))
                    && dupGroups.Count == groupsAtStart - 2 && File.Exists(Q(@"a\song.mp3")) && File.Exists(Q(@"x\pic.jpg"))
                    && SayText.Text.Contains(Cut(Lang.N(2, "{0} copy deleted (in the Recycle Bin)  ·  {1} freed", "{0} copies deleted (in the Recycle Bin)  ·  {1} freed", Fmt.N(2), X))), ask2 + " / " + SayText.Text);

                pick(new[] { @"ro2\data.bin" });
                HandleKey(Key.Delete, ModifierKeys.Shift, false);
                string ask3 = ConfirmText.Text, note3 = ConfirmNote.Text, yes3 = (string)DeleteYes.Content;
                int binBefore = recycled.Count;
                OnDeleteYes(null, null);
                await deleted();
                check("for good with Shift+Del (a read-only file too): the words DELETE FOR GOOD, no way back, not to the Recycle Bin",
                    ask3.StartsWith(Cut(Lang.F("DELETE FOR GOOD   \"{0}\"   in   {1}   ({2})?", "data.bin", X, ""))) && yes3 == Lang.T("[ YES, FOR GOOD: NO WAY BACK ]")
                    && note3.StartsWith(Lang.T("this does NOT go to the Recycle Bin: there is no way back. one copy of each file stays.")) && !File.Exists(Q(@"ro2\data.bin"))
                    && File.Exists(Q(@"ro\data.bin")) && recycled.Count == binBefore && SayText.Text.Contains(Cut(Lang.N(1, "{0} copy deleted for good  ·  {1} freed", "{0} copies deleted for good  ·  {1} freed", Fmt.N(1), X))),
                    ask3 + " / " + SayText.Text);

                using (new FileStream(Q(@"held2\clip.mov"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    pick(new[] { @"held2\clip.mov" });
                    AskDelete(true);
                    OnDeleteYes(null, null);
                    await deleted();
                }
                check("a file held open by another program stays, and is named", File.Exists(Q(@"held2\clip.mov")) && SayText.Text.Contains("\"clip.mov\" (" + Lang.T("in use by another program") + ")"), SayText.Text);

                File.WriteAllBytes(Q(@"chg2\doc.pdf"), noise(1_500_000, 55));
                pick(new[] { @"chg2\doc.pdf" });
                AskDelete(false);
                OnDeleteYes(null, null);
                await deleted();
                check("a copy changed after it was proven is skipped and said", File.Exists(Q(@"chg2\doc.pdf")) && SayText.Text.Contains(Lang.T("changed since it was checked: press update")), SayText.Text);

                pick(new[] { @"keep2\vid.mp4" });
                AskDelete(false);
                File.Delete(Q(@"keep\vid.mp4"));                        // the copy that was to stay vanishes before the "yes"
                OnDeleteYes(null, null);
                await deleted();
                check("the copy that was to stay is gone before the yes: its twin is NOT deleted", File.Exists(Q(@"keep2\vid.mp4")) && SayText.Text.Contains(Lang.T("the copy that was to stay is not there any more, changed, or is the same file: nothing of it deleted")), SayText.Text);

                if (!hardLinked) lines.Add("SKIP  a second name of a file (hard link) can be deleted while another name stays   [no hard link could be made]");
                else
                {
                    pick(new[] { @"hl\second name.dat" });
                    AskDelete(false);
                    OnDeleteYes(null, null);
                    await deleted();
                    Row hlHead = rows.FirstOrDefault(r => r.IsHead && r.Group != null && r.Group.Size == 1_700_000);
                    check("a second name of a file (hard link) can go while another name stays: it frees nothing, the group stays", !File.Exists(Q(@"hl\second name.dat")) && File.Exists(Q(@"hl\orig.dat"))
                        && File.Exists(Q(@"hl2\copy.dat")) && hlHead != null && hlHead.HeadCopies == "2"
                        && SayText.Text.Contains(Lang.N(1, "{0} copy deleted (in the Recycle Bin)  ·  {1} freed", "{0} copies deleted (in the Recycle Bin)  ·  {1} freed", Fmt.N(1), Fmt.Size(0))), SayText.Text);
                }

                SetDupMode(false);
                before = applied;
                Box.Text = "song";
                await Settled(before);
                bool forgotten = rows.Count == 1 && rows[0].Path == Q(@"a\song.mp3") && !rows.Any(r => r.Gone);
                Box.Text = "";
                check("the Finder's memory of the place forgets the deleted copies (no \"not there any more\" ghosts)", forgotten, Names());

                // ---------------------------------------------------------------- likely first; only what he picks is verified (2026-12-12)
                string lp = P("likelyplace");
                Func<string, string> LP = n => { string f = Path.Combine(lp, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
                byte[] l1 = noise(1_100_000, 21), l2 = noise(1_200_000, 22), l3 = noise(1_400_000, 23), lk = noise(1_500_000, 24);
                File.WriteAllBytes(LP(@"a\one.bin"), l1); File.WriteAllBytes(LP(@"b\one.bin"), l1);
                File.WriteAllBytes(LP(@"a\two.bin"), l2); File.WriteAllBytes(LP(@"b\two.bin"), l2);
                File.WriteAllBytes(LP(@"a\three.bin"), l3); File.WriteAllBytes(LP(@"b\three.bin"), l3);
                File.WriteAllBytes(LP(@"a\look.bin"), lk);
                lk[375_000] ^= 1;                                               // a quarter in: no quick look sees it
                File.WriteAllBytes(LP(@"b\look.bin"), lk);
                SetPlace(lp);
                await ReadDone();
                SetDupMode(true);
                await settle();
                bool likelyShown = rows.Count(r => r.IsHead) == 4 && rows.Where(r => r.IsHead).All(r => r.HeadLikely == Lang.T("not proven yet") && r.HeadFade < 1)
                    && ListLegend.Text == Lang.T("nothing proven yet") && LikelyNote.Text == Lang.F("{0} not proven yet  ·  about {1}", Fmt.N(4), Fmt.Size(5_200_000))
                    && WorkText.Text == Lang.T("not proven yet = alike at a quick look  ·  \"verify\" reads them whole  ·  only proven copies can be deleted");
                check("after the quick looks the likely groups are listed (\"not proven yet\", dimmer, \"likely … about\") and the reading stops: nothing whole is read unless asked",
                    likelyShown && checker.Done && !checker.Verifying && checker.BytesRead == 8L * 3 * DupChecker.Piece && checker.LikelyAtFirstFull == -1
                    && VerifyAllBtn.IsEnabled && ((string)VerifyAllBtn.Content).StartsWith(Cut(Lang.F("verify all ({0})", X)) + Fmt.Size(2L * 5_200_000)),ListLegend.Text + " / " + LikelyNote.Text + " / " + WorkText.Text + " / " + VerifyAllBtn.Content);

                // opening a group is only looking
                long readBefore = checker.BytesRead;
                Row smallHead = rows.Last(r => r.IsHead);
                DupGroup smallGroup = smallHead.Group;
                ClickHead(smallHead);
                check("opening a group does not verify it", !checker.Verifying && !smallGroup.Proven && checker.BytesRead == readBefore && rows.Count(r => !r.IsHead) == 2, "");
                // round 3: ctrl+enter on a COPY shows it in its folder (as the menu says); only on a group's line it verifies
                int shownBefore = shown.Count;
                List.SelectedItems.Clear();
                List.SelectedItem = rows.First(r => !r.IsHead && r.Group == smallGroup);
                HandleKey(Key.Enter, ModifierKeys.Control, false);
                check("round 3: ctrl+enter on a copy shows it in its folder (never verify), as its menu line says", shown.Count == shownBefore + 1 && !checker.Verifying && !smallGroup.Proven
                    && RowMenuLines().Any(m => m.Text == Lang.T("show in its folder") && m.Note == "ctrl+enter"), shown.Count + "");

                // he picks one (selects its header line): "verify 1", ctrl+enter
                List.SelectedItems.Clear();
                List.SelectedItem = rows.First(r => r.IsHead && r.Group == smallGroup);
                bool pickShown = VerifySelBtn.IsEnabled && (string)VerifySelBtn.Content == Lang.T("verify");
                HandleKey(Key.Enter, ModifierKeys.Control, false);
                await Until(() => !checker.Verifying && smallGroup.Proven, 30);
                await Until(() => rows.Any(r => r.IsHead && r.Group == smallGroup && r.HeadLikely == ""), 10);
                Row smallNow = rows.FirstOrDefault(r => r.IsHead && r.Group == smallGroup);
                check("verify the selected: only that group is read whole and proven in place (still open, same place); the others stay likely",
                    pickShown && smallGroup.Proven && smallNow != null && smallNow.Open && smallNow.HeadLikely == "" && rows.Last(r => r.IsHead) == smallNow
                    && checker.BytesRead == readBefore + 2L * 1_100_000 && dupGroups.Count(g => !g.Proven) == 3, checker.BytesRead.ToString());

                // a delete on the look-alike group verifies that group first: no question while it is likely
                DupChecker.HoldFull = new ManualResetEventSlim(false);
                ClickHead(rows.First(r => r.IsHead && r.Group.Size == 1_500_000));
                Row lookCopy = rows.FirstOrDefault(r => !r.IsHead && r.Group != null && r.Group.Size == 1_500_000);
                List.SelectedItems.Clear();
                List.SelectedItem = lookCopy;
                AskDelete(false);
                bool provesFirst = ProvingForDelete && ConfirmBar.Visibility == Visibility.Collapsed
                    && SayText.Text.StartsWith("  ·  " + Cut(Lang.F("checking this one first: \"{0}\" is not proven yet, its whole content is read now (nothing is deleted before)", X)));
                // and the "yes" itself refuses a copy of a group that is not proven, even if asked directly
                DupGroup stillLikely = dupGroups.First(g => !g.Proven && g.Size == 1_200_000);
                pendingDelete = new List<KeyValuePair<DupGroup, DupCopy>> { new KeyValuePair<DupGroup, DupCopy>(stillLikely, stillLikely.Copies[0]) };
                pendingForGood = false;
                OnDeleteYes(null, null);
                await Until(() => !deleting, 15);
                bool notOnLikely = File.Exists(stillLikely.Copies[0].Path)
                    && SayText.Text.Contains(Lang.F("\"{0}\" (not proven yet: nothing is deleted on a quick look alone)", Path.GetFileName(stillLikely.Copies[0].Path)));
                check("nothing can be deleted on a likely match alone: a delete verifies the group first (no question yet), and the \"yes\" refuses a copy that is not proven",
                    provesFirst && notOnLikely, SayText.Text);
                DupChecker.HoldFull.Set();
                DupChecker.HoldFull = null;
                await Until(() => !ProvingForDelete, 30);
                await Until(() => !checker.Verifying, 30);
                check("the look-alike turns out not the same: nothing deleted, it says so, it leaves the list and is counted", ConfirmBar.Visibility == Visibility.Collapsed
                    && SayText.Text.Contains(Lang.F("not the same after all: \"{0}\" differs inside from its other copies. nothing deleted", "look.bin")) && File.Exists(LP(@"a\look.bin")) && File.Exists(LP(@"b\look.bin"))
                    && !dupGroups.Any(g => g.Size == 1_500_000) && StatusText.Text.Contains(Lang.F("{0} looked alike but were not", Fmt.N(2))), SayText.Text + " / " + StatusText.Text);

                // "verify all", with the size of the job (and the time, now that a speed was measured) said before it starts
                await Until(() => VerifyAllBtn.IsEnabled, 10);
                string job = (string)VerifyAllBtn.Content;
                VerifyAllBtn.RaiseEvent(click);
                await Until(() => !checker.Verifying && dupGroups.All(g => g.Proven), 30);
                await Until(() => ListLegend.Text.Contains(Cut(Lang.N(3, "{0} group proven  ·  {1} could be freed", "{0} groups proven  ·  {1} could be freed", Fmt.N(3), X))), 10);
                check("\"verify all\" says what it would read before it starts, then proves the rest; the sums are proven only", job.StartsWith(Lang.F("verify all ({0}, {1})", Fmt.Size(2L * 2_600_000), Lang.T("a few seconds")))
                    && dupGroups.Count == 3 && dupGroups.All(g => g.Proven) && !VerifyAllBtn.IsEnabled
                    && ListLegend.Text == Lang.N(3, "{0} group proven  ·  {1} could be freed", "{0} groups proven  ·  {1} could be freed", Fmt.N(3), Fmt.Size(3_700_000)), job + " / " + ListLegend.Text);

                // a delete on a likely group that IS the same: verified first, then the usual question
                string lq = P("likely2");
                byte[] l5 = noise(1_300_000, 25);
                File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(lq, "a")).FullName, "five.bin"), l5);
                File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(lq, "b")).FullName, "five.bin"), l5);
                SetPlace(lq);
                await ReadDone();
                RunSearch();
                await settle();
                ClickHead(rows.First(r => r.IsHead));
                List.SelectedItems.Clear();
                List.SelectedItem = rows.FirstOrDefault(r => !r.IsHead && r.Path == Path.Combine(lq, @"b\five.bin"));
                DupChecker.HoldFull = new ManualResetEventSlim(false);
                AskDelete(false);
                bool waits = ProvingForDelete && ConfirmBar.Visibility == Visibility.Collapsed;
                DupChecker.HoldFull.Set();
                DupChecker.HoldFull = null;
                await Until(() => !ProvingForDelete && ConfirmBar.Visibility == Visibility.Visible, 30);
                check("a delete on a likely group that is the same: verified first, then the usual question", waits && ConfirmBar.Visibility == Visibility.Visible
                    && ConfirmText.Text.StartsWith(Cut(Lang.F("DELETE   \"{0}\"   in   {1}   ({2})?", "five.bin", X, ""))) && dupGroups.All(g => g.Proven), ConfirmText.Text);
                OnDeleteNo(null, null);

                // ---------------------------------------------------------------- after the review (2026-12-12)
                string rv = P("reviewplace");
                Func<string, string> RV = n => { string f = Path.Combine(rv, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
                byte[] hv = noise(1_600_000, 61), vv = noise(1_700_000, 62), wv = noise(1_800_000, 63), uv = noise(1_900_000, 64);
                File.WriteAllBytes(RV(@"x\orig.dat"), hv);
                File.WriteAllBytes(RV(@"y\copy.dat"), hv);
                bool linkMade = Native.HardLink(RV(@"x\second.dat"), Path.Combine(rv, @"x\orig.dat"));
                File.WriteAllBytes(RV(@"v\v1.bin"), vv); File.WriteAllBytes(RV(@"v\v2.bin"), vv);
                File.WriteAllBytes(RV(@"w\w1.bin"), wv); File.WriteAllBytes(RV(@"w\w2.bin"), wv);
                File.WriteAllBytes(RV(@"u\u1.bin"), uv); File.WriteAllBytes(RV(@"u\u2.bin"), uv);
                SetDupMode(false);
                string placeBeforeRv = set.Place;
                SetPlace(rv);
                await ReadDone();
                SetDupMode(true);
                await settle();
                // 17: while a verify runs, the taskbar and the title show how far; at the end, a blink if the window is behind
                DupChecker.HoldFull = new ManualResetEventSlim(false);
                StartVerify(dupGroups.Where(g => !g.Proven).ToList());
                await Until(() => checker.Verifying && Title.EndsWith("% · finder"), 15);
                string titleWhile = Title;
                var barWhile = Taskbar.ProgressState;
                int behindBefore = EndedBehind;
                InFront = () => false;
                DupChecker.HoldFull.Set();
                DupChecker.HoldFull = null;
                await Until(() => !checker.Verifying && dupGroups.All(g => g.Proven), 30);
                await Until(() => Title == "finder" && EndedBehind > behindBefore, 10);
                check("17: while it verifies the title says how far (\"62% · finder\") and the taskbar shows it; at the end the button blinks if the window is behind",
                    titleWhile.EndsWith("% · finder") && barWhile == System.Windows.Shell.TaskbarItemProgressState.Normal && Title == "finder"
                    && Taskbar.ProgressState == System.Windows.Shell.TaskbarItemProgressState.None && EndedBehind > behindBefore,
                    titleWhile + " | " + barWhile + " | " + Title + " | " + Taskbar.ProgressState + " | " + EndedBehind + " > " + behindBefore);
                openAll();
                Func<string, DupCopy> cp = rel => dupGroups.SelectMany(g => g.Copies).First(c => c.Path == Path.Combine(rv, rel));
                Func<string, DupGroup> gp = rel => dupGroups.First(g => g.Copies.Any(c => c.Path == Path.Combine(rv, rel)));
                Action<string[]> pickRv = names =>
                {
                    List.SelectedItems.Clear();
                    foreach (string n in names) { Row r = rows.FirstOrDefault(x => !x.IsHead && x.Path == Path.Combine(rv, n)); if (r != null) List.SelectedItems.Add(r); }
                };

                // 12, 13, 19: the words, the quiet "delete…", the "oldest" hint
                // round 3: the row of buttons is always there; "delete…" is greyed until a copy is chosen
                List.SelectedItems.Clear();
                List.UpdateLayout();
                bool greyedFirst = DupBar.IsVisible && DeleteSelBtn.IsVisible && !DeleteSelBtn.IsEnabled && VerifySelBtn.IsVisible && OpenAllBtn.IsVisible;
                check("round 3: in the duplicates view the buttons are one row (verify, verify all, open all, delete…); delete is shown but greyed until a copy is chosen", greyedFirst, "");
                pickRv(new[] { @"v\v2.bin" });
                bool delShown = DeleteSelBtn.IsEnabled && DeleteSelBtn.IsVisible && (string)DeleteSelBtn.Content == Lang.T("delete…");
                Row oldestRow = rows.FirstOrDefault(r => !r.IsHead && r.Pieces.Any(p => p.Text == Lang.T("   oldest")));
                check("12, 13, 19: the switch's tooltip says what is true; \"delete…\" shows on the legend line for selected copies; \"oldest\" has a hint in plain words",
                    (string)DupBtn.ToolTip == Lang.T("show files that are the same, in groups. a quick look lists the likely ones; \"verify\" proves them by their whole content. the box and the filters narrow what is checked. nothing is deleted unless you choose a copy and say yes")
                    && !((string)DupBtn.ToolTip).Contains("nothing is ever deleted") && delShown
                    && oldestRow != null && oldestRow.NameTip.EndsWith(Lang.T("oldest: of these copies, this one has the earliest \"changed\" date (the date its content was last written).\nonly a hint: it does not mean the others can go.")), oldestRow?.NameTip ?? "");

                // A1: the copy that stays must be another physical file
                if (!linkMade) lines.Add("SKIP  A1: a second name of the file being deleted is not a keeper   [no hard link could be made]");
                else
                {
                    pickRv(new[] { @"x\orig.dat", @"y\copy.dat" });
                    AskDelete(false);
                    bool refused = ConfirmBar.Visibility == Visibility.Collapsed
                        && SayText.Text.Contains(Tail(Lang.F("\"{0}\" and \"{1}\" are the same file under two names: deleting one deletes the other. keep a copy that is another file", X, X)));
                    DupGroup hg = gp(@"x\orig.dat");
                    pendingDelete = new List<KeyValuePair<DupGroup, DupCopy>> { new KeyValuePair<DupGroup, DupCopy>(hg, cp(@"x\orig.dat")), new KeyValuePair<DupGroup, DupCopy>(hg, cp(@"y\copy.dat")) };
                    pendingForGood = false;
                    OnDeleteYes(null, null);
                    await Until(() => !deleting, 15);
                    check("A1: the copy that stays must be another physical file: keeping only a second name (hard link) of a doomed file is refused, also at the \"yes\"",
                        refused && File.Exists(Path.Combine(rv, @"x\orig.dat")) && File.Exists(Path.Combine(rv, @"y\copy.dat")) && SayText.Text.Contains(Lang.T("nothing deleted")), SayText.Text);
                }

                // A2 at the "yes": content rewritten, the date put back
                DateTime v2when = File.GetLastWriteTimeUtc(Path.Combine(rv, @"v\v2.bin"));
                pickRv(new[] { @"v\v2.bin" });
                AskDelete(false);
                // English: ")?" with no space; French: ") ?" with a space that never breaks
                bool askedV = ConfirmBar.Visibility == Visibility.Visible && ConfirmText.Text.EndsWith(Tail(Lang.F("DELETE   \"{0}\"   in   {1}   ({2})?", "", "", X)));
                File.WriteAllBytes(Path.Combine(rv, @"v\v2.bin"), noise(1_700_000, 65));
                File.SetLastWriteTimeUtc(Path.Combine(rv, @"v\v2.bin"), v2when);
                OnDeleteYes(null, null);
                await Until(() => !deleting, 15);
                check("A2, 14: rewritten with the date put back after the proof: not deleted, said (and the question ends without a space before ?)",
                    askedV && File.Exists(Path.Combine(rv, @"v\v2.bin")) && SayText.Text.Contains(Lang.T("changed since it was checked: press update")), SayText.Text);

                // A6: one save at a time per drive; a failed save would be said
                Part part0 = parts[0];
                Store.SaveHold = new ManualResetEventSlim(false);
                KeepAgain(part0);
                await Until(() => File.Exists(Store.FileFor(part0.Place) + ".part"), 10);
                KeepAgain(part0);
                await Task.Delay(200);
                Store.SaveHold.Set();
                await Until(() => !part0.Saving, 20);
                Store.SaveHold = null;
                DateTime at6;
                string why6;
                check("A6: two saves of one drive in a row: the second waits for the first, both succeed, nothing is said wrong",
                    !part0.Saving && !SayText.Text.Contains(Cut(Lang.F("could not keep the reading of {0} ({1}): {2}", X, "", ""))) && Store.Load(Store.FileFor(part0.Place), part0.Place, 7, false, out at6, out why6) != null, SayText.Text);

                // A5: an update closes the question; no delete while it reads; a copy from the old reading never marks the new one
                pickRv(new[] { @"u\u2.bin" });
                AskDelete(false);
                bool openBefore = ConfirmBar.Visibility == Visibility.Visible;
                DupGroup oldU = gp(@"u\u2.bin");
                DupCopy oldU2 = cp(@"u\u2.bin");
                File.WriteAllText(RV(@"aaa first now.txt"), "shifts the numbers of the new reading");
                Reader.Hold = new ManualResetEventSlim(false);
                UpdateParts(parts);
                bool closedByUpdate = ConfirmBar.Visibility == Visibility.Collapsed;
                pickRv(new[] { @"u\u2.bin" });
                AskDelete(false);
                bool refusedWhileReading = ConfirmBar.Visibility == Visibility.Collapsed && SayText.Text.Contains(Lang.T("wait until the reading is done, then delete"));
                Reader.Hold.Set();
                Reader.Hold = null;
                await ReadDone();
                await settle();
                Store newStore = parts[0].Store;
                bool otherNumbers = oldU2.From != newStore;
                pendingDelete = new List<KeyValuePair<DupGroup, DupCopy>> { new KeyValuePair<DupGroup, DupCopy>(oldU, oldU2) };
                pendingForGood = false;
                OnDeleteYes(null, null);
                await Until(() => !deleting, 15);
                check("A5: an update closes the question and no delete starts while it reads; a copy of the old reading deleted later never marks the new reading",
                    openBefore && closedByUpdate && refusedWhileReading && otherNumbers && !File.Exists(Path.Combine(rv, @"u\u2.bin")) && !newStore.IsDeleted(oldU2.Id), SayText.Text);

                // 15: the bottom bar is one line; the reading line keeps its slot; "duplicates" does not move when a filter's words change
                Point dupAt = DupBtn.TranslatePoint(new Point(0, 0), Root);
                SetFilter(5, 3, 4);
                UpdateLayout();
                Point dupAt2 = DupBtn.TranslatePoint(new Point(0, 0), Root);
                SetFilter(0, 0, 0);
                check("15: one line at the bottom (full text in its tooltip), the reading line keeps its slot, the filter buttons keep their width",
                    StatusLine.TextWrapping == TextWrapping.NoWrap && WorkLine.Visibility != Visibility.Collapsed && Math.Abs(dupAt.X - dupAt2.X) < 0.5 && KindBtn.Width == SizeBtn.Width,
                    dupAt.X + " / " + dupAt2.X);

                // 16: a filter that hides what he looks for: the bottom line offers to clear the filters
                SetDupMode(false);
                SetPlace(place);
                await ReadDone();
                before = applied;
                Box.Text = "beach";
                await Settled(before);
                int noFilter = rows.Count;
                before = applied;
                SetFilter(4, 0, 0);
                await Settled(before);
                bool offered = ClearFiltersBtn.Visibility == Visibility.Visible && (string)ClearFiltersBtn.Content == Lang.F("clear filters ({0} without them)", Fmt.N(noFilter));
                before = applied;
                ClearFiltersBtn.RaiseEvent(click);
                await Settled(before);
                check("16: few found with a filter on: \"clear filters (7 without them)\" in the bottom line; a click clears them", offered && set.Kind == 0 && rows.Count == noFilter
                    && ClearFiltersBtn.Visibility == Visibility.Collapsed, noFilter.ToString());

                // 18: alt+left goes back to the place before; up in an empty box brings the last searches back
                string here = set.Place;
                SetPlace(rv);
                await ReadDone();
                HandleKey(Key.Left, ModifierKeys.Alt, false);
                await ReadDone();
                bool wentBack = set.Place == here;
                // round 3: the mouse's side buttons go forward and back the same way (alt+right too)
                MouseSide(false);
                await ReadDone();
                bool mouseForward = set.Place == rv;
                MouseSide(true);
                await ReadDone();
                bool mouseBack = set.Place == here;
                HandleKey(Key.Right, ModifierKeys.Alt, false);
                await ReadDone();
                bool altForward = set.Place == rv;
                HandleKey(Key.Left, ModifierKeys.Alt, false);
                await ReadDone();
                check("round 3: the mouse's forward and back buttons (and alt+right) move through the places like alt+left",
                    mouseForward && mouseBack && altForward && set.Place == here, set.Place);
                Box.Text = "beach";
                RememberSearch();
                Box.Text = "song";
                RememberSearch();
                Box.Text = "";
                HandleKey(Key.Up, ModifierKeys.None, true);
                string up1 = Box.Text;
                HandleKey(Key.Up, ModifierKeys.None, true);
                string up2 = Box.Text;
                check("18: alt+left goes back to the place before; up in an empty box brings back the last searches, newest first", wentBack && up1 == "song" && up2 == "beach", up1 + " / " + up2);

                // ---------------------------------------------------------------- the real-use test (2026-12-12)
                string ru = P("realuse");
                Func<string, string> RU = n => { string f = Path.Combine(ru, n); Directory.CreateDirectory(Path.GetDirectoryName(f)); return f; };
                byte[] r400 = noise(400_000, 71);
                File.WriteAllBytes(RU(@"a\r.bin"), r400);
                File.WriteAllBytes(RU(@"b\r.bin"), r400);
                byte[] r500 = noise(500_000, 75);
                File.WriteAllBytes(RU(@"ro\p1.bin"), r500);
                File.WriteAllBytes(RU(@"ro\p2.bin"), r500);
                byte[] s50 = noise(50 * 1024 * 1024, 72);
                File.WriteAllBytes(RU(@"s\s1.bin"), s50);
                File.WriteAllBytes(RU(@"s\s2.bin"), s50);
                s50 = null;
                byte[] hl3 = noise(1_300_000, 73);
                File.WriteAllBytes(RU(@"hl\h1.dat"), hl3);
                File.WriteAllBytes(RU(@"hl2\h3.dat"), hl3);
                bool hlMade = Native.HardLink(RU(@"hl\h2.dat"), Path.Combine(ru, @"hl\h1.dat"));
                // the date set through one name: NTFS leaves the OTHER name's folder entry with the old date (as after real use)
                if (hlMade) File.SetLastWriteTimeUtc(Path.Combine(ru, @"hl\h1.dat"), DateTime.UtcNow.AddHours(-3));
                // a pair of a few hundred MB, written in pieces (for the whole re-read of "delete for good")
                using (var r1 = new FileStream(RU(@"big\x1.bin"), FileMode.Create))
                using (var r2 = new FileStream(RU(@"big\x2.bin"), FileMode.Create))
                {
                    var piece = noise(8 * 1024 * 1024, 74);
                    for (int i = 0; i < 25; i++) { piece[0] = (byte)i; r1.Write(piece); r2.Write(piece); }
                }
                SetDupMode(false);
                Box.Text = "";
                debounce.Stop();
                SetPlace(ru);
                await ReadDone();
                SetDupMode(true);
                await settle();

                // F: a likely group with a hard link lists every name from the start
                if (!hlMade) lines.Add("SKIP  F: a likely group lists every name   [no hard link could be made]");
                else
                {
                    DupGroup hg = dupGroups.First(g => g.Size == 1_300_000);
                    ClickHead(rows.First(r => r.IsHead && r.Group == hg));
                    var names = rows.Where(r => !r.IsHead && r.Group == hg).ToList();
                    check("F: a likely group with a hard link lists all its names from the start, the second name marked as such", !hg.Proven && names.Count == 3
                        && names.Count(r => string.Concat(r.Pieces.Select(p => p.Text)).EndsWith(Lang.T("   same file as above"))) == 1, string.Join(" | ", names.Select(r => r.Name)));
                }

                // D: from the click on, the tag says checking; its line goes when the verify ends
                DupChecker.HoldFull = new ManualResetEventSlim(false);
                StartVerify(dupGroups.Where(g => !g.Proven).ToList());
                UpdateWorking();
                string tagAtOnce = StateTag.Text;
                string verifyLine = verifySay;
                bool saidVerifying = verifyLine.Length > 0 && SayText.Text.Contains(verifyLine)
                    && verifyLine.StartsWith(Cut(Lang.N(dupGroups.Count(g => !g.Proven), "verifying {0} group: {1} to read at most", "verifying {0} groups: {1} to read at most", X, "")));
                DupChecker.HoldFull.Set();
                DupChecker.HoldFull = null;
                await Until(() => !verifyRunning && !checker.Verifying && dupGroups.All(g => g.Proven), 120);
                await Until(() => checker != null && dupShown == Volatile.Read(ref checker.Version), 10);
                check("D: the tag says \"[ checking ]\" from the click on; the \"verifying …\" line goes when the verify ends", tagAtOnce == Lang.T("[ checking ]") && saidVerifying
                    && !SayText.Text.Contains(verifyLine) && StateTag.Text == Lang.T("[ ready ]"), tagAtOnce + " / " + SayText.Text);
                openAll();
                Action<string[]> pickRu = paths =>
                {
                    List.SelectedItems.Clear();
                    foreach (string n in paths) { Row r = rows.FirstOrDefault(x => !x.IsHead && x.Path == Path.Combine(ru, n)); if (r != null) List.SelectedItems.Add(r); }
                };

                // A: the tester's case: one byte changed outside the sampled places, both times put back: "for good" refuses
                DupGroup rg = dupGroups.First(g => g.Size == 400_000);
                DupCopy rb = rg.Copies.First(c => c.Path == Path.Combine(ru, @"b\r.bin"));
                byte[] changed = (byte[])r400.Clone();
                changed[100_000] ^= 1;
                File.WriteAllBytes(Path.Combine(ru, @"b\r.bin"), changed);
                bool timesBack = Native.SetBothTimes(Path.Combine(ru, @"b\r.bin"), new DateTime(rb.Ticks, DateTimeKind.Utc).ToFileTimeUtc(), rb.ChangeTicks);
                bool looksProven = DupDelete.StillProven(rb, rg.Size) && DupDelete.SameLook(rg, rb);
                pickRu(new[] { @"b\r.bin" });
                DeleteSelClick(true);                                               // B: shift + click = for good
                string askGood = ConfirmText.Text, noteGood = ConfirmNote.Text;
                long sumBefore = dupGroups.Where(g => g.Proven).Sum(g => g.Waste);
                OnDeleteYes(null, null);
                await Until(() => !deleting, 60);
                Row rHead = rows.FirstOrDefault(r => r.IsHead && r.Group == rg);
                check("A: one byte changed outside the sampled places, both times put back: \"for good\" reads both whole once more and refuses",
                    timesBack && looksProven && File.Exists(Path.Combine(ru, @"b\r.bin")) && SayText.Text.Contains(Lang.T("its whole content is not the same as the copy that stays: not deleted")), SayText.Text);
                check("C: that group falls back to \"not proven yet\" at once, in the list and in every sum", !rg.Proven && rHead != null && rHead.HeadLikely == Lang.T("not proven yet")
                    && dupGroups.Where(g => g.Proven).Sum(g => g.Waste) == sumBefore - 400_000
                    && !ListLegend.Text.StartsWith(Cut(Lang.N(dupGroups.Count, "{0} group proven  ·  {1} could be freed", "{0} groups proven  ·  {1} could be freed", Fmt.N(dupGroups.Count), X))), ListLegend.Text);
                // round 3: a group put back to "not proven yet" is verified again (here one copy really differs: it goes)
                StartVerify(new List<DupGroup> { rg });
                await Until(() => !verifyRunning && !checker.Verifying, 60);
                await Until(() => checker != null && dupShown == Volatile.Read(ref checker.Version), 10);
                check("round 3: a group put back to \"not proven yet\" is verified again; one copy differs inside, so the group goes",
                    !dupGroups.Contains(rg) && !rows.Any(r => r.Group == rg), string.Join(" | ", dupGroups.Select(g => Fmt.Size(g.Size) + (g.Proven ? " proven" : " likely"))));

                // round 3: only the read-only mark changed: the delete refuses, the group goes back, and "verify" proves it again
                string ro2 = Path.Combine(ru, @"ro\p2.bin");
                DupGroup og = dupGroups.First(g => g.Size == 500_000);
                bool ogWasProven = og.Proven;
                File.SetAttributes(ro2, FileAttributes.ReadOnly);
                pickRu(new[] { @"ro\p2.bin" });
                AskDelete(false);
                OnDeleteYes(null, null);
                await Until(() => !deleting, 60);
                bool refusedRo = File.Exists(ro2) && SayText.Text.Contains(Lang.T("changed since it was checked: press update")) && !og.Proven;
                StartVerify(new List<DupGroup> { og });
                await Until(() => !verifyRunning && !checker.Verifying, 60);
                await Until(() => checker != null && dupShown == Volatile.Read(ref checker.Version), 10);
                File.SetAttributes(ro2, FileAttributes.Normal);
                check("round 3: only the read-only mark changed: refused, back to \"not proven yet\", then \"verify\" proves it again",
                    ogWasProven && refusedRo && og.Proven && dupGroups.Contains(og) && og.Copies.Count == 2, SayText.Text);

                // round 3: a row holds its own copy; two names that differ only in case are two copies (README.md, Readme.md)
                var cc1 = new DupCopy { Path = Path.Combine(ru, @"case\README.md"), Volume = 1, Index = 1 };
                var cc2 = new DupCopy { Path = Path.Combine(ru, @"case\Readme.md"), Volume = 1, Index = 2 };
                var cg = new DupGroup { Size = 10, Proven = true, Distinct = 2 };
                cg.Copies = new List<DupCopy> { cc1, cc2 };
                var caseRows = new List<Row>
                {
                    new Row { Group = cg, Copy = cc1, Path = cc1.Path, Name = "README.md", Folder = Path.Combine(ru, "case") },
                    new Row { Group = cg, Copy = cc2, Path = cc2.Path, Name = "Readme.md", Folder = Path.Combine(ru, "case") },
                };
                List<Row> realRows = rows;
                rows = caseRows;
                List.ItemsSource = caseRows;
                List.UpdateLayout();
                List.SelectedItems.Clear();
                List.SelectedItems.Add(caseRows[1]);
                var onlySecond = ChosenCopies();
                List.SelectedItems.Add(caseRows[0]);
                var bothCase = ChosenCopies();
                string whyBoth = DupDelete.WhyNotSelection(bothCase);
                List.SelectedItems.Clear();
                rows = realRows;
                ShowDupes(dupGroups, dupDoneFlag, dupStoppedFlag);
                check("round 3: names that differ only in case: each row is its own copy, and both selected = every copy, refused",
                    onlySecond.Count == 1 && onlySecond[0].Value == cc2 && bothCase.Count == 2 && bothCase.Select(z => z.Value).Distinct().Count() == 2
                    && whyBoth.StartsWith(Cut(Lang.F("that would delete every copy of \"{0}\": unselect the one to keep", X))), whyBoth);

                // addendum: every copy of a real group selected at once (the tester could not select several lines)
                pickRu(new[] { @"ro\p1.bin", @"ro\p2.bin" });
                int pickedAll = SelectedRows().Count;
                AskDelete(true);
                bool askedAll = ConfirmBar.Visibility == Visibility.Visible;
                check("every copy of a group selected: nothing is asked, the refusal shows, both stay", pickedAll == 2 && !askedAll
                    && SayText.Text.Contains(Cut(Lang.F("that would delete every copy of \"{0}\": unselect the one to keep", X))) && File.Exists(Path.Combine(ru, @"ro\p1.bin")) && File.Exists(ro2), SayText.Text);

                check("round 3: the \"for good\" question works its time out from the size (400 KB: a few seconds, not \"about a minute\")",
                    noteGood.Contains(Lang.T("a few seconds")) && !noteGood.Contains(Lang.F("about {0}", Lang.T("a minute"))), noteGood);
                check("A, B: shift + click asks \"for good\", and the question says beforehand that the whole of both is read once more",
                    askGood.StartsWith(Cut(Lang.F("DELETE FOR GOOD   \"{0}\"   in   {1}   ({2})?", X, "", "")))
                    && noteGood.Contains(Cut(Lang.F("first each copy and the copy that stays are read once more, whole, and compared ({0}, {1}): only the same content goes", X, "")))
                    && ((string)DeleteSelBtn.ToolTip).Contains(Lang.IsEnglish ? "shift+click" : "shift+clic")
                    && string.Join(",", DeleteSelMenuLines().Select(m => m.Text)) == L(new[] { "delete…", "delete for good…" }), noteGood);
                check("A: the Recycle Bin question says it is checked by a quick look and can be put back", ((Func<bool>)(() =>
                {
                    pickRu(new[] { @"s\s2.bin" });
                    AskDelete(false);
                    bool ok2 = ConfirmNote.Text.Contains(Lang.T("checked by a quick look (start, middle, end) right before")) && ConfirmNote.Text.Contains(Lang.T("to the Recycle Bin: it can be put back from the bin. one copy of each file stays."));
                    OnDeleteNo(null, null);
                    return ok2;
                }))(), ConfirmNote.Text);

                // A: "for good" can be stopped while it reads: then nothing is deleted
                DupDelete.SlowDownMs = 30;
                pickRu(new[] { @"s\s2.bin" });
                AskDelete(true);
                OnDeleteYes(null, null);
                await Until(() => rechecking && Interlocked.Read(ref recheckRead) > 0, 20);
                string recheckLine = WorkText.Text, recheckTag = StateTag.Text;
                UpdateBtn.RaiseEvent(click);
                await Until(() => !deleting, 30);
                DupDelete.SlowDownMs = 0;
                check("A: while it reads, the line says so (how much, how far) and the tag says checking; \"stop\" stops it and nothing is deleted",
                    recheckLine.StartsWith(Lang.F("checking the copies once more before deleting for good: {0} to read", Fmt.Size(2L * 50 * 1024 * 1024))) && recheckTag == Lang.T("[ checking ]")
                    && File.Exists(Path.Combine(ru, @"s\s2.bin")) && SayText.Text.Contains(Lang.T("stopped before it was checked: not deleted")), recheckLine + " / " + SayText.Text);

                // A, G: an unchanged pair of a few hundred MB is deleted for good after the whole re-read; "things" goes down
                long thingsBefore = Things();
                pickRu(new[] { @"big\x2.bin" });
                AskDelete(true);
                var clockBig = Stopwatch.StartNew();
                OnDeleteYes(null, null);
                await Until(() => !deleting, 300);
                double bigSecs = clockBig.Elapsed.TotalSeconds;
                long bigBytes = 2L * 25 * 8 * 1024 * 1024;
                await Task.Delay(50);
                check("A: an unchanged pair of 200 MB each: read whole once more (both), then deleted for good",
                    !File.Exists(Path.Combine(ru, @"big\x2.bin")) && File.Exists(Path.Combine(ru, @"big\x1.bin"))
                    && SayText.Text.Contains(Cut(Lang.N(1, "{0} copy deleted for good  ·  {1} freed", "{0} copies deleted for good  ·  {1} freed", Fmt.N(1), X))),
                    Fmt.Size(bigBytes) + " read again in " + bigSecs.ToString("0.0", CultureInfo.InvariantCulture) + " s = " + (bigBytes / 1048576.0 / Math.Max(0.01, bigSecs)).ToString("0", CultureInfo.InvariantCulture) + " MB a second");
                check("G: the \"things\" count goes down after a delete", Things() == thingsBefore - 1 && StatusText.Text.Contains(Cut(things(thingsBefore - 1))), Things() + " / " + thingsBefore);
                File.Delete(Path.Combine(ru, @"big\x1.bin"));

                // ---------------------------------------------------------------- F4 (round 3): the first window fits the screen
                var fitWords = new List<string>();
                bool allFit = true;
                double ow = Width, oh = Height;
                foreach (Rect area in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672) })
                {
                    Rect r = FitInto(new Size(1060, 720), new Size(MinWidth, MinHeight), area);         // the window's own first size
                    Width = r.Width; Height = r.Height;
                    UpdateLayout();
                    Point corner = UpdateBtn.TranslatePoint(new Point(UpdateBtn.ActualWidth, UpdateBtn.ActualHeight), Root);
                    bool ok = r.Left >= area.Left && r.Top >= area.Top && r.Right <= area.Right && r.Bottom <= area.Bottom
                        && corner.Y <= Root.ActualHeight - 4 && corner.X <= Root.ActualWidth && Math.Abs(r.Left + r.Width / 2 - area.Width / 2) < 1;
                    allFit &= ok;
                    fitWords.Add(area.Width + "x" + area.Height + ": " + r.Width + "x" + r.Height + " at " + r.Left + "," + r.Top + ", bottom bar ends at " + corner.Y.ToString("0") + " of " + Root.ActualHeight.ToString("0"));
                }
                Width = ow; Height = oh;
                UpdateLayout();
                check("F4: the first window fits the usable screen (1536x816 and 1280x672), centred, the bottom bar inside; smallest size at most 900x600",
                    allFit && MinWidth <= 900 && MinHeight <= 600, string.Join(" | ", fitWords));

                // ---------------------------------------------------------------- what the command line gives (2026-12-12)
                string sa = P("startargs");
                Directory.CreateDirectory(Path.Combine(sa, "one"));
                Directory.CreateDirectory(Path.Combine(sa, "two"));
                File.WriteAllText(Path.Combine(sa, @"one\holiday plan.txt"), "x");
                File.WriteAllText(Path.Combine(sa, @"one\other.txt"), "x");
                SetDupMode(false);
                // a file: its folder is the place, its name in the box, selected
                BeginWith(new[] { "\"" + Path.Combine(sa, @"one\holiday plan.txt") + "\"" });
                bool rd1 = await ReadDone();
                check("a file given at the start: its folder is the place, its name in the box (selected), and it is found",
                    rd1 && set.Place == Reader.NormRoot(Path.Combine(sa, "one")) && Box.Text == "\"holiday plan.txt\"" && Box.SelectedText == Box.Text
                    && rows.Count == 1 && rows[0].Name == "holiday plan.txt", set.Place + " / " + Box.Text + " / " + rows.Count);
                // something that is not there, while the remembered place is "everywhere": said, nothing read
                Box.Text = "";
                debounce.Stop();
                StopAll(false);
                set.Place = "*";
                int everywhereAsked = 0;
                var realEverywhere = Drives.Everywhere;
                Drives.Everywhere = () => { everywhereAsked++; return new List<string>(); };
                BeginWith(new[] { Path.Combine(sa, "not here.txt") });
                await Task.Delay(300);
                Drives.Everywhere = realEverywhere;
                check("something given that is not there: said in the status line, nothing is read (never \"everywhere\")",
                    everywhereAsked == 0 && !AnyReading && set.Place == "*"
                    && SayText.Text.Contains(Lang.F("\"{0}\" is not a file or folder that is there: nothing was read. pick a place above", Fmt.Middle(Path.Combine(sa, "not here.txt"), 60))), SayText.Text);
                check("round 3: then the place button says there is no place (not the place before)", PlaceText.Text == Lang.T("no place: pick one") && parts.Count == 0, PlaceText.Text);
                // several folders: the first, said
                BeginWith(new[] { Path.Combine(sa, "one"), Path.Combine(sa, "two"), sa });
                bool rd2 = await ReadDone();
                check("several folders given: the first is shown and the status line says so",
                    rd2 && set.Place == Reader.NormRoot(Path.Combine(sa, "one")) && SayText.Text.Contains(Lang.F("{0} folders were given: showing the first", Fmt.N(3))), SayText.Text);
                // round 3: a name ending in a space, given exactly as the right-click helper passes it
                string spaced = Path.Combine(sa, "two", "endsspace ");
                File.WriteAllText(@"\\?\" + spaced, "x");
                BeginWith(new[] { spaced });
                bool rd3 = await ReadDone();
                check("round 3: a file whose name ends in a space, given on the command line, is taken exactly: its folder, and it is found",
                    rd3 && set.Place == Reader.NormRoot(Path.Combine(sa, "two")) && rows.Count == 1 && rows[0].Name == "endsspace ", set.Place + " / [" + Box.Text + "] / " + rows.Count + " / " + SayText.Text);
                Box.Text = "";
                debounce.Stop();
            }
            catch (Exception ex) { bad++; lines.Add("FAIL  the window test stopped: " + ex); }
            HubLink.Exe = "";
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count + " checks, " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s)" : "UITEST FAIL (" + bad + " of " + lines.Count + ")");
            try { File.WriteAllLines(resultFile, lines); } catch { }
            StopAll(false);
            try { Task.WaitAll(saves.ToArray(), 20000); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }

        bool Pick2(List<MenuLine> menu, string text)
        {
            lastMenu = menu;
            return Pick(text);
        }
    }
}
