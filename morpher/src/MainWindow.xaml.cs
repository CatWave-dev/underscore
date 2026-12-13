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
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Morpher
{
    // what one kind of file is converted with: each kind keeps its own, shown in its format picker
    public sealed class KindOpt
    {
        public int Quality { get; set; } = 1;           // 0 small, 1 balanced, 2 best
        [System.Text.Json.Serialization.JsonIgnore]
        public int MaxSide { get; set; }                // 0 = same size. never carried into the next start: it changes results (F6)
        public double MaxMB { get; set; }               // the size limit used last for this kind: only offered again, never applied by itself
        public string Way { get; set; } = "auto";       // how a result is made to fit: auto / quality / picture
        public bool Copy { get; set; } = true;          // no re-encode when it fits
        public bool Card { get; set; }                  // the graphics card makes the video
        public string Unit { get; set; } = "MB";        // the unit of the hand-typed size limit: "MB" or "KB"
    }

    public sealed class Settings
    {
        public Dictionary<string, KindOpt> Kinds { get; set; } = new Dictionary<string, KindOpt>();
        public bool OneFolder { get; set; }
        public string Folder { get; set; } = "";
        public bool OpenWhenDone { get; set; }
        public List<string> Recent { get; set; } = new List<string>();
        public Dictionary<string, string> Last { get; set; } = new Dictionary<string, string>();      // kind -> the target picked last
        public double WinLeft { get; set; }                     // where the window was (used again only if it still fits a screen)
        public double WinTop { get; set; }
        public double WinWidth { get; set; }
        public double WinHeight { get; set; }
        public bool WinMax { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;                             // made-up settings (pictures of the window): never written to disk

        static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

        public KindOpt For(Kind k)
        {
            KindOpt o;
            if (!Kinds.TryGetValue(k.ToString(), out o) || o == null) Kinds[k.ToString()] = o = new KindOpt();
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
        public static readonly Brush Text = Make("#D9CCF5"), Bright = Make("#F3ECFF"), Dim = Make("#8873AB"), Faint = Make("#4D4163"), Accent = Make("#B48CFF"),
                                     Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Teal = Make("#5EEAD4"), Blue = Make("#6BA8FF"), Pink = Make("#FF7AD9"), SelBack = Make("#1D1633");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // One line of the list: a file, what it becomes, and how that is going.
    public sealed class FileRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Path { get; private set; }
        public string Name { get; private set; }
        public MediaInfo Info;              // null while the file is being read
        public Kind Kind;
        public Target Target;
        public Job Job;                     // null until it is converted; its result stays here afterwards
        public bool Selected;               // a format picked for one selected line goes to all the selected lines
        public string WantId;               // a target asked on the command line, applied once the file is read
        public double LimitMB;              // this file's result may not be bigger than this (0 = no limit, the usual case)
        public string Problem = "";         // why it cannot become its target (known before converting)
        public string Advice = "";          // it can, but there is something to know first
        public string ForeText = "";        // what its size limit will make of it ("" = nothing worth saying)
        public bool Measuring;              // the engine is working out what its size limit makes of it
        public int Gen;                     // changes with every new choice: an old forecast is not shown
        public Brush SegOn;
        string shown = "";

        public FileRow(string path)
        {
            Path = path;
            try { Name = System.IO.Path.GetFileName(path); } catch { Name = path; }
        }

        public bool Broken { get { return Info != null && Info.Error.Length > 0; } }
        public bool Busy { get { return Job != null && (Job.State == JobState.Running || Job.State == JobState.Waiting); } }
        public bool IsDone { get { return Job != null && Job.State == JobState.Done; } }
        // it would be converted if CONVERT was pressed now
        public bool Ready { get { return Info != null && !Broken && Target != null && Problem.Length == 0 && (Job == null || Job.State == JobState.Failed || Job.State == JobState.Stopped); } }

        public string KindTag
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Video: return Lang.T("VIDEO");
                    case Kind.Audio: return Lang.T("SOUND");
                    case Kind.Picture: return Lang.T("PIC");
                    case Kind.Animation: return Lang.T("GIF");
                    case Kind.Subtitle: return Lang.T("SUBS");
                }
                return "?";
            }
        }

        public Brush KindBrush
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Video: return Ink.Accent;
                    case Kind.Audio: return Ink.Teal;
                    case Kind.Picture: return Ink.Amber;
                    case Kind.Animation: return Ink.Pink;
                    case Kind.Subtitle: return Ink.Blue;
                }
                return Ink.Faint;
            }
        }

        // the facts shown: as many as fit the room the line has, the least important left out whole (never half a word)
        public string ShownDetails
        {
            get
            {
                if (Info == null || Broken || Room <= 0 || Measure == null) return Details;
                // which fact goes first when the line is short: codecs, then extras, then counts, then the length; size
                // last (the rank comes with each fact: the words are never read back)
                var parts = Info.Facts();
                Func<string> all = () => string.Join("  ·  ", parts.Select(p => p.Key));
                while (parts.Count > 1 && Measure(all()) > Room)
                {
                    int rank = parts.Min(p => p.Value);
                    parts.RemoveAt(parts.FindLastIndex(p => p.Value == rank));
                }
                return all();
            }
        }

        public double Room = -1;                        // the width the facts have on screen (set by the window)
        public Func<string, double> Measure;            // how wide a text is on screen

        public string Details { get { return Info == null ? (Volatile.Read(ref Prober.Waiting) > 0 ? Lang.T("still starting the converter (the first time can be slow)…") : Lang.T("reading…")) : Broken ? Lang.T("cannot be converted") : Info.Describe(); } }
        public Brush DetailBrush { get { return Broken ? Ink.Red : Ink.Dim; } }
        // a size limit is always seen next to the format: "gif  ·  under 500 KB"
        public string TargetLabel { get { return Broken || Kind == Kind.Unknown ? Lang.T("nothing") : Target == null ? "…" : Target.Shown + Side + (LimitMB > 0 ? "  ·  " + Lang.F("under {0}", MainWindow.Mb(LimitMB)) : ""); } }
        public string Side = "";            // the size choice, when it is set and concerns this file: "  ·  720p"
        public bool CanPick { get { return !Broken && Kind != Kind.Unknown && !Busy; } }

        public Visibility LineVisibility { get { return Job != null || Problem.Length > 0 || Advice.Length > 0 || Broken ? Visibility.Visible : Visibility.Hidden; } }      // Hidden: a line keeps its second row
        public Visibility BarVisibility { get { return Job != null && Job.State == JobState.Running ? Visibility.Visible : Visibility.Collapsed; } }
        public double Percent { get { return Job == null ? 0 : Job.Progress * 100.0; } }
        public Brush BarBrush { get { return SegOn; } }
        public Brush RowBrush { get { return Selected ? Ink.SelBack : Brushes.Transparent; } }
        public Brush MarkBrush { get { return Selected ? Ink.Accent : Brushes.Transparent; } }
        // Hidden (not Collapsed): the button still holds its place, so the format buttons stay in one straight column
        public Visibility ShowVisibility { get { return IsDone ? Visibility.Visible : Visibility.Hidden; } }
        public string Tip { get { return Path + "\n" + Details; } }       // the whole line, for when it is cut

        public Brush StateBrush
        {
            get
            {
                if (Job == null) return Broken ? Ink.Red : Measuring && Problem.Length == 0 ? Ink.Dim : Ink.Amber;
                switch (Job.State)
                {
                    case JobState.Done: return Job.Warn.Length > 0 ? Ink.Amber : Ink.Go;       // done, with something to look at
                    case JobState.Failed: return Ink.Red;
                    case JobState.Stopped: return Ink.Amber;
                    case JobState.Running: return Ink.Text;
                }
                return Ink.Dim;
            }
        }

        public string StateText
        {
            get
            {
                Job j = Job;
                if (j == null && Broken) return Info.Error;               // why it cannot be converted, on its own line (wraps, never cut)
                if (j == null) return Problem.Length > 0 ? (Target == null ? Lang.F("cannot become that: {0}", Problem) : Lang.F("cannot become {0}: {1}", Target.Shown, Problem)) : Advice;
                string note = j.Note.Length > 0 ? "  ·  " + j.Note : "";
                switch (j.State)
                {
                    case JobState.Waiting: return Lang.T("waiting");
                    case JobState.Running:
                        if (j.PageJpeg != null) return Lang.T("page ready, waiting for the others");
                        return Lang.Pct((j.Progress * 100).ToString("0", CultureInfo.InvariantCulture)) + (j.Speed > 0 && (j.Class == "video" || j.Class == "sound") ? "  ·  " + Fmt.Show(j.Speed, "0.0") + "x" : "") + note;
                    case JobState.Failed:
                        // the converter's own words come with what to do (Said: the failure was only its last line)
                        if (j.Said.Length > 0) return Lang.F("{0}. try another format", j.Error.TrimEnd('.', ' '));
                        return Lang.F("failed: {0}", j.Error);
                    case JobState.Stopped: return j.Error.Length > 0 ? Lang.T("stopped") + "  ·  " + j.Error : Lang.T("stopped");
                    case JobState.Done:
                        string size = "";
                        if (j.OutBytes > 0)
                        {
                            size = Fmt.Size(j.OutBytes);
                            if (Info != null && Info.Size > 0 && !j.Target.Many)
                            {
                                size = Lang.F("{0} (was {1}, {2})", Fmt.Size(j.OutBytes), Fmt.Size(Info.Size), MainWindow.Pct(j.OutBytes, Info.Size));
                            }
                        }
                        string name = "";
                        try { name = System.IO.Path.GetFileName(j.OutPath); } catch { }
                        // something to look at comes first, so a long line never cuts it off (all of it is in the tooltip)
                        return Lang.T("done") + "  ·  " + (j.Warn.Length > 0 ? j.Warn + "  ·  " : "") + name + (size.Length > 0 ? "  ·  " + size : "")
                             + (j.Seconds > 0 && !j.Target.Many ? "  ·  " + Fmt.Time(j.Seconds) : "") + note;
                }
                return "";
            }
        }

        // tells the screen, but only when something it shows has changed
        public void Refresh(bool force = false)
        {
            Job j = Job;
            string now = (Selected ? "S" : "") + LimitMB + Problem + Advice + (Info == null ? "?" : Info.Error) + "|" + Kind + "|" + (Target == null ? "" : Target.Id) + "|"
                       + (j == null ? "" : j.State + "|" + (int)(j.Progress * 200) + "|" + j.OutBytes + "|" + j.Note + "|" + j.Error + "|" + j.Warn + "|" + (int)(j.Speed * 10) + "|" + (j.PageJpeg != null));
            if (!force && now == shown) return;
            shown = now;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
        }
    }

    public sealed class ChipVm
    {
        public Kind Kind;
        public Target Target;
        public string Label { get; set; }
        public string Hint { get; set; }
        public bool On { get; set; }
        public Thickness Gap { get; set; }
    }

    // one line of the format picker: a kind of file and what it can become
    public sealed class KindLine
    {
        public Kind Kind;
        public string Title { get; set; }
        public string CountText { get; set; }
        public double TitleWidth { get; set; }
        public List<ChipVm> Chips { get; set; }
    }

    public sealed class LogLine
    {
        public string Text { get; set; }
        public Brush Color { get; set; }
    }

    // above the list, one per kind of file in it: "10 videos -> gif" (one click sets them all)
    public sealed class KindBtn
    {
        public Kind Kind;
        public string Label { get; set; }
        public string TargetText { get; set; }     // the format they all become, or "mixed"
        public Brush Color { get; set; }
    }

    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        public ObservableCollection<FileRow> Rows { get; } = new ObservableCollection<FileRow>();
        public ObservableCollection<KindBtn> KindBtns { get; } = new ObservableCollection<KindBtn>();
        public ObservableCollection<LogLine> LogLines { get; } = new ObservableCollection<LogLine>();
        public bool Idle { get { return !running; } }

        const int MaxRows = 5000;
        static readonly Kind[] KindOrder = { Kind.Video, Kind.Audio, Kind.Picture, Kind.Animation, Kind.Subtitle };

        Settings set;
        readonly DispatcherTimer timer;
        readonly SemaphoreSlim readGate = new SemaphoreSlim(4);
        Converter conv;
        bool running, testing, loading;
        int reading;
        string card = "";                   // the graphics card encoder found on this PC ("" = none)
        bool cardHevc;                      // ... and it makes H.265 too
        DateTime slowSaid = DateTime.MinValue;
        string lastFolder = "";
        double finishIn = -1;
        DateTime closeAsked = DateTime.MinValue;
        List<FileRow> popRows = new List<FileRow>();
        int anchor = -1;                    // where a shift+click range starts
        bool keepTag;                       // the header keeps saying how the last run ended until the list changes
        bool resultsOpen;                   // "change" was clicked: the folded results bar is open again until the next run
        DateTime escAt = DateTime.MinValue; // esc during a run asks once: a second esc within 3 s stops

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            // the hints of the text fields (a Tag is not reached by Apply), and their tooltips
            AddBox.Tag = Lang.T("type or paste a path, then enter");
            DestBox.Tag = Lang.T("type, browse or drop a folder");
            DestBox.ToolTip = Lang.T("the folder for every result: type it, browse, or drop a folder here");
            PctText.Text = Lang.Pct(Fmt.Show(0, "0.0"));           // "0.0%" / "0,0 %" before anything ran
            FitStateTag();
            DataContext = this;
            set = Settings.Load();
            ShowSettings();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += Tick;
            RowList.LayoutUpdated += (s, e) => SnapList();          // a line that grew or shrank: still only whole lines
            Loaded += (s, e) => { if (!testing) { FindCard(); Task.Run(() => Converter.SweepTemp()); } };      // work folders of a Morpher that was killed
            // a slow first start of the converter (a virus scanner checking it) is said, not taken for broken files
            Prober.Slow += path => Dispatcher.BeginInvoke(new Action(() =>
            {
                if ((DateTime.Now - slowSaid).TotalSeconds > 60) { slowSaid = DateTime.Now; Say(0, Lang.T("the converter is still starting (the first time can be slow): waiting…")); }
                foreach (FileRow r in Rows) if (r.Info == null) r.Refresh(true);
            }));
            Buttons();
        }

        // every text the state tag can say, in this language (the tag has a fixed width: the buttons never move)
        static readonly string[] StateTexts = { Lang.K("[ idle ]"), Lang.K("[ reading ]"), Lang.K("[ converting ]"), Lang.K("[ paused ]"), Lang.K("[ stopping ]"),
                                                Lang.K("[ stopped ]"), Lang.K("[ done ]"), Lang.K("[ done, with problems ]") };

        // the tag is as wide as its longest text in this language, and never narrower than it always was (200)
        void FitStateTag()
        {
            try
            {
                double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var face = new Typeface(StateTag.FontFamily, StateTag.FontStyle, StateTag.FontWeight, StateTag.FontStretch);
                double widest = StateTexts.Max(t => new FormattedText(Lang.T(t), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, StateTag.FontSize, Brushes.White, dip).WidthIncludingTrailingWhitespace);
                StateTag.Width = Math.Max(200, Math.Ceiling(widest) + 4);
            }
            catch { }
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
            // the first window never reaches past the usable part of its screen (a 1080p laptop at 125 or 150 %)
            try
            {
                int l, t, r, b;
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (!testing && Native.WorkAreaOf(new WindowInteropHelper(this).Handle, out l, out t, out r, out b))
                    FitToWorkArea(new Rect(l / m.M11, t / m.M22, (r - l) / m.M11, (b - t) / m.M22));
            }
            catch { }
        }

        // the window made to fit this usable area (in window units): smaller if it must, and then centred in it.
        // Returns where the window now is. (A test gives it pretend areas: 1536x816 and 1280x672.)
        internal Rect FitToWorkArea(Rect wa)
        {
            if (WindowState == WindowState.Maximized) return wa;
            double w = double.IsNaN(Width) ? ActualWidth : Width, h = double.IsNaN(Height) ? ActualHeight : Height;
            bool shrunk = false;
            if (w > wa.Width) { w = Math.Max(Math.Min(MinWidth, wa.Width), wa.Width); shrunk = true; }
            if (h > wa.Height) { h = Math.Max(Math.Min(MinHeight, wa.Height), wa.Height); shrunk = true; }
            Width = w;
            Height = h;
            double left = double.IsNaN(Left) ? wa.Left : Left, top = double.IsNaN(Top) ? wa.Top : Top;
            if (shrunk || left < wa.Left || top < wa.Top || left + w > wa.Right + 1 || top + h > wa.Bottom + 1)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                left = wa.Left + (wa.Width - w) / 2;
                top = wa.Top + (wa.Height - h) / 2;
                Left = left;
                Top = top;
            }
            return new Rect(left, top, w, h);
        }

        // ---- the window comes back where it was, if that place still fits a screen

        void RestorePlace()
        {
            try
            {
                if (set == null || set.WinWidth < 200 || set.WinHeight < 200) return;
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                if (!Native.FitsAScreen((int)(set.WinLeft * m.M11), (int)(set.WinTop * m.M22), (int)((set.WinLeft + set.WinWidth) * m.M11), (int)((set.WinTop + set.WinHeight) * m.M22))) return;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = set.WinLeft;
                Top = set.WinTop;
                Width = Math.Max(MinWidth, set.WinWidth);
                Height = Math.Max(MinHeight, set.WinHeight);
                if (set.WinMax) WindowState = WindowState.Maximized;
            }
            catch { }
        }

        void RememberPlace()
        {
            if (testing || set == null || set.Frozen) return;
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 200 || b.Height < 200) return;
            set.WinLeft = b.Left; set.WinTop = b.Top; set.WinWidth = b.Width; set.WinHeight = b.Height;
            set.WinMax = WindowState == WindowState.Maximized;
        }

        // ---- the keyboard on the list: Enter / F2 = the formats of the selected line(s), Ctrl+C = their paths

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

        // ---- only whole lines are shown: the list is a whole number of lines tall (each line has the same height)

        double lineHeight = 58;

        void OnRowHostSize(object sender, SizeChangedEventArgs e) { SnapList(); }

        // the list is as tall as the whole lines that fit from the first one shown (a line with a long note is taller:
        // it is shown whole or not at all). Done again when the window, the scroll place or a line's height changes.
        internal void SnapList()
        {
            double room = RowHost.ActualHeight;
            if (room <= 0) return;
            VirtualizingStackPanel panel = RowPanel();
            double used = 0;
            if (panel != null && Rows.Count > 0)
            {
                int first = (int)Math.Floor((Kids<ScrollViewer>(RowList).FirstOrDefault() ?? FindVisual<ScrollViewer>(RowList))?.VerticalOffset ?? 0);
                var lines = Enumerable.Range(first, Math.Max(0, Rows.Count - first)).Select(i => RowList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement)
                                      .TakeWhile(c => c != null).ToList();
                foreach (FrameworkElement c in lines)
                {
                    if (c.ActualHeight <= 0 || used + c.ActualHeight > room + 0.5) break;
                    used += c.ActualHeight;
                    lineHeight = c.ActualHeight;
                }
                // lines not drawn yet below: room for as many of the usual height as fit
                if (lines.Count > 0 && first + lines.Count < Rows.Count && used + lineHeight <= room + 0.5 && lines.Sum(c => c.ActualHeight) <= used + 0.5)
                    used += Math.Floor((room + 0.5 - used) / lineHeight) * lineHeight;
            }
            if (used <= 0) used = Math.Max(lineHeight, Math.Floor((room + 0.5) / lineHeight) * lineHeight);
            if (Math.Abs(RowList.Height - used) > 0.5 || double.IsNaN(RowList.Height)) RowList.Height = Math.Min(room, used);
        }

        void OnFactsSize(object sender, SizeChangedEventArgs e) { FitFacts(sender as TextBlock); }
        void OnFactsContext(object sender, DependencyPropertyChangedEventArgs e) { FitFacts(sender as TextBlock); }

        // the room the facts have on a line: its width minus the name's
        void FitFacts(TextBlock tb)
        {
            var row = tb?.DataContext as FileRow;
            if (row == null || tb.ActualWidth <= 0) return;
            double dip = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
            var plain = new Typeface(tb.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var bold = new Typeface(tb.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            Func<string, Typeface, double> wide = (t, f) => new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f, tb.FontSize, Brushes.White, dip).WidthIncludingTrailingWhitespace;
            double room = tb.ActualWidth - wide(row.Name, bold) - wide("   ", plain) - 2;
            if (Math.Abs(room - row.Room) < 0.5 && row.Measure != null) return;
            row.Room = room;
            row.Measure = t => wide(t, plain);
            row.Refresh(true);
        }

        // the drawn line of a row, scrolled into view first (a line far down is not drawn until it is on screen)
        FrameworkElement ElementOf(FileRow row)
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
            FileRow row = anchor >= 0 && anchor < Rows.Count && Rows[anchor].Selected ? Rows[anchor] : Rows.FirstOrDefault(r => r.Selected);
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
            catch (Exception ex) { Say(2, Lang.F("could not copy the paths: {0}. try again", Converter.Plain(ex))); }
        }

        // 0 plain, 1 good, 2 warning, 3 error
        void Say(int level, string text)
        {
            LogLines.Add(new LogLine { Text = DateTime.Now.ToString("HH:mm:ss") + "  " + text, Color = level == 1 ? Ink.Go : level == 2 ? Ink.Amber : level == 3 ? Ink.Red : Ink.Dim });
            while (LogLines.Count > 400) LogLines.RemoveAt(0);
            LastLine.Text = text;
            LastLine.ToolTip = text;                // the line is cut when it is long: the whole of it on hover
            LastLine.Foreground = LogLines[LogLines.Count - 1].Color;
            try { if (LogPop.IsOpen) LogList.ScrollIntoView(LogLines[LogLines.Count - 1]); } catch { }
        }

        // ------------------------------------------------------------------------------------------------ adding files

        Target DefaultFor(Kind k, string ext)
        {
            string id;
            if (set.Last.TryGetValue(k.ToString(), out id))
            {
                Target t = Formats.Find(id);
                if (t != null && Formats.For(k).Contains(t) && t.Ext != ext) return t;
            }
            return Formats.Default(k, ext);
        }

        // files and folders; targetId = "turn them all into this" (from the command line)
        // typed = text typed or pasted as text (trimmed); else the path came from Windows (the command line, a drop, a
        // dialog, copied files) and is taken EXACTLY: a name may end with a space or a dot
        public void AddPaths(IEnumerable<string> paths, string targetId = null, bool typed = false)
        {
            keepTag = false;
            int added = 0, other = 0, twice = 0, missing = 0;
            bool full = false;
            foreach (string raw in paths ?? new string[0])
            {
                string p = typed ? (raw ?? "").Trim().Trim('"') : (raw ?? "").Trim('"');
                if (p.Trim().Length == 0) continue;
                try { p = typed ? Path.GetFullPath(p) : ExactPath.Full(p); } catch { missing++; continue; }
                if (Directory.Exists(ExactPath.Io(p)))
                {
                    List<string> files;
                    try
                    {
                        // (a folder whose name ends with a dot or a space is read in the "\\?\" form; the names come back plain)
                        files = Directory.EnumerateFiles(ExactPath.Io(p), "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                                                                                         AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
                                         .Select(ExactPath.Strip).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    catch { missing++; continue; }
                    foreach (string f in files)
                    {
                        if (!Formats.Known(f) || f.Contains(Converter.PartMark)) { other++; continue; }
                        if (Rows.Count >= MaxRows) { full = true; break; }
                        if (AddOne(f, targetId)) added++; else twice++;
                    }
                }
                else if (File.Exists(ExactPath.Io(p)))
                {
                    if (Rows.Count >= MaxRows) { full = true; break; }
                    if (AddOne(p, targetId)) added++; else twice++;
                }
                else missing++;
            }
            if (added > 0)
            {
                if (other == 0) Say(0, Lang.N(added, "added {0} file", "added {0} files"));
                else if (other == 1) Say(0, Lang.N(added, "added {0} file (1 other file in the folders is not something Morpher converts)", "added {0} files (1 other file in the folders is not something Morpher converts)"));
                else Say(0, Lang.N(added, "added {0} file ({1} other files in the folders are not something Morpher converts)", "added {0} files ({1} other files in the folders are not something Morpher converts)", added, other));
            }
            else if (other > 0) Say(2, Lang.N(other, "nothing to convert in there: {0} file, not a kind Morpher converts", "nothing to convert in there: {0} files, none of a kind Morpher converts"));
            if (twice > 0) Say(0, Lang.N(twice, "{0} file was already in the list", "{0} files were already in the list"));
            if (missing > 0) Say(2, Lang.N(missing, "{0} path was not found", "{0} paths were not found"));
            if (full) Say(2, Lang.F("the list is full ({0} lines): convert these, clear, then add the rest", MaxRows));
            RebuildKinds();
            Buttons();
        }

        bool AddOne(string path, string targetId)
        {
            foreach (FileRow r in Rows) if (!r.IsDone && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) return false;
            var row = new FileRow(path) { Kind = Formats.GuessKind(path), WantId = targetId };
            row.SegOn = (Brush)FindResource("SegOn");
            row.Target = PickTarget(row);
            Rows.Add(row);
            StartRead(row);
            return true;
        }

        Target PickTarget(FileRow row)
        {
            if (row.Kind == Kind.Unknown) return null;
            Target want = row.WantId == null ? null : Formats.Find(row.WantId);
            if (want != null && Formats.For(row.Kind).Contains(want)) return want;
            return DefaultFor(row.Kind, Formats.ExtOf(row.Path));
        }

        void StartRead(FileRow row)
        {
            reading++;
            string path = row.Path;
            Task.Run(() =>
            {
                readGate.Wait();
                try
                {
                    // a file that is "online only" (OneDrive and the like) would be downloaded by reading it: not read unasked
                    if (OnlineOnly(path)) return new MediaInfo { Path = path, Error = OnlineWords };
                    MediaInfo m = Prober.Read(path);
                    Prober.QuickLook(m);            // a broken picture or sound is said at once
                    return m;
                }
                catch (Exception ex) { return new MediaInfo { Path = path, Error = Lang.F("it could not be read: {0}", Converter.Plain(ex)) }; }
                finally { readGate.Release(); }
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                reading--;
                if (!Rows.Contains(row)) { Buttons(); return; }
                row.Info = t.Result;
                if (row.Broken) row.Target = null;
                else if (row.Info.Kind != row.Kind || row.Target == null)
                {
                    row.Kind = row.Info.Kind;
                    row.Target = PickTarget(row);
                }
                Recheck(row);
                row.Refresh(true);
                RebuildKinds();
                Buttons();
            })));
        }

        internal static string OnlineWords { get { return Lang.T("online only: not read, as reading would download it. in Explorer: 'always keep on this device', then add it again"); } }

        // the cloud marks: 0x400000 (opened = downloaded), 0x40000 (recall on open), 0x1000 (offline)
        internal static bool OnlineOnly(string path)
        {
            try { return ((int)File.GetAttributes(ExactPath.Io(path)) & (0x400000 | 0x40000 | 0x1000)) != 0; }
            catch { return false; }
        }

        public static string ParseCommandLine(string[] args, List<string> paths)
        {
            string to = null;
            for (int i = 0; i < (args ?? new string[0]).Length; i++)
            {
                if (args[i] == "--to" && i + 1 < args.Length) { to = args[++i]; continue; }
                if (args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                paths.Add(args[i]);
            }
            return to;
        }

        public void AddFromCommandLine(string[] args)
        {
            var paths = new List<string>();
            string to = ParseCommandLine(args, paths);
            if (to != null && Formats.Find(to) == null)
            {
                if (paths.Count > 0) AddPaths(paths);
                // said last, so it is the line that stays in the status
                Say(2, Lang.F("'{0}' is not a format morpher knows: each file got its usual one. pick the format on its line", to));
                return;
            }
            if (paths.Count > 0) AddPaths(paths, to);
        }

        // ------------------------------------------------------------------------------------------------ what they become

        List<ChipVm> ChipsFor(Kind k, Func<Target, bool> on)
        {
            var chips = new List<ChipVm>();
            string group = null;
            foreach (Target t in Formats.For(k))
            {
                bool newGroup = group != null && t.Group != group;
                group = t.Group;
                chips.Add(new ChipVm { Kind = k, Target = t, Label = t.Shown, Hint = t.Tip, On = on(t), Gap = new Thickness(newGroup ? 14 : 0, 0, 5, 5) });
            }
            return chips;
        }

        static string Word(Kind k)
        {
            return k == Kind.Audio ? Lang.T("sound") : k == Kind.Picture ? Lang.T("pictures") : k == Kind.Animation ? Lang.T("gifs") : k == Kind.Subtitle ? Lang.T("subtitles") : Lang.T("video");
        }

        static Brush KindInk(Kind k)
        {
            return k == Kind.Audio ? Ink.Teal : k == Kind.Picture ? Ink.Amber : k == Kind.Animation ? Ink.Pink : k == Kind.Subtitle ? Ink.Blue : Ink.Accent;
        }

        static string Count(Kind k, int n)
        {
            switch (k)
            {
                case Kind.Audio: return Lang.N(n, "{0} sound", "{0} sounds");
                case Kind.Picture: return Lang.N(n, "{0} picture", "{0} pictures");
                case Kind.Animation: return Lang.N(n, "{0} gif", "{0} gifs");
                case Kind.Subtitle: return Lang.N(n, "{0} subtitle file", "{0} subtitle files");
            }
            return Lang.N(n, "{0} video", "{0} videos");
        }

        // the strip above the list: per kind of file, ONE button that sets them all ("10 videos -> gif")
        void RebuildKinds()
        {
            KindBtns.Clear();
            var good = Rows.Where(r => !r.Broken && r.Kind != Kind.Unknown).ToList();
            if (good.Count > 1)
                foreach (Kind k in KindOrder)
                {
                    var mine = good.Where(r => r.Kind == k).ToList();
                    if (mine.Count == 0) continue;
                    Target first = mine[0].Target;
                    bool same = first != null && mine.All(r => r.Target == first);
                    KindBtns.Add(new KindBtn { Kind = k, Label = Count(k, mine.Count), TargetText = (same ? first.Shown : Lang.T("mixed")) + (mine.All(r => r.LimitMB > 0 && r.LimitMB == mine[0].LimitMB) ? "  ·  " + Lang.F("under {0}", Mb(mine[0].LimitMB)) : ""), Color = KindInk(k) });
                }
            int n = Rows.Count(r => r.Selected);
            SelStrip.Visibility = good.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            SelBtn.Visibility = n >= 2 ? Visibility.Visible : Visibility.Collapsed;
            SelBtn.Content = Lang.F("the {0} selected -> …", n);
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

        // what is already known to be impossible, or unwise, is said on the line BEFORE converting
        void Recheck(FileRow row)
        {
            row.Problem = "";
            row.Advice = "";
            row.Gen++;                                  // a forecast still being worked out for the old choice is dropped
            row.Measuring = false;
            row.Side = "";
            if (row.Info == null || row.Broken || row.Target == null) return;
            Options o = OptionsFor(row);
            // the size choice is seen on the line (it is not kept for the next start)
            if (o.MaxSide > 0 && row.Target.Id != "ico" && (row.Target.Group == "video" || row.Target.Group == "moving picture" || row.Target.Group == "picture"))
                row.Side = "  ·  " + o.MaxSide + (row.Target.Group == "picture" ? " px" : "p");
            Plan plan = Recipe.Build(row.Info, row.Target, o);
            row.Problem = plan.Error;
            if (row.Problem.Length > 0) return;
            // a size limit that will make it very small (or cannot be met) is said before, with the numbers: video and
            // sound at once (the engine's maths), gifs and pictures once the engine has done the fitting on them
            Foresight fs = Converter.Foresee(row.Info, row.Target, o);
            row.ForeText = fs.Text;
            if (fs.NeedsRun)
            {
                row.Measuring = true;
                row.ForeText = Lang.F("working out what fits {0}…", Mb(row.LimitMB));
                int gen = row.Gen;
                MediaInfo info = row.Info;
                Target t = row.Target;
                Task.Run(() =>
                {
                    measureGate.Wait();
                    try { return row.Gen != gen ? new Foresight() : Converter.Measure(info, t, o, () => row.Gen != gen); }
                    catch { return new Foresight(); }
                    finally { measureGate.Release(); }
                }).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (row.Gen != gen) return;
                    row.Measuring = false;
                    row.ForeText = task.Result.Text;
                    Advise(row, plan, o);
                    row.Refresh(true);
                })));
            }
            Advise(row, plan, o);
        }

        readonly SemaphoreSlim measureGate = new SemaphoreSlim(2);

        // the amber line before converting: the forecast, a word about long gifs, what does not come along
        void Advise(FileRow row, Plan plan, Options o)
        {
            var say = new List<string>();
            if (row.ForeText.Length > 0) say.Add(row.ForeText);
            else if (row.Target.Id == "gif" && row.Kind == Kind.Video && row.Info.Duration > 15 && o.MaxBytes <= 0)
                say.Add(Lang.F("a gif of {0} will be very big: 'animated webp' looks the same and is far smaller", Fmt.Time(row.Info.Duration)));
            // what does not come along (a second sound track, subtitles the new format cannot hold)
            if (plan.LeftOut.Length > 0) say.Add(plan.LeftOut);
            row.Advice = string.Join("  ·  ", say);
        }

        internal bool Measuring { get { return Rows.Any(r => r.Measuring); } }

        void RecheckKind(Kind k)
        {
            foreach (FileRow r in Rows) if (r.Kind == k && r.Job == null) { Recheck(r); r.Refresh(true); }
        }

        // ---- selecting lines, the way Explorer does it

        internal void ClickRow(FileRow row, bool ctrl, bool shift)
        {
            int i = Rows.IndexOf(row);
            if (i < 0) return;
            if (shift && anchor >= 0 && anchor < Rows.Count)
            {
                if (!ctrl) foreach (FileRow r in Rows) r.Selected = false;
                for (int k = Math.Min(anchor, i); k <= Math.Max(anchor, i); k++) Rows[k].Selected = true;
            }
            else if (ctrl) { row.Selected = !row.Selected; anchor = i; }
            else
            {
                bool wasAlone = row.Selected && Rows.Count(r => r.Selected) == 1;
                foreach (FileRow r in Rows) r.Selected = false;
                row.Selected = !wasAlone;
                anchor = i;
            }
            AfterSelect();
        }

        internal void SelectWhere(Func<FileRow, bool> which)
        {
            foreach (FileRow r in Rows) r.Selected = which(r);
            AfterSelect();
        }

        void AfterSelect()
        {
            foreach (FileRow r in Rows) r.Refresh();
            RebuildKinds();
        }

        void OnRowClick(object sender, MouseButtonEventArgs e)
        {
            FileRow row = RowOf(sender);
            if (row == null) return;
            if (e.ClickCount == 2)
            {
                string path = row.IsDone && File.Exists(row.Job.OutPath) ? row.Job.OutPath : row.Path;
                try { if (File.Exists(ExactPath.Io(path))) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception ex) { Say(2, Lang.F("could not open it: {0}. try again, or open it from its folder", Converter.Plain(ex))); }
                return;
            }
            ClickRow(row, (Keyboard.Modifiers & ModifierKeys.Control) != 0, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }

        // right click = the formats, for this line or for the selection it is part of
        void OnRowRight(object sender, MouseButtonEventArgs e)
        {
            FileRow row = RowOf(sender);
            if (row == null || running) return;
            if (!row.Selected) { foreach (FileRow r in Rows) r.Selected = false; row.Selected = true; anchor = Rows.IndexOf(row); AfterSelect(); }
            LineMenu(row).IsOpen = true;
            e.Handled = true;
        }

        // right-click on a line, the same in every tool: show in folder, copy path, remove, then Morpher's own line
        internal ContextMenu LineMenu(FileRow row)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("Menu"), PlacementTarget = ElementOf(row) ?? (UIElement)RowList, Placement = PlacementMode.MousePoint };
            Func<string, string, Action, bool, MenuItem> item = (text, keys, act, on) =>
            {
                var m = new MenuItem { Header = Lang.T(text), InputGestureText = keys, IsEnabled = on, Style = (Style)FindResource("MenuLine") };
                m.Click += (s, e) => act();
                menu.Items.Add(m);
                return m;
            };
            item(Lang.K("show in folder"), "ctrl+enter", () => ShowInFolder(row), true);
            item(Lang.K("copy path"), "ctrl+c", CopySelected, true);
            item(Lang.K("remove from the list"), "del", RemoveSelected, !running);
            menu.Items.Add(new Separator { Style = (Style)FindResource("MenuGap") });
            item(Lang.K("what it becomes…"), "F2", () => OpenPicker(ElementOf(row) ?? (UIElement)RowList, RowsFor(row), false), !running && row.CanPick);
            return menu;
        }

        void OnKindBtn(object sender, RoutedEventArgs e)
        {
            var b = (sender as FrameworkElement)?.DataContext as KindBtn;
            if (b != null) OpenPicker(sender as UIElement, Rows.Where(r => r.Kind == b.Kind && !r.Broken).ToList(), false);
        }

        void OnSelBtn(object sender, RoutedEventArgs e)
        {
            OpenPicker(sender as UIElement, Rows.Where(r => r.Selected).ToList(), false);
        }

        internal void RemoveSelected()
        {
            if (running) return;
            var gone = Rows.Where(r => r.Selected).ToList();
            if (gone.Count == 0) return;
            keepTag = false;
            foreach (FileRow r in gone) Rows.Remove(r);
            anchor = -1;
            RebuildKinds();
            Buttons();
        }

        // ---- picking what files become

        // the lines a pick on this line applies to: the whole selection when it is part of one, else itself
        internal List<FileRow> RowsFor(FileRow row)
        {
            if (row.Selected && Rows.Count(r => r.Selected) > 1) return Rows.Where(r => r.Selected).ToList();
            return new List<FileRow> { row };
        }

        // one line per kind of file among those lines, each with the formats that kind can become
        internal List<KindLine> PickerLines(List<FileRow> rows)
        {
            var lines = new List<KindLine>();
            foreach (Kind k in KindOrder)
            {
                var mine = rows.Where(r => r.Kind == k && r.CanPick).ToList();
                if (mine.Count == 0) continue;
                lines.Add(new KindLine { Kind = k, Title = Word(k), CountText = mine.Count > 1 ? " (" + mine.Count + ")" : "", Chips = ChipsFor(k, t => mine.All(r => r.Target == t)) });
            }
            foreach (KindLine l in lines) l.TitleWidth = lines.Count > 1 ? 128 : 0;
            return lines;
        }

        void OpenPicker(UIElement at, List<FileRow> rows, bool atMouse)
        {
            if (running) return;
            if (PickerLines(rows).Count == 0) return;
            popRows = rows;
            int n = rows.Count(r => r.CanPick);
            TargetPopTitle.Text = n == 1 ? Lang.F("{0}  becomes:", rows.First(r => r.CanPick).Name) : Lang.F("{0} files become:", n);
            FillPicker();
            TargetPop.PlacementTarget = at;
            TargetPop.Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom;
            TargetPop.IsOpen = true;
        }

        void OnRowTarget(object sender, RoutedEventArgs e)
        {
            FileRow row = RowOf(sender);
            if (row != null) OpenPicker(sender as UIElement, RowsFor(row), false);
        }

        // "options (for every video of the list)": one whole sentence per kind
        static string OptionsTitle(Kind k)
        {
            switch (k)
            {
                case Kind.Audio: return Lang.T("options (for every sound of the list)");
                case Kind.Picture: return Lang.T("options (for every picture of the list)");
                case Kind.Animation: return Lang.T("options (for every gif of the list)");
                case Kind.Subtitle: return Lang.T("options (for every subtitle file of the list)");
            }
            return Lang.T("options (for every video of the list)");
        }

        // Every choice reacts to BEING CHOSEN, whatever chose it (the mouse, the keyboard, a screen reader, UI
        // Automation): never to the click alone. A real click chooses once, so the work is done once.
        ToggleButton MakeChip(string text, bool on, string tip, Thickness gap, Action click)
        {
            var b = new ToggleButton { Content = text, IsChecked = on, Style = (Style)FindResource("Chip"), Margin = gap, ToolTip = tip };
            b.Checked += (s, e) => click();
            b.Unchecked += (s, e) => FillPicker();         // the lit choice chosen again stays the choice
            return b;
        }

        static void OnFlip(ToggleButton b, Action<bool> flip)
        {
            b.Checked += (s, e) => flip(true);
            b.Unchecked += (s, e) => flip(false);
        }

        FrameworkElement MakePills(string[] labels, string[] tips, int on, Action<int> pick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            string group = "g" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < labels.Length; i++)
            {
                int n = i;
                var b = new RadioButton { Content = labels[i], IsChecked = i == on, GroupName = group, Style = (Style)FindResource("Pill"), ToolTip = tips == null ? null : tips[i] };
                b.Checked += (s, e) => pick(n);
                row.Children.Add(b);
            }
            return new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
        }

        static void OptionRow(Panel root, string label, FrameworkElement what)
        {
            var d = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var l = new TextBlock { Text = label, Foreground = Ink.Dim, Width = 96, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(l, Dock.Left);
            d.Children.Add(l);
            what.HorizontalAlignment = HorizontalAlignment.Left;
            d.Children.Add(what);
            root.Children.Add(d);
        }

        // The picker: per kind of file among the chosen lines, the formats it can become and, under them, ONLY the
        // options that concern what was picked. It rebuilds itself after every click and stays open.
        void FillPicker()
        {
            var root = new StackPanel();
            List<KindLine> lines = PickerLines(popRows);
            for (int i = 0; i < lines.Count; i++)
            {
                Kind k = lines[i].Kind;
                var mine = popRows.Where(r => r.Kind == k && r.CanPick).ToList();
                if (lines.Count > 1)
                {
                    if (i > 0) root.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(0, 13, 0, 11) });
                    root.Children.Add(new TextBlock { Text = Count(k, mine.Count), Foreground = KindInk(k), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 7) });
                }
                var chips = new WrapPanel();
                foreach (ChipVm chip in lines[i].Chips)
                {
                    Target t = chip.Target;
                    chips.Children.Add(MakeChip(chip.Label, chip.On, chip.Hint, chip.Gap, () => { SetTargets(mine, t); FillPicker(); }));
                }
                root.Children.Add(chips);
                AddOptions(root, k, mine);
            }
            PickHost.Content = root;
        }

        void AddOptions(Panel root, Kind k, List<FileRow> mine)
        {
            List<string> names = OptionNames(k, mine);
            if (names.Count == 0) return;
            KindOpt o = set.For(k);
            Action<Action> change = what => { what(); set.Save(); RecheckKind(k); RebuildKinds(); FillPicker(); };
            Thickness gap = new Thickness(0, 0, 5, 5);
            if (names.Any(n => n != "limit" && n != "max size" && n != "to fit"))
                root.Children.Add(new TextBlock { Text = OptionsTitle(k), Foreground = Ink.Faint, Margin = new Thickness(0, 9, 0, 0) });
            if (names.Contains("quality"))
                OptionRow(root, Lang.T("quality"), MakePills(new[] { Lang.T("small", "quality"), Lang.T("balanced"), Lang.T("best") },
                    new[] { Lang.T("the smallest results, quality a bit lower"), Lang.T("good quality at a reasonable size"), Lang.T("the best quality: bigger files, slower") }, Math.Max(0, Math.Min(2, o.Quality)), i => change(() => o.Quality = i)));
            if (names.Contains("size"))
            {
                int[] sides = { 0, 2160, 1080, 720, 480 };
                OptionRow(root, Lang.T("size"), MakePills(new[] { Lang.T("same"), "2160", "1080", "720", "480" },
                    new[] { Lang.T("keep the size of the picture"), Lang.T("down to 2160 on the short side (4K). never enlarges"), Lang.F("down to {0} on the short side. never enlarges", 1080), Lang.F("down to {0} on the short side. never enlarges", 720), Lang.F("down to {0} on the short side. never enlarges", 480) },
                    Math.Max(0, Array.IndexOf(sides, o.MaxSide)), i => change(() => o.MaxSide = sides[i])));
            }
            if (names.Contains("no re-encode") || names.Contains("card"))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                if (names.Contains("no re-encode"))
                {
                    var b = new CheckBox { Content = Lang.T("copied as it is when it fits"), IsChecked = o.Copy, Style = (Style)FindResource("Check"), Margin = new Thickness(0, 0, 22, 0),
                                           ToolTip = Lang.T("when the new format can hold the picture and sound as they are (mkv to mp4, video to m4a…), they are just moved over: instant, no quality lost") };
                    OnFlip(b, v => change(() => o.Copy = v));
                    row.Children.Add(b);
                }
                if (names.Contains("card"))
                {
                    string who = card == "nvenc" ? "NVIDIA" : card == "amf" ? "AMD" : "Intel";
                    // a video copied as it is is not made again: the card has nothing to do for it (off and greyed)
                    bool needed = CardNeeded(mine);
                    var b = new CheckBox { Content = Lang.F("{0} card", who), IsChecked = needed && o.Card, IsEnabled = needed, Style = (Style)FindResource("Check"),
                                           ToolTip = needed ? Lang.F("the {0} graphics card makes the H.264 / H.265 video: several times faster, about the same size (if it fails, the processor makes it)", who)
                                                            : Lang.T("copied as it is: nothing is made again, so the card is not needed") };
                    ToolTipService.SetShowOnDisabled(b, true);
                    OnFlip(b, v => change(() => o.Card = v));
                    row.Children.Add(b);
                    if (!needed)
                        row.Children.Add(new TextBlock { Text = Lang.T("copied as it is: the card is not needed"), Foreground = Ink.Faint, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                }
                root.Children.Add(row);
            }
            if (!names.Contains("limit")) return;

            // the rare case, off unless ticked, and only for the files this picker was opened for
            var able = mine.Where(r => CanLimit(r.Target)).ToList();
            bool on = able.Count > 0 && able.All(r => r.LimitMB > 0);
            double usual = o.MaxMB > 0 ? o.MaxMB : k == Kind.Picture ? 0.5 : k == Kind.Audio ? 5 : 10;
            var tick = new CheckBox { Content = Lang.N(able.Count, "limit the size of this file", "limit the size of these {0} files"), IsChecked = on, Style = (Style)FindResource("Check"),
                                      Margin = new Thickness(0, 11, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                                      ToolTip = Lang.T("the result will not be bigger than the size you choose: it keeps as much quality as that size allows, and it is measured. for these files only") };
            OnFlip(tick, v => { SetLimit(able, v ? usual : 0); FillPicker(); });
            root.Children.Add(tick);
            if (names.Contains("max size"))
            {
                var limits = able.Where(r => r.LimitMB > 0).Select(r => r.LimitMB).Distinct().ToList();
                double current = limits.Count == 1 ? limits[0] : -1;
                // sizes people really need: profile pictures and emoji are counted in KB, uploads in MB
                bool smallOnes = k == Kind.Animation || mine.Any(r => r.Target != null && r.Target.Group == "moving picture");
                double[] presets = k == Kind.Picture ? new[] { 0.1, 0.25, 0.5, 1, 2, 5, 8 } : k == Kind.Audio ? new[] { 1.0, 5, 10, 20, 50 }
                                 : smallOnes ? new[] { 0.25, 0.5, 1, 2, 5, 8, 10, 20, 25, 50 } : new[] { 8.0, 10, 20, 25, 50, 100, 500 };
                var row = new WrapPanel();
                foreach (double p in presets)
                {
                    double v = p;
                    row.Children.Add(MakeChip(Mb(v), Math.Abs(current - v) < 1e-9, Lang.F("not bigger than {0}", Mb(v)), gap, () => { SetLimit(able, v); FillPicker(); }));
                }
                bool custom = current > 0 && !presets.Any(p => Math.Abs(p - current) < 1e-9);
                // any other size: a number, and a unit that switches between MB and KB when clicked
                string unit = o.Unit == "KB" ? "KB" : "MB";
                // after a typed number that is not a size, the box shows the limit that stays
                bool again = boxAgain && current > 0;
                boxAgain = false;
                var box = new TextBox { Style = (Style)FindResource("Field"), Width = 78, Name = "OtherSize", Tag = Lang.T("other"), Text = custom || again ? Fmt.Num(current / (unit == "KB" ? 0.001 : 1), "0.###") : "",
                                        ToolTip = Lang.F("another size: type the number, then enter (click the unit to switch between {0} and {1})", Lang.Unit("MB"), Lang.Unit("KB")), Margin = new Thickness(6, 0, 5, 5) };
                box.KeyDown += (s, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    ApplyCustom(k, able, box.Text, unit);
                    FillPicker();
                    e.Handled = true;
                };
                row.Children.Add(box);
                var unitBtn = new Button { Style = (Style)FindResource("Link"), Foreground = custom ? Ink.Accent : Ink.Text, Margin = new Thickness(0, 0, 0, 5), VerticalAlignment = VerticalAlignment.Center,
                                           Content = new TextBlock { Text = Lang.Unit(unit), TextDecorations = TextDecorations.Underline, FontWeight = FontWeights.Bold },
                                           ToolTip = Lang.F("click to switch between {0} and {1}", Lang.Unit("MB"), Lang.Unit("KB")) };
                unitBtn.Click += (s, e) => { ApplyCustom(k, able, box.Text, unit == "KB" ? "MB" : "KB"); FillPicker(); };
                row.Children.Add(unitBtn);
                OptionRow(root, Lang.T("under"), row);
            }
            if (names.Contains("to fit"))
            {
                string[] ways = { "auto", "quality", "picture" };
                // plain words (round 3): what gives way to make it fit
                OptionRow(root, Lang.T("to fit it"), MakePills(new[] { Lang.T("best mix"), Lang.T("lower the quality"), Lang.T("a smaller picture") },
                    new[] { Lang.T("the best mix: quality first, then a smaller picture or fewer pictures a second, only as far as needed"),
                            Lang.T("the picture keeps its size: only the quality (or the pace of a gif) comes down"),
                            Lang.T("a smaller but clean picture, rather than a big blurry one") },
                    Math.Max(0, Array.IndexOf(ways, o.Way ?? "auto")), i => change(() => o.Way = ways[i])));
            }
        }

        // these files become that (those it makes no sense for are left as they are)
        internal void SetTargets(IEnumerable<FileRow> rows, Target t)
        {
            if (running || t == null) return;
            keepTag = false;
            bool any = false;
            foreach (FileRow r in rows.ToList())
            {
                if (r.Busy || r.Broken || !Formats.For(r.Kind).Contains(t)) continue;
                r.Target = t;
                if (!CanLimit(t)) r.LimitMB = 0;        // a size limit means nothing for an icon or a flac
                r.Job = null;                           // a finished line is ready again, for the new format
                Recheck(r);
                r.Refresh(true);
                set.Last[r.Kind.ToString()] = t.Id;     // new files of that kind start with the format picked last
                any = true;
            }
            if (!any) return;
            Picks++;
            set.Save();
            RebuildKinds();
            Buttons();
        }

        internal int Picks;                     // how many times a format was set (a real click must set it once)

        internal void SetKindTarget(Kind k, Target t) { SetTargets(Rows.Where(r => r.Kind == k), t); }
        internal void SetRowTarget(FileRow row, Target t) { if (row != null) SetTargets(new[] { row }, t); }

        static FileRow RowOf(object sender) { return (sender as FrameworkElement)?.DataContext as FileRow; }

        void OnLog(object sender, RoutedEventArgs e)
        {
            LogPop.PlacementTarget = sender as UIElement;
            LogPop.IsOpen = true;
            try { if (LogLines.Count > 0) LogList.ScrollIntoView(LogLines[LogLines.Count - 1]); } catch { }
        }

        // ------------------------------------------------------------------------------------------------ list buttons

        void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("files to convert"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddPaths(d.FileNames);
        }

        void OnAddFolder(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = Lang.T("folders: every file Morpher can convert inside them") };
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
                    if (paths.Count > 0) { AddPaths(paths, null, true); return; }
                }
                Say(0, Lang.T("nothing to paste: copy files in Explorer first, or copy a path"));
            }
            catch (Exception ex) { Say(2, Lang.F("could not read the clipboard: {0}. copy again, then paste", Converter.Plain(ex))); }
        }

        void OnClear(object sender, RoutedEventArgs e) { Clear(); }

        internal void Clear()
        {
            if (running) return;
            keepTag = false;
            var done = Rows.Where(r => r.IsDone).ToList();
            if (done.Count > 0) foreach (FileRow r in done) Rows.Remove(r);
            else Rows.Clear();
            RebuildKinds();
            Buttons();
        }

        void OnRemove(object sender, RoutedEventArgs e)
        {
            FileRow row = RowOf(sender);
            if (row == null || running) return;
            keepTag = false;
            Rows.Remove(row);
            RebuildKinds();
            Buttons();
        }

        void OnShowRow(object sender, RoutedEventArgs e) { ShowInFolder(RowOf(sender)); }

        // the file in Explorer: the result once it is done, else the original
        internal void ShowInFolder(FileRow row)
        {
            if (row == null) return;
            string path = row.IsDone && File.Exists(row.Job.OutPath) ? row.Job.OutPath : row.Path;
            try { if (File.Exists(ExactPath.Io(path))) Process.Start("explorer.exe", "/select,\"" + path + "\""); else Say(2, Lang.F("it is not there any more: {0}", path)); }
            catch (Exception ex) { Say(2, Lang.F("could not open Explorer: {0}. try again", Converter.Plain(ex))); }
        }

        void OnAddKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            string p = AddBox.Text.Trim().Trim('"');
            if (p.Length == 0) return;
            AddPaths(new[] { p }, null, true);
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

        // ------------------------------------------------------------------------------------------------ options

        void ShowSettings()
        {
            loading = true;
            (set.OneFolder ? OutOne : OutNext).IsChecked = true;
            DestBox.Text = set.Folder ?? "";
            OpenBox.IsChecked = set.OpenWhenDone;
            loading = false;
            FolderState();
        }

        void FindCard()
        {
            Task.Run(() => { try { string c = Converter.DetectHw(); return new[] { c, Converter.CardWorks(c, true) ? "1" : "" }; } catch { return new[] { "", "" }; } })
                .ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => { card = t.Result[0] ?? ""; cardHevc = t.Result[1] == "1"; })));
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

        // the options a file of this kind is converted with (a size limit is not one of them: that is per file)
        internal Options OptionsFor(Kind k)
        {
            KindOpt o = set.For(k);
            return new Options { Quality = o.Quality, MaxSide = o.MaxSide, Copy = o.Copy, Hw = o.Card ? card : "", Way = o.Way ?? "auto" };
        }

        // can the size of this result be chosen? (not an icon, not subtitles, not sound formats that keep every bit)
        internal static bool CanLimit(Target t)
        {
            if (t == null || t.Id == "ico" || t.Id == "pdf-all" || t.Group == "text") return false;
            return t.Group != "sound" || Recipe.LossySound(t.Id);
        }

        internal Options OptionsFor(FileRow r)
        {
            Options x = OptionsFor(r.Kind);
            if (r.Target != null && r.Target.Id == "mp4-h265" && !cardHevc) x.Hw = "";       // a card without H.265: the processor makes it
            if (r.LimitMB > 0 && CanLimit(r.Target)) x.MaxBytes = (long)Math.Round(r.LimitMB * 1000000);        // 1 MB = 1,000,000 bytes: under any reading of "MB"
            return x;
        }

        internal void SetOpt(Kind k, Action<KindOpt> change)
        {
            change(set.For(k));
            set.Save();
            RecheckKind(k);
            RebuildKinds();
        }

        // A size limit for THESE files only (0 = none). It is a rare need, so it is never a default: a new file
        // starts without one. The size is only remembered to be offered first the next time the box is ticked.
        internal void SetLimit(IEnumerable<FileRow> rows, double mb)
        {
            if (running) return;
            keepTag = false;
            foreach (FileRow r in rows.ToList())
            {
                if (r.Busy || r.Broken) continue;
                double now = mb > 0 && CanLimit(r.Target) ? mb : 0;
                if (now == r.LimitMB) continue;
                r.LimitMB = now;
                r.Job = null;                               // a finished line is ready again, for the new size
                if (now > 0) set.For(r.Kind).MaxMB = now;
                Recheck(r);                                 // what the limit will make of it is said at once
                r.Refresh(true);
            }
            set.Save();
            RebuildKinds();
            Buttons();
        }

        // a hand-typed size limit for these files: the number is read in the given unit ("1,5" and "1.5" both work);
        // the unit is remembered even when the number is empty or not a number
        // a number that is not a sensible size (0, letters, a negative, a million MB) is refused out loud: the limit
        // stays, the status line says so, and the box shows the limit that stays
        internal void ApplyCustom(Kind k, IEnumerable<FileRow> rows, string text, string unit)
        {
            KindOpt o = set.For(k);
            o.Unit = unit == "KB" ? "KB" : "MB";
            var list = rows.ToList();
            double v;
            string typed = (text ?? "").Trim();
            // a unit typed after the number is understood in either language ("8 mo", "500 KB", "2mb") and becomes the unit
            string number = typed;
            var tail = System.Text.RegularExpressions.Regex.Match(typed, @"^(.*?\d)\s*([A-Za-z]{1,2})$");
            if (tail.Success)
            {
                string u = Lang.ReadUnit(tail.Groups[2].Value);
                if (u == "KB" || u == "MB") { number = tail.Groups[1].Value; o.Unit = u; }
            }
            if (Fmt.ReadSize(number, out v, Numbers) && v * (o.Unit == "KB" ? 0.001 : 1) >= 0.001 && v * (o.Unit == "KB" ? 0.001 : 1) < 1000000)
            {
                double mb = v * (o.Unit == "KB" ? 0.001 : 1);
                SetLimit(list, mb);
                // what was understood is said at once (and stays on the format button): "1,500" is not the same everywhere
                Say(0, number.Contains(',') || number.Contains('.') ? Lang.F("limit: {0} (read from {1} {2})", Mb(mb), number, Lang.Unit(o.Unit)) : Lang.F("limit: {0}", Mb(mb)));
            }
            else
            {
                set.Save();
                if (typed.Length == 0) return;              // only the unit was switched
                var now = list.Where(r => r.LimitMB > 0).Select(r => r.LimitMB).Distinct().ToList();
                Say(2, now.Count == 1 ? Lang.F("{0} is not a size: the limit stays at {1}. type a number like 8 or 0.5", typed, Mb(now[0]))
                     : now.Count == 0 ? Lang.F("{0} is not a size: no limit was set. type a number like 8 or 0.5", typed)
                     : Lang.F("{0} is not a size: the limits stay as they were. type a number like 8 or 0.5", typed));
                boxAgain = true;
            }
        }

        internal CultureInfo Numbers;   // how typed numbers are read (null = the way this PC writes them; a test sets one)
        bool boxAgain;                  // the next picker shows the limit that stays in the typed-size box

        // the graphics card only matters for a file that is really made again (not one copied as it is)
        internal bool CardNeeded(List<FileRow> rows)
        {
            return rows.Any(r => r.Info != null && r.Target != null && H26(r.Target)
                                 && (r.LimitMB > 0 || Recipe.Build(r.Info, r.Target, OptionsFor(r)).Class == "video"));
        }

        // how much smaller or bigger: "-94%", "-0.1%", "+12%"; never "-100%" for a result that is not empty ("-99.5%")
        internal static string Pct(long now, long was)
        {
            if (was <= 0) return "";
            double c = (now - was) * 100.0 / was, a = Math.Abs(c);
            string n = c < 0 && a > 99 ? Fmt.Show(now > 0 ? Math.Min(99.9, Math.Floor(a * 10) / 10) : 100, "0.0") : Fmt.Show(a, a < 10 ? "0.0" : "0");
            return Lang.Pct((c <= 0 ? "-" : "+") + n);
        }

        internal static string Mb(double mb) { return mb >= 1 ? Fmt.Show(mb, "0.##") + " " + Lang.Unit("MB") : Fmt.Show(mb * 1000, "0") + " " + Lang.Unit("KB"); }

        static bool H26(Target t) { return t.Id == "mp4" || t.Id == "mp4-h265" || t.Id == "mkv" || t.Id == "mov" || t.Id == "flv" || t.Id == "ts" || t.Id == "3gp"; }

        // Which options concern these files, given what they are set to become: a picture going to png has no
        // "quality", sound has no "size", only video that the card can make shows the card...
        internal List<string> OptionNames(Kind k, List<FileRow> mine)
        {
            var names = new List<string>();
            var targets = mine.Select(r => r.Target).Where(t => t != null).Distinct().ToList();
            bool vid = targets.Any(t => t.Group == "video"), mov = targets.Any(t => t.Group == "moving picture"), anySound = targets.Any(t => t.Group == "sound"),
                 lossy = targets.Any(t => t.Group == "sound" && Recipe.LossySound(t.Id)), pic = targets.Any(t => t.Group == "picture" && t.Id != "ico");
            if (vid || mov || lossy || targets.Any(t => t.Id == "jpg" || t.Id == "webp" || t.Id == "avif" || t.Id == "pdf" || t.Id == "pdf-all")) names.Add("quality");
            if (vid || mov || pic) names.Add("size");
            if ((k == Kind.Video && (vid || anySound)) || (k == Kind.Audio && anySound)) names.Add("no re-encode");
            if (k == Kind.Video && card.Length > 0 && targets.Any(H26)) names.Add("card");
            if (targets.Any(CanLimit))
            {
                names.Add("limit");                         // the tick box; what follows only once it is ticked
                if (mine.Any(r => r.LimitMB > 0 && CanLimit(r.Target)))
                {
                    names.Add("max size");
                    if (vid || mov || pic) names.Add("to fit");
                }
            }
            return names;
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

        // ------------------------------------------------------------------------------------------------ running

        // Only what concerns the files in the list is on screen: no size for sound, no graphics card for pictures,
        // no options at all for an empty list, no status before something ran.
        void Relevant()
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
            StatusPanel.Visibility = running || Rows.Any(r => r.Job != null) ? Visibility.Visible : Visibility.Collapsed;
        }

        void Buttons()
        {
            Relevant();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SnapList));
            int ready = Rows.Count(r => r.Ready);
            int blocked = Rows.Count(r => r.Info != null && !r.Ready && !r.IsDone && !r.Busy);      // lines that cannot be done (the reason is on them)
            StartBtn.IsEnabled = !running && (ready > 0 || reading > 0);
            StartBtn.Content = running ? Lang.T("[ CONVERTING ]") : reading > 0 && ready == 0 ? Lang.T("[ READING… ]")
                             : ready > 0 ? (blocked > 0 ? Lang.F("[ CONVERT {0} of {1} ]", ready, ready + blocked) : Lang.F("[ CONVERT {0} ]", ready)) : Lang.T("[ CONVERT ]");
            PauseBtn.IsEnabled = running;
            StopBtn.IsEnabled = running;
            PauseBtn.Content = running && conv != null && conv.Paused ? Lang.T("[ RESUME ]") : Lang.T("[ PAUSE ]");
            FolderBtn.IsEnabled = lastFolder.Length > 0;
            EmptyHint.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ListLegend.Text = Rows.Count == 0 ? Lang.T("files") : Lang.F("files ({0})", Rows.Count);
            if (!running && !keepTag)
            {
                StateTag.Text = reading > 0 ? Lang.T("[ reading ]") : Lang.T("[ idle ]");
                StateTag.Foreground = Ink.Dim;
            }
        }

        void OnResultsChange(object sender, RoutedEventArgs e) { resultsOpen = true; Buttons(); }

        void OnStart(object sender, RoutedEventArgs e) { StartRun(); }
        void OnPause(object sender, RoutedEventArgs e) { TogglePause(); }
        void OnStop(object sender, RoutedEventArgs e) { StopRun(); }

        internal void TogglePause()
        {
            if (!running || conv == null) return;
            if (conv.Paused) { conv.Resume(); Say(0, Lang.T("carrying on")); }
            else { conv.Pause(); Say(0, Lang.T("paused")); }
            Buttons();
        }

        internal void StopRun()
        {
            if (running && conv != null) { conv.Cancel(); Say(2, Lang.T("stopping: unfinished results are removed, originals are untouched")); }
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

        // false = nothing was started (the log says why)
        internal bool StartRun()
        {
            if (running) return false;
            if (reading > 0) { Say(2, Lang.N(reading, "still reading {0} file: one moment, then press convert again", "still reading {0} files: one moment, then press convert again")); return false; }
            var todo = Rows.Where(r => r.Ready).ToList();
            if (todo.Count == 0)
            {
                Say(0, Rows.Count == 0 ? Lang.T("nothing to convert: add files first")
                     : Rows.Any(r => r.Problem.Length > 0 && r.Job == null) ? Lang.T("nothing to convert: the lines that are left cannot become what was picked (the reason is on each line)")
                     : Lang.T("nothing left to convert: every line is done. pick another format to convert a file again"));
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
                try
                {
                    folder = ExactPath.Full(folder);
                    if (ExactPath.Odd(folder)) { Say(3, Lang.T("the results folder's name ends with a dot or a space, which Windows handles badly: pick another folder")); return false; }
                    if (File.Exists(folder)) { Say(3, Lang.T("the results folder is a file, not a folder: pick another folder")); return false; }
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex) { Say(3, Lang.F("cannot use that results folder: {0}. pick another folder", Converter.Plain(ex))); return false; }
                Remember(folder);
            }
            foreach (FileRow r in todo)
            {
                r.Job = new Job { Src = r.Info, Target = r.Target, OutDir = folder, Opt = OptionsFor(r) };
                r.Refresh(true);
            }
            conv = new Converter(todo.Select(r => r.Job), new Options());
            conv.Finished += () => Dispatcher.BeginInvoke(new Action(FinishRun));
            lastFolder = folder.Length > 0 ? folder : (Path.GetDirectoryName(todo[0].Path) ?? "");
            running = true;
            resultsOpen = false;
            escAt = DateTime.MinValue;
            N("Idle");
            finishIn = -1;
            Native.KeepAwake(true);
            StateTag.Text = Lang.T("[ converting ]");
            StateTag.Foreground = Ink.Accent;
            // short: the bottom line is never cut at the usual size (where the results go is on the results line)
            Say(0, todo.Any(r => r.Kind == Kind.Video && r.Job.Opt.Hw.Length > 0) ? Lang.N(todo.Count, "converting {0} file, video by the card", "converting {0} files, video by the card")
                                                                              : Lang.N(todo.Count, "converting {0} file", "converting {0} files"));
            conv.Start();
            timer.Start();
            Buttons();
            return true;
        }

        void Tick(object sender, EventArgs e)
        {
            if (conv == null) return;
            KeyValuePair<int, string> ev;
            while (conv.Events.TryDequeue(out ev)) Say(ev.Key, ev.Value);
            foreach (FileRow r in Rows) if (r.Job != null) r.Refresh();
            ShowEstimate(conv.Snapshot(), conv.Paused, running);
        }

        void ShowEstimate(Estimate e, bool paused, bool live)
        {
            Bar.Value = e.Percent;
            PctText.Text = Lang.Pct(Fmt.Show(e.Percent, "0.0"));
            if (live)
            {
                // the predicted end is smoothed, not the speed: it does not jump when one file ends and the next starts
                finishIn = finishIn < 0 ? e.SecondsLeft : finishIn + 0.2 * (e.SecondsLeft - finishIn);
                if (paused) TimeLine.Text = Lang.T("paused") + "  ·  " + Lang.F("{0} of work left", Fmt.Time(finishIn));
                else TimeLine.Text = Lang.F("time left {0}", Fmt.Time(finishIn)) + "  ·  " + Lang.F("done around {0}", DateTime.Now.AddSeconds(finishIn).ToString("HH:mm:ss")) + "  ·  " + Lang.F("running for {0}", Fmt.Time(e.Elapsed));
                StateTag.Text = paused ? Lang.T("[ paused ]") : conv != null && conv.Stopping ? Lang.T("[ stopping ]") : Lang.T("[ converting ]");
                StateTag.Foreground = paused ? Ink.Amber : Ink.Accent;
                Title = Lang.Pct(Math.Floor(Math.Max(0, Math.Min(100, e.Percent))).ToString("0", CultureInfo.InvariantCulture)) + " · morpher";       // seen on the taskbar, like Hauler
            }
            string sizes = "";
            if (e.BytesIn > 0 && e.BytesOut > 0)
            {
                double change = (e.BytesOut - e.BytesIn) * 100.0 / e.BytesIn;
                sizes = "  ·  " + Lang.F("results {0} from {1} ({2})", Fmt.Size(e.BytesOut), Fmt.Size(e.BytesIn), Pct(e.BytesOut, e.BytesIn));
            }
            Stat1.Text = Lang.F("{0} of {1} done", e.Done, e.Total) + (e.RunningNow > 0 ? "  ·  " + Lang.F("{0} at work now", e.RunningNow) : "") + (e.Failed > 0 ? "  ·  " + Lang.F("{0} failed", e.Failed) : "") + sizes;
            Stat1.Foreground = e.Failed > 0 ? Ink.Amber : Ink.Text;
            // one short entry per kind of work: each goes at its own pace (the kind's name is English in the engine: shown here)
            // short, so it fits one line: the pace only while something of that kind is left (all of it in the tooltip)
            Stat2.Text = string.Join("  ·  ", e.Rows.Select(r => r.Left <= 0 ? Lang.F("{0}: done", Lang.T(r.Name))
                : r.Pace.Length > 0 ? Lang.F("{0}: {1} left, {2} at {3}", Lang.T(r.Name), r.Left, Fmt.Time(r.Seconds), r.Pace) : Lang.F("{0}: {1} left, {2}", Lang.T(r.Name), r.Left, Fmt.Time(r.Seconds))));
            // a cut line shows all of it on hover (one entry per line there)
            TimeLine.ToolTip = TimeLine.Text.Length > 0 ? TimeLine.Text : null;
            Stat1.ToolTip = Stat1.Text.Length > 0 ? Stat1.Text : null;
            Stat2.ToolTip = e.Rows.Count > 0 ? string.Join("\n", e.Rows.Select(r =>
            {
                string what = r.Left > 0 ? r.LeftText + ", " + Fmt.Time(r.Seconds) : r.LeftText;
                return r.Pace.Length > 0 ? Lang.F("{0}: {1} at {2}", Lang.T(r.Name), what, r.Pace) : Lang.T(r.Name) + ": " + what;
            })) : null;
            try
            {
                Taskbar.ProgressState = !live ? TaskbarItemProgressState.None : paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
                Taskbar.ProgressValue = Math.Max(0, Math.Min(1, e.Percent / 100.0));
            }
            catch { }
        }

        void FinishRun()
        {
            if (!running) return;
            timer.Stop();
            running = false;
            Title = "morpher";
            N("Idle");
            Native.KeepAwake(false);
            KeyValuePair<int, string> ev;
            while (conv.Events.TryDequeue(out ev)) Say(ev.Key, ev.Value);
            foreach (FileRow r in Rows) if (r.Job != null) r.Refresh(true);
            Estimate e = conv.Snapshot();
            ShowEstimate(e, false, false);
            int stopped = conv.Jobs.Count(j => j.State == JobState.Stopped);
            string took = Fmt.Time(e.Elapsed);
            if (stopped > 0)
            {
                TimeLine.Text = Lang.F("stopped after {0}: {1} done, {2} not done", took, e.Done, stopped);
                Say(2, e.Failed > 0 ? Lang.F("stopped: {0} done, {1} not done, {2} failed", e.Done, stopped, e.Failed) : Lang.F("stopped: {0} done, {1} not done", e.Done, stopped));
            }
            else
            {
                TimeLine.Text = e.Failed == 0 ? Lang.F("all done in {0}", took) : Lang.F("{0} done, {1} failed, in {2}", e.Done, e.Failed, took);
                Say(e.Failed == 0 ? 1 : 2, (e.Failed > 0 ? Lang.F("{0} done, {1} failed (the reason is on each line) in {2}", e.Done, e.Failed, took) : Lang.F("{0} done in {1}", e.Done, took))
                    + (e.BytesOut > 0 ? "  ·  " + Lang.F("{0} of results", Fmt.Size(e.BytesOut)) : ""));
            }
            StateTag.Text = stopped > 0 ? Lang.T("[ stopped ]") : e.Failed > 0 ? Lang.T("[ done, with problems ]") : Lang.T("[ done ]");
            StateTag.Foreground = stopped > 0 || e.Failed > 0 ? Ink.Amber : Ink.Go;
            keepTag = true;
            Buttons();
            if (testing) return;
            try { if (!IsActive) Native.FlashUntilFront(new WindowInteropHelper(this).Handle); } catch { }      // blinks until the window is looked at
            if (set.OpenWhenDone && stopped == 0 && e.Done > 0) OpenResults();
        }

        void OnOpenResults(object sender, RoutedEventArgs e) { OpenResults(); }

        void OpenResults()
        {
            try
            {
                // with one result, show that file; with several, the folder
                var done = Rows.Where(r => r.IsDone && File.Exists(r.Job.OutPath)).Select(r => r.Job.OutPath).Distinct().ToList();
                if (done.Count == 1) Process.Start("explorer.exe", "/select,\"" + done[0] + "\"");
                else if (Directory.Exists(lastFolder)) Process.Start("explorer.exe", "\"" + lastFolder + "\"");
            }
            catch (Exception ex) { Say(2, Lang.F("could not open Explorer: {0}. try again", Converter.Plain(ex))); }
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
            else if (e.Key == Key.A && ctrl && !typing) { SelectWhere(r => true); e.Handled = true; }
            else if (e.Key == Key.Delete && !typing && !running) { RemoveSelected(); e.Handled = true; }
            else if (e.Key == Key.Space && !typing && running) { TogglePause(); e.Handled = true; }
            else if (e.Key == Key.V && ctrl && !typing) { Paste(); e.Handled = true; }
            else if (e.Key == Key.C && ctrl && !typing && Rows.Any(r => r.Selected)) { CopySelected(); e.Handled = true; }
            else if (e.Key == Key.Enter && ctrl && !typing && Rows.Any(r => r.Selected)) { ShowInFolder(Rows.First(r => r.Selected)); e.Handled = true; }
            else if ((e.Key == Key.F2 || (e.Key == Key.Enter && !(Keyboard.FocusedElement is ButtonBase))) && !typing && !TargetPop.IsOpen && PickForSelected()) e.Handled = true;
            else if (e.Key == Key.O && ctrl && !running) { if (shift) OnAddFolder(this, null); else OnAddFiles(this, null); e.Handled = true; }
        }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            RememberPlace();
            set.Save();
            if (!running || testing) return;
            if ((DateTime.Now - closeAsked).TotalSeconds > 6)
            {
                // first try: say what closing would do
                e.Cancel = true;
                closeAsked = DateTime.Now;
                Say(2, Lang.T("still converting. close again within a few seconds to stop and quit (finished results stay, originals are untouched)"));
                return;
            }
            conv.Cancel();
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

        FileRow Demo(string name, Kind kind, string target, Action<MediaInfo> fill, JobState? state = null, float progress = 0, Action<Job> more = null)
        {
            var info = new MediaInfo { Path = @"D:\stuff\" + name, Kind = kind };
            fill(info);
            var row = new FileRow(info.Path) { Info = info, Kind = kind, Target = target == null ? null : Formats.Find(target), SegOn = (Brush)FindResource("SegOn") };
            if (state != null)
            {
                row.Job = new Job { Src = info, Target = row.Target, State = state.Value, Progress = progress };
                more?.Invoke(row.Job);
            }
            Rows.Add(row);
            return row;
        }

        // made-up files: a picture of the window must not show anything from this PC
        void LoadDemo(string state)
        {
            bool run = state == "running", done = state == "done";
            JobState? wait = run ? JobState.Waiting : done ? JobState.Done : (JobState?)null;
            JobState? first = run || done ? JobState.Done : (JobState?)null;
            Demo("holiday 2026.mkv", Kind.Video, "mp4", m => { m.Width = 3840; m.Height = 2160; m.Duration = 754; m.VideoCodec = "h264"; m.AudioCodec = "aac"; m.AudioStreams = 2; m.SubCodecs.Add("subrip"); m.Size = 4831838208; },
                first, 1, j => { j.OutPath = @"D:\stuff\holiday 2026.mp4"; j.OutBytes = 4825329664; j.Seconds = 9.4; j.Class = "copy"; j.Note = Lang.T("copied as it is: only the kind of file changes"); });
            Demo("gameplay clip.mov", Kind.Video, "mp4", m => { m.Width = 2560; m.Height = 1440; m.Duration = 312; m.VideoCodec = "prores"; m.AudioCodec = "pcm_s16le"; m.AudioStreams = 1; m.Size = 9126805504; },
                run ? JobState.Running : wait, run ? 0.42f : 1, j => { j.Speed = 3.1; j.Class = "video"; j.OutPath = @"D:\stuff\gameplay clip.mp4"; j.OutBytes = done ? 248512512 : 104857600; j.Seconds = 101; j.Note = Lang.T("made by the graphics card"); });
            Demo("voice memo.wav", Kind.Audio, "mp3", m => { m.Duration = 1260; m.AudioCodec = "pcm_s16le"; m.AudioStreams = 1; m.Size = 222298112; },
                first, 1, j => { j.OutPath = @"D:\stuff\voice memo.mp3"; j.OutBytes = 30198989; j.Seconds = 6.1; j.Class = "sound"; });
            Demo("album track.flac", Kind.Audio, "mp3", m => { m.Duration = 241; m.AudioCodec = "flac"; m.AudioStreams = 1; m.HasCover = true; m.Size = 31876710; },
                run ? JobState.Running : wait, run ? 0.71f : 1, j => { j.Speed = 48; j.Class = "sound"; j.OutPath = @"D:\stuff\album track.mp3"; j.OutBytes = 3565158; j.Seconds = 4.8; });
            Demo("screenshot 01.png", Kind.Picture, "jpg", m => { m.Width = 2560; m.Height = 1440; m.VideoCodec = "png"; m.HasAlpha = true; m.Size = 6501171; },
                first, 1, j => { j.OutPath = @"D:\stuff\screenshot 01.jpg"; j.Note = Lang.T("transparent parts become white"); j.OutBytes = 412876; j.Seconds = 0.4; });
            Demo("IMG_4410.heic", Kind.Picture, "jpg", m => { m.Width = 4032; m.Height = 3024; m.VideoCodec = "heic"; m.ViaWindows = true; m.Size = 2306867; },
                wait, 1, j => { j.OutPath = @"D:\stuff\IMG_4410.jpg"; j.OutBytes = 3145728; j.Seconds = 0.6; });
            Demo("reaction.gif", Kind.Animation, "webp-anim", m => { m.Width = 480; m.Height = 270; m.Duration = 6; m.VideoCodec = "gif"; m.Size = 8703180; },
                wait, 1, j => { j.OutPath = @"D:\stuff\reaction.webp"; j.OutBytes = 402653; j.Seconds = 0.9; });
            Demo("episode 04.srt", Kind.Subtitle, "vtt", m => { m.SubCodecs.Add("subrip"); m.Size = 48230; },
                wait, 1, j => { j.OutPath = @"D:\stuff\episode 04.vtt"; j.OutBytes = 47912; j.Seconds = 0.1; });
            Demo("report.docx", Kind.Unknown, null, m => { m.Size = 88213; m.Error = Lang.T("not a format Morpher can read"); });
            if (state == "limits")
            {
                // round 3: the amber warnings and the limit on the format button, so they can be looked at
                Rows[0].Target = Formats.Find("gif"); Rows[0].LimitMB = 0.5; Rows[0].Side = "  ·  720p";
                Rows[0].Advice = Lang.F("to fit {0} this becomes about {1}x{2}: very small", Mb(0.5), 179, 101);
                Rows[1].Target = Formats.Find("avi");
                Rows[1].Advice = Lang.F("1 of {0} sound tracks kept", 2) + "  ·  " + Lang.F("subtitles left out: {0} cannot hold them", "avi");
                Rows[2].LimitMB = 1;
                Rows[2].Job = new Job { Src = Rows[2].Info, Target = Rows[2].Target, State = JobState.Done, Progress = 1, OutPath = @"D:\stuff\voice memo.mp3", OutBytes = 980000, Seconds = 3.2,
                                        Note = Lang.F("made to fit under {0}", Mb(1)) + "  ·  6 kb/s", Warn = Lang.F("to fit {0} the sound became {1} kb/s: very low quality", Mb(1), 6) };
                Rows[3].Job = new Job { Src = Rows[3].Info, Target = Rows[3].Target, State = JobState.Done, Progress = 1, OutPath = @"D:\stuff\album track.mp3", OutBytes = 1210000, Seconds = 1.4,
                                        Warn = Lang.F("only {0} of {1} could be read: the file is damaged or cut", Fmt.Time(62), Fmt.Time(241)) };
                Rows[4].Measuring = true; Rows[4].LimitMB = 0.05; Rows[4].Advice = Lang.F("working out what fits {0}…", Mb(0.05));
            }
            else if (!run && !done) { Rows[4].Selected = true; Rows[5].Selected = true; }
            foreach (FileRow r in Rows) r.Refresh(true);
            card = "nvenc";
            set = new Settings { Frozen = true };           // the picture never shows (or changes) this PC's own settings
            set.For(Kind.Video).Card = true;
            if (state == "picker") foreach (FileRow r in Rows) r.Selected = r.Kind == Kind.Video || r.Kind == Kind.Picture;
            ShowSettings();
            RebuildKinds();
            Buttons();
            if (run)
            {
                var e = new Estimate { Percent = 47.3, SecondsLeft = 168, Elapsed = 131, Total = 8, Done = 3, RunningNow = 2, Left = 5, BytesIn = 5060638000, BytesOut = 4855941000 };
                e.Rows.Add(new ClassRow { Name = "video", Left = 2, LeftText = Lang.N(2, "{0} file", "{0} files"), Pace = Fmt.Show(3.1, "0.0") + "x", Seconds = 168 });
                e.Rows.Add(new ClassRow { Name = "sound", Left = 1, LeftText = Lang.N(1, "{0} file", "{0} files"), Pace = "48x", Seconds = 2 });
                e.Rows.Add(new ClassRow { Name = "pictures", Left = 2, LeftText = Lang.N(2, "{0} file", "{0} files"), Pace = Lang.F("{0} /s each", Fmt.Show(2.5, "0.0")), Seconds = 1 });
                e.Rows.Add(new ClassRow { Name = "copied", Left = 0, LeftText = Lang.T("done"), Pace = "490 " + Lang.Unit("MB/s") });
                running = true;
                N("Idle");
                finishIn = -1;
                ShowEstimate(e, false, true);
                Buttons();
                Say(0, Lang.N(8, "converting {0} file, video by the card", "converting {0} files, video by the card"));
            }
            else if (done)
            {
                var e = new Estimate { Percent = 100, Elapsed = 244, Total = 8, Done = 8, BytesIn = 14230000000, BytesOut = 5112000000 };
                e.Rows.Add(new ClassRow { Name = "video", LeftText = Lang.T("done"), Pace = Fmt.Show(3.2, "0.0") + "x" });
                e.Rows.Add(new ClassRow { Name = "sound", LeftText = Lang.T("done"), Pace = "51x" });
                e.Rows.Add(new ClassRow { Name = "pictures", LeftText = Lang.T("done"), Pace = Lang.F("{0} /s each", Fmt.Show(2.4, "0.0")) });
                e.Rows.Add(new ClassRow { Name = "copied", LeftText = Lang.T("done"), Pace = "490 " + Lang.Unit("MB/s") });
                ShowEstimate(e, false, false);
                TimeLine.Text = Lang.F("all done in {0}", Fmt.Time(244));
                StateTag.Text = Lang.T("[ done ]");
                StateTag.Foreground = Ink.Go;
                keepTag = true;
                Buttons();
                Say(0, Lang.N(8, "converting {0} file, video by the card", "converting {0} files, video by the card"));
                Say(1, Lang.F("{0} done in {1}", 8, Fmt.Time(244)) + "  ·  " + Lang.F("{0} of results", Fmt.Size(5112000000)));
            }
            else Say(0, Lang.N(9, "added {0} file", "added {0} files"));
        }

        // Morpher.exe --shot <png> empty | ready | running | done
        public void Shot(string png, string state)
        {
            OffScreen();
            if (state != "empty") LoadDemo(state);
            FrameworkElement what = Root;
            if (state == "picker")
            {
                // the format picker on its own: two videos set to gif, and two pictures, chosen together
                popRows = Rows.Where(r => r.Selected).ToList();
                SetTargets(popRows.Where(r => r.Kind == Kind.Video).ToList(), Formats.Find("gif"));
                SetLimit(popRows.Where(r => r.Kind == Kind.Video).ToList(), 8);
                FillPicker();
                var panel = (UIElement)PickHost.Content;
                PickHost.Content = null;
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = Lang.F("{0} files become:", 4), Foreground = Ink.Dim, Margin = new Thickness(0, 0, 0, 8) });
                stack.Children.Add(panel);
                var frame = new Border { Background = Ink.Make("#100D15"), BorderBrush = (Brush)FindResource("LineHi"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 8, 8), Width = 820, Child = stack };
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

        // for the window test in every language: the words of a text up to one of its places ("to fit {0} this becomes
        // about {1}x{2}..." cut at "{1}" with the goal put in), and after its last place (": very small")
        static string Head(string english, string cut, params object[] values)
        {
            string w = Lang.T(english);
            int i = w.IndexOf(cut, StringComparison.Ordinal);
            return string.Format(CultureInfo.InvariantCulture, i < 0 ? w : w.Substring(0, i), values);
        }

        static string Tail(string english, string after)
        {
            string w = Lang.T(english);
            int i = w.LastIndexOf(after, StringComparison.Ordinal);
            return i < 0 ? w : w.Substring(i + after.Length);
        }

        // every element of a type under 'root' (the picker is built in code: its parts are found by what they say)
        static List<T> Kids<T>(object root) where T : DependencyObject
        {
            var found = new List<T>();
            var todo = new Stack<object>();
            if (root != null) todo.Push(root);
            while (todo.Count > 0)
            {
                object o = todo.Pop();
                if (o is T t) found.Add(t);
                if (o is DependencyObject d) foreach (object c in LogicalTreeHelper.GetChildren(d)) todo.Push(c);
            }
            return found;
        }

        // The checks of the fixes after the real-use test (2026-12-12). The choices are made through UI Automation (what
        // the keyboard, a screen reader or a test tool use), never through the click handlers.
        async Task RealUseTest(Func<string, string> P, Func<string[], bool> make, Action<string, bool, string> check)
        {
            Rows.Clear();
            anchor = -1;
            RebuildKinds();
            Buttons();
            set.For(Kind.Video).Unit = "MB";
            Func<string, ToggleButton> part = text => Kids<ToggleButton>(PickHost.Content).FirstOrDefault(b => b.Content as string == text);
            Func<string, bool> said = text => Kids<TextBlock>(PickHost.Content).Any(b => b.Text == text);
            Action<ToggleButton> toggle = b => ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(b).GetPattern(PatternInterface.Toggle)).Toggle();
            Action<ToggleButton> choose = b => ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(b).GetPattern(PatternInterface.SelectionItem)).Select();

            // E. every choice applies when chosen by UI Automation
            AddPaths(new[] { P("clip.mp4") });
            await Until(() => reading == 0, 30);
            FileRow c = Rows[0];
            card = "nvenc";
            popRows = new List<FileRow> { c };
            FillPicker();
            KindOpt vo = set.For(Kind.Video);
            SetOpt(Kind.Video, o => { o.Quality = 1; o.MaxSide = 0; o.Copy = true; o.Card = false; o.Way = "auto"; });
            FillPicker();
            var got = new List<string>();
            toggle(part("webm")); if (c.Target.Id != "webm") got.Add("format chip");
            choose(part(Lang.T("best"))); if (vo.Quality != 2) got.Add("quality pill");
            choose(part("720")); if (vo.MaxSide != 720) got.Add("size pill");
            toggle(part("mkv"));
            // C. mp4 -> mkv is copied as it is: the card choice says it is not needed there
            string nvidia = Lang.F("{0} card", "NVIDIA"), notNeeded = Lang.T("copied as it is: the card is not needed"), limitOne = Lang.N(1, "limit the size of this file", "limit the size of these {0} files");
            bool cardIdle = c.Target.Id == "mkv" && part(nvidia) != null && said(notNeeded) && !part(nvidia).IsEnabled && part(nvidia).IsChecked == false;
            toggle(part(Lang.T("copied as it is when it fits"))); if (vo.Copy) got.Add("copied as it is");
            bool cardBusy = part(nvidia) != null && !said(notNeeded);          // made again now: the card matters
            toggle(part(nvidia)); if (!vo.Card) got.Add("card");
            toggle(part(limitOne)); if (c.LimitMB <= 0) got.Add("limit tick");
            toggle(part(Mb(8))); if (c.LimitMB != 8) got.Add("size chip");
            choose(part(Lang.T("a smaller picture"))); if (vo.Way != "picture") got.Add("to fit pill");
            toggle(part(limitOne)); if (c.LimitMB != 0) got.Add("limit untick");
            int before = Picks;
            typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(part("ogv"), null);      // what a real click does
            if (c.Target.Id != "ogv" || Picks != before + 1) got.Add("real click once (" + (Picks - before) + ")");
            choose(OutOne); if (!set.OneFolder || !DestBox.IsEnabled) got.Add("one folder");
            choose(OutNext); if (set.OneFolder || DestBox.IsEnabled) got.Add("next to the original");
            toggle(OpenBox); bool opened = set.OpenWhenDone;
            toggle(OpenBox); if (!opened || set.OpenWhenDone) got.Add("open when done");
            check("every choice applies when chosen by UI Automation (keyboard, screen reader), and a real click applies it once", got.Count == 0, string.Join(", ", got));
            check("the card choice says 'copied as it is: the card is not needed' when the film is only copied, not when it is made again", cardIdle && cardBusy, cardIdle + " / " + cardBusy);
            SetOpt(Kind.Video, o => { o.Quality = 1; o.MaxSide = 0; o.Copy = true; o.Card = false; o.Way = "auto"; });
            card = "";

            // A. a limit is seen on its line, and what it will make of the file is said before, in amber, with the numbers
            AddPaths(new[] { P("long.mp4") });
            await Until(() => reading == 0, 30);
            FileRow lg = Rows.First(r => r.Name == "long.mp4");
            SetRowTarget(lg, Formats.Find("gif"));
            SetLimit(new[] { lg }, 0.25);
            bool working = lg.Measuring && lg.Advice == Lang.F("working out what fits {0}…", Mb(0.25)) && lg.StateBrush == Ink.Dim;      // the engine works it out first
            await Until(() => !lg.Measuring, 120);
            check("while the forecast is worked out the line says so (dim)", working, lg.Advice);
            check("a limit is seen next to the format; one that will make the file very small says so before, in amber, with the numbers",
                lg.TargetLabel == "gif  ·  " + Lang.F("under {0}", Mb(0.25)) && lg.Advice.StartsWith(Head("to fit {0} this becomes about {1}x{2}: very small", "{1}", Mb(0.25)))
                && lg.Advice.EndsWith(Tail("to fit {0} this becomes about {1}x{2}: very small", "{2}")) && lg.StateText == lg.Advice
                && lg.StateBrush == Ink.Amber && lg.LineVisibility == Visibility.Visible, lg.TargetLabel + " | " + lg.Advice);
            // a typed size that is not a size: refused out loud, the limit stays, the box shows it again
            popRows = new List<FileRow> { lg };
            var refused = new List<string>();
            foreach (string typed in new[] { "0", "abc", "-3", "1000000" })
            {
                ApplyCustom(Kind.Video, popRows, typed, "MB");
                FillPicker();
                TextBox box = Kids<TextBox>(PickHost.Content).FirstOrDefault(b => b.Name == "OtherSize");
                if (LastLine.Text != Lang.F("{0} is not a size: the limit stays at {1}. type a number like 8 or 0.5", typed, Mb(0.25)) || lg.LimitMB != 0.25 || box == null || box.Text != "0.25")
                    refused.Add(typed + " -> " + LastLine.Text + " / " + lg.LimitMB + " / " + (box == null ? "no box" : box.Text));
            }
            check("a typed size that is not a size (0, letters, negative, a million): the status says so, the limit stays, the box shows it again", refused.Count == 0, string.Join(" | ", refused));

            // D. what does not come along is said before converting
            make(new[] { "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=1", "-f", "lavfi", "-i", "sine=duration=1", "-f", "lavfi", "-i", "sine=frequency=660:duration=1",
                         "-i", P("words.srt"), "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "srt", "-shortest", P("tracks.mkv") });
            AddPaths(new[] { P("tracks.mkv") });
            await Until(() => reading == 0, 30);
            FileRow tr = Rows.First(r => r.Name == "tracks.mkv");
            SetRowTarget(tr, Formats.Find("avi"));
            check("2 sound tracks and subtitles set to avi: the line says before what is left out", tr.Advice == Lang.F("1 of {0} sound tracks kept", 2) + "  ·  " + Lang.F("subtitles left out: {0} cannot hold it", "avi") && tr.Ready, tr.Advice);

            // F. small ones: an unknown --to, a results folder that is a file, a broken picture
            Rows.Clear();
            AddFromCommandLine(new[] { "--to", "xyz", P("tone.wav") });
            await Until(() => reading == 0, 30);
            bool unknown = LastLine.Text == Lang.F("'{0}' is not a format morpher knows: each file got its usual one. pick the format on its line", "xyz") && Rows.Count == 1 && Rows[0].Target != null && Rows[0].WantId == null;
            UseFolder(P("tone.wav"));
            bool asFile = !StartRun() && !running && LastLine.Text == Lang.T("the results folder is a file, not a folder: pick another folder");
            OutNext.IsChecked = true;
            byte[] head = File.ReadAllBytes(P(@"album\two.png")).Take(120).ToArray(), junk = new byte[30000];
            new Random(3).NextBytes(junk);
            File.WriteAllBytes(P("broken.png"), head.Concat(junk).ToArray());
            AddPaths(new[] { P("broken.png") });
            await Until(() => reading == 0, 30);
            FileRow bp = Rows.First(r => r.Name == "broken.png");
            check("--to with an unknown format is said; a results folder that is a file is said in plain words; a broken picture is marked when added",
                unknown && asFile && bp.Broken && !bp.Ready && bp.Details == Lang.T("cannot be converted") && bp.DetailBrush == Ink.Red
                && bp.StateText == Lang.T("damaged: the picture inside cannot be read") && bp.StateBrush == Ink.Red && bp.LineVisibility == Visibility.Visible,
                unknown + " / " + asFile + " (" + LastLine.Text + ") / " + bp.Details + " / " + bp.StateText);
            // names ending with a dot or a space, the way the right-click menu starts Morpher: taken exactly, converted
            Rows.Clear();
            File.Copy(P("tone.wav"), @"\\?\" + P("dot.wav."), true);
            File.Copy(P("tone.wav"), @"\\?\" + P("space.wav "), true);
            AddFromCommandLine(new[] { @"\\?\" + P("dot.wav."), P("space.wav ") });          // both spellings
            string addedSaid = LastLine.Text;
            AddPaths(new[] { "  " + P("words.srt") + "  " }, null, true);           // typed text is trimmed
            await Until(() => reading == 0, 30);
            bool taken = Rows.Count == 3 && Rows[0].Path == P("dot.wav.") && Rows[1].Path == P("space.wav ") && Rows.All(r => !r.Broken && r.Ready) && addedSaid == Lang.N(2, "added {0} file", "added {0} files");
            SetKindTarget(Kind.Audio, Formats.Find("mp3"));
            UseFolder(P("odd-out"));
            StartRun();
            await Until(() => !running, 60);
            check("names ending with a dot or a space (as the right-click menu gives them): added as they are, converted to normal names; typed text is trimmed",
                taken && Rows.All(r => r.IsDone) && File.Exists(P(@"odd-out\dot.mp3")) && File.Exists(P(@"odd-out\space.mp3")) && File.Exists(@"\\?\" + P("dot.wav.")),
                taken + " " + addedSaid + " | " + string.Join(" / ", Rows.Select(r => "[" + r.Name + "] " + r.Details + " " + r.StateText)));
            foreach (string n in new[] { "dot.wav.", "space.wav " }) try { File.Delete(@"\\?\" + P(n)); } catch { }       // the folder can be wiped again
            OutNext.IsChecked = true;
            Rows.Clear();
            RebuildKinds();
            Buttons();
        }

        // round 3 (2026-12-12): ten reviewers and a second tester. "you really need to check everything from all point of view"
        async Task Round3Test(Func<string, string> P, Func<string[], bool> make, Action<string, bool, string> check)
        {
            Rows.Clear();
            RebuildKinds();
            Buttons();
            // F6: the size choice is seen on the line, and is not carried into the next start
            AddPaths(new[] { P("clip.mp4") });
            await Until(() => reading == 0, 30);
            SetRowTarget(Rows[0], Formats.Find("mp4"));
            SetOpt(Kind.Video, o => o.MaxSide = 720);
            bool sideSeen = Rows[0].TargetLabel == "mp4  ·  720p" && OptionsFor(Rows[0]).MaxSide == 720;
            bool sideGone = Settings.Load().For(Kind.Video).MaxSide == 0;
            SetOpt(Kind.Video, o => o.MaxSide = 0);
            check("the size choice is on the line ('mp4  ·  720p') and is not kept for the next start", sideSeen && sideGone && Rows[0].TargetLabel == "mp4", sideSeen + " / " + sideGone + " / " + Rows[0].TargetLabel);

            // the typed limit is read the way the PC writes numbers, and what was understood is said
            var typedSeen = new List<string>();
            foreach (var c in new[] { new { culture = "de-DE", text = "1,500", mb = 1.5 }, new { culture = "en-US", text = "1,500", mb = 1500.0 }, new { culture = "de-DE", text = "1.500", mb = 1500.0 },
                                      new { culture = "en-US", text = "1.5", mb = 1.5 }, new { culture = "de-DE", text = "1.5", mb = 1.5 }, new { culture = "en-US", text = "1,5", mb = 1.5 } })
            {
                Numbers = CultureInfo.GetCultureInfo(c.culture);
                ApplyCustom(Kind.Video, Rows.ToList(), c.text, "MB");
                if (Math.Abs(Rows[0].LimitMB - c.mb) > 1e-9 || !LastLine.Text.StartsWith(Lang.F("limit: {0} (read from {1} {2})", Mb(c.mb), c.text, Lang.Unit("MB"))))
                    typedSeen.Add(c.culture + " " + c.text + " -> " + Rows[0].LimitMB + " / " + LastLine.Text);
            }
            Numbers = null;
            SetLimit(Rows, 0);
            check("a typed size is read the way the PC writes numbers ('1,500' = 1.5 in German, 1500 in English) and the status says what was understood", typedSeen.Count == 0, string.Join(" | ", typedSeen));

            // a slow first start of the converter (a virus scanner): not taken for a broken file, said and waited for
            Rows.Clear();
            Prober.FirstWaitMs = 1;
            AddPaths(new[] { P("tone.wav") });
            await Until(() => reading == 0, 240);
            Prober.FirstWaitMs = 30000;
            await Task.Delay(100);
            check("a slow first start of the converter: 'still starting', then the file is read (not 'broken')", Rows.Count == 1 && !Rows[0].Broken && Rows[0].Kind == Kind.Audio
                && LogLines.Any(l => l.Text.Contains(Lang.T("the converter is still starting (the first time can be slow): waiting…"))), Rows.Count > 0 ? Rows[0].Details : "no row");

            // F9: an "online only" file is never read unasked (reading would download it)
            File.Copy(P("tone.wav"), P("cloud.wav"), true);
            File.SetAttributes(P("cloud.wav"), FileAttributes.Offline);
            AddPaths(new[] { P("cloud.wav") });
            await Until(() => reading == 0, 30);
            FileRow cloud = Rows.First(r => r.Name == "cloud.wav");
            File.SetAttributes(P("cloud.wav"), FileAttributes.Normal);
            check("an 'online only' file is not read (it would be downloaded): the line says so", cloud.Broken && cloud.StateText == OnlineWords && !cloud.Ready, cloud.StateText);

            // F7: right-click a line: show in folder, copy path, remove, then Morpher's own line
            ContextMenu menu = LineMenu(Rows[0]);
            string items = string.Join(" | ", menu.Items.OfType<MenuItem>().Select(m => m.Header + " " + m.InputGestureText));
            check("right-click on a line: show in folder (ctrl+enter), copy path (ctrl+c), remove (del), then what it becomes (F2)",
                items == Lang.T("show in folder") + " ctrl+enter | " + Lang.T("copy path") + " ctrl+c | " + Lang.T("remove from the list") + " del | " + Lang.T("what it becomes…") + " F2", items);

            // F1: the header buttons never move when the state tag changes
            UpdateLayout();
            double idleX = HeadBtns.TranslatePoint(new Point(0, 0), Root).X;
            string was = StateTag.Text;
            StateTag.Text = Lang.T("[ done, with problems ]");
            UpdateLayout();
            double doneX = HeadBtns.TranslatePoint(new Point(0, 0), Root).X;
            StateTag.Text = was;
            check("the header buttons stay where they are whatever the state tag says", Math.Abs(idleX - doneX) < 0.5, idleX + " / " + doneX);

            // F2: the list shows whole lines only, and keeps the scrollbar's room
            Rows.Clear();
            for (int i = 0; i < 40; i++) Rows.Add(new FileRow(P("line " + i + ".srt")) { Info = new MediaInfo { Path = P("line " + i + ".srt"), Kind = Kind.Subtitle, Size = 100 }, Kind = Kind.Subtitle, Target = Formats.Find("vtt"), SegOn = (Brush)FindResource("SegOn") });
            Rows[3].Advice = "a word on line 4";
            Rows[5].Advice = string.Join("  ·  ", Enumerable.Repeat("a long note that does not fit on one line", 6));       // it wraps: the line grows
            foreach (FileRow r in Rows) r.Refresh(true);
            Buttons();
            for (int pass = 0; pass < 3; pass++) { UpdateLayout(); SnapList(); }
            var line0 = RowList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
            var line3 = RowList.ItemContainerGenerator.ContainerFromIndex(3) as FrameworkElement;
            var line5 = RowList.ItemContainerGenerator.ContainerFromIndex(5) as FrameworkElement;
            double lh = line0 == null ? 0 : line0.ActualHeight, whole = 0;
            for (int i = 0; i < Rows.Count; i++)
            {
                var c = RowList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (c == null || whole + c.ActualHeight > RowList.ActualHeight + 0.5) break;
                whole += c.ActualHeight;
            }
            var sv = Kids<ScrollViewer>(RowList).FirstOrDefault() ?? FindVisual<ScrollViewer>(RowList);
            check("the list shows only whole lines; a short note keeps the usual height, a long one wraps (the line grows, never cut); the scrollbar's room is kept",
                lh > 0 && line3 != null && Math.Abs(line3.ActualHeight - lh) < 0.5 && line5 != null && line5.ActualHeight > lh + 5 && Math.Abs(whole - RowList.ActualHeight) < 0.5
                && sv != null && sv.VerticalScrollBarVisibility == ScrollBarVisibility.Visible, "line " + lh + ", long line " + (line5 == null ? 0 : line5.ActualHeight) + ", list " + RowList.ActualHeight + ", whole lines " + whole);

            // the facts line leaves out whole facts (least important first), never half a word; the size stays
            var demo = new FileRow(P("holiday.mkv")) { Info = new MediaInfo { Path = P("holiday.mkv"), Kind = Kind.Video, Width = 3840, Height = 2160, Duration = 754, VideoCodec = "h264", AudioCodec = "aac", AudioStreams = 2, Size = 4831838208 }, Kind = Kind.Video };
            demo.Info.SubCodecs.Add("subrip");
            demo.Measure = t => t.Length * 8;
            demo.Room = 8 * 30;
            var all = demo.Details.Split(new[] { "  ·  " }, StringSplitOptions.None);
            var shownFacts = demo.ShownDetails.Split(new[] { "  ·  " }, StringSplitOptions.None);
            check("facts that do not fit are left out whole (least important first, the size stays); percent: never -100% for a result that is not empty",
                shownFacts.All(f => all.Contains(f)) && shownFacts.Length < all.Length && shownFacts.Last() == all.Last() && demo.ShownDetails.Length * 8 <= 240
                && Pct(980000, 222298112) == Lang.Pct("-" + Fmt.Show(99.5, "0.0")) && Pct(4825329664, 4831838208) == Lang.Pct("-" + Fmt.Show(0.1, "0.0")) && Pct(403000, 6500000) == Lang.Pct("-94") && Pct(130, 100) == Lang.Pct("+30"),
                demo.ShownDetails + " | " + Pct(980000, 222298112));
            Rows.Clear();
            Buttons();

            // F4: the first window fits the usable part of the screen (1080p at 125 % and 150 %), bottom bar included
            var fits = new List<string>();
            double l0 = Left, t0 = Top, w0 = Width, h0 = Height;
            foreach (Rect wa in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672) })
            {
                Width = 1060; Height = 760;
                Rect at = FitToWorkArea(wa);
                UpdateLayout();
                Point foot = StartBtn.TranslatePoint(new Point(0, StartBtn.ActualHeight), Root);
                bool inside = at.Left >= wa.Left - 0.5 && at.Top >= wa.Top - 0.5 && at.Right <= wa.Right + 0.5 && at.Bottom <= wa.Bottom + 0.5 && foot.Y <= Root.ActualHeight + 0.5 && Root.ActualHeight > 0;
                if (!inside) fits.Add(wa.Width + "x" + wa.Height + ": " + at + " foot " + foot.Y + " of " + Root.ActualHeight);
            }
            Width = w0; Height = h0; Left = l0; Top = t0;
            check("the window fits a 1536x816 and a 1280x672 usable area (centred when it had to shrink), the bottom bar inside; MinHeight <= 600, MinWidth <= 900",
                fits.Count == 0 && MinHeight <= 600 && MinWidth <= 900, string.Join(" | ", fits));
        }

        static T FindVisual<T>(DependencyObject root) where T : DependencyObject
        {
            var todo = new Stack<DependencyObject>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                DependencyObject d = todo.Pop();
                if (d is T t) return t;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) todo.Push(VisualTreeHelper.GetChild(d, i));
            }
            return null;
        }

        // Morpher.exe --uitest <folder> <resultFile> : the real window, off screen, driven through its own handlers,
        // with real files made by the engine and real conversions
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                string W = Path.GetFullPath(folder);
                if (!W.Contains("morpher", StringComparison.OrdinalIgnoreCase)) throw new Exception("the test folder must have 'morpher' in its path (it gets wiped)");
                SelfTest.FreshTestFolder(W);            // wiped only if a test made it (it holds the test mark)
                Directory.CreateDirectory(Path.Combine(W, "album"));
                AppPaths.Use(Path.Combine(W, "data"), AppPaths.Engines);        // the test's own settings file
                set = Settings.Load();
                ShowSettings();
                Func<string, string> P = n => Path.Combine(W, n);
                Func<string[], bool> make = args =>
                {
                    var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
                    full.AddRange(args);
                    return Ffmpeg.Capture(full, 120000).ExitCode == 0;
                };
                bool ok = make(new[] { "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=2", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", P("clip.mp4") });
                ok &= make(new[] { "-f", "lavfi", "-i", "sine=frequency=330:duration=2", P("tone.wav") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", P("photo.jpg") });
                ok &= make(new[] { "-f", "lavfi", "-i", "color=c=blue@0.5:size=200x100,format=rgba", "-frames:v", "1", P(@"album\one.png") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc=size=320x240", "-frames:v", "1", P(@"album\two.png") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10:duration=1", P("loop.gif") });
                ok &= make(new[] { "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=20", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", P("long.mp4") });
                File.WriteAllText(P("words.srt"), "1\n00:00:00,000 --> 00:00:01,000\nhello\n");
                File.WriteAllText(P("fake.mp4"), "not a video at all");
                File.WriteAllText(P(@"album\notes.txt"), "not something to convert");
                check("test files made", ok, "");

                OffScreen();
                await Task.Delay(50);
                check("starts empty: hint shown, nothing to convert", EmptyHint.Visibility == Visibility.Visible && !StartBtn.IsEnabled && SelStrip.Visibility == Visibility.Collapsed && OptionsPanel.Visibility == Visibility.Collapsed && StatusPanel.Visibility == Visibility.Collapsed
                    && (string)StartBtn.Content == Lang.T("[ CONVERT ]"), (string)StartBtn.Content);
                check("pressing convert with nothing says so and starts nothing", !StartRun() && !running && LogLines.Last().Text.EndsWith(Lang.T("nothing to convert: add files first")), LogLines.Last().Text);

                AddPaths(new[] { P("photo.jpg") });
                await Until(() => reading == 0, 30);
                card = "nvenc";                 // pretend there is a card: the picker must still not offer it for a picture
                bool forPicture = OptionsPanel.Visibility == Visibility.Visible && StatusPanel.Visibility == Visibility.Collapsed && SelStrip.Visibility == Visibility.Collapsed
                    && PickerLines(RowsFor(Rows[0])).Count == 1 && PickerLines(RowsFor(Rows[0]))[0].Chips.All(c => c.Target.Group == "picture" || c.Target.Id == "gif")
                    && string.Join(",", OptionNames(Kind.Picture, Rows.ToList())) == "size,limit";                          // photo.jpg -> png: no quality to choose
                SetRowTarget(Rows[0], Formats.Find("webp"));
                forPicture &= string.Join(",", OptionNames(Kind.Picture, Rows.ToList())) == "quality,size,limit";
                SetRowTarget(Rows[0], Formats.Find("ico"));
                forPicture &= OptionNames(Kind.Picture, Rows.ToList()).Count == 0;
                Clear();
                AddPaths(new[] { P("tone.wav") });
                await Until(() => reading == 0, 30);
                bool forSound = PickerLines(RowsFor(Rows[0]))[0].Chips.All(c => c.Target.Group == "sound") && string.Join(",", OptionNames(Kind.Audio, Rows.ToList())) == "quality,no re-encode,limit";
                SetRowTarget(Rows[0], Formats.Find("flac"));
                forSound &= string.Join(",", OptionNames(Kind.Audio, Rows.ToList())) == "no re-encode";                     // flac: nothing to choose about quality or size
                Clear();
                AddPaths(new[] { P("clip.mp4") });
                await Until(() => reading == 0, 30);
                bool forVideo = string.Join(",", OptionNames(Kind.Video, Rows.ToList())) == "quality,size,no re-encode,card,limit" && Rows[0].LimitMB == 0;      // the size limit is only a tick box, off
                SetLimit(Rows, 20);
                forVideo &= string.Join(",", OptionNames(Kind.Video, Rows.ToList())) == "quality,size,no re-encode,card,limit,max size,to fit" && Rows[0].TargetLabel == "mp4  ·  " + Lang.F("under {0}", Mb(20));
                SetRowTarget(Rows[0], Formats.Find("gif"));
                forVideo &= string.Join(",", OptionNames(Kind.Video, Rows.ToList())) == "quality,size,limit,max size,to fit";       // a gif: no sound to keep, nothing for the card
                SetRowTarget(Rows[0], Formats.Find("mp3"));
                forVideo &= string.Join(",", OptionNames(Kind.Video, Rows.ToList())) == "quality,no re-encode,limit,max size" && Rows[0].LimitMB == 20;
                SetRowTarget(Rows[0], Formats.Find("flac"));
                forVideo &= Rows[0].LimitMB == 0 && string.Join(",", OptionNames(Kind.Video, Rows.ToList())) == "no re-encode";     // flac keeps every bit: no size to choose, the limit is dropped
                Clear();
                card = "";
                set.Last.Clear();
                check("the options follow what was picked: a picture has no sound options, a png no quality, a gif no card, flac no size limit...", forPicture && forSound && forVideo, forPicture + " " + forSound + " " + forVideo);
                LogLines.Clear();

                AddPaths(new[] { P("clip.mp4"), P("tone.wav"), P("photo.jpg"), P("loop.gif"), P("words.srt"), P("fake.mp4"), P("album"), P("nowhere.mp4") });
                check("adding: a guess at once from the names, real reading in the background", Rows.Count == 8 && Rows[0].Kind == Kind.Video && Rows[0].Target != null && Rows[0].Details == Lang.T("reading…"), Rows.Count + " rows, " + Rows[0].Details);
                check("adding: a folder gives its convertible files only, a missing path is reported", Rows.Count(r => r.Path.Contains(@"\album\")) == 2 && LogLines.Any(l => l.Text.EndsWith(Lang.N(8, "added {0} file (1 other file in the folders is not something Morpher converts)", "added {0} files (1 other file in the folders is not something Morpher converts)")))
                    && LogLines.Any(l => l.Text.EndsWith(Lang.N(1, "{0} path was not found", "{0} paths were not found"))), string.Join(" / ", LogLines.Select(l => l.Text.Substring(10))));
                await Until(() => reading == 0, 60);
                Func<string, FileRow> row = n => Rows.First(r => r.Name == n);
                check("read: each kind is recognised", reading == 0 && row("clip.mp4").Kind == Kind.Video && row("tone.wav").Kind == Kind.Audio && row("photo.jpg").Kind == Kind.Picture
                    && row("loop.gif").Kind == Kind.Animation && row("words.srt").Kind == Kind.Subtitle && row("clip.mp4").Details.Contains("640x360"), row("clip.mp4").Details);
                check("read: sensible first choices (never the format it already is)", row("clip.mp4").Target.Id == "mp4" && row("tone.wav").Target.Id == "mp3" && row("photo.jpg").Target.Id == "png"
                    && row("one.png").Target.Id == "jpg" && row("loop.gif").Target.Id == "mp4" && row("words.srt").Target.Id == "vtt",
                    string.Join(",", Rows.Select(r => r.Name + ">" + (r.Target == null ? "-" : r.Target.Id))));
                check("read: a file that lies about itself is shown as not convertible, in red", row("fake.mp4").Broken && !row("fake.mp4").Ready && !row("fake.mp4").CanPick
                    && row("fake.mp4").Details == Lang.T("cannot be converted") && row("fake.mp4").TargetLabel == Lang.T("nothing"), row("fake.mp4").Details);
                AddPaths(new[] { P("clip.mp4") });
                check("adding the same file twice changes nothing", Rows.Count == 8 && LogLines.Last().Text.EndsWith(Lang.N(1, "{0} file was already in the list", "{0} files were already in the list")), LogLines.Last().Text);
                check("above the list: one button per kind of file, saying what they all become", SelStrip.Visibility == Visibility.Visible && KindBtns.Count == 5
                    && KindBtns[0].Label == Lang.N(1, "{0} video", "{0} videos") && KindBtns[0].TargetText == "mp4" && KindBtns[2].Label == Lang.N(3, "{0} picture", "{0} pictures") && KindBtns[2].TargetText == Lang.T("mixed")
                    && SelBtn.Visibility == Visibility.Collapsed && (string)StartBtn.Content == Lang.F("[ CONVERT {0} of {1} ]", 7, 8), string.Join(" | ", KindBtns.Select(l => l.Label + " -> " + l.TargetText)) + " / " + (string)StartBtn.Content);
                SetKindTarget(Kind.Picture, Formats.Find("tiff"));
                check("a bunch in one click: the kind button sets all 3 pictures", Rows.Where(r => r.Kind == Kind.Picture).All(r => r.Target.Id == "tiff") && KindBtns[2].TargetText == "tiff" && row("clip.mp4").Target.Id == "mp4", "");
                SetRowTarget(row("photo.jpg"), Formats.Find("png"));

                // selecting, the way Explorer does it
                ClickRow(row("clip.mp4"), false, false);
                bool one = Rows.Count(r => r.Selected) == 1 && row("clip.mp4").Selected;
                ClickRow(row("photo.jpg"), false, true);
                bool range = Rows.Count(r => r.Selected) == 3 && row("tone.wav").Selected && row("photo.jpg").Selected;
                ClickRow(row("tone.wav"), true, false);
                bool minus = Rows.Count(r => r.Selected) == 2 && !row("tone.wav").Selected;
                check("click selects one line, shift+click a range, ctrl+click adds or takes away", one && range && minus && SelBtn.Visibility == Visibility.Visible
                    && (string)SelBtn.Content == Lang.F("the {0} selected -> …", 2), one + " " + range + " " + minus + " " + (string)SelBtn.Content);
                List<KindLine> both = PickerLines(RowsFor(row("clip.mp4")));
                check("a format button on a selected line offers the formats for the whole selection, one line per kind", both.Count == 2 && both[0].Kind == Kind.Video && both[0].Chips.Count == 20
                    && both[0].Chips.First(c => c.Target.Id == "mp4").On && both[1].Kind == Kind.Picture && PickerLines(RowsFor(row("tone.wav"))).Count == 1, both.Count + " lines");
                string copied = SelectedPaths();
                bool picked = PickForSelected() && popRows.Count == 2;
                TargetPop.IsOpen = false;
                check("keyboard: Enter / F2 opens the formats of the selected lines; Ctrl+C copies their paths", picked && copied == P("clip.mp4") + "\r\n" + P("photo.jpg"), picked + " / " + copied);
                check("the window's place is used again only if it still fits a screen", Native.FitsAScreen(100, 100, 700, 600) && !Native.FitsAScreen(-40000, -40000, -39000, -39000)
                    && !Native.FitsAScreen(0, 0, 100000, 100000), "");

                SelectWhere(r => r.Kind == Kind.Picture);
                SetTargets(RowsFor(row("one.png")), Formats.Find("webp"));
                check("a bunch together: one pick sets every selected file", Rows.Where(r => r.Kind == Kind.Picture).All(r => r.Target.Id == "webp") && row("clip.mp4").Target.Id == "mp4"
                    && PickerLines(RowsFor(row("one.png")))[0].Chips.First(c => c.Target.Id == "webp").On, "");
                SelectWhere(r => false);
                SetTargets(RowsFor(row("one.png")), Formats.Find("ico"));
                check("per file: without a selection the button sets that file only", row("one.png").Target.Id == "ico" && row("two.png").Target.Id == "webp" && RowsFor(row("one.png")).Count == 1, "");
                SelectWhere(r => true);
                SetTargets(RowsFor(row("clip.mp4")), Formats.Find("mp3"));
                check("a format that makes no sense for a file leaves that file alone (mp3: the pictures keep theirs)", row("clip.mp4").Target.Id == "mp3" && row("tone.wav").Target.Id == "mp3"
                    && row("two.png").Target.Id == "webp" && row("words.srt").Target.Id == "vtt", "");
                SetRowTarget(row("clip.mp4"), Formats.Find("mp4"));
                SelectWhere(r => false);
                SetRowTarget(row("clip.mp4"), Formats.Find("jpg"));
                check("a video cannot become a jpg: refused", row("clip.mp4").Target.Id == "mp4", row("clip.mp4").Target.Id);

                // options are kept
                SetOpt(Kind.Video, o => { o.Quality = 2; o.MaxSide = 720; o.Copy = false; });
                Settings kept = Settings.Load();
                check("each kind keeps its own options, and the format picked last", kept.For(Kind.Video).Quality == 2 && kept.For(Kind.Video).MaxSide == 0 && !kept.For(Kind.Video).Copy
                    && kept.For(Kind.Audio).Quality == 1 && kept.Last["Picture"] == "ico" && kept.Last["Video"] == "mp4" && OptionsFor(Kind.Video).MaxSide == 720 && OptionsFor(Kind.Picture).MaxSide == 0, "");
                var pics = Rows.Where(r => r.Kind == Kind.Picture).ToList();
                SetLimit(new[] { row("photo.jpg") }, 0.5);
                check("a size limit is per file: ticked for one picture, the others and the other kinds have none", OptionsFor(row("photo.jpg")).MaxBytes == 500000 && OptionsFor(row("two.png")).MaxBytes == 0
                    && OptionsFor(row("clip.mp4")).MaxBytes == 0 && row("photo.jpg").TargetLabel == "webp  ·  " + Lang.F("under {0}", Mb(0.5)) && row("two.png").TargetLabel == "webp"
                    && KindBtns.First(b => b.Kind == Kind.Picture).TargetText == Lang.T("mixed"), row("photo.jpg").TargetLabel + " / " + KindBtns.First(b => b.Kind == Kind.Picture).TargetText);
                SetLimit(pics, 0.5);
                bool icon = row("one.png").LimitMB == 0 && OptionsFor(row("one.png")).MaxBytes == 0;             // an icon has no size to choose
                ApplyCustom(Kind.Picture, pics, "300", "KB");
                bool kb = OptionsFor(row("photo.jpg")).MaxBytes == 300000 && set.For(Kind.Picture).Unit == "KB";
                ApplyCustom(Kind.Picture, pics, "1,5", "MB");
                bool mb = OptionsFor(row("two.png")).MaxBytes == 1500000 && Settings.Load().For(Kind.Picture).Unit == "MB";
                ApplyCustom(Kind.Picture, pics, "1,000", "KB");
                bool thousand = OptionsFor(row("two.png")).MaxBytes == 1000000;            // "1,000" is a thousand, not one
                ApplyCustom(Kind.Picture, pics, "1,5", "MB");
                ApplyCustom(Kind.Picture, pics, "abc", "KB");
                check("a hand-typed size: read in the unit shown, MB or KB (click the unit to switch); '1,000' is a thousand; set for a bunch at once", icon && kb && mb && thousand && OptionsFor(row("photo.jpg")).MaxBytes == 1500000
                    && set.For(Kind.Picture).Unit == "KB", icon + " " + kb + " " + mb);
                SetLimit(pics, 0);
                check("unticked again: no limit anywhere", Rows.All(r => r.LimitMB == 0 && OptionsFor(r).MaxBytes == 0), "");
                SetOpt(Kind.Video, o => { o.Quality = 1; o.MaxSide = 0; o.Copy = true; });
                SetOpt(Kind.Video, o => o.Card = true);
                check("no graphics card on this PC: nothing is offered, nothing is used", !OptionNames(Kind.Video, Rows.Where(r => r.Kind == Kind.Video).ToList()).Contains("card") && OptionsFor(Kind.Video).Hw == "", "");

                // one folder for everything
                OutOne.IsChecked = true; OnOption(this, null);
                DestBox.Text = "";
                check("'one folder' without a folder: refuses to start and says what to do", !StartRun() && !running && LogLines.Last().Text.EndsWith(Lang.T("pick the folder the results go into (or switch to 'next to the original')")), LogLines.Last().Text);
                UseFolder(P("results"));
                check("convert: starts, the window locks while it works, the status shows up, 'results' folds to one line", StartRun() && running && !Idle && !StartBtn.IsEnabled && StopBtn.IsEnabled && (string)StartBtn.Content == Lang.T("[ CONVERTING ]") && StatusPanel.Visibility == Visibility.Visible
                    && OptionsPanel.Visibility == Visibility.Collapsed && ResultsLine.Visibility == Visibility.Visible && ResultsText.Text.StartsWith(Head("results go into {0}", "{0}")) && ResultsChange.Visibility == Visibility.Collapsed, ResultsText.Text);
                await Until(() => !running, 120);
                bool folded = ResultsLine.Visibility == Visibility.Visible && OptionsPanel.Visibility == Visibility.Collapsed && ResultsChange.Visibility == Visibility.Visible && Title == "morpher";
                OnResultsChange(this, null);
                check("done: 'results' stays folded until 'change' opens it; the title is plain again", folded && OptionsPanel.Visibility == Visibility.Visible && ResultsLine.Visibility == Visibility.Collapsed, folded + " / " + Title);
                check("convert: every file became what was asked, in the chosen folder", !running && Rows.Where(r => !r.Broken).All(r => r.IsDone) && Directory.GetFiles(P("results")).Length == 7
                    && new[] { "clip.mp4", "tone.mp3", "photo.webp", "one.ico", "two.webp", "loop.mp4", "words.vtt" }.All(n => File.Exists(Path.Combine(P("results"), n))),
                    string.Join(", ", Directory.Exists(P("results")) ? Directory.GetFiles(P("results")).Select(Path.GetFileName) : new string[0]) + " | " + string.Join(" / ", Rows.Select(r => r.Name + ":" + r.StateText)));
                check("convert: each line tells its result, the status and the log sum it up", row("tone.wav").StateText.StartsWith(Lang.T("done") + "  ·  tone.mp3") && row("tone.wav").StateText.Contains(Head("{0} (was {1}, {2})", "{1}", "").Trim())
                    && StateTag.Text == Lang.T("[ done ]") && PctText.Text == Lang.Pct(Fmt.Show(100, "0.0")) && TimeLine.Text.StartsWith(Head("all done in {0}", "{0}")) && Stat1.Text.StartsWith(Lang.F("{0} of {1} done", 7, 7))
                    && LogLines.Last().Text.Contains(Head("{0} done in {1}", "{1}", 7)) && FolderBtn.IsEnabled && Stat2.Text.Contains(Lang.F("{0}: done", Lang.T("sound"))) && LastLine.Text.Contains(Head("{0} done in {1}", "{1}", 7)), row("tone.wav").StateText + " | " + TimeLine.Text + " | " + Stat1.Text);
                check("the originals are all still there", new[] { "clip.mp4", "tone.wav", "photo.jpg", "loop.gif", "words.srt", @"album\one.png", @"album\two.png" }.All(n => File.Exists(P(n))), "");
                check("convert again with nothing new: says so", !StartRun() && LogLines.Last().Text.EndsWith(Lang.T("nothing left to convert: every line is done. pick another format to convert a file again")) && (string)StartBtn.Content == Lang.T("[ CONVERT ]"), LogLines.Last().Text);

                // the same file again in another format; "next to the original"
                // a size limit, set for the sounds only
                SetRowTarget(row("tone.wav"), Formats.Find("opus"));
                SetLimit(new[] { row("tone.wav") }, 0.006);
                StartRun();
                await Until(() => !running, 60);
                check("max size through the window: the sound comes out under 6 KB and the line says how", row("tone.wav").IsDone && row("tone.wav").Job.OutBytes <= 6000
                    && row("tone.wav").StateText.Contains(Lang.F("made to fit under {0}", Mb(0.006)))
                    && row("tone.wav").StateText.Contains(Tail("to fit {0} the sound became {1} kb/s: very low quality", "{1}")) && row("tone.wav").StateBrush == Ink.Amber, row("tone.wav").StateText);     // squeezed that far: it stays amber
                SetLimit(new[] { row("tone.wav") }, 0);

                SetRowTarget(row("tone.wav"), Formats.Find("flac"));
                OutNext.IsChecked = true; OnOption(this, null);
                check("picking another format for a finished line makes it ready again (the broken line counts as one that cannot be done)", row("tone.wav").Ready && (string)StartBtn.Content == Lang.F("[ CONVERT {0} of {1} ]", 1, 2) && !DestBox.IsEnabled, (string)StartBtn.Content);
                StartRun();
                await Until(() => !running, 60);
                check("'next to the original': the result lands beside its source", row("tone.wav").IsDone && File.Exists(P("tone.flac")) && row("tone.wav").Job.OutPath == P("tone.flac"), row("tone.wav").StateText);

                // pictures into one pdf
                SetKindTarget(Kind.Picture, Formats.Find("pdf-all"));
                UseFolder(P("book"));
                StartRun();
                await Until(() => !running, 60);
                var pages = Rows.Where(r => r.Kind == Kind.Picture).ToList();
                check("3 pictures -> one pdf", pages.All(r => r.IsDone) && Directory.GetFiles(P("book")).Length == 1 && Directory.GetFiles(P("book"))[0].EndsWith("photo.pdf")
                    && pages[1].StateText.Contains(Head("page {0} of {1} in {2}", "{2}", 2, 3)), string.Join(" / ", pages.Select(r => r.StateText)));

                // clear
                int before = Rows.Count;
                Clear();
                check("clear takes the finished lines off the list, the broken one stays to be seen", Rows.Count == 1 && Rows[0].Broken && before == 8, Rows.Count + " left");
                Clear();
                check("clear again empties the list", Rows.Count == 0 && EmptyHint.Visibility == Visibility.Visible && SelStrip.Visibility == Visibility.Collapsed, "");

                // thousands of lines: only the lines on screen are drawn; enter on a line far down brings it into view
                var many = Enumerable.Range(0, 3000).Select(i => new FileRow(P("many " + i + ".srt")) { Info = new MediaInfo { Path = P("many " + i + ".srt"), Kind = Kind.Subtitle, Size = 100 },
                                                                                                       Kind = Kind.Subtitle, Target = Formats.Find("vtt"), SegOn = (Brush)FindResource("SegOn") }).ToList();
                foreach (FileRow r in many) Rows.Add(r);
                RebuildKinds();
                Buttons();
                UpdateLayout();
                VirtualizingStackPanel vp = RowPanel();
                int drawn = vp == null ? -1 : vp.Children.Count;
                ClickRow(many[2900], false, false);
                bool far = PickForSelected() && popRows.Count == 1 && popRows[0] == many[2900] && RowList.ItemContainerGenerator.ContainerFromIndex(2900) != null;
                TargetPop.IsOpen = false;
                bool hidden = many[0].ShowVisibility == Visibility.Hidden;        // no "show" yet: the button keeps its place
                many[1].Job = new Job { Src = many[1].Info, Target = many[1].Target, State = JobState.Failed, Error = Lang.F("could not convert it: {0}", "Error while opening encoder."), Said = "Error while opening encoder." };
                bool words = many[1].StateText == Lang.F("{0}. try another format", Lang.F("could not convert it: {0}", "Error while opening encoder"));
                Rows.Clear();
                anchor = -1;
                RebuildKinds();
                Buttons();
                check("3000 lines: only those on screen are drawn, enter on a line far down scrolls to it; the converter's words come with what to do", vp != null && VirtualizingPanel.GetIsVirtualizing(RowList)
                    && drawn > 0 && drawn < 60 && far && hidden && words, "drawn " + drawn + ", far " + far + ", hidden " + hidden + ", words " + words);

                // pause and stop, through the window
                AddPaths(new[] { P("photo.jpg"), P("tone.wav") });
                await Until(() => reading == 0, 30);
                check("a size limit is never a default: files added later have none (the last size is only offered when the box is ticked)", Rows.All(r => r.LimitMB == 0 && OptionsFor(r).MaxBytes == 0)
                    && set.For(Kind.Audio).MaxMB == 0.006, "");
                SelectWhere(r => true);
                RemoveSelected();
                check("delete takes the selected lines off the list (the files stay)", Rows.Count == 0 && File.Exists(P("photo.jpg")) && File.Exists(P("tone.wav")), Rows.Count + " left");
                // said before converting: what cannot work, what is unwise
                make(new[] { "-f", "lavfi", "-i", "testsrc2=size=360x640:rate=30:duration=1", "-c:v", "libx264", "-pix_fmt", "yuv420p", P("silent.mp4") });
                AddPaths(new[] { P("silent.mp4"), P("long.mp4") });
                await Until(() => reading == 0, 30);
                SetRowTarget(row("silent.mp4"), Formats.Find("mp3"));
                SetRowTarget(row("long.mp4"), Formats.Find("gif"));
                check("a video without sound set to mp3: the line says so at once and is left out", row("silent.mp4").Problem == Lang.T("there is no sound in it") && !row("silent.mp4").Ready
                    && row("silent.mp4").StateText.StartsWith(Head("cannot become {0}: {1}", "{1}", "mp3")) && (string)StartBtn.Content == Lang.F("[ CONVERT {0} of {1} ]", 1, 2), row("silent.mp4").StateText + " / " + (string)StartBtn.Content);
                check("a long video set to gif: a word of advice on the line, still allowed", row("long.mp4").Advice.Contains(Tail("a gif of {0} will be very big: 'animated webp' looks the same and is far smaller", "{0}")) && row("long.mp4").Ready, row("long.mp4").StateText);
                SetRowTarget(row("silent.mp4"), Formats.Find("mkv"));
                check("picking something possible clears it", row("silent.mp4").Problem == "" && row("silent.mp4").Ready && row("silent.mp4").LineVisibility == Visibility.Hidden, "");
                SelectWhere(r => true);
                RemoveSelected();
                AddPaths(new[] { P("long.mp4") }, "webm");
                await Until(() => reading == 0, 30);
                check("command line: --to webm is applied to the file", Rows.Count == 1 && Rows[0].Target != null && Rows[0].Target.Id == "webm" && ParseCommandLine(new[] { "--to", "mp3", @"C:\a b.wav", "--x", "c.flac" }, new List<string>()) == "mp3", "");
                UseFolder(P("stop"));
                SetOpt(Kind.Video, o => o.Quality = 2);
                StartRun();
                await Until(() => Rows[0].Job.Progress > 0, 60);
                Tick(this, null);
                bool shows = Rows[0].BarVisibility == Visibility.Visible && Rows[0].StateText.Contains("%") && TimeLine.Text.StartsWith(Head("time left {0}", "{0}")) && Bar.Value > 0 && Title.EndsWith("% · morpher");
                TogglePause();
                await Task.Delay(900);
                float at = Rows[0].Job.Progress;
                await Task.Delay(1200);
                Tick(this, null);
                check("while it runs: the line shows its bar and percent, the status a time left; pause freezes it", shows && conv.Paused && Rows[0].Job.Progress == at
                    && (string)PauseBtn.Content == Lang.T("[ RESUME ]") && StateTag.Text == Lang.T("[ paused ]"), TimeLine.Text + " | " + Rows[0].StateText);
                TogglePause();
                bool asked = !EscDuringRun() && running && !conv.Stopping && LogLines.Last().Text.EndsWith(Lang.T("press esc again to stop"));
                bool second = EscDuringRun();
                check("esc while it works only asks; a second esc within 3 s stops", asked && second, asked + " / " + second);
                await Until(() => !running, 30);
                check("stop: the line says stopped, nothing unfinished is left, it can be started again", Rows[0].Job.State == JobState.Stopped && Rows[0].StateText == Lang.T("stopped") && Rows[0].Ready
                    && (!Directory.Exists(P("stop")) || Directory.GetFiles(P("stop")).Length == 0) && StateTag.Text == Lang.T("[ stopped ]") && (string)StartBtn.Content == Lang.F("[ CONVERT {0} ]", 1),
                    Rows[0].StateText + " / " + StateTag.Text + " / " + (string)StartBtn.Content);
                check("no engine left running", Process.GetProcessesByName("ffmpeg").All(p => { try { return !p.MainModule.FileName.StartsWith(AppPaths.Engines, StringComparison.OrdinalIgnoreCase); } catch { return true; } }), "");

                await RealUseTest(P, make, check);
                await Round3Test(P, make, check);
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
