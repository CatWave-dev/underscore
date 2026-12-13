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
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Sizer
{
    internal static class Ui
    {
        public static readonly Brush Text = Make("#F3E3B8"), Bright = Make("#FFF7E0"), Dim = Make("#94845C"), Faint = Make("#5A4E32"),
            Accent = Make("#FFC857"), Go = Make("#37F58B"), GoDim = Make("#2FA868"), Red = Make("#FF6B5E");

        static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    public abstract class Notifier : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
    }

    public sealed class DriveVm
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Free { get; set; }
        public string Tip { get; set; }
        public double Percent { get; set; }
        public Brush Bar { get; set; }
    }

    public sealed class CrumbVm
    {
        public string Text { get; set; }
        public string Sep { get; set; }
        public Brush Brush { get; set; }
        public Node Node;
    }

    // a line that can be ticked: the choice is kept by the window, which may say no
    public abstract class PickVm : Notifier
    {
        public MainWindow Owner;
        public string Path { get; set; }
        public long Size;
        public string Label = "";
        public bool CanMove;
        bool selected;

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                if (Owner != null && !Owner.Toggle(Path, Size, value))
                {
                    Owner.Dispatcher.BeginInvoke(new Action(() => N("Selected")));       // refused: put the box back
                    return;
                }
                selected = value;
                N("Selected");
            }
        }

        public void SetQuiet(bool value) { if (selected != value) { selected = value; N("Selected"); } }
    }

    public sealed class RowVm : PickVm
    {
        public Node Node;
        public bool IsDir;
        public long FilesCount, Newest;
        public string Name { get; set; }
        public string KindText { get; set; }
        public string KindTip { get; set; }
        public Brush NameBrush { get; set; }
        public Brush KindBrush { get; set; }
        public Brush Bar { get; set; }
        public double Percent { get; set; }
        public string SizeText { get; set; }
        public string PctText { get; set; }
        public string FilesText { get; set; }
        public string AgeText { get; set; }
        public Visibility CheckVisibility { get; set; }
        public long Cloud;                 // a file only in the cloud: its size there (0 on this PC)
    }

    public sealed class FindingVm : PickVm
    {
        public Node Node;
        public string Shown { get; set; }
        public string KindText { get; set; }
        public Brush KindBrush { get; set; }
        public string SizeText { get; set; }
        public string Note { get; set; }
        public Brush NoteBrush { get; set; }
    }

    // one ticked thing, with the folder it should go into
    public sealed class BasketVm : Notifier
    {
        public string Path { get; set; }
        public long Size;
        public string SizeText { get; set; }
        public string Shown { get; set; }
        public bool Manual;          // its destination was set by hand: "all to" leaves it alone
        string dest = "";

        public string Dest
        {
            get { return dest; }
            set { value = value ?? ""; if (dest == value) return; dest = value; Manual = true; N("Dest"); }
        }

        public void SetAuto(string value)
        {
            value = value ?? "";
            Manual = false;
            if (dest == value) return;
            dest = value;
            N("Dest");
        }
    }

    // what a right click (or the Del key) is about
    public sealed class Target
    {
        public string Path, Label = "";
        public long Size;
        public Node Node;            // the folder, when it is one
        public Node Parent;          // the folder it sits in
        public bool CanMove;
        public string Note = "";     // what deleting it really frees, when that is not its size ("frees nothing: …")
        public long Cloud;           // how much of it is only in the cloud: deleting it deletes it there too
    }

    public sealed class Settings
    {
        public string LastPath { get; set; } = "";
        public string Dest { get; set; } = "";
        public bool Layout { get; set; } = true;
        public string Hauler { get; set; } = "";
        public double Width { get; set; }
        public double Height { get; set; }
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public bool Max { get; set; }
        public double MapWidth { get; set; }            // how wide he made the map (0 = as it comes)
        public double MoveHeight { get; set; }          // how high he made the "to move" list

        static string FilePath { get { return System.IO.Path.Combine(AppPaths.Data, "settings.json"); } }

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

    public partial class MainWindow : Window
    {
        public List<RowVm> Rows { get { return rows; } }
        public List<FindingVm> Findings { get { return findingRows; } }
        public ObservableCollection<BasketVm> Basket { get; } = new ObservableCollection<BasketVm>();

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string Hint { get { return Lang.T("enter = go in  ·  alt+left = back  ·  space = tick  ·  right-click = menu  ·  del = delete  ·  F5 = scan again"); } }

        // columns whose words are longer in French: sized for the longer of the languages' words, measured (see the
        // window test), so the English window stays exactly as it was
        public static GridLength AgeWidth { get { return new GridLength(Lang.IsEnglish ? 104 : 124); } }
        public static GridLength FindKindWidth { get { return new GridLength(Lang.IsEnglish ? 68 : 100); } }

        readonly Settings settings;
        readonly DispatcherTimer timer;
        readonly Brush segOn, segGo, segRed;
        readonly Dictionary<string, BasketVm> selected = new Dictionary<string, BasketVm>(StringComparer.OrdinalIgnoreCase);
        readonly ContextMenu rowMenu, mapMenu;

        Scanner scanner;
        Task scanTask;
        Node root, current;
        List<Node> findings = new List<Node>();
        List<RowVm> rows = new List<RowVm>();
        List<FindingVm> findingRows = new List<FindingVm>();
        string sortBy = "size";
        bool sortDown = true, scanning, deleting, demo, testing, ready;
        PickVm lastPick;                 // the line under the cursor, in whichever list was used last
        Target menuTarget, pendingDelete;
        DateTime scanStart, lastLive;
        long driveUsed;
        internal Func<string, IntPtr, string> recycler = (path, owner) => Native.Recycle(path, owner, false);      // replaced in the window test

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            UpBtn.Content = MapUpBtn.Content = Lang.T("up", "folder");     // one folder up ("up" alone means something else in other tools)
            Panes.ColumnDefinitions[0].MinWidth = LeftMin;          // the folders' table, sized for the words of this language
            DataContext = this;
            segOn = (Brush)FindResource("SegOn");
            segGo = (Brush)FindResource("SegGo");
            segRed = (Brush)FindResource("SegRed");
            settings = Settings.Load();
            // F6: the place of last time changes where things go, so it is only offered (double-click the field), never filled in
            LayoutBox.IsChecked = true;
            DestBox.Text = "";
            if (!string.IsNullOrWhiteSpace(settings.Dest)) DestBox.Tag = Lang.F("last time: {0}  (double-click to use it)", settings.Dest);
            PathBox.Text = settings.LastPath ?? "";
            if (settings.MapWidth >= MapCol.MinWidth) MapCol.Width = new GridLength(settings.MapWidth);
            if (settings.MoveHeight >= MoveRow.MinHeight) MoveRow.Height = new GridLength(settings.MoveHeight);
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += Tick;
            Map.Picked += n => { if (!scanning && !deleting && n.Kind != Kind.Link && n.Kind != Kind.Denied) ShowFolder(n, null); };
            Map.Hover += text => { if (ConfirmBar.Visibility != Visibility.Visible) StatusText.Text = text.Length > 0 ? text : Hint; };
            rowMenu = MakeMenu(false);
            mapMenu = MakeMenu(true);
            FolderList.ContextMenu = rowMenu;
            Map.ContextMenu = mapMenu;
            LoadDrives();
            ready = true;
            Status("");
            SetState();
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
            if (!demo && !testing && !RestorePlace()) FitInto(SystemParameters.WorkArea);
            Activated += OnBackInFront;
        }

        // F4: the first window is never bigger than the usable part of the screen, and is centred when it had to shrink
        internal bool FitInto(Rect work)
        {
            bool shrank = false;
            if (Width > work.Width) { Width = Math.Max(MinWidth, work.Width); shrank = true; }
            if (Height > work.Height) { Height = Math.Max(MinHeight, work.Height); shrank = true; }
            if (shrank)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
                Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
            }
            return shrank;
        }

        void OnDestBoxDouble(object sender, MouseButtonEventArgs e)
        {
            if (DestBox.Text.Length == 0 && !string.IsNullOrWhiteSpace(settings.Dest)) { DestBox.Text = settings.Dest; DestBox.CaretIndex = DestBox.Text.Length; }
        }

        // the place, size and "maximised" of the last run, only if that place still fits a screen (as Finder)
        bool RestorePlace()
        {
            try
            {
                Settings s = settings;
                if (s.Width < MinWidth || s.Height < MinHeight) return false;
                if (double.IsNaN(s.Left) || double.IsNaN(s.Top)) return false;     // an older settings file: only a size, which may not fit this screen
                if (!PlaceFits(s.Left, s.Top, s.Width, s.Height)) return false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.Left; Top = s.Top; Width = s.Width; Height = s.Height;
                if (s.Max) WindowState = WindowState.Maximized;
                return true;
            }
            catch { return false; }
        }

        internal bool PlaceFits(double left, double top, double width, double height)
        {
            Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            return Native.FitsAScreen((int)(left * m.M11), (int)(top * m.M22), (int)((left + width) * m.M11), (int)((top + height) * m.M22));
        }

        void RememberPlace()
        {
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < MinWidth || b.Height < MinHeight) return;
            settings.Left = b.Left; settings.Top = b.Top; settings.Width = b.Width; settings.Height = b.Height;
            settings.Max = WindowState == WindowState.Maximized;
        }

        // ------------------------------------------------------------ small helpers

        void Status(string text) { StatusText.Text = string.IsNullOrEmpty(text) ? Hint : text; }

        internal void Say(string text) { Status(text); }

        static string Shorten(string path, int max)
        {
            if (path == null) return "";
            if (path.Length <= max) return path;
            int head = max / 3;
            return path.Substring(0, head) + "…" + path.Substring(path.Length - (max - head - 1));
        }

        static bool IsInside(string child, string parent)
        {
            return child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        string Relative(string path)
        {
            if (root == null) return path;
            string prefix = root.FullPath().TrimEnd('\\') + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
        }

        void SetState()
        {
            if (!ready) return;
            bool busy = scanning || deleting;
            ScanBtn.IsEnabled = !busy;
            StopBtn.IsEnabled = scanning;
            UpBtn.IsEnabled = !busy && current != null && current.Parent != null;
            MapUpBtn.IsEnabled = UpBtn.IsEnabled;               // the same "up", next to the map
            EmptyHint.Visibility = root == null && !scanning ? Visibility.Visible : Visibility.Collapsed;
            MapHint.Visibility = EmptyHint.Visibility;
            bool any = !busy && HaulTargets().Count > 0;
            HaulBtn.IsEnabled = any; CopyBtn.IsEnabled = any; NoneBtn.IsEnabled = selected.Count > 0;
            DeleteBtn.Visibility = !busy && DeleteTarget() != null ? Visibility.Visible : Visibility.Hidden;       // Hidden keeps its room: nothing moves
            PickVm high = Highlighted();
            if (selected.Count > 0) { SelText.Text = Lang.F("ticked: {0}  ·  {1}", Fmt.N(selected.Count), Fmt.Size(selected.Values.Sum(b => b.Size))); SelText.Foreground = Ui.Go; }
            else if (high != null) { SelText.Text = Lang.F("highlighted: {0}  ·  {1}", Shorten(high.Label, 22), Fmt.Size(high.Size)); SelText.Foreground = Ui.Accent; }
            else { SelText.Text = Lang.T("click a line to move it"); SelText.Foreground = Ui.Dim; }
            if (deleting) { StateTag.Text = Lang.T("[ deleting ]"); StateTag.Foreground = Ui.Red; }
            else if (scanning) { StateTag.Text = Lang.T("[ scanning ]"); StateTag.Foreground = Ui.Accent; }
            else if (root != null) { StateTag.Text = Lang.T("[ done ]"); StateTag.Foreground = Ui.Go; }
            else { StateTag.Text = Lang.T("[ idle ]"); StateTag.Foreground = Ui.Dim; }
            ShowPanel();
        }

        void LoadDrives()
        {
            if (demo) return;
            var list = new List<DriveVm>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                    long total = d.TotalSize, free = d.AvailableFreeSpace;
                    if (total <= 0) continue;
                    double pct = (total - free) * 100.0 / total;
                    list.Add(new DriveVm
                    {
                        Name = d.Name.TrimEnd('\\'), Path = d.Name, Percent = pct, Free = Lang.F("{0} free", Fmt.Size(free)),
                        Bar = pct >= 90 ? segRed : segOn,
                        Tip = Lang.F("scan {0}   {1} used of {2}", d.Name, Fmt.Size(total - free), Fmt.Size(total)) + (string.IsNullOrEmpty(d.VolumeLabel) ? "" : "   (" + d.VolumeLabel + ")")
                    });
                }
                catch { }
            }
            DriveList.ItemsSource = list;
        }

        // ------------------------------------------------------------ scanning

        public void StartScan(string path) { userScanAt = DateTime.UtcNow; StartScan(path, null); }

        DateTime userScanAt = DateTime.MinValue;      // when he last started a scan himself

        // ticks (and their places) to put back after a scan that Sizer started by itself, and the folder that was on screen
        List<BasketVm> keepTicks;
        string keepFolder, afterScan;
        double lastScanSeconds = -1;

        // again: a scan Sizer starts by itself (after a part-way delete, after Hauler): what was ticked and still
        // exists stays ticked, the same folder comes back on screen, and 'then' is said when it is done
        void StartScan(string path, string then)
        {
            if (scanning || deleting) return;
            string full;
            try { full = Scanner.NormRoot(path ?? ""); }
            catch { Status(Lang.T("that is not a folder path")); return; }
            if (!Directory.Exists(full)) { Status(Lang.F("no such folder: {0}", full)); return; }
            keepTicks = then != null ? Basket.ToList() : null;
            keepFolder = then != null && current != null ? current.FullPath() : null;
            afterScan = then;
            PathBox.Text = full;
            settings.LastPath = full;
            touched.Clear();
            backList.Clear(); forwardList.Clear();
            listGen++;
            HideConfirm();
            selected.Clear();
            Basket.Clear();
            lastPick = null;
            root = null; current = null;
            rows = new List<RowVm>(); FolderList.ItemsSource = rows;
            findingRows = new List<FindingVm>(); FindingList.ItemsSource = findingRows;
            findings = new List<Node>();
            Crumbs.ItemsSource = null; HereText.Text = ""; MapWhere.Text = "";
            Map.Show(null);
            driveUsed = 0;
            try
            {
                string r = Path.GetPathRoot(full) ?? "";
                if (string.Equals(r, full, StringComparison.OrdinalIgnoreCase)) { var d = new DriveInfo(r); driveUsed = d.TotalSize - d.TotalFreeSpace; }
            }
            catch { }
            scanner = new Scanner();
            Scanner s = scanner;
            scanning = true;
            scanStart = DateTime.UtcNow;
            lastLive = DateTime.MinValue;
            scanTask = Task.Run(() => s.Run(full, new ScanOptions()));
            timer.Start();
            Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
            Status(then != null ? Lang.T("scanning again…") : "");
            SetState();
        }

        void Tick(object sender, EventArgs e)
        {
            Scanner s = scanner;
            if (s == null) return;
            if (!s.Running && scanTask != null && scanTask.IsCompleted) { FinishScan(s); return; }
            long files = Interlocked.Read(ref s.Files), bytes = Interlocked.Read(ref s.Bytes), dirs = Interlocked.Read(ref s.Dirs);
            double secs = Math.Max(0.05, (DateTime.UtcNow - scanStart).TotalSeconds);
            double pct = driveUsed > 0 ? Math.Min(99, bytes * 100.0 / driveUsed) : -1;
            ScanBar.Value = pct >= 0 ? pct : (secs * 40) % 100;
            if (pct >= 0) { Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal; Taskbar.ProgressValue = pct / 100; }
            ScanLine.Text = (pct >= 0 ? Lang.Pct(pct.ToString("0", Inv)) + "  ·  " : "") + Fmt.Files(files) + "  ·  " + Fmt.Size(bytes) + "  ·  " + Fmt.Folders(dirs) + "  ·  "
                            + Lang.F("{0} files/s", Fmt.N((long)(files / secs))) + "  ·  " + Fmt.Span(secs) + "     " + Shorten(s.Current, 60);
            ScanLine.Foreground = Ui.Text;
            if ((DateTime.UtcNow - lastLive).TotalMilliseconds >= 400) { lastLive = DateTime.UtcNow; ShowLive(s); }
        }

        // while the scan runs: the top folders, growing
        void ShowLive(Scanner s)
        {
            Node r = s.Root;
            if (r == null) return;
            Node[] kids = r.Children;
            var list = new List<RowVm>();
            long sum = Interlocked.Read(ref r.Live);
            if (kids != null) foreach (Node c in kids) sum += Interlocked.Read(ref c.Live);
            sum = Math.Max(1, sum);
            if (kids != null)
                foreach (Node c in kids)
                {
                    long live = Interlocked.Read(ref c.Live);
                    bool go = Kinds.CanGo(c.Kind);
                    list.Add(new RowVm
                    {
                        Node = c, Name = c.Name + "\\", Size = live, NameBrush = Ui.Text, KindText = Kinds.Tag(c.Kind), KindBrush = go ? Ui.Go : Ui.Dim,
                        Percent = live * 100.0 / sum, Bar = go ? segGo : segOn, SizeText = Fmt.Size(live), PctText = "", FilesText = "", AgeText = "",
                        CheckVisibility = Visibility.Hidden
                    });
                }
            list.Sort((a, b) => b.Size.CompareTo(a.Size));
            rows = list;
            FolderList.ItemsSource = rows;
            HereText.Text = Lang.T("counting…");
        }

        void FinishScan(Scanner s)
        {
            timer.Stop();
            scanning = false;
            Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
            lastScanSeconds = s.Seconds;
            if (!demo && !testing && !IsActive) Native.FlashUntilFront(new WindowInteropHelper(this).Handle);
            string then = afterScan;
            List<BasketVm> keep = keepTicks;
            string folder = keepFolder;
            afterScan = null; keepTicks = null; keepFolder = null;
            if (s.Cancelled || !s.Done)
            {
                ScanBar.Value = 0;
                ScanLine.Text = s.Cancelled ? Lang.T("stopped. scan again to see sizes.") : Lang.F("could not scan: {0}", s.Error);
                ScanLine.Foreground = s.Cancelled ? Ui.Dim : Ui.Red;
                rows = new List<RowVm>(); FolderList.ItemsSource = rows;
                HereText.Text = "";
                SetState();
                return;
            }
            root = s.Root;
            findings = s.Findings;
            ScanBar.Value = 100;
            ScanLine.Foreground = Ui.Text;
            ScanLine.Text = Lang.F("done in {0}", Fmt.Span(s.Seconds)) + "  ·  " + Fmt.Files(root.TotalFiles) + "  ·  " + Fmt.Size(root.TotalSize) + "  ·  " + Fmt.Folders(root.TotalDirs)
                            + (root.TotalCloud > 0 ? "  ·  " + Lang.F("{0} only in the cloud", Fmt.Size(root.TotalCloud)) : "")
                            + (s.DeniedCount > 0 ? "  ·  " + Lang.F("{0} unreadable", Fmt.N(s.DeniedCount)) : "")
                            + (s.Links > 0 ? "  ·  " + Lang.N(s.Links, "{0} link not followed", "{0} links not followed", Fmt.N(s.Links)) : "");
            ShowFindings();
            if (keep != null) PutTicksBack(keep);
            Node back = folder != null ? NodeAt(folder) : null;
            ShowFolder(back ?? root, null);
            LoadDrives();
            if (then != null) Status(then);
            SetState();
        }

        // a folder of the tree on screen, by its path (null = not in it)
        internal Node NodeAt(string path)
        {
            if (root == null || path == null) return null;
            string top = root.FullPath().TrimEnd('\\');
            if (string.Equals(path.TrimEnd('\\'), top, StringComparison.OrdinalIgnoreCase)) return root;
            if (!IsInside(path, top)) return null;
            Node n = root;
            foreach (string part in path.Substring(top.Length).Trim('\\').Split('\\'))
            {
                if (n.Children == null) return null;
                n = n.Children.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
                if (n == null) return null;
            }
            return n;
        }

        // after a scan Sizer started by itself: what is still there stays ticked, with the place it had; what is gone is unticked
        void PutTicksBack(List<BasketVm> keep)
        {
            foreach (BasketVm b in keep)
            {
                long size;
                Node n = NodeAt(b.Path);
                if (n != null) size = n.TotalSize;
                else if (File.Exists(b.Path)) { try { size = new FileInfo(b.Path).Length; } catch { continue; } }
                else continue;
                var nb = new BasketVm { Path = b.Path, Size = size, SizeText = Fmt.Size(size), Shown = Relative(b.Path) };
                if (b.Manual) nb.Dest = b.Dest; else nb.SetAuto(Scanner.DestFor(b.Path, AllTo, KeepLayout));
                selected[b.Path] = nb;
                Basket.Add(nb);
            }
            foreach (FindingVm f in findingRows) f.SetQuiet(selected.ContainsKey(f.Path));
        }

        // ------------------------------------------------------------ the folder list

        RowVm DirRow(Node c, long total)
        {
            bool go = Kinds.CanGo(c.Kind);
            bool warn = go && (c.Unsure || (c.HasRepo && c.Kind != Kind.Bin));
            string tip = go ? Lang.F("maybe junk: {0}", Kinds.Note(c.Kind)) + (c.Unsure ? "  \u00b7  " + Lang.T("but it holds a few huge files: maybe not junk at all") : "") + (c.HasRepo && c.Kind != Kind.Bin ? "  \u00b7  " + Lang.T("git work inside: check inside first") : "") : Kinds.Note(c.Kind);
            double pct = c.TotalSize * 100.0 / total;
            string kindText = Kinds.Tag(c.Kind) + (c.Unsure ? "?" : "");
            Brush kindBrush = warn ? Ui.Red : go ? Ui.Go : Ui.Dim;
            // an ordinary folder that HOLDS things that may be junk: say how much, so you know where to dig
            if (c.Kind == Kind.None && c.GoSize >= (100L << 20) && c.GoSize * 50 >= c.TotalSize)
            {
                kindText = Lang.F("{0} inside", Fmt.Size(c.GoSize));
                kindBrush = Ui.GoDim;
                tip = Lang.F("{0} of it is in folders that may be junk (caches, temp files, build output): go in to see them", Fmt.Size(c.GoSize));
            }
            else if (c.Kind == Kind.None && c.TotalCloud > 0)
            {
                kindText = Lang.T("+ cloud");
                tip = Lang.F("and {0} only in the cloud, 0 on this PC (not counted in its size)", Fmt.Size(c.TotalCloud));
            }
            var r = new RowVm
            {
                Owner = this, Node = c, Path = c.FullPath(), IsDir = true, Name = c.Name + "\\", Size = c.TotalSize, FilesCount = c.TotalFiles, Newest = c.Newest,
                NameBrush = c.Kind == Kind.Denied || c.Kind == Kind.Link ? Ui.Dim : Ui.Bright,
                KindText = kindText, KindBrush = kindBrush, KindTip = tip.Length > 0 ? tip : null,
                Percent = pct, Bar = go && !c.Unsure ? segGo : segOn, SizeText = Fmt.Size(c.TotalSize), PctText = Fmt.Pct(pct),
                FilesText = Fmt.N(c.TotalFiles), AgeText = Fmt.Age(c.Newest),
                CheckVisibility = c.Kind == Kind.Link || c.Kind == Kind.Denied ? Visibility.Hidden : Visibility.Visible
            };
            r.SetQuiet(selected.ContainsKey(r.Path));
            r.CanMove = r.CheckVisibility == Visibility.Visible;
            r.Label = c.Name + "\\";
            return r;
        }

        RowVm FileRow(string name, string path, long size, long newest, long total, bool pick, long cloud = 0)
        {
            double pct = size * 100.0 / total;
            var r = new RowVm
            {
                Owner = this, Path = path, IsDir = false, Name = name, Size = size, FilesCount = 0, Newest = newest, NameBrush = Ui.Dim, KindText = "", KindBrush = Ui.Dim,
                Percent = pct, Bar = segOn, SizeText = Fmt.Size(size), PctText = Fmt.Pct(pct), FilesText = "", AgeText = Fmt.Age(newest),
                CheckVisibility = pick ? Visibility.Visible : Visibility.Hidden, Cloud = cloud
            };
            if (cloud > 0)
            {
                // only in the cloud: never read (that would download it)
                r.KindText = Lang.T("in the cloud");
                r.KindTip = Lang.F("in the cloud, 0 on this PC: {0} in the cloud", Fmt.Size(cloud));
            }
            if (pick) r.SetQuiet(selected.ContainsKey(path));
            r.CanMove = pick;
            r.Label = name;
            return r;
        }

        // a folder with more files than this is listed on a background task, so the window never freezes on it
        internal int syncFileLimit = 2000;
        int listGen;

        sealed class FileLine { public string Name, Full; public long Size, When, CloudSize; }

        // the biggest files directly inside a folder (at most 'max'), without sorting all of them
        static List<FileLine> BiggestFiles(string folder, int max)
        {
            var heap = new PriorityQueue<FileLine, long>();
            try
            {
                var list = new System.IO.Enumeration.FileSystemEnumerable<FileLine>(Scanner.Exact(folder),       // "foo " as itself, not its neighbour "foo"
                    (ref System.IO.Enumeration.FileSystemEntry e) => Scanner.IsCloud(e.Attributes)
                        ? new FileLine { Name = e.FileName.ToString(), Size = 0, CloudSize = e.Length, When = e.LastWriteTimeUtc.UtcTicks }      // only in the cloud: 0 on this PC
                        : new FileLine { Name = e.FileName.ToString(), Size = e.Length, When = e.LastWriteTimeUtc.UtcTicks },
                    new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true })
                { ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.IsDirectory };
                foreach (FileLine f in list)
                {
                    if (heap.Count < max) heap.Enqueue(f, f.Size);
                    else if (f.Size > heap.Peek().Size) { heap.Dequeue(); heap.Enqueue(f, f.Size); }
                }
            }
            catch { }
            var all = new List<FileLine>(heap.Count);
            while (heap.Count > 0) { FileLine f = heap.Dequeue(); f.Full = Path.Combine(folder, f.Name); all.Add(f); }
            all.Reverse();
            return all;
        }

        List<RowVm> FolderRows(Node n, List<FileLine> files, bool listing)
        {
            long total = Math.Max(1, n.TotalSize);
            var list = new List<RowVm>();
            if (n.Children != null) foreach (Node c in n.Children) list.Add(DirRow(c, total));
            if (n.OwnFiles > 0)
            {
                long shown = 0; int count = 0;
                if (files != null) foreach (FileLine f in files) { list.Add(FileRow(f.Name, f.Full, f.Size, f.When, total, true, f.CloudSize)); shown += f.Size; count++; }
                if (n.OwnFiles > count && n.OwnSize > shown)
                    list.Add(FileRow(listing ? Lang.F("({0} here, listing them…)", Fmt.Files(n.OwnFiles))
                        : count == 0 ? Lang.F("({0} here)", Fmt.Files(n.OwnFiles)) : Lang.N(n.OwnFiles - count, "({0} smaller file)", "({0} smaller files)", Fmt.N(n.OwnFiles - count)),
                        null, n.OwnSize - shown, 0, total, false));
            }
            return list;
        }

        void ShowFolder(Node n, string selectPath)
        {
            if (n == null) return;
            if (!walking && current != null && current != n && root != null && Attached(current)) { backList.Add(current); forwardList.Clear(); }
            current = n;
            int gen = ++listGen;
            bool later = !demo && n.OwnFiles > syncFileLimit;
            List<FileLine> files = demo || n.OwnFiles == 0 || later ? null : BiggestFiles(n.FullPath(), 300);
            rows = FolderRows(n, files, later);
            SortRows();
            FolderList.ItemsSource = rows;
            if (later)
            {
                string path = n.FullPath();
                Task.Run(() => BiggestFiles(path, 300)).ContinueWith(t =>
                {
                    if (gen != listGen || current != n || scanning) return;        // the view moved on meanwhile
                    string keep = (FolderList.SelectedItem as RowVm)?.Path;
                    rows = FolderRows(n, t.Result, false);
                    SortRows();
                    FolderList.ItemsSource = rows;
                    RowVm again = keep == null ? null : rows.FirstOrDefault(r => string.Equals(r.Path, keep, StringComparison.OrdinalIgnoreCase));
                    if (again != null) { FolderList.SelectedItem = again; lastPick = again; }
                    SetState();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }

            var crumbs = new List<CrumbVm>();
            for (Node x = n; x != null; x = x.Parent) crumbs.Insert(0, new CrumbVm { Node = x, Text = x.Name.TrimEnd('\\'), Sep = "\\", Brush = Ui.Text });
            crumbs[crumbs.Count - 1].Sep = "";
            crumbs[crumbs.Count - 1].Brush = Ui.Accent;
            Crumbs.ItemsSource = crumbs;
            HereText.Text = Fmt.Size(n.TotalSize) + "  ·  " + Fmt.Files(n.TotalFiles) + "  ·  " + Fmt.Folders(n.TotalDirs);
            MapWhere.Text = n.Parent == null ? n.FullPath() : n.Name + "\\";
            Map.Show(n);
            RowVm pick = selectPath == null ? null : rows.FirstOrDefault(r => string.Equals(r.Path, selectPath, StringComparison.OrdinalIgnoreCase));
            if (pick == null && rows.Count > 0) pick = rows[0];
            lastPick = null;
            if (pick != null) { FolderList.SelectedItem = pick; FolderList.ScrollIntoView(pick); lastPick = pick; }
            SetState();
        }

        void SortRows()
        {
            Comparison<RowVm> c;
            if (sortBy == "name") c = (a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            else if (sortBy == "files") c = (a, b) => a.FilesCount.CompareTo(b.FilesCount);
            else if (sortBy == "age") c = (a, b) => a.Newest.CompareTo(b.Newest);
            else c = (a, b) => a.Size.CompareTo(b.Size);
            bool down = sortBy == "name" ? !sortDown : sortDown;
            rows.Sort((a, b) => down ? c(b, a) : c(a, b));
        }

        internal void SortBy(string what)
        {
            if (scanning || current == null) return;
            if (sortBy == what) sortDown = !sortDown; else { sortBy = what; sortDown = true; }
            RowVm keep = FolderList.SelectedItem as RowVm;
            SortRows();
            FolderList.ItemsSource = null;
            FolderList.ItemsSource = rows;
            if (keep != null) FolderList.SelectedItem = keep;
        }

        void OnSortName(object sender, RoutedEventArgs e) { SortBy("name"); }
        void OnSortSize(object sender, RoutedEventArgs e) { SortBy("size"); }
        void OnSortFiles(object sender, RoutedEventArgs e) { SortBy("files"); }
        void OnSortAge(object sender, RoutedEventArgs e) { SortBy("age"); }

        void GoUp()
        {
            if (scanning || deleting || current == null || current.Parent == null) return;
            string from = current.FullPath();
            ShowFolder(current.Parent, from);
        }

        void OpenRow(RowVm r)
        {
            if (scanning || deleting || r == null || !r.IsDir || r.Node == null) return;
            if (r.Node.Kind == Kind.Link) { Status(Lang.T("a link to another place: Sizer does not follow links")); return; }
            if (r.Node.Kind == Kind.Denied) { Status(Lang.T("Windows does not let this folder be read (try starting Sizer as administrator)")); return; }
            ShowFolder(r.Node, null);
        }

        void OnUp(object sender, RoutedEventArgs e) { GoUp(); }
        void OnRowDouble(object sender, MouseButtonEventArgs e)
        {
            var r = FolderList.SelectedItem as RowVm;
            if (r != null && !r.IsDir) OpenFile(r); else OpenRow(r);
        }

        void OnCrumb(object sender, RoutedEventArgs e)
        {
            var c = (sender as FrameworkElement)?.DataContext as CrumbVm;
            if (c != null && !scanning && !deleting) ShowFolder(c.Node, current != null ? current.FullPath() : null);
        }

        // ------------------------------------------------------------ the bottom panel: selected / could go

        void ShowFindings()
        {
            var list = new List<FindingVm>();
            foreach (Node f in findings)
            {
                string path = f.FullPath();
                bool repo = f.HasRepo && f.Kind != Kind.Bin;
                bool warn = f.Unsure || repo;
                var v = new FindingVm
                {
                    Owner = this, Node = f, Path = path, Size = f.TotalSize, Shown = Relative(path),
                    KindText = Kinds.Tag(f.Kind) + (f.Unsure ? "?" : ""), KindBrush = warn ? Ui.Red : Ui.Go, SizeText = Fmt.Size(f.TotalSize),
                    Note = repo ? Lang.T("! git work inside: check inside first") : f.Unsure ? Lang.T("? a few huge files: maybe not junk") : Kinds.Note(f.Kind),
                    NoteBrush = warn ? Ui.Red : Ui.Dim
                };
                v.SetQuiet(selected.ContainsKey(path));
                v.CanMove = true;
                v.Label = v.Shown;
                list.Add(v);
            }
            findingRows = list;
            FindingList.ItemsSource = findingRows;
        }

        // which list the bottom panel shows, and the line next to its switch
        void ShowPanel()
        {
            if (!ready) return;
            bool go = TabGo.IsChecked == true;
            FindingList.Visibility = go ? Visibility.Visible : Visibility.Collapsed;
            BasketList.Visibility = go ? Visibility.Collapsed : Visibility.Visible;
            BasketHint.Visibility = !go && Basket.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AllToRow.Visibility = go ? Visibility.Hidden : Visibility.Visible;          // Hidden: the list above keeps its height
            if (!go)
            {
                SummaryText.Foreground = Ui.Text;
                SummaryText.Text = Basket.Count == 0 ? "" : Fmt.Lines(Basket.Count) + "  ·  " + Fmt.Size(Basket.Sum(b => b.Size))
                    + "     " + Lang.T("each one can have its own place");
                return;
            }
            if (root == null) { SummaryText.Text = ""; return; }
            var per = new long[10];
            foreach (Node f in findings) if (!f.Red) per[(int)f.Kind] += f.TotalSize;          // red ones ("look first") are not counted as able to go
            long all = per.Sum();
            SummaryText.Foreground = Ui.Text;
            if (findings.Count == 0) { SummaryText.Text = Lang.T("nothing here looks like a cache, temp files, build output or an old backup"); SummaryText.Foreground = Ui.Dim; return; }
            var parts = new List<string>();
            foreach (Kind k in new[] { Kind.Temp, Kind.Cache, Kind.Build, Kind.Backup, Kind.Env, Kind.Logs, Kind.Bin })
                if (per[(int)k] > 0) parts.Add(Kinds.Tag(k) + " " + Fmt.Size(per[(int)k]));
            SummaryText.Text = Lang.F("{0} (a guess from the names):   {1}", Fmt.Size(all), string.Join("  ·  ", parts));
        }

        internal void OnTab(object sender, RoutedEventArgs e) { ShowPanel(); }

        void OnFindingDouble(object sender, MouseButtonEventArgs e)
        {
            var f = FindingList.SelectedItem as FindingVm;
            if (f == null || scanning || deleting || f.Node.Parent == null) return;
            ShowFolder(f.Node.Parent, f.Path);
            FolderList.Focus();
        }

        void Reveal(string path)
        {
            try
            {
                if (File.Exists(path) || Directory.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else Status(Lang.F("it is not there any more: {0}", path));
            }
            catch (Exception ex) { Status(Lang.F("could not open Explorer: {0}", ex.Message)); }
        }

        // ------------------------------------------------------------ ticking, destinations

        bool KeepLayout { get { return LayoutBox.IsChecked == true; } }
        string AllTo { get { return DestBox.Text.Trim().Trim('"'); } }

        // called by a tick box. false = refused.
        internal bool Toggle(string path, long size, bool on)
        {
            if (path == null || scanning || deleting) return false;
            if (!on)
            {
                Untick(path);
                SetState();
                return true;
            }
            string holder = selected.Keys.FirstOrDefault(p => IsInside(path, p));
            if (holder != null) { Status(Lang.F("already included: its folder {0} is already ticked", holder)); return false; }
            foreach (string inner in selected.Keys.Where(k => IsInside(k, path)).ToList()) Untick(inner);
            var b = new BasketVm { Path = path, Size = size, SizeText = Fmt.Size(size), Shown = Relative(path) };
            b.SetAuto(Scanner.DestFor(path, AllTo, KeepLayout));
            selected[path] = b;
            Basket.Add(b);
            Sync(path, true);
            SetState();
            return true;
        }

        void Untick(string path)
        {
            BasketVm b;
            if (!selected.TryGetValue(path, out b)) return;
            selected.Remove(path);
            Basket.Remove(b);
            Sync(path, false);
        }

        void Sync(string path, bool value)
        {
            foreach (RowVm r in rows) if (r.Path != null && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) r.SetQuiet(value);
            foreach (FindingVm f in findingRows) if (string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) f.SetQuiet(value);
        }

        internal void OnNone(object sender, RoutedEventArgs e)
        {
            foreach (string p in selected.Keys.ToList()) Untick(p);
            SetState();
        }

        // "all to" changed: every line that was not placed by hand follows
        void Reapply()
        {
            foreach (BasketVm b in Basket) if (!b.Manual) b.SetAuto(Scanner.DestFor(b.Path, AllTo, KeepLayout));
        }

        void OnDestAll(object sender, TextChangedEventArgs e) { if (ready) Reapply(); }
        internal void OnLayout(object sender, RoutedEventArgs e) { Reapply(); }

        void OnDestBrowse(object sender, RoutedEventArgs e)
        {
            var d = new OpenFolderDialog { Title = Lang.T("The same place for every ticked line") };
            try { if (Directory.Exists(DestBox.Text)) d.InitialDirectory = DestBox.Text; } catch { }
            if (d.ShowDialog(this) == true) DestBox.Text = d.FolderName;
        }

        void OnBasketRemove(object sender, RoutedEventArgs e)
        {
            var b = (sender as FrameworkElement)?.DataContext as BasketVm;
            if (b == null) return;
            Untick(b.Path);
            SetState();
        }

        // one line's own place; when several lines are highlighted, they all get it
        void OnBasketBrowse(object sender, RoutedEventArgs e)
        {
            var b = (sender as FrameworkElement)?.DataContext as BasketVm;
            if (b == null) return;
            var d = new OpenFolderDialog { Title = Lang.F("Where should {0} go? (it is placed INSIDE the folder you pick)", Shorten(b.Shown, 50)) };
            try { if (Directory.Exists(b.Dest)) d.InitialDirectory = b.Dest; } catch { }
            if (d.ShowDialog(this) != true) return;
            SetDest(b, d.FolderName);
        }

        internal void SetDest(BasketVm b, string folder)
        {
            var many = BasketList.SelectedItems.Cast<BasketVm>().ToList();
            if (!many.Contains(b)) many = new List<BasketVm> { b };
            foreach (BasketVm x in many) x.Dest = folder;
            Status(many.Count == 1 ? Lang.F("{0} goes to {1}", Shorten(b.Shown, 40), folder) : Lang.F("{0} lines go to {1}", Fmt.N(many.Count), folder));
        }

        void OnDestDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDestDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            var b = (sender as FrameworkElement)?.DataContext as BasketVm;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (b == null || files == null || files.Length == 0) return;
            string p = files[0];
            if (!Directory.Exists(p)) p = Path.GetDirectoryName(p) ?? p;
            SetDest(b, p);
        }

        // ------------------------------------------------------------ what the big button acts on

        // the line under the cursor, if it is something that can be moved
        PickVm Highlighted()
        {
            if (scanning || lastPick == null || !lastPick.CanMove || lastPick.Path == null) return null;
            return rows.Contains(lastPick as RowVm) || findingRows.Contains(lastPick as FindingVm) ? lastPick : null;
        }

        // path -> the folder it goes into. The ticked lines, or, when nothing is ticked, the highlighted line.
        internal List<KeyValuePair<string, string>> HaulTargets()
        {
            var list = new List<KeyValuePair<string, string>>();
            if (selected.Count > 0)
            {
                foreach (BasketVm b in Basket.OrderByDescending(x => x.Size)) list.Add(new KeyValuePair<string, string>(b.Path, b.Dest.Trim().Trim('"')));
                return list;
            }
            PickVm high = Highlighted();
            if (high != null) list.Add(new KeyValuePair<string, string>(high.Path, Scanner.DestFor(high.Path, AllTo, KeepLayout)));
            return list;
        }

        internal List<string> HaulerArguments() { return Scanner.HaulerArgs(HaulTargets()); }

        void OnListPick(object sender, SelectionChangedEventArgs e) { Picked(sender); }
        void OnListFocus(object sender, KeyboardFocusChangedEventArgs e) { Picked(sender); }

        void Picked(object list)
        {
            var box = list as ListBox;
            if (box == null || (box != FolderList && box != FindingList)) return;
            var v = box.SelectedItem as PickVm;
            if (v == null || v == lastPick) return;
            lastPick = v;
            SetState();
        }

        string FindHauler()
        {
            if (!string.IsNullOrEmpty(HubLink.Exe) && File.Exists(HubLink.Exe)) return HubLink.Exe;      // inside the hub: Hauler is in the same program
            var places = new List<string> { settings.Hauler ?? "", Path.Combine(AppContext.BaseDirectory, "Hauler.exe") };
            try { places.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\hauler\app\Hauler.exe"))); } catch { }
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Hauler.exe"));
            string found = FirstOurHauler(places);
            if (found != null) return found;
            var d = new OpenFileDialog { Title = Lang.T("Where is Hauler.exe? (it does the moving)"), Filter = "Hauler|Hauler.exe|" + Lang.T("Programs") + "|*.exe" };
            if (d.ShowDialog(this) != true) return null;
            if (!IsOurHauler(d.FileName)) { Status(Lang.T("that is not Underscore's Hauler: it was not started")); return null; }
            settings.Hauler = d.FileName;
            return d.FileName;
        }

        // The stand-alone Sizer starts only a Hauler.exe that is ours: the one built from Underscore's Hauler (its
        // own name, product and company inside the file), never just any program that happens to be called Hauler.exe.
        internal static bool IsOurHauler(string path) { return IsOurTool(path, "Hauler"); }

        internal static bool IsOurTool(string path, string name)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                if (!string.Equals(Path.GetFileName(path), name + ".exe", StringComparison.OrdinalIgnoreCase)) return false;
                var v = FileVersionInfo.GetVersionInfo(path);
                return v.ProductName == name && v.CompanyName == name && string.Equals(v.OriginalFilename, name + ".dll", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static string FirstOurHauler(IEnumerable<string> places)
        {
            foreach (string p in places) if (IsOurHauler(p)) return p;
            return null;
        }

        void Handoff(List<KeyValuePair<string, string>> items)
        {
            if (scanning || deleting) return;
            if (items.Count == 0) { Status(Lang.T("click the folder you want to move (or tick several) first")); return; }
            List<string> args = Scanner.HaulerArgs(items);
            if (args.Sum(a => a.Length + 3) > 30000) { Status(Lang.T("too many for Hauler at once: tick fewer, or tick their parent folder")); return; }
            string exe = FindHauler();
            if (exe == null) { Status(Lang.T("Hauler was not found: it is the program that does the moving")); return; }
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                if (string.Equals(exe, HubLink.Exe, StringComparison.OrdinalIgnoreCase)) foreach (string a in HubLink.Prefix) psi.ArgumentList.Add(a);
                foreach (string a in args) psi.ArgumentList.Add(a);
                Process started = Process.Start(psi);
                haulerEnded = started == null ? null : (Func<bool>)(() => { try { return started.HasExited; } catch { return false; } });
                Status(Lang.N(items.Count, "Hauler is open with {0} line: check it there and press start. Then scan again here (F5).", "Hauler is open with {0} lines: check it there and press start. Then scan again here (F5).", Fmt.N(items.Count)));
                SaveSettings();
            }
            catch (Exception ex) { Status(Lang.F("could not start Hauler: {0}", ex.Message)); }
        }

        void OnHauler(object sender, RoutedEventArgs e) { Handoff(HaulTargets()); }

        // the Hauler that "move with Hauler" started: has it ended? (null = none started; replaced in the window test)
        internal Func<bool> haulerEnded;
        const double QuickScan = 30;

        // back in front after a hand-off: once that Hauler has ended, a quick scan (under 30 s last time) runs again by
        // itself; a long one is left to him (F5), as the line says
        void OnBackInFront(object sender, EventArgs e) { AfterHauler(); }

        // The click that brings the window back often IS a scan he starts himself: so wait a moment, and never start
        // while a scan runs or within a second of one he started.
        DispatcherTimer haulerWait;
        internal const int HaulerWaitMs = 1200;

        internal void AfterHauler()
        {
            if (haulerEnded == null) return;
            if (haulerWait == null)
            {
                haulerWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HaulerWaitMs) };
                haulerWait.Tick += (s, e) => { haulerWait.Stop(); AfterHaulerNow(); };
            }
            haulerWait.Stop();
            backAt = DateTime.UtcNow;
            haulerWait.Start();
        }

        DateTime backAt = DateTime.MinValue;

        internal void AfterHaulerNow()
        {
            if (haulerEnded == null || deleting || root == null || !haulerEnded()) return;
            // his own scan: running now, or started from a second before the window came back until now
            DateTime since = (backAt == DateTime.MinValue ? DateTime.UtcNow : backAt).AddSeconds(-1);
            if (scanning || userScanAt >= since)
            {
                haulerEnded = null;                   // his own scan is running (or just ran): that one is up to date
                return;
            }
            haulerEnded = null;
            if (lastScanSeconds < 0 || lastScanSeconds >= QuickScan) { Status(Lang.T("Hauler has ended: F5 scans again to show what changed")); return; }
            StartScan(root.FullPath(), Lang.T("Hauler has ended: scanned again, the sizes are up to date"));
        }

        void OnCopyPaths(object sender, RoutedEventArgs e)
        {
            try { var t = HaulTargets(); Clipboard.SetText(string.Join("\r\n", t.Select(kv => kv.Key))); Status(Lang.N(t.Count, "{0} path copied", "{0} paths copied", Fmt.N(t.Count))); }
            catch (Exception ex) { Status(Lang.F("could not copy the paths: {0}", ex.Message)); }
        }

        // ------------------------------------------------------------ right click: menu, delete

        ContextMenu MakeMenu(bool forMap)
        {
            var m = new ContextMenu();
            Action<string, Action<Target>, Brush> add = (text, act, brush) =>
            {
                var item = new MenuItem { Header = text };
                if (brush != null) item.Foreground = brush;
                item.Click += (s, e) => { Target t = menuTarget; if (t != null) act(t); };
                m.Items.Add(item);
            };
            // F7: show in folder, copy path first; then Sizer's own lines
            add(Lang.T("show in folder"), t => Reveal(t.Path), null);
            add(Lang.T("copy path"), t => { try { Clipboard.SetText(t.Path); Status(Lang.T("path copied")); } catch (Exception ex) { Status(Lang.F("could not copy the path: {0}", Plain(ex))); } }, null);
            m.Items.Add(new Separator());
            add(Lang.T("go in"), t => { if (t.Node != null && t.Node.Kind != Kind.Link && t.Node.Kind != Kind.Denied) ShowFolder(t.Node, null); else Status(Lang.T("that is not a folder you can go into")); }, null);
            add(Lang.T("tick / untick"), t => { if (t.CanMove) Toggle(t.Path, t.Size, !selected.ContainsKey(t.Path)); }, null);
            add(Lang.T("move with Hauler"), t => { if (t.CanMove) Handoff(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(t.Path, Scanner.DestFor(t.Path, AllTo, KeepLayout)) }); }, null);
            add(Lang.T("rename with Renamer"), t => { if (t.CanMove) SendTo("Renamer", t.Path); }, null);
            add(Lang.T("pack with Squeezer"), t => { if (t.CanMove) SendTo("Squeezer", t.Path); }, null);
            if (forMap)
            {
                var up = new MenuItem { Header = Lang.T("up", "folder") };
                up.Click += (s, e) => GoUp();
                m.Items.Add(up);
            }
            m.Items.Add(new Separator());
            add(Lang.T("delete…"), AskDelete, Ui.Red);
            add(Lang.T("delete for good…"), AskErase, Ui.Red);
            return m;
        }

        // Plain words for a Windows error, then what to do (as Morpher's and Squeezer's Plain)
        internal static string Plain(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return Lang.T("Windows refused (it is protected, or in use): try again, or close what uses it");
            if (ex is IOException) return Lang.T("it is in use or busy: close what uses it, then try again");
            return Lang.F("something went wrong ({0}): try again", ex.Message);
        }

        // hands a path to another tool of the family: the hub's own exe ("--tool renamer"), else that tool's own exe,
        // only if it is ours (as for Hauler)
        internal static string FindTool(string name)
        {
            var places = new List<string> { Path.Combine(AppContext.BaseDirectory, name + ".exe") };
            try { places.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\" + name.ToLowerInvariant() + @"\app\" + name + ".exe"))); } catch { }
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), name + ".exe"));
            foreach (string p in places) if (IsOurTool(p, name)) return p;
            return null;
        }

        void SendTo(string name, string path)
        {
            try
            {
                ProcessStartInfo psi;
                if (!string.IsNullOrEmpty(HubLink.Exe) && File.Exists(HubLink.Exe))
                {
                    psi = new ProcessStartInfo(HubLink.Exe) { UseShellExecute = false };
                    psi.ArgumentList.Add("--tool"); psi.ArgumentList.Add(name.ToLowerInvariant());
                }
                else
                {
                    string exe = FindTool(name);
                    if (exe == null) { Status(Lang.F("{0} was not found next to Sizer or on the Desktop", name)); return; }
                    psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                }
                psi.ArgumentList.Add(path);
                if (!testing) Process.Start(psi);
                lastSent = name + " " + path;
                Status(Lang.F("{0} is open with {1}: nothing happens until you say so there", name, Shorten(path, 50)));
            }
            catch (Exception ex) { Status(Lang.F("could not start {0}: {1}", name, Plain(ex))); }
        }

        internal string lastSent = "";          // for the window test: what SendTo would have started

        // a right click moves the cursor to the line under the mouse first
        void OnListRightDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement((ListBox)sender, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null) item.IsSelected = true;
        }

        internal Target TargetOf(RowVm r)
        {
            if (r == null || r.Path == null) return null;
            return new Target { Path = r.Path, Size = r.Size, Node = r.IsDir ? r.Node : null, Parent = current, Label = r.Label, CanMove = r.CanMove, Cloud = r.IsDir && r.Node != null ? r.Node.TotalCloud : r.Cloud };
        }

        void OnRowMenuOpening(object sender, ContextMenuEventArgs e)
        {
            menuTarget = scanning || deleting ? null : TargetOf(FolderList.SelectedItem as RowVm);
            if (menuTarget == null) e.Handled = true;       // nothing to act on: no menu
        }

        void OnMapMenuOpening(object sender, ContextMenuEventArgs e)
        {
            menuTarget = null;
            if (scanning || deleting || current == null) { e.Handled = true; return; }
            Node n = Map.NodeAt(Mouse.GetPosition(Map));
            if (n == null) { e.Handled = true; return; }
            menuTarget = new Target { Path = n.FullPath(), Size = n.TotalSize, Node = n, Parent = n.Parent, Label = n.Name + "\\", CanMove = n.Kind != Kind.Link && n.Kind != Kind.Denied, Cloud = n.TotalCloud };
        }

        // the question takes the footer's place (same height): nothing else on the window moves
        void HideConfirm()
        {
            pendingDelete = null;
            ConfirmBar.Visibility = Visibility.Collapsed;
            FooterBar.Visibility = Visibility.Visible;
        }

        void ShowConfirm()
        {
            ConfirmBar.Visibility = Visibility.Visible;
            FooterBar.Visibility = Visibility.Hidden;
        }

        // "delete for good" (his wish, 2026-12-12): asked for on its own (the menu line under "delete", or shift + del),
        // asked first like the other one, and it says in so many words that there is no way back.
        internal bool pendingForGood;
        internal Func<string, DateTime, string> eraser = (path, scanUtc) => Native.Erase(path, scanUtc);
        bool deletingForGood;
        static string GoneLine { get { return Lang.T("this does NOT go to the Recycle Bin: it cannot be brought back"); } }
        static string BinLine { get { return Lang.T("goes to the Recycle Bin: you can get it back"); } }
        readonly Dictionary<string, DateTime> touched = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);     // folder dates Sizer itself changed by deleting inside them

        // "" = it may be deleted now; else why not. Asked when the delete is asked for, and again at the "yes".
        string WhyNotNow(Target t, bool forGood = false)
        {
            string why = Scanner.WhyNotDelete(t.Path, AppContext.BaseDirectory, forGood);
            if (why.Length > 0) return why;
            if (root != null && string.Equals(Scanner.NormRoot(t.Path), root.FullPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return Scanner.No(Lang.T("that is the folder you scanned (scan the folder above it to delete it)"));
            DateTime known;
            why = Scanner.WhyChanged(t.Path, t.Node != null, scanStart, touched.TryGetValue(t.Path, out known) ? known : (DateTime?)null);
            if (why.Length > 0) return why;
            if (forGood) return "";
            if (t.Node != null)
            {
                // a short folder path can still HOLD a path the bin cannot take: Windows would then ask "permanently delete?"
                int longest = Scanner.LongestInside(t.Node, Scanner.NormRoot(t.Path).Length);
                if (longest > 259) return Scanner.No(Lang.F("a path inside it is too long for the Recycle Bin ({0} characters): only 'delete for good' works there", Fmt.N(longest)));
            }
            return binCheck(t.Path, t.Size);         // can the drive's bin take it at all? else Windows would offer to delete it for good
        }

        // what deleting it really frees: a file with another name (hard link) frees nothing; a sparse one less than its size
        internal static string FreeNote(Target t)
        {
            if (t.Node != null || t.Path == null) return "";
            if (t.Cloud > 0) return Lang.T("0 on this PC (it is in the cloud)");              // never opened: that could download it
            int links; long onDisk;
            Native.FileFacts(t.Path, out links, out onDisk);
            if (links > 1) return Lang.T("frees nothing: its content has another name");
            if (onDisk >= 0 && onDisk < t.Size) return Lang.F("frees only {0} (the rest was never on the disk)", Fmt.Size(onDisk));
            return "";
        }

        internal Func<string, long, string> binCheck = Scanner.WhyBinCannot;
        internal Func<string, long> binCount = root => Native.BinItems(root);       // replaced in the window test

        // what the "delete…" button and the Del key act on: the highlighted line; with none, the one ticked line
        internal Target DeleteTarget()
        {
            if (scanning || root == null) return null;
            PickVm high = Highlighted();
            if (high == null && selected.Count == 1)
            {
                string p = selected.Keys.First();
                high = (PickVm)rows.FirstOrDefault(r => string.Equals(r.Path, p, StringComparison.OrdinalIgnoreCase))
                       ?? findingRows.FirstOrDefault(f => string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase));
            }
            var row = high as RowVm;
            if (row != null) return TargetOf(row);
            var f2 = high as FindingVm;
            if (f2 != null && f2.Node != null) return new Target { Path = f2.Path, Size = f2.Size, Node = f2.Node, Parent = f2.Node.Parent, Label = f2.Label, CanMove = true, Cloud = f2.Node.TotalCloud };
            return null;
        }

        internal void OnDeleteBtn(object sender, RoutedEventArgs e)
        {
            Target t = DeleteTarget();
            if (t == null) { Status(Lang.T("click the line you want to delete first")); return; }
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) AskErase(t); else AskDelete(t);
        }

        internal void AskDelete(Target t) { Ask(t, false); }
        internal void AskErase(Target t) { Ask(t, true); }

        // The question sits in the footer, where the hand already is. Del (or "delete…") offers BOTH: the Recycle Bin, and a
        // red "DELETE FOR GOOD"; each is judged with all its own refusals, now and again at the yes. shift+del asks for
        // "for good" alone, as before.
        void Ask(Target t, bool forGood)
        {
            if (scanning || deleting || t == null) return;
            if (!t.CanMove) { Status(Lang.T("Sizer does not delete links or folders it could not read")); return; }
            string whyGood = WhyNotNow(t, true);
            string whyBin = forGood ? whyGood : WhyNotNow(t, false);
            string why = forGood ? whyGood : (whyBin.Length > 0 && whyGood.Length > 0 ? whyBin : "");
            if (why.Length > 0) { HideConfirm(); Status(Lang.F("not deleting {0}: {1}", Shorten(t.Path, 50), why)); return; }
            pendingDelete = t;
            pendingForGood = forGood;
            t.Note = FreeNote(t);
            string what = t.Note.Length > 0 ? Fmt.Size(t.Size) + ", " + t.Note : Fmt.Size(t.Size) + (t.Node != null ? ", " + Fmt.Files(t.Node.TotalFiles) : "");
            if (t.Cloud > 0) what = Lang.F("{0}, it also goes from the cloud", what);
            ConfirmText.Text = forGood ? Lang.F("DELETE FOR GOOD  {0}  {1}?", Shorten(t.Path, 40), what) : Lang.F("DELETE  {0}  {1}?", Shorten(t.Path, 40), what);
            ConfirmText.ToolTip = t.Path + "\n" + what;
            if (forGood)
            {
                DeleteYes.Content = Lang.T("[ YES, FOR GOOD: NO WAY BACK ]");
                DeleteYes.Visibility = Visibility.Visible;
                DeleteGood.Visibility = Visibility.Collapsed;
                Status(GoneLine);
            }
            else
            {
                DeleteYes.Content = Lang.T("[ YES, TO THE RECYCLE BIN ]");
                DeleteYes.Visibility = whyBin.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                DeleteGood.Visibility = whyGood.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                DeleteGood.ToolTip = Lang.T("deletes it at once, NOT to the Recycle Bin: it cannot be brought back (shift+del)");
                Status(whyBin.Length == 0 ? BinLine + "  ·  " + GoodLine : Lang.F("not to the Recycle Bin: {0}", whyBin));
            }
            ShowConfirm();
        }

        static string GoodLine { get { return Lang.T("DELETE FOR GOOD cannot be undone"); } }

        internal void OnDeleteNo(object sender, RoutedEventArgs e) { HideConfirm(); Status(""); }

        // the red "[ DELETE FOR GOOD ]" in the question: the same as shift+del's yes (every refusal and re-check)
        internal void OnDeleteGood(object sender, RoutedEventArgs e)
        {
            if (pendingDelete == null) return;
            pendingForGood = true;
            OnDeleteYes(sender, e);
        }

        internal void OnDeleteYes(object sender, RoutedEventArgs e)
        {
            Target t = pendingDelete;
            bool forGood = pendingForGood;
            HideConfirm();
            pendingForGood = false;
            if (t == null || scanning || deleting) return;
            string why = WhyNotNow(t, forGood);         // the disk may have changed while the question was on screen
            if (why.Length > 0) { Status(Lang.F("not deleting {0}: {1}", Shorten(t.Path, 50), why)); return; }
            deleting = true;
            deletingForGood = forGood;
            Status(forGood ? Lang.F("deleting for good: {0}", t.Path) : Lang.F("sending to the Recycle Bin: {0}", t.Path));
            SetState();
            IntPtr owner = new WindowInteropHelper(this).Handle;
            Func<string, IntPtr, string> job = recycler;
            Func<string, DateTime, string> wipe = eraser;
            Func<string, long> count = binCount;
            DateTime scanned = scanStart;
            var ours = new Dictionary<string, DateTime>(touched, StringComparer.OrdinalIgnoreCase);
            string drive = Path.GetPathRoot(t.Path) ?? "";
            var th = new Thread(() =>
            {
                string err, refused = null;
                bool inBin = false, nothing = false;
                try
                {
                    if (forGood && t.Node != null)
                    {
                        // a folder's date does not change when something is saved deeper inside: look at every level first
                        string newer;
                        try { newer = Scanner.ChangedInside(t.Path, scanned, (p, w) => { DateTime k; return ours.TryGetValue(p, out k) && k == w; }); }
                        catch (Exception ex) { newer = null; refused = Lang.F("Sizer could not look into all of it, so it could not tell what changed: {0}", Plain(ex)); }
                        if (newer != null && newer.Length > 0) refused = Lang.F("something inside changed after the scan: {0}. scan again first", newer);
                        if (refused == null)
                        {
                            // dates cannot see a file copied in with its old dates kept: compare with what the scan counted, level by level
                            try { string differs = Scanner.NotAsScanned(t.Node, t.Path); if (differs.Length > 0) refused = differs; }
                            catch (Exception ex) { refused = Lang.F("Sizer could not look into all of it, so it could not tell what changed: {0}", Plain(ex)); }
                        }
                    }
                    else if (forGood)
                    {
                        long len = -1;
                        try { len = new FileInfo(t.Path).Length; } catch { }
                        if (len != t.Size) refused = Lang.F("this is not what the scan saw ({0}): scan again first", Lang.F("{0} then, {1} now", Fmt.Size(t.Size), len < 0 ? Lang.T("unreadable") : Fmt.Size(len)));
                    }
                    if (refused != null) err = "";
                    else if (forGood) { Native.NothingWent = false; err = wipe(t.Path, scanned); nothing = Native.NothingWent; }      // decided by Erase, never by its words
                    else
                    {
                        long before = count(drive);
                        err = job(t.Path, owner);
                        long after = count(drive);
                        inBin = before >= 0 && after > before;
                    }
                }
                catch (Exception ex) { err = Lang.F("it stopped: {0}", ex.Message); }
                Dispatcher.BeginInvoke(new Action(() => { if (refused != null) { deleting = false; Status(Lang.F("not deleting {0}: {1}", Shorten(t.Path, 50), refused)); SetState(); } else DeleteDone(t, err, forGood, inBin, nothing); }));
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        void DeleteDone(Target t, string err, bool forGood = false, bool inBin = false, bool nothing = false)
        {
            deleting = false;
            bool gone = !Directory.Exists(t.Path) && !File.Exists(t.Path);
            if (!gone)
            {
                if (forGood && nothing)
                {
                    // nothing went at all (and every mark was put back): no new scan, just what is true
                    Status(err + "   (" + Shorten(t.Path, 50) + ")");
                    SetState();
                    return;
                }
                if (forGood && root != null)
                {
                    // "for good" may have removed a part before it met something it could not delete: the sizes on
                    // screen are old, so scan again by itself and say what is still there and why
                    string what = string.IsNullOrEmpty(err) ? Lang.T("Windows left something there") : err;
                    StartScan(root.FullPath(), Lang.F("deleted part of {0}: {1}. scanned again: the sizes are up to date", Shorten(t.Path, 40), what));
                    return;
                }
                Status(string.IsNullOrEmpty(err) ? Lang.F("not deleted: {0}", t.Path) : Lang.F("not deleted ({0}): {1}", err, t.Path));
                SetState();
                return;
            }
            // the folder it sat in got a new date from this delete: that change is ours, not a reason to refuse later
            try
            {
                string parent = Path.GetDirectoryName(t.Path);
                if (parent != null && Directory.Exists(parent)) touched[parent] = Directory.GetLastWriteTimeUtc(parent);
            }
            catch { }
            // the disk changed: make the picture match, without a new scan
            if (t.Node != null) Scanner.RemoveNode(t.Node); else Scanner.RemoveFile(t.Parent, t.Size, t.Cloud, Path.GetFileName(t.Path));
            foreach (string p in selected.Keys.Where(k => string.Equals(k, t.Path, StringComparison.OrdinalIgnoreCase) || IsInside(k, t.Path)).ToList()) Untick(p);
            findings = findings.Where(f => { string p = f.FullPath(); return !string.Equals(p, t.Path, StringComparison.OrdinalIgnoreCase) && !IsInside(p, t.Path) && Attached(f); }).ToList();
            ShowFindings();
            Node show = current;
            for (Node x = current; x != null; x = x.Parent) if (x == t.Node) { show = t.Parent; break; }      // we were inside what is gone
            ShowFolder(show ?? root, null);
            LoadDrives();
            // the bin's own count says whether Windows really put it there; if it did not grow, no promise is made
            string shown = Shorten(t.Path, 60), freed = t.Note.Length > 0 ? t.Note : Fmt.Size(t.Size);
            Status(forGood ? Lang.F("deleted for good: {0}   {1}", shown, freed)
                : inBin ? Lang.F("deleted (in the Recycle Bin): {0}   {1}", shown, freed)
                : Lang.F("deleted, but Windows did not put it in the Recycle Bin: do not count on getting it back (look in the Recycle Bin): {0}   {1}", shown, freed));
            SetState();
        }

        // still part of the tree that is on screen?
        bool Attached(Node n)
        {
            for (Node x = n; x != null; x = x.Parent) if (x == root) return true;
            return false;
        }

        // ------------------------------------------------------------ buttons, keys, closing

        void OnDrive(object sender, RoutedEventArgs e)
        {
            var d = (sender as FrameworkElement)?.DataContext as DriveVm;
            if (d != null && d.Path != null) StartScan(d.Path);
        }

        internal void OnScan(object sender, RoutedEventArgs e) { StartScan(PathBox.Text); }
        void OnStop(object sender, RoutedEventArgs e) { if (scanning && scanner != null) scanner.Cancel(); }

        void OnBrowse(object sender, RoutedEventArgs e)
        {
            var d = new OpenFolderDialog { Title = Lang.T("Folder to scan") };
            if (d.ShowDialog(this) == true) StartScan(d.FolderName);
        }

        void OnPathKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            StartScan(PathBox.Text);
            e.Handled = true;
        }

        void OnFolderDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !scanning && !deleting ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        void OnFolderDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            string p = files[0];
            if (!Directory.Exists(p)) p = Path.GetDirectoryName(p) ?? p;
            StartScan(p);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (e.Key == Key.F5) { if (!scanning && PathBox.Text.Length > 0) StartScan(root != null ? root.FullPath() : PathBox.Text); e.Handled = true; }
            else if (e.Key == Key.F4 || (ctrl && e.Key == Key.L)) { PathBox.Focus(); PathBox.SelectAll(); e.Handled = true; }
            else if (key == Key.Up && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) { GoUp(); e.Handled = true; }
            else if (key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) { GoBack(); e.Handled = true; }
            else if (key == Key.Right && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) { GoForward(); e.Handled = true; }
            else if (e.Key == Key.Escape && scanning) { scanner.Cancel(); e.Handled = true; }
            else if (e.Key == Key.Escape && ConfirmBar.Visibility == Visibility.Visible) { HideConfirm(); Status(""); e.Handled = true; }
            else if (typing) return;
            else if (e.Key == Key.Escape && !deleting && selected.Count > 0) { OnNone(null, null); Status(Lang.T("everything unticked")); e.Handled = true; }
            else if (ctrl && e.Key == Key.A) { TickAll(FindingList.IsKeyboardFocusWithin ? (System.Collections.IEnumerable)findingRows : rows); e.Handled = true; }
            else if (e.Key == Key.Enter && ctrl)
            {
                // ctrl+enter: show it in its folder, wherever the focus is
                PickVm v = FindingList.IsKeyboardFocusWithin ? (PickVm)(FindingList.SelectedItem as FindingVm) : (FolderList.SelectedItem as RowVm) ?? lastPick;
                if (v != null && v.Path != null) Reveal(v.Path); else if (current != null) Reveal(current.FullPath());
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.V)
            {
                IDataObject data = null;
                try { data = Clipboard.GetDataObject(); } catch { }
                ScanFrom(data);
                e.Handled = true;
            }
            else if (e.Key == Key.Back) { GoUp(); e.Handled = true; }
            else if (e.Key == Key.Enter && FolderList.IsKeyboardFocusWithin) { OpenRow(FolderList.SelectedItem as RowVm); e.Handled = true; }
            else if (e.Key == Key.Delete && FolderList.IsKeyboardFocusWithin)
            {
                Target t = TargetOf(FolderList.SelectedItem as RowVm);
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) AskErase(t); else AskDelete(t);       // shift + del = for good, as in Explorer
                e.Handled = true;
            }
            else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && FolderList.IsKeyboardFocusWithin)
            {
                string text = SelectedPathsText();
                if (text.Length > 0)
                {
                    try { Clipboard.SetText(text); Status(text.Contains("\r\n") ? Lang.T("paths copied") : Lang.T("path copied")); } catch (Exception ex) { Status(Lang.F("could not copy the path: {0}", Plain(ex))); }
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Space && !BasketList.IsKeyboardFocusWithin)
            {
                PickVm v = FindingList.IsKeyboardFocusWithin ? (PickVm)(FindingList.SelectedItem as FindingVm) : FolderList.SelectedItem as RowVm;
                if (v != null && v.Path != null && v.CanMove) v.Selected = !v.Selected;
                e.Handled = true;
            }
        }

        // ctrl + v: scan the folder that was copied (a path as text, or a folder copied in Explorer). A file: its folder.
        internal void ScanFrom(IDataObject data)
        {
            if (scanning || deleting) return;
            string p = null;
            try
            {
                if (data == null) p = null;
                else if (data.GetDataPresent(DataFormats.FileDrop)) p = (data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault();
                else if (data.GetDataPresent(DataFormats.UnicodeText)) p = (data.GetData(DataFormats.UnicodeText) as string)?.Trim().Trim('"');
            }
            catch { p = null; }
            if (string.IsNullOrWhiteSpace(p) || p.Contains('\n')) { Status(Lang.T("nothing to scan was copied: copy a folder (or its path) first")); return; }
            try
            {
                if (!Directory.Exists(p) && File.Exists(p)) p = Path.GetDirectoryName(p);
            }
            catch { }
            if (p == null || !Directory.Exists(p)) { Status(Lang.F("what was copied is not a folder: {0}", Shorten(p ?? "", 60))); return; }
            StartScan(p);
        }

        // typing letters in the folder list jumps to the first line that starts with them (like Explorer)
        string typed = "";
        DateTime typedAt;

        void OnTypeAhead(object sender, TextCompositionEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox || !FolderList.IsKeyboardFocusWithin || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || e.Text == " ") return;
            if (JumpTo(e.Text)) e.Handled = true;
        }

        internal bool JumpTo(string text)
        {
            if (scanning || rows.Count == 0) return false;
            DateTime now = DateTime.UtcNow;
            typed = (now - typedAt).TotalMilliseconds < 1000 ? typed + text : text;
            typedAt = now;
            RowVm hit = rows.FirstOrDefault(r => r.Name != null && r.Path != null && r.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase));
            if (hit == null && typed.Length > 1 && typed.All(c => char.ToLowerInvariant(c) == char.ToLowerInvariant(typed[0])))
            {
                // the same letter again and again: the next line with that letter, as in Explorer
                var same = rows.Where(r => r.Name != null && r.Path != null && r.Name.StartsWith(typed.Substring(0, 1), StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.Count > 0) hit = same[(typed.Length - 1) % same.Count];
            }
            if (hit == null) return false;
            FolderList.SelectedItem = hit;
            FolderList.ScrollIntoView(hit);
            var item = FolderList.ItemContainerGenerator.ContainerFromItem(hit) as ListBoxItem;
            if (item != null && FolderList.IsKeyboardFocusWithin) item.Focus();
            return true;
        }

        // the mouse's back / forward buttons = back / forward through the folders he looked at (as alt+left / alt+right)
        void OnMouseButtons(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; }
            else if (e.ChangedButton == MouseButton.XButton2) { GoForward(); e.Handled = true; }
        }

        // ctrl+a: tick every visible line that may go (in the list that has the focus)
        internal void TickAll(System.Collections.IEnumerable list)
        {
            if (scanning || deleting) return;
            int n = 0;
            foreach (PickVm v in list.OfType<PickVm>().ToList())
                if (v.Path != null && v.CanMove && !v.Selected) { v.Selected = true; if (v.Selected) n++; }
            Status(n == 0 ? Lang.T("nothing more to tick here") : Lang.N(n, "{0} line ticked  ·  esc unticks everything", "{0} lines ticked  ·  esc unticks everything", Fmt.N(n)));
        }

        // back / forward: the folders looked at since the scan
        readonly List<Node> backList = new List<Node>(), forwardList = new List<Node>();
        bool walking;

        internal void GoBack() { Walk(backList, forwardList); }
        internal void GoForward() { Walk(forwardList, backList); }

        void Walk(List<Node> from, List<Node> to)
        {
            if (scanning || deleting || current == null) return;
            while (from.Count > 0)
            {
                Node n = from[from.Count - 1];
                from.RemoveAt(from.Count - 1);
                if (!Attached(n) || n == current) continue;                 // deleted meanwhile
                to.Add(current);
                string was = current.FullPath();
                walking = true;
                try { ShowFolder(n, IsInside(was, n.FullPath()) ? ChildOnWay(n, was) : null); }
                finally { walking = false; }
                return;
            }
        }

        // the line in folder n that leads towards 'path' (so going back up selects where we were)
        static string ChildOnWay(Node n, string path)
        {
            string top = n.FullPath().TrimEnd('\\');
            string rest = path.Substring(top.Length).Trim('\\');
            int cut = rest.IndexOf('\\');
            return top + "\\" + (cut < 0 ? rest : rest.Substring(0, cut));
        }

        // double-click: a folder goes in, a file opens (as in Explorer)
        internal string lastOpened = "";

        void OpenFile(RowVm r)
        {
            if (r == null || r.IsDir || r.Path == null) return;
            lastOpened = r.Path;
            if (testing) return;
            try { Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true }); }
            catch (Exception ex) { Status(Lang.F("could not open it: {0}", Plain(ex))); }
        }

        // the path(s) of what is selected in the folder list, one per line ("" when nothing real is selected)
        internal string SelectedPathsText()
        {
            return string.Join("\r\n", FolderList.SelectedItems.OfType<RowVm>().Where(r => r.Path != null).Select(r => r.Path));
        }

        void SaveSettings()
        {
            if (DestBox.Text.Trim().Length > 0) settings.Dest = DestBox.Text.Trim();     // offered next time, never filled in by itself
            settings.Layout = LayoutBox.IsChecked == true;
            if (IsLoaded && !demo) RememberPlace();
            settings.MapWidth = MapCol.Width.Value;
            settings.MoveHeight = MoveRow.Height.Value;
            if (!demo && !testing) settings.Save();
        }

        // ------------------------------------------------------------ the dividers: the map (and the "to move" list) made bigger

        // LeftMin: what the folders table needs to stay readable (its fixed columns alone are 610 wide).
        // MapShare: the map never takes more than three quarters of the width (his wish: dragged too far it "bugs out").
        // (LeftMin grows by what the language's wider "changed" column takes)
        const double MapNormal = 430, MoveNormal = 236, TopMin = 160, MapShare = 0.75;
        static double LeftMin { get { return 620 + (AgeWidth.Value - 104); } }

        // how wide the map may be right now
        double MapMax()
        {
            double w = Panes.ActualWidth;
            if (w <= 0) return MapNormal;
            return Math.Max(MapCol.MinWidth, Math.Min(w * MapShare, w - LeftMin - 8));
        }

        void OnPanesSize(object sender, SizeChangedEventArgs e) { ClampPanes(); }

        // a pane never gets so big that its neighbour vanishes (the window made smaller after the map was made big)
        void ClampPanes()
        {
            if (Panes.ActualWidth > 0)
            {
                double max = MapMax();
                MapCol.MaxWidth = max;              // the divider itself stops there while it is dragged
                if (MapCol.Width.Value > max) MapCol.Width = new GridLength(max);
            }
            if (Panes.ActualHeight > 0)
            {
                double max = Math.Max(MoveRow.MinHeight, Panes.ActualHeight - TopMin - 6);
                if (MoveRow.Height.Value > max) MoveRow.Height = new GridLength(max);
            }
        }

        internal void SetMapWidth(double w) { MapCol.Width = new GridLength(Math.Max(MapCol.MinWidth, w)); ClampPanes(); }
        internal void SetMoveHeight(double h) { MoveRow.Height = new GridLength(Math.Max(MoveRow.MinHeight, h)); ClampPanes(); }

        void OnSplitDone(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            // whatever the drag left behind: the folders take what is left over, the map and the list below keep a fixed size
            double map = MapCol.ActualWidth, move = MoveRow.ActualHeight;
            Panes.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            Panes.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            if (map > 0) MapCol.Width = new GridLength(map);
            if (move > 0) MoveRow.Height = new GridLength(move);
            ClampPanes();
            SaveSettings();
        }

        internal void OnSplitReset(object sender, MouseButtonEventArgs e)
        {
            if (sender == MapSplit) MapCol.Width = new GridLength(MapNormal);
            else MoveRow.Height = new GridLength(MoveNormal);
            ClampPanes();
            SaveSettings();
        }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            // Windows is moving something to the Recycle Bin for Sizer: wait for it to finish
            if (deleting) { e.Cancel = true; Status(deletingForGood ? Lang.T("still deleting it for good: wait until it is done") : Lang.T("still moving it to the Recycle Bin: wait until it is done")); return; }
            if (scanning && scanner != null) scanner.Cancel();
            SaveSettings();
        }

        // ------------------------------------------------------------ pictures and self-checks (no screen grab)

        static Node D(string name, Kind kind, double gb, long files, int daysOld, params Node[] kids)
        {
            var n = new Node { Name = name, Kind = kind, OwnSize = (long)(gb * (1L << 30)), OwnFiles = files, Newest = DateTime.UtcNow.AddDays(-daysOld).Ticks };
            if (kids.Length > 0) { n.Children = kids; foreach (Node k in kids) k.Parent = n; }
            return n;
        }

        static void Sum(Node n)
        {
            long size = n.OwnSize, files = n.OwnFiles, dirs = 0, newest = n.Newest, go = 0;
            bool repo = n.HasRepo;
            if (n.Children != null)
            {
                foreach (Node c in n.Children) { Sum(c); size += c.TotalSize; files += c.TotalFiles; dirs += 1 + c.TotalDirs; go += c.GoSize; repo |= c.HasRepo; if (c.Newest > newest) newest = c.Newest; }
                Array.Sort(n.Children, (a, b) => b.TotalSize.CompareTo(a.TotalSize));
            }
            n.TotalSize = size; n.TotalFiles = files; n.TotalDirs = dirs; n.HasRepo = repo; n.Newest = newest;
            n.GoSize = Kinds.CanGo(n.Kind) ? (n.Red ? 0 : size) : go;
        }

        static void CollectDemo(Node n, List<Node> into)
        {
            if (n.Children == null) return;
            foreach (Node c in n.Children) { if (Kinds.CanGo(c.Kind)) { into.Add(c); continue; } CollectDemo(c, into); }
        }

        // a made-up drive, so the pictures show no real folder names
        void LoadDemo()
        {
            Node worktrees = D("worktrees", Kind.None, 96, 610000, 28);
            worktrees.HasRepo = true;
            Node vault = D("cache", Kind.Cache, 512, 2, 104);
            vault.Unsure = true;
            root = D("F:\\", Kind.None, 0.2, 14, 2,
                D("projects", Kind.None, 0.1, 40, 3,
                    D("chat-app", Kind.None, 1.2, 5400, 3,
                        D(".tmp", Kind.Temp, 310, 880000, 28, worktrees),
                        D("target", Kind.Build, 159, 375000, 28),
                        D("app", Kind.None, 0.9, 2100, 5, D("node_modules", Kind.Cache, 1.4, 16000, 29)),
                        D("src", Kind.None, 0.3, 900, 3)),
                    D("space-game", Kind.None, 2, 800, 40,
                        D("Library", Kind.Cache, 22, 19700, 41), D("Assets", Kind.None, 31, 5200, 40), D("Temp", Kind.Temp, 6.5, 2100, 41), D("Logs", Kind.Logs, 0.4, 60, 41)),
                    D("voice-lab", Kind.None, 10, 71, 32, D(".venv", Kind.Env, 8, 35000, 32)),
                    D("tools", Kind.None, 19, 3000, 60)),
                D("vault", Kind.None, 0, 4, 104, vault),
                D("games", Kind.None, 0, 0, 12,
                    D("Open Seas", Kind.None, 54, 610, 12), D("mod lab", Kind.None, 0, 0, 55, D("backup", Kind.Backup, 45, 220, 64), D("game copy", Kind.None, 45, 1700, 55)),
                    D("engine", Kind.None, 180, 590000, 70, D("Intermediate", Kind.Build, 24, 22000, 70))),
                D("video", Kind.None, 310, 420, 9),
                D("photos", Kind.None, 118, 30200, 20),
                D("downloads", Kind.None, 34, 900, 1, D("old", Kind.Backup, 30, 300, 400)),
                D("$RECYCLE.BIN", Kind.Bin, 32, 7300, 6),
                D("System Volume Information", Kind.Denied, 0, 0, 0));
            Sum(root);
            findings = new List<Node>();
            CollectDemo(root, findings);
            findings.Sort((a, b) => b.TotalSize.CompareTo(a.TotalSize));
            PathBox.Text = "F:\\";
            DestBox.Text = @"G:\moved-from-F";
            DriveList.ItemsSource = new List<DriveVm>
            {
                new DriveVm { Name = "C:", Percent = 41, Free = Lang.F("{0} free", Fmt.Size(548L << 30)), Bar = segOn },
                new DriveVm { Name = "F:", Percent = 91, Free = Lang.F("{0} free", Fmt.Size(182L << 30)), Bar = segRed },
                new DriveVm { Name = "G:", Percent = 22, Free = Lang.F("{0} free", Fmt.Size((long)(12.4 * (1L << 40)))), Bar = segOn }
            };
            ScanBar.Value = 100;
            ScanLine.Foreground = Ui.Text;
            ScanLine.Text = Lang.F("done in {0}", Fmt.Span(21.4)) + "  ·  " + Fmt.Files(root.TotalFiles) + "  ·  " + Fmt.Size(root.TotalSize) + "  ·  " + Fmt.Folders(root.TotalDirs) + "  ·  " + Lang.F("{0} unreadable", Fmt.N(1));
            ShowFindings();
            ShowFolder(root, null);
            foreach (string end in new[] { "target", "Library", "backup" })
            {
                FindingVm f = findingRows.FirstOrDefault(x => x.Shown.EndsWith(end));
                if (f != null) f.Selected = true;
            }
            BasketVm own = Basket.FirstOrDefault(b => b.Shown.EndsWith("backup"));
            if (own != null) own.Dest = @"D:\backups\games";
            SetState();
        }

        // Sizer.exe --shot <png> [empty|scan|delete]
        public void Shot(string png, string state)
        {
            demo = true; testing = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
            if (state != "empty") LoadDemo();
            else DriveList.ItemsSource = new List<DriveVm> { new DriveVm { Name = "C:", Percent = 41, Free = Lang.F("{0} free", Fmt.Size(548L << 30)), Bar = segOn }, new DriveVm { Name = "F:", Percent = 91, Free = Lang.F("{0} free", Fmt.Size(182L << 30)), Bar = segRed } };
            if (state == "delete")
            {
                RowVm r = rows.FirstOrDefault(x => x.Name == "downloads\\");
                if (r != null)
                {
                    FolderList.SelectedItem = r;
                    pendingDelete = TargetOf(r);
                    ConfirmText.Text = Lang.F("DELETE  {0}  {1}?", r.Path, Fmt.Size(r.Size) + ", " + Fmt.Files(r.FilesCount));
                    DeleteYes.Content = Lang.T("[ YES, TO THE RECYCLE BIN ]");
                    DeleteGood.Visibility = Visibility.Visible;
                    ShowConfirm();
                    Status(BinLine + "  ·  " + GoodLine);
                }
            }
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    UpdateLayout();
                    const double scale = 1.25;
                    var bmp = new RenderTargetBitmap((int)(Root.ActualWidth * scale), (int)(Root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(Root);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = File.Create(png)) enc.Save(fs);
                    Application.Current.Shutdown(0);
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(png + ".error.txt", ex.ToString()); } catch { }
                    Application.Current.Shutdown(1);
                }
            }));
        }

        // Sizer.exe --uitest <folder> <resultFile> : drives the real window (off screen) through a scan, going in and out
        // of folders, ticking, destinations, the hand-off and a delete. The folder is filled by this test: give a throwaway one.
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            testing = true;
            try
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -30000; Top = -30000; ShowActivated = false; ShowInTaskbar = false;
                Show();
                check("window: before any scan the map says what to do", MapHint.Visibility == Visibility.Visible && MapHint.Text == Lang.T("click a drive above (or drop a folder): the biggest things show here as blocks. click a block to go in."), MapHint.Visibility.ToString());
                // the test deletes inside its folder: only one it made itself (marker inside), or a new one
                string own = Path.GetFullPath(folder).TrimEnd('\\');
                string claim = TestFolder.Claim(own);
                if (claim.Length > 0) throw new Exception(claim);
                string r = Path.Combine(own, "root");
                Action<string, int> write = (rel, size) => { string p = Path.Combine(r, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[size]); };
                write(@"big\movie.bin", 60 << 20);
                write(@"proj\Cargo.toml", 10); write(@"proj\target\debug\x.bin", 55 << 20); write(@"proj\src\main.rs", 500);
                write(@"web\package.json", 10); write(@"web\node_modules\m\i.js", 52 << 20);
                write("readme.txt", 3000);
                DestBox.Text = "";
                LayoutBox.IsChecked = false;
                // the test never touches the real Recycle Bin: it removes its own throwaway folder directly
                recycler = (path, owner) =>
                {
                    if (!IsInside(path, own) || !TestFolder.Owned(own)) return "test guard";
                    if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                    return "";
                };

                PathBox.Text = r;
                OnScan(this, null);
                check("window: scan started", scanning && !ScanBtn.IsEnabled && StopBtn.IsEnabled, "");
                for (int i = 0; i < 600 && scanning; i++) await Task.Delay(25);
                check("window: scan finished", !scanning && root != null && root.TotalFiles == 7 && StateTag.Text == Lang.T("[ done ]"), root == null ? "no root" : root.TotalFiles + " files");
                check("window: biggest folder first, the loose file is listed", rows.Count == 4 && rows[0].Name == "big\\" && rows[3].Name == "readme.txt", string.Join(",", rows.Select(x => x.Name)));
                check("window: nothing ticked: the highlighted folder is what the button moves", HaulBtn.IsEnabled && HaulTargets().Count == 1 && HaulTargets()[0].Key == Path.Combine(r, "big")
                    && Starts(SelText.Text, "highlighted: {0}  ·  {1}") && SelText.Text.Contains("big\\") && BasketHint.Visibility == Visibility.Visible, SelText.Text);
                FolderList.SelectedItem = rows[1];
                check("window: it follows the cursor", HaulTargets().Count == 1 && HaulTargets()[0].Key == Path.Combine(r, "proj") && HaulerArguments().Last() == Path.Combine(r, "proj"), SelText.Text);

                TabGo.IsChecked = true; OnTab(this, null);
                check("window: the 'could go' list", findingRows.Count == 2 && FindingList.Visibility == Visibility.Visible && BasketList.Visibility == Visibility.Collapsed
                    && SummaryText.Text.Contains(Kinds.Tag(Kind.Build)) && SummaryText.Text.Contains(Kinds.Tag(Kind.Cache)), findingRows.Count + " / " + SummaryText.Text);
                FindingVm target = findingRows.First(f => f.Shown == @"proj\target");
                target.Selected = true;
                TabPicked.IsChecked = true; OnTab(this, null);
                check("window: ticking puts it in the selection panel", selected.Count == 1 && Basket.Count == 1 && Basket[0].Shown == @"proj\target" && SelText.Text == Lang.F("ticked: {0}  ·  {1}", Fmt.N(1), Fmt.Size(Basket[0].Size))
                    && BasketList.Visibility == Visibility.Visible && BasketHint.Visibility == Visibility.Collapsed && HaulTargets()[0].Key == Path.Combine(r, "proj", "target"), SelText.Text);

                RowVm proj = rows.First(x => x.Name == "proj\\");
                OpenRow(proj);
                check("window: going into a folder", current != null && current.Name == "proj" && rows.Any(x => x.Name == "target\\" && x.KindText == Kinds.Tag(Kind.Build)) && rows.Any(x => x.Name == "Cargo.toml"), string.Join(",", rows.Select(x => x.Name)));
                RowVm targetRow = rows.First(x => x.Name == "target\\");
                check("window: the same folder shows ticked in the list", targetRow.Selected, "");
                OpenRow(targetRow);
                RowVm inner = rows.First(x => x.Name == "debug\\");
                inner.Selected = true;
                await Task.Delay(50);
                check("window: a folder inside a ticked one is refused", !inner.Selected && selected.Count == 1, "ticked " + selected.Count);
                GoUp();
                GoUp();
                check("window: going back up selects where we were", current == root && (FolderList.SelectedItem as RowVm) != null && (FolderList.SelectedItem as RowVm).Name == "proj\\", "");
                rows.First(x => x.Name == "proj\\").Selected = true;
                check("window: ticking the parent replaces the child", selected.Count == 1 && Basket.Count == 1 && selected.ContainsKey(Path.Combine(r, "proj")) && !target.Selected, string.Join(",", selected.Keys));
                rows.First(x => x.Name == "readme.txt").Selected = true;
                rows.First(x => x.Name == "big\\").Selected = true;
                BasketVm bProj = Basket.First(b => b.Shown == "proj"), bRead = Basket.First(b => b.Shown == "readme.txt"), bBig = Basket.First(b => b.Shown == "big");

                check("window: no place yet = empty destinations", Basket.Count == 3 && Basket.All(b => b.Dest == ""), "");
                string moved = Path.Combine(Path.GetFullPath(folder), "moved");
                DestBox.Text = moved;
                check("window: 'all to' fills every line", Basket.All(b => b.Dest == moved && !b.Manual), string.Join(" | ", Basket.Select(b => b.Dest)));
                LayoutBox.IsChecked = true; OnLayout(this, null);
                check("window: 'same folders' keeps the layout", bProj.Dest == Scanner.DestFor(bProj.Path, moved, true) && bProj.Dest.StartsWith(moved + "\\") && bProj.Dest.EndsWith("root"), bProj.Dest);
                LayoutBox.IsChecked = false; OnLayout(this, null);
                bRead.Dest = @"X:\elsewhere";
                DestBox.Text = moved + "2";
                check("window: a line placed by hand keeps its place", bRead.Dest == @"X:\elsewhere" && bRead.Manual && bProj.Dest == moved + "2" && bBig.Dest == moved + "2", bRead.Dest + " / " + bProj.Dest);
                BasketList.SelectedItems.Clear(); BasketList.SelectedItems.Add(bProj); BasketList.SelectedItems.Add(bBig);
                SetDest(bProj, @"Y:\both");
                check("window: one place for the highlighted lines", bProj.Dest == @"Y:\both" && bBig.Dest == @"Y:\both" && bRead.Dest == @"X:\elsewhere", bProj.Dest + " / " + bBig.Dest);
                List<string> args = HaulerArguments();
                check("window: the hand-off for Hauler, a destination per line", args.SequenceEqual(new[] { "--move", "--to", @"Y:\both", Path.Combine(r, "big"), Path.Combine(r, "proj"), "--to", @"X:\elsewhere", Path.Combine(r, "readme.txt") }), string.Join(" | ", args));

                // delete: refused where it must be, asked first, then the picture follows without a new scan
                AskDelete(new Target { Path = Path.GetPathRoot(r), Size = 1, CanMove = true });
                check("window: deleting a whole drive is refused", pendingDelete == null && ConfirmBar.Visibility == Visibility.Collapsed && Starts(StatusText.Text, "not deleting {0}: {1}"), StatusText.Text);
                RowVm web = rows.First(x => x.Name == "web\\");
                AskDelete(TargetOf(web));
                check("window: delete asks first", pendingDelete != null && ConfirmBar.Visibility == Visibility.Visible && ConfirmText.Text.Contains("web") && Directory.Exists(Path.Combine(r, "web")), ConfirmText.Text);
                OnDeleteNo(this, null);
                check("window: 'no' keeps it", pendingDelete == null && ConfirmBar.Visibility == Visibility.Collapsed && Directory.Exists(Path.Combine(r, "web")), "");
                AskDelete(TargetOf(web));
                OnDeleteYes(this, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                check("window: 'yes' removes it and the totals follow", !deleting && !Directory.Exists(Path.Combine(r, "web")) && rows.All(x => x.Name != "web\\") && root.TotalFiles == 5
                    && findingRows.Count == 1 && Deleted(StatusText.Text), root.TotalFiles + " files / " + StatusText.Text);
                AskDelete(TargetOf(rows.First(x => x.Name == "big\\")));
                OnDeleteYes(this, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                check("window: deleting a ticked folder takes it out of the selection", !Directory.Exists(Path.Combine(r, "big")) && Basket.Count == 2 && !selected.ContainsKey(Path.Combine(r, "big")), "basket " + Basket.Count);
                AskDelete(TargetOf(rows.First(x => x.Name == "readme.txt")));
                OnDeleteYes(this, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                check("window: deleting a single file", !File.Exists(Path.Combine(r, "readme.txt")) && root.TotalFiles == 3 && root.OwnFiles == 0 && Basket.Count == 1, root.TotalFiles + " files");

                SortBy("name");
                check("window: sort by name", rows.Count == 1 && rows[0].Name == "proj\\", string.Join(",", rows.Select(x => x.Name)));
                OnNone(this, null);
                check("window: clearing the ticks goes back to the highlighted line", selected.Count == 0 && Basket.Count == 0 && !NoneBtn.IsEnabled && Starts(SelText.Text, "highlighted: {0}  ·  {1}"), SelText.Text);

                // closing while Windows is still moving something to the Recycle Bin: not allowed
                Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                bool closed = false;
                Closed += (s, ev) => closed = true;
                var hold = new ManualResetEventSlim(false);
                Func<string, IntPtr, string> plain = recycler;
                recycler = (path, owner) => { hold.Wait(10000); return plain(path, owner); };
                AskDelete(TargetOf(rows.First(x => x.Name == "proj\\")));
                OnDeleteYes(this, null);
                Close();
                await Task.Delay(100);
                check("window: no closing while something goes to the Recycle Bin", deleting && !closed && StatusText.Text == Lang.T("still moving it to the Recycle Bin: wait until it is done"), StatusText.Text);
                hold.Set();
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                recycler = plain;
                check("window: and the delete still ends normally", !deleting && !closed && !Directory.Exists(Path.Combine(r, "proj")), StatusText.Text);

                // a new scan, then: the file list of a big folder comes from a background task
                write(@"many\f0.dat", 100);
                for (int i = 1; i < 30; i++) write(@"many\f" + i + ".dat", 100 + i);
                write(@"later\a.bin", 5000);
                OnScan(this, null);
                for (int i = 0; i < 600 && scanning; i++) await Task.Delay(25);
                syncFileLimit = 5;
                OpenRow(rows.First(x => x.Name == "many\\"));
                bool notYet = !rows.Any(x => x.Name == "f0.dat") && rows.Any(x => Whole(x.Name, "({0} here, listing them…)"));
                for (int i = 0; i < 200 && !rows.Any(x => x.Name == "f0.dat"); i++) await Task.Delay(10);
                check("window: a big folder's files are listed in the background", notYet && rows.Count == 30 && rows.Any(x => x.Name == "f29.dat") && !rows.Any(x => x.Path == null),
                    string.Join(",", rows.Take(5).Select(x => x.Name)) + " ... " + rows.Count);
                syncFileLimit = 2000;
                GoUp();

                // ctrl+c: the path of what is selected
                RowVm later = rows.First(x => x.Name == "later\\");
                FolderList.SelectedItem = later;
                check("window: ctrl+c copies the selected path", SelectedPathsText() == Path.Combine(r, "later"), SelectedPathsText());

                // it changed after the question was asked: refused at the "yes", and when asked again
                AskDelete(TargetOf(later));
                bool asked = pendingDelete != null;
                File.WriteAllText(Path.Combine(r, "later", "new.txt"), "x");
                OnDeleteYes(this, null);
                check("window: changed after the question: refused at the yes", asked && !deleting && Directory.Exists(Path.Combine(r, "later")) && Fits(StatusText.Text, "this changed since the scan: scan again"), StatusText.Text);
                AskDelete(TargetOf(later));
                check("window: and refused when asked again", pendingDelete == null && Fits(StatusText.Text, "this changed since the scan: scan again"), StatusText.Text);

                // the folder that was scanned is not deleted from inside its own view
                AskDelete(new Target { Path = root.FullPath(), Node = root, Size = 1, CanMove = true });
                check("window: the scanned folder itself is refused", pendingDelete == null && Fits(StatusText.Text, "that is the folder you scanned (scan the folder above it to delete it)") && Directory.Exists(r), StatusText.Text);

                // "delete for good": its own question, its own words, and the thing is really gone (not in the bin)
                string doomed = Path.Combine(r, "for-good");
                Directory.CreateDirectory(Path.Combine(doomed, "inner"));
                File.WriteAllText(Path.Combine(doomed, "inner", "x.bin"), "x");
                File.WriteAllText(Path.Combine(doomed, "locked.txt"), "read-only");
                File.SetAttributes(Path.Combine(doomed, "locked.txt"), FileAttributes.ReadOnly);
                StartScan(r);
                await Task.Delay(60);
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                int binCalls = 0;
                Func<string, IntPtr, string> realBin = recycler;
                recycler = (path, owner) => { binCalls++; return realBin(path, owner); };
                RowVm doomedRow = rows.FirstOrDefault(x => x.Name == "for-good\\");
                AskErase(TargetOf(doomedRow));
                bool askedGood = pendingDelete != null && pendingForGood && Starts(ConfirmText.Text, "DELETE FOR GOOD  {0}  {1}?") && (string)DeleteYes.Content == Lang.T("[ YES, FOR GOOD: NO WAY BACK ]") && StatusText.Text == GoneLine && Directory.Exists(doomed);
                OnDeleteNo(null, null);
                bool keptOnNo = pendingDelete == null && Directory.Exists(doomed);
                AskDelete(TargetOf(doomedRow));
                bool binWords = !pendingForGood && Starts(ConfirmText.Text, "DELETE  {0}  {1}?") && !Starts(ConfirmText.Text, "DELETE FOR GOOD  {0}  {1}?") && (string)DeleteYes.Content == Lang.T("[ YES, TO THE RECYCLE BIN ]")
                    && DeleteYes.Visibility == Visibility.Visible && DeleteGood.Visibility == Visibility.Visible;
                OnDeleteNo(null, null);
                AskErase(TargetOf(doomedRow));
                OnDeleteYes(null, null);
                for (int i = 0; i < 800 && deleting; i++) await Task.Delay(25);
                check("window: 'delete for good' asks first in its own words, 'no' keeps it, 'yes' removes it at once (read-only file included) without going through the Recycle Bin",
                    askedGood && keptOnNo && binWords && !Directory.Exists(doomed) && binCalls == 0 && Starts(StatusText.Text, "deleted for good: {0}   {1}") && rows.All(x => x.Name != "for-good\\"),
                    askedGood + " " + keptOnNo + " " + binWords + " bin calls " + binCalls + " | " + StatusText.Text);
                recycler = realBin;

                // the "up" next to the map
                RowVm anyDir = rows.FirstOrDefault(x => x.IsDir && x.Node != null && x.Node.Kind != Kind.Link && x.Node.Kind != Kind.Denied);
                bool atTop = !MapUpBtn.IsEnabled && !UpBtn.IsEnabled && MapWhere.Text.Length > 0;
                bool went = false, back = false;
                if (anyDir != null)
                {
                    ShowFolder(anyDir.Node, null);
                    went = current == anyDir.Node && MapUpBtn.IsEnabled && MapWhere.Text == anyDir.Node.Name + "\\";
                    MapUpBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    back = current == root && !MapUpBtn.IsEnabled;
                }
                check("window: the small 'up' next to the map does what the other 'up' does, and the map says which folder it shows", atTop && went && back, atTop + " " + went + " " + back + " " + MapWhere.Text);

                // ---- second review: a fresh set of things to delete, scanned once
                write("binA.txt", 10); write("binB.txt", 20);
                write(@"deep\one\two\w.txt", 30);
                write(@"partial\free.txt", 40); write(@"partial\held.txt", 50);
                write(@"keepme\k.txt", 60);
                StartScan(r);
                bool taskbarBusy = Taskbar.ProgressState != System.Windows.Shell.TaskbarItemProgressState.None;
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                check("window: the taskbar button shows the scan, and goes back to normal after it", taskbarBusy && Taskbar.ProgressState == System.Windows.Shell.TaskbarItemProgressState.None, Taskbar.ProgressState.ToString());
                Func<string, RowVm> row = name => rows.FirstOrDefault(x => x.Name == name);

                // S11: a quiet "delete…" button for what is highlighted: the same question as del
                FolderList.SelectedItem = row("binA.txt");
                bool btnShown = DeleteBtn.Visibility == Visibility.Visible;
                OnDeleteBtn(null, null);
                bool btnAsks = pendingDelete != null && pendingDelete.Path == Path.Combine(r, "binA.txt") && !pendingForGood && ConfirmText.Text.EndsWith("?") && !ConfirmText.Text.EndsWith(" ?");
                OnDeleteNo(null, null);
                check("window: with a line highlighted, a 'delete…' button shows and asks the same question as del (no space before the ?)", btnShown && btnAsks, btnShown + " " + btnAsks + " | " + ConfirmText.Text);

                // S5: a drive whose bin cannot take it: refused in plain words, "for good" is still offered
                Func<string, long, string> realCheck = binCheck;
                binCheck = (p, s) => Scanner.BinVerdict("F:", false, 1, s);
                AskDelete(TargetOf(row("binA.txt")));
                // the bin button is not offered (only "for good" is), and the line says why
                bool binRefused = pendingDelete != null && DeleteYes.Visibility == Visibility.Collapsed && DeleteGood.Visibility == Visibility.Visible
                    && Fits(StatusText.Text, "not to the Recycle Bin: {0}") && Fits(StatusText.Text, "too big for the Recycle Bin of {0} (it takes up to {1}): use 'delete for good…' or move it away with Hauler");
                OnDeleteNo(null, null);
                AskErase(TargetOf(row("binA.txt")));
                bool goodOffered = pendingDelete != null && pendingForGood;
                OnDeleteNo(null, null);
                binCheck = realCheck;
                check("window: too big for the Recycle Bin: refused before Windows can ask 'delete permanently?'; 'delete for good' still works there", binRefused && goodOffered, StatusText.Text);

                // S5: after a bin delete, the bin's count decides the words
                long binItems = 100;
                binCount = _ => binItems;
                Func<string, IntPtr, string> direct = recycler;
                recycler = (p, o) => { string e2 = direct(p, o); binItems++; return e2; };
                AskDelete(TargetOf(row("binA.txt"))); OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                bool saidBin = Starts(StatusText.Text, "deleted (in the Recycle Bin): {0}   {1}");
                recycler = direct;                                   // this time the count stays the same
                AskDelete(TargetOf(row("binB.txt"))); OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                bool noPromise = !File.Exists(Path.Combine(r, "binB.txt")) && Starts(StatusText.Text, "deleted, but Windows did not put it in the Recycle Bin: do not count on getting it back (look in the Recycle Bin): {0}   {1}");
                binCount = root2 => Native.BinItems(root2);
                check("window: 'in the Recycle Bin' is said only when the bin's count grew", saidBin && noPromise, StatusText.Text);

                // S1: a file saved two folders deep after the scan: "for good" refuses, nothing at all is deleted
                File.WriteAllText(Path.Combine(r, "deep", "one", "two", "new.txt"), "saved after the scan");
                AskErase(TargetOf(row("deep\\")));
                bool askedDeep = pendingDelete != null;
                OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                check("window: for good refuses a folder with something saved deep inside after the scan, and deletes nothing",
                    askedDeep && File.Exists(Path.Combine(r, "deep", "one", "two", "w.txt")) && File.Exists(Path.Combine(r, "deep", "one", "two", "new.txt"))
                    && Fits(StatusText.Text, "something inside changed after the scan: {0}. scan again first") && StatusText.Text.Contains("new.txt"), StatusText.Text);

                // S6: a for-good delete that only gets part of it: scanned again by itself, ticks kept, what is left said
                row("keepme\\").Selected = true;
                using (new FileStream(Path.Combine(r, "partial", "held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    AskErase(TargetOf(row("partial\\")));
                    OnDeleteYes(null, null);
                    for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                    for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                }
                Node left = NodeAt(Path.Combine(r, "partial"));
                check("window: a part-way 'for good' scans again by itself, keeps the other ticks, and says what is still there and why",
                    !scanning && left != null && left.TotalFiles == 1 && !File.Exists(Path.Combine(r, "partial", "free.txt")) && selected.ContainsKey(Path.Combine(r, "keepme"))
                    && StatusText.Text.Contains(Lang.N(1, "{0} thing is still there: {1}", "{0} things are still there: {1}", Lang.Count(1), "")) && StatusText.Text.Contains("held.txt") && !StatusText.Text.Contains("()"),
                    (left == null ? "gone" : left.TotalFiles + " files") + " | " + StatusText.Text);

                // S7: closing during a for-good delete: the right words
                var hold2 = new ManualResetEventSlim(false);
                Func<string, DateTime, string> realErase = eraser;
                eraser = (p, s) => { hold2.Wait(10000); return realErase(p, s); };
                AskErase(TargetOf(row("partial\\")));
                OnDeleteYes(null, null);
                Close();
                await Task.Delay(100);
                bool goodWords = deleting && !closed && StatusText.Text == Lang.T("still deleting it for good: wait until it is done");
                hold2.Set();
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                eraser = realErase;
                check("window: closing during 'delete for good' is held back, in its own words", goodWords && !Directory.Exists(Path.Combine(r, "partial")), StatusText.Text);

                // S12: the refusal for a folder inside a ticked one
                OpenRow(row("keepme\\"));
                row("k.txt").Selected = true;
                check("window: inside a ticked folder: 'its folder … is already ticked'", Whole(StatusText.Text, "already included: its folder {0} is already ticked"), StatusText.Text);
                GoUp();

                // S15: ctrl+v scans a copied folder (a path as text, or a folder copied in Explorer); letters jump in the list
                ScanFrom(new DataObject(DataFormats.UnicodeText, "\"" + Path.Combine(r, "many") + "\""));
                bool pasted = scanning && PathBox.Text == Path.Combine(r, "many");
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                var drop = new DataObject();
                drop.SetData(DataFormats.FileDrop, new[] { Path.Combine(r, "later", "new.txt") });
                ScanFrom(drop);
                bool dropped = scanning && PathBox.Text == Path.Combine(r, "later");
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                ScanFrom(new DataObject(DataFormats.UnicodeText, "not a folder at all"));
                bool notOne = !scanning && Starts(StatusText.Text, "what was copied is not a folder: {0}");
                check("window: ctrl+v scans the folder that was copied (text or Explorer), a file's own folder, and says so when it is not a folder", pasted && dropped && notOne, pasted + " " + dropped + " " + notOne);
                StartScan(r);
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                typed = "";
                typedAt = DateTime.MinValue;
                bool jumpK = JumpTo("k") && (FolderList.SelectedItem as RowVm)?.Name == "keepme\\";
                typedAt = DateTime.MinValue;
                bool jumpMa = JumpTo("m") && JumpTo("a") && (FolderList.SelectedItem as RowVm)?.Name == "many\\";
                check("window: typing letters in the folder list jumps to the first line that starts with them", jumpK && jumpMa, (FolderList.SelectedItem as RowVm)?.Name);

                // S16: back in front after Hauler ended: a quick scan runs again by itself, a long one leaves the F5 hint
                row("keepme\\").Selected = true;
                lastScanSeconds = 1;
                userScanAt = DateTime.MinValue;
                haulerEnded = () => true;
                OnBackInFront(this, EventArgs.Empty);            // the hook: the window came back to the front (it never does on the invisible desktop)
                bool notAtOnce = !scanning;                      // the click that brought it back may be his own scan: wait first
                for (int i = 0; i < 100 && !scanning; i++) await Task.Delay(25);
                bool again = scanning;
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                bool againOk = notAtOnce && again && haulerEnded == null && StatusText.Text == Lang.T("Hauler has ended: scanned again, the sizes are up to date") && selected.ContainsKey(Path.Combine(r, "keepme"));
                lastScanSeconds = 40;
                haulerEnded = () => true;
                userScanAt = DateTime.MinValue;
                AfterHaulerNow();
                bool slowOk = !scanning && StatusText.Text.Contains("F5");
                haulerEnded = () => false;
                AfterHaulerNow();
                bool stillRunning = !scanning && haulerEnded != null;
                // G: he starts a scan himself at the same moment: his runs, the automatic one never starts on top of it
                lastScanSeconds = 1;
                haulerEnded = () => true;
                AfterHauler();
                StartScan(r);
                Scanner his = scanner;
                bool hisRuns = scanning;
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);
                await Task.Delay(HaulerWaitMs + 300);
                bool noSecond = hisRuns && scanner == his && !scanning && haulerEnded == null && StatusText.Text != Lang.T("Hauler has ended: scanned again, the sizes are up to date") && StatusText.Text != Lang.T("Hauler has ended: F5 scans again to show what changed");
                haulerEnded = null;
                check("window: after Hauler ends, a quick scan runs again by itself a moment later (ticks kept); after a long one only the F5 hint; not while Hauler still runs; never on top of a scan he starts himself",
                    againOk && slowOk && stillRunning && noSecond, notAtOnce + " " + again + " " + againOk + " " + slowOk + " " + stillRunning + " " + noSecond + " | " + StatusText.Text);

                // ---- the real-use test (2026-12-12)
                for (int i = 0; i < 3; i++) write(@"rc\f" + i + ".bin", 100 + i);
                write(@"rc\one\two\w.bin", 50); write(@"rc\other\o.bin", 10);
                string ld = @"lp";
                for (int i = 0; i < 4; i++) ld = Path.Combine(ld, "a-rather-long-folder-name-to-pass-the-limit-" + i);
                write(Path.Combine(ld, "a-file-with-a-long-name-as-well-to-be-sure.bin"), 10);
                write(@"hl\orig.bin", 2 << 20);
                var mk = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /H \"" + Path.Combine(r, "hl", "other-name.bin") + "\" \"" + Path.Combine(r, "hl", "orig.bin") + "\"") { CreateNoWindow = true, UseShellExecute = false });
                mk.WaitForExit(10000);
                write(@"ro\ro.txt", 5);
                File.SetAttributes(Path.Combine(r, "ro", "ro.txt"), FileAttributes.ReadOnly);
                string elsewhere = Path.Combine(own, "elsewhere");
                Directory.CreateDirectory(elsewhere);
                File.WriteAllBytes(Path.Combine(elsewhere, "late.bin"), new byte[77]);
                DateTime oldDay = DateTime.UtcNow.AddDays(-30);
                File.SetLastWriteTimeUtc(Path.Combine(elsewhere, "late.bin"), oldDay); File.SetCreationTimeUtc(Path.Combine(elsewhere, "late.bin"), oldDay);
                StartScan(r);
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);

                // A: robocopy an older file deep into the folder, folder dates put back: "for good" refuses, nothing goes
                string two = Path.Combine(r, "rc", "one", "two");
                DateTime twoW = Directory.GetLastWriteTimeUtc(two), oneW = Directory.GetLastWriteTimeUtc(Path.Combine(r, "rc", "one"));
                bool copied = SelfTest.Robocopy(elsewhere, two, "late.bin");
                Directory.SetLastWriteTimeUtc(two, twoW); Directory.SetLastWriteTimeUtc(Path.Combine(r, "rc", "one"), oneW);
                AskErase(TargetOf(row("rc\\")));
                bool askedFive = ConfirmText.Text.Contains(Fmt.Files(5));
                OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                int stillThere = Directory.GetFiles(Path.Combine(r, "rc"), "*", SearchOption.AllDirectories).Length;
                check("window: 'for good' after a file was robocopied in with its old dates: refused, all 6 files still there",
                    copied && askedFive && stillThere == 6 && StatusText.Text.Contains(Lang.F("this is not what the scan saw ({0}): scan again first", Lang.F("{0} then, {1} now", Fmt.Files(5), Fmt.N(6)))), copied + " " + askedFive + " " + stillThere + " | " + StatusText.Text);

                // C: a read-only file held open: nothing deleted, the mark stays, and the words say exactly that
                using (new FileStream(Path.Combine(r, "ro", "ro.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    AskErase(TargetOf(row("ro\\")));
                    OnDeleteYes(null, null);
                    for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                }
                bool roKept = File.Exists(Path.Combine(r, "ro", "ro.txt")) && (File.GetAttributes(Path.Combine(r, "ro", "ro.txt")) & FileAttributes.ReadOnly) != 0;
                check("window: a for-good delete that deletes nothing says 'could not delete it' (not 'deleted part of'), and the read-only mark stays",
                    roKept && !scanning && Starts(StatusText.Text, "could not delete it: {0}") && !Fits(StatusText.Text, "deleted part of {0}: {1}. scanned again: the sizes are up to date"), roKept + " | " + StatusText.Text);
                File.SetAttributes(Path.Combine(r, "ro", "ro.txt"), FileAttributes.Normal);

                // D: a short folder that holds a path over 259 letters: the bin is refused beforehand, "for good" offered
                AskDelete(TargetOf(row("lp\\")));
                bool longRefused = pendingDelete != null && DeleteYes.Visibility == Visibility.Collapsed && DeleteGood.Visibility == Visibility.Visible
                    && Fits(StatusText.Text, "a path inside it is too long for the Recycle Bin ({0} characters): only 'delete for good' works there");
                OnDeleteNo(null, null);
                AskErase(TargetOf(row("lp\\")));
                bool longGood = pendingDelete != null && pendingForGood;
                OnDeleteNo(null, null);
                check("window: a path inside too long for the Recycle Bin: the bin is refused before Windows can ask; 'for good' is offered", longRefused && longGood, StatusText.Text);

                // F: a file with another name (hard link): the question and the result do not promise space
                OpenRow(row("hl\\"));
                bool linked = File.Exists(Path.Combine(r, "hl", "other-name.bin"));
                AskErase(TargetOf(row("orig.bin")));
                bool honestAsk = ConfirmText.Text.Contains(Lang.T("frees nothing: its content has another name"));
                OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                bool honestDone = Starts(StatusText.Text, "deleted for good: {0}   {1}") && StatusText.Text.Contains(Lang.T("frees nothing: its content has another name")) && !StatusText.Text.Contains(Fmt.Size(2 << 20));
                GoUp();
                check("window: deleting one name of a file with two names promises nothing: 'frees nothing: its content has another name'", linked && honestAsk && honestDone,
                    linked + " " + honestAsk + " | " + ConfirmText.Text + " | " + StatusText.Text);

                // ---- round 3
                DateTime oldTime = DateTime.UtcNow.AddDays(-20);
                Action<string> age = p => { if (Directory.Exists(p)) { Directory.SetCreationTimeUtc(p, oldTime); Directory.SetLastWriteTimeUtc(p, oldTime); } else { File.SetCreationTimeUtc(p, oldTime); File.SetLastWriteTimeUtc(p, oldTime); } };
                write(@"sw\a.bin", 300); write(@"sw\sub\one.bin", 4033); write(@"sw\sub\two.bin", 10);
                foreach (string p in Directory.GetFileSystemEntries(Path.Combine(r, "sw"), "*", SearchOption.AllDirectories)) age(p);
                age(Path.Combine(r, "sw"));
                write(@"cl\here.bin", 100); write(@"cl\cloud.bin", 5000);
                File.SetAttributes(Path.Combine(r, "cl", "cloud.bin"), FileAttributes.Offline);
                write(@"gd\x.bin", 10);
                write(@"nav\a\b\c.bin", 10);
                StartScan(r);
                for (int i = 0; i < 800 && scanning; i++) await Task.Delay(25);

                // the tester's exact steps: in a sub-folder one file deleted, another of the same size added under another
                // name, old dates kept on the file and the folder. Both ways to say "for good" refuse; nothing goes.
                string swSub = Path.Combine(r, "sw", "sub");
                File.Delete(Path.Combine(swSub, "one.bin"));
                File.WriteAllBytes(Path.Combine(swSub, "never-seen.bin"), new byte[4033]);
                age(Path.Combine(swSub, "never-seen.bin")); age(swSub); age(Path.Combine(r, "sw"));
                AskErase(TargetOf(row("sw\\")));
                OnDeleteYes(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                bool refusedShift = File.Exists(Path.Combine(swSub, "never-seen.bin")) && Fits(StatusText.Text, "this is not what the scan saw ({0}): scan again first");
                AskDelete(TargetOf(row("sw\\")));
                OnDeleteGood(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                bool refusedRed = File.Exists(Path.Combine(swSub, "never-seen.bin")) && File.Exists(Path.Combine(r, "sw", "a.bin")) && Fits(StatusText.Text, "this is not what the scan saw ({0}): scan again first");
                check("window: the tester's case (a file swapped for another of the same size, old dates kept): shift+del and the red DELETE FOR GOOD both refuse, nothing goes",
                    refusedShift && refusedRed, refusedShift + " " + refusedRed + " | " + StatusText.Text);

                // the red "[ DELETE FOR GOOD ]" in the plain question does delete for good when nothing changed (not through the bin)
                int binUsed = 0;
                Func<string, IntPtr, string> binBefore = recycler;
                recycler = (p, o) => { binUsed++; return binBefore(p, o); };
                AskDelete(TargetOf(row("gd\\")));
                bool both = DeleteYes.Visibility == Visibility.Visible && DeleteGood.Visibility == Visibility.Visible && ((string)DeleteGood.Content) == Lang.T("[ DELETE FOR GOOD ]");
                OnDeleteGood(null, null);
                for (int i = 0; i < 400 && deleting; i++) await Task.Delay(25);
                recycler = binBefore;
                check("window: the question offers both the Recycle Bin and a red DELETE FOR GOOD; the red one deletes for good, not through the bin",
                    both && binUsed == 0 && !Directory.Exists(Path.Combine(r, "gd")) && Starts(StatusText.Text, "deleted for good: {0}   {1}"), both + " " + binUsed + " | " + StatusText.Text);

                // the footer: nothing moves when "delete…" appears, and the question sits in the footer's own room
                lastPick = null; FolderList.SelectedItem = null; OnNone(null, null); SetState();
                UpdateLayout();
                bool hiddenNoTarget = DeleteBtn.Visibility == Visibility.Hidden;
                double haulX = HaulBtn.TranslatePoint(new Point(0, 0), Root).X, panesH = Panes.ActualHeight;
                FolderList.SelectedItem = row("nav\\");
                UpdateLayout();
                double haulX2 = HaulBtn.TranslatePoint(new Point(0, 0), Root).X;
                AskDelete(TargetOf(row("nav\\")));
                UpdateLayout();
                bool inFooter = ConfirmBar.Visibility == Visibility.Visible && Footer.IsAncestorOf(ConfirmBar) && Math.Abs(Panes.ActualHeight - panesH) < 1
                    && ConfirmBar.TranslatePoint(new Point(0, 0), Root).Y >= Panes.TranslatePoint(new Point(0, Panes.ActualHeight), Root).Y;
                OnDeleteNo(null, null);
                check("window: 'delete…' appearing moves nothing (it keeps its room); the question sits in the footer; the panes keep their size",
                    hiddenNoTarget && DeleteBtn.Visibility == Visibility.Visible && Math.Abs(haulX - haulX2) < 0.5 && inFooter, hiddenNoTarget + " " + haulX + " " + haulX2 + " " + inFooter);

                // files only in the cloud: "in the cloud", 0 on this PC; the question says it also goes from the cloud
                OpenRow(row("cl\\"));
                RowVm cloudRow = row("cloud.bin");
                bool cloudShown = cloudRow != null && cloudRow.KindText == Lang.T("in the cloud") && cloudRow.Size == 0 && Whole(cloudRow.KindTip, "in the cloud, 0 on this PC: {0} in the cloud") && current.TotalSize == 100;
                AskErase(TargetOf(cloudRow));
                bool cloudAsk = Fits(ConfirmText.Text, "{0}, it also goes from the cloud");
                OnDeleteNo(null, null);
                GoUp();
                File.SetAttributes(Path.Combine(r, "cl", "cloud.bin"), FileAttributes.Normal);
                check("window: a file only in the cloud shows 'in the cloud, 0 on this PC'; deleting it says it also goes from the cloud", cloudShown && cloudAsk,
                    (cloudRow == null ? "-" : cloudRow.KindText + " " + cloudRow.Size) + " | " + ConfirmText.Text);

                // ctrl+a ticks every visible line that may go; esc unticks
                OnNone(null, null);
                TickAll(rows);
                int movable = rows.Count(x => x.Path != null && x.CanMove);
                bool allTicked = selected.Count == movable && movable > 3;
                var esc = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                OnKey(this, esc);
                check("window: ctrl+a ticks every visible line that may go, esc unticks them", allTicked && selected.Count == 0, movable + " / " + selected.Count);

                // back / forward through the folders looked at (alt+left / alt+right, the mouse's side buttons)
                Node navA = NodeAt(Path.Combine(r, "nav", "a")), navB = NodeAt(Path.Combine(r, "nav", "a", "b"));
                ShowFolder(navA, null); ShowFolder(navB, null);
                GoBack();
                bool back1 = current == navA;
                GoBack();
                bool back2 = current == root && (FolderList.SelectedItem as RowVm)?.Name == "nav\\";
                GoForward();
                bool fwd = current == navA;
                check("window: back and forward go through the folders looked at", back1 && back2 && fwd, back1 + " " + back2 + " " + fwd);
                ShowFolder(root, null);

                // right-click: rename with Renamer, pack with Squeezer (only our own tools); double-click a file opens it
                Status("");
                SendTo("Renamer", Path.Combine(r, "nav"));
                string sentR = lastSent, saidR = StatusText.Text;
                SendTo("Squeezer", Path.Combine(r, "nav"));
                string sentS = lastSent;
                bool sendOk = (sentR.StartsWith("Renamer ") || Whole(saidR, "{0} was not found next to Sizer or on the Desktop")) && (sentS.StartsWith("Squeezer ") || Whole(StatusText.Text, "{0} was not found next to Sizer or on the Desktop"));
                bool menuHas = rowMenu.Items.OfType<MenuItem>().Any(mi => (string)mi.Header == Lang.T("rename with Renamer")) && rowMenu.Items.OfType<MenuItem>().Any(mi => (string)mi.Header == Lang.T("pack with Squeezer"))
                    && (string)rowMenu.Items.OfType<MenuItem>().First().Header == Lang.T("show in folder");
                OpenRow(row("nav\\")); OpenRow(row("a\\")); OpenRow(row("b\\"));
                OpenFile(row("c.bin"));
                bool opened = lastOpened == Path.Combine(r, "nav", "a", "b", "c.bin");
                ShowFolder(root, null);
                check("window: the menu starts with 'show in folder' and has 'rename with Renamer' and 'pack with Squeezer'; a file opens on double-click", sendOk && menuHas && opened,
                    sendOk + " " + menuHas + " " + opened + " | " + sentR + " | " + sentS);

                // F4: the first window fits a laptop's work area (1536x816 and 1280x672), bottom bar included
                bool fits = true;
                string fitWhy = "";
                foreach (Rect area in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672) })
                {
                    WindowState = WindowState.Normal;
                    Width = 1260; Height = 960;
                    FitInto(area);
                    UpdateLayout();
                    double bottom = Footer.TranslatePoint(new Point(0, Footer.ActualHeight), Root).Y;
                    bool ok = Width <= area.Width && Height <= area.Height && bottom <= Root.ActualHeight + 0.5 && MinHeight <= 600 && MinWidth <= 900;
                    if (!ok) { fits = false; fitWhy += area + ": " + Width + "x" + Height + " bottom " + bottom.ToString("0") + " of " + Root.ActualHeight.ToString("0") + "; "; }
                }
                Width = 1260; Height = 960; UpdateLayout();
                check("window: the first window fits a 1536x816 and a 1280x672 work area, bottom bar inside", fits, fitWhy);

                // S13: the window's place is remembered, and used again only where it still fits a screen
                Rect work = SystemParameters.WorkArea;
                bool fitsHere = PlaceFits(work.Left + 10, work.Top + 10, 1100, 800), farAway = !PlaceFits(-30000, -30000, 1260, 960);
                RememberPlace();
                bool kept2 = settings.Left == Left && settings.Top == Top && !settings.Max;
                check("window: its place is remembered, and a place that fits no screen is not used again", fitsHere && farAway && kept2, fitsHere + " " + farAway + " " + kept2);

                // the dividers (in a window of a known size: the size remembered on this PC must not decide the test)
                WindowState = WindowState.Normal;
                Width = 1260;
                Height = 960;
                SetMapWidth(MapNormal);
                SetMoveHeight(MoveNormal);
                UpdateLayout();
                double mapWas = Map.ActualWidth, colWas = MapCol.ActualWidth, moveWas = MoveRow.ActualHeight;
                SetMapWidth(colWas + 100);
                UpdateLayout();
                bool wider = Math.Abs(MapCol.ActualWidth - Math.Min(colWas + 100, MapCol.MaxWidth)) < 2 && Map.ActualWidth > mapWas + 60;
                SetMapWidth(99999);
                UpdateLayout();
                bool kept = Panes.ColumnDefinitions[0].ActualWidth >= LeftMin - 1 && MapCol.ActualWidth <= Panes.ActualWidth * MapShare + 1
                    && Math.Abs(MapCol.MaxWidth - MapCol.ActualWidth) < 2 && Rows.Count >= 0;
                // a very wide window: three quarters is the limit there, not the folders' minimum
                Width = 3000;
                UpdateLayout();
                SetMapWidth(99999);
                UpdateLayout();
                bool threeQuarters = Math.Abs(MapCol.ActualWidth - Panes.ActualWidth * MapShare) < 2 && Panes.ColumnDefinitions[0].ActualWidth > LeftMin;
                Width = 1260;
                UpdateLayout();
                kept = kept && threeQuarters && MapCol.ActualWidth <= Panes.ActualWidth - LeftMin - 8 + 1;
                SetMoveHeight(moveWas + 80);
                UpdateLayout();
                bool taller = Math.Abs(MoveRow.ActualHeight - (moveWas + 80)) < 2;
                SaveSettings();
                bool remembered = Math.Abs(settings.MapWidth - MapCol.ActualWidth) < 2 && Math.Abs(settings.MoveHeight - MoveRow.ActualHeight) < 2;
                OnSplitReset(MapSplit, null);
                OnSplitReset(MoveSplit, null);
                UpdateLayout();
                check("window: the map can be made bigger with its divider, but never past three quarters of the width and never so far that the folders' table gets squeezed; the 'to move' list too; the sizes are remembered; a double-click puts them back",
                    wider && kept && taller && remembered && Math.Abs(MapCol.ActualWidth - MapNormal) < 2 && Math.Abs(MoveRow.ActualHeight - MoveNormal) < 2,
                    wider + " " + kept + " " + taller + " " + remembered + " map " + MapCol.ActualWidth.ToString("0") + " move " + MoveRow.ActualHeight.ToString("0"));
                LangChecks(check);
            }
            catch (Exception ex) { check("window test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed)");
            try { File.WriteAllLines(resultFile, lines); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }

        // ---- the window test in any language: what it expects comes through Lang, as the window's own words do

        // the words of 'english' in the current language, as a pattern: every {place} stands for any text
        static System.Text.RegularExpressions.Regex Pattern(string english, string head, string tail)
        {
            string[] parts = System.Text.RegularExpressions.Regex.Split(Lang.T(english), @"\{\d+(?::[^}]*)?\}");
            return new System.Text.RegularExpressions.Regex(head + string.Join("(.*?)", parts.Select(System.Text.RegularExpressions.Regex.Escape)) + tail,
                System.Text.RegularExpressions.RegexOptions.Singleline);
        }

        internal static bool Fits(string shown, string english) { return shown != null && Pattern(english, "", "").IsMatch(shown); }
        internal static bool Starts(string shown, string english) { return shown != null && Pattern(english, "^", "").IsMatch(shown); }
        internal static bool Whole(string shown, string english) { return shown != null && Pattern(english, "^", "$").IsMatch(shown); }

        static bool Deleted(string shown)
        {
            return Starts(shown, "deleted for good: {0}   {1}") || Starts(shown, "deleted (in the Recycle Bin): {0}   {1}")
                || Starts(shown, "deleted, but Windows did not put it in the Recycle Bin: do not count on getting it back (look in the Recycle Bin): {0}   {1}");
        }

        // how wide a text is in a text block's own font
        double TextWidth(string text, TextBlock like)
        {
            var ft = new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(like.FontFamily, like.FontStyle, like.FontWeight, like.FontStretch), like.FontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return ft.WidthIncludingTrailingWhitespace;
        }

        // a text block shows all of its words (nothing cut with "…")
        static bool Whole(TextBlock t)
        {
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double need = t.DesiredSize.Width;
            t.InvalidateMeasure();
            t.UpdateLayout();
            return need <= t.ActualWidth + 0.75;
        }

        static IEnumerable<T> Below<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(d, i);
                if (c is T) yield return (T)c;
                foreach (T x in Below<T>(c)) yield return x;
            }
        }

        // the right edge of column i of a grid, on the window
        double RightEdge(Grid g, int i)
        {
            double x = 0;
            for (int k = 0; k <= i; k++) x += g.ColumnDefinitions[k].ActualWidth;
            return g.TranslatePoint(new Point(x, 0), Root).X;
        }

        // the words of this language fit where the English words fit; the table's headings line up with its numbers
        void LangChecks(Action<string, bool, string> check)
        {
            List<string> bad = Lang.Check();
            check("words: the language tables are sound (Lang.Check)", bad.Count == 0, string.Join(" | ", bad.Take(5)));

            WindowState = WindowState.Normal;
            Width = 1260; Height = 960;
            SetMapWidth(MapNormal); SetMoveHeight(MoveNormal);
            ShowFolder(root, null);
            UpdateLayout();

            // the headings: every one whole, and the right edges of the number columns the same as in the lines below
            var cut = new List<string>();
            foreach (TextBlock t in Below<TextBlock>(HeadGrid)) if (t.Text.Length > 0 && !Whole(t)) cut.Add(t.Text);
            var item = rows.Count > 0 ? FolderList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem : null;
            Grid line = item == null ? null : Below<Grid>(item).FirstOrDefault(g => g.ColumnDefinitions.Count == HeadGrid.ColumnDefinitions.Count);
            string off = "";
            if (line == null) off = "no line on screen";
            else for (int i = 1; i < HeadGrid.ColumnDefinitions.Count; i++)
                {
                    double a = RightEdge(HeadGrid, i), b = RightEdge(line, i);
                    // (the list's own frame puts its lines 1 unit to the right of the headings, in English as before)
                    if (Math.Abs(a - b) > 1.5) off += "column " + i + ": " + a.ToString("0.0", Inv) + " / " + b.ToString("0.0", Inv) + "; ";
                }
            check("words: the folders' headings are whole and line up with the numbers under them (" + Lang.Current + ")", cut.Count == 0 && off.Length == 0, string.Join(", ", cut) + " " + off);

            // the longest words each column can get, measured in the column's own font
            TextBlock sample = line == null ? null : Below<TextBlock>(line).FirstOrDefault();
            var tooLong = new List<string>();
            if (sample != null)
            {
                Action<string, double> fit = (text, room) => { if (TextWidth(text, sample) > room) tooLong.Add(text + " > " + room); };
                long day = TimeSpan.TicksPerDay, now = DateTime.UtcNow.Ticks;
                foreach (long d in new long[] { 0, 1, 2, 59, 61, 335, 700, 800, 36000 }) fit(Fmt.Age(now - d * day - day / 2), AgeWidth.Value);
                foreach (long b in new long[] { 999, 1023L << 10, (long)(999.6 * (1 << 20)), (long)(1023.4 * (1L << 30)), (long)(99.96 * (1L << 30)), (long)(12.34 * (1L << 40)) })
                    fit(Fmt.Size(b), 84 - 0);
                fit(Fmt.Pct(100), 56);
                fit(Fmt.N(12345678), 80);
                foreach (Kind k in new[] { Kind.Temp, Kind.Cache, Kind.Build, Kind.Env, Kind.Logs, Kind.Backup, Kind.Bin, Kind.Link, Kind.Denied })
                {
                    fit(Kinds.Tag(k) + (k == Kind.Env ? "" : "?"), 128 - 6);
                    if (k != Kind.Env) fit(Kinds.Tag(k) + "?", FindKindWidth.Value);       // "python packages" is cut in English too (its tooltip says it)
                }
                fit(Lang.F("{0} inside", Fmt.Size((long)(1023.4 * (1L << 30)))), 128 - 6);
                fit(Lang.T("in the cloud"), 128 - 6);
                fit(Lang.T("+ cloud"), 128 - 6);
            }
            check("words: the longest sizes, ages, percents and guesses fit their columns (" + Lang.Current + ")", sample != null && tooLong.Count == 0, string.Join(" | ", tooLong));

            // F1: every state tag fits the tag's fixed width, so the header never moves
            var tags = new List<string>();
            foreach (string tag in new[] { Lang.T("[ idle ]"), Lang.T("[ scanning ]"), Lang.T("[ deleting ]"), Lang.T("[ done ]") })
                if (TextWidth(tag, StateTag) > StateTag.Width) tags.Add(tag);
            check("words: every state tag fits its fixed width (F1)", tags.Count == 0, string.Join(", ", tags));

            // the map's colour key, the panel switch, the footer: whole at the default size
            OnNone(null, null);
            lastPick = null; FolderList.SelectedItem = null; SetState();
            UpdateLayout();
            var parts = new List<string>();
            if (!Whole(MapLegend)) parts.Add("map key");
            if (!Whole(SelText)) parts.Add("footer: " + SelText.Text);
            foreach (TextBlock t in Below<TextBlock>(AllToRow)) if (t.Text.Length > 0 && !(t.TemplatedParent is TextBox) && !Whole(t)) parts.Add(t.Text);
            check("words: the map's colour key, the footer and 'same place for all' are whole at the default size", parts.Count == 0, string.Join(" | ", parts));
        }
    }
}
