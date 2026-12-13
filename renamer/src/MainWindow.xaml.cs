using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Renamer
{
    // What is remembered between runs: where the window was, whether "more" is open, and the last names that were used
    // (only offered: "up" in the box brings them back; never put in by themselves). The choices for the new name and
    // the order of the list are NOT applied at the next start: every start begins with "nothing changes".
    public sealed class Settings
    {
        public double WinLeft { get; set; }
        public double WinTop { get; set; }
        public double WinWidth { get; set; }
        public double WinHeight { get; set; }
        public bool WinMax { get; set; }
        public bool More { get; set; }
        public string Sort { get; set; } = "added";     // kept only so an older settings.json still reads; not used
        public List<string> Recent { get; set; } = new List<string>();
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;                             // made-up settings (pictures of the window): never written to disk

        static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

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
        public static readonly Brush Text = Make("#F3D7EA"), Bright = Make("#FFEDF9"), Dim = Make("#A37F97"), Faint = Make("#5E4756"), Accent = Make("#FF7AD9"),
                                     Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Teal = Make("#5EEAD4"), Blue = Make("#6BA8FF"), Violet = Make("#B48CFF"), Orange = Make("#FF8A4C");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // One line of the list, as the window shows it.
    public sealed class Row : INotifyPropertyChanged
    {
        public readonly Item It;
        public int Seq;                     // the order it was added in

        public Row(Item it) { It = it; }

        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh() { PropertyChangedEventHandler h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs("")); }

        bool Goes { get { return It.State == State.Fresh && It.Changes && It.Problem.Length == 0; } }

        // what kind of thing it is, for the program (FOLDER PIC VIDEO SOUND DOC ARCHIVE FILE); Tag is the same in words
        public string Kind { get { return Reader.Tag(It.Name, It.IsFolder); } }
        public string Tag
        {
            get
            {
                switch (Kind)
                {
                    case "FOLDER": return Lang.T("FOLDER");
                    case "PIC": return Lang.T("PIC");
                    case "VIDEO": return Lang.T("VIDEO");
                    case "SOUND": return Lang.T("SOUND");
                    case "DOC": return Lang.T("DOC");
                    case "ARCHIVE": return Lang.T("ARCHIVE");
                    default: return Lang.T("FILE");
                }
            }
        }
        public Brush TagBrush
        {
            get
            {
                switch (Kind)
                {
                    case "FOLDER": return Ink.Accent;
                    case "PIC": return Ink.Amber;
                    case "VIDEO": return Ink.Violet;
                    case "SOUND": return Ink.Teal;
                    case "ARCHIVE": return Ink.Blue;
                    default: return Ink.Text;
                }
            }
        }
        public string Old { get { return It.State == State.Done ? It.Was : It.Name; } }
        public Brush OldBrush { get { return Goes ? Ink.Text : Ink.Dim; } }
        public string New
        {
            get
            {
                if (It.State == State.Done) return It.Name;
                if (It.State == State.Failed) return It.NewName;
                if (It.Problem.Length > 0) return It.NewName.Length > 0 ? It.NewName : Lang.T("(no name)");
                return It.Changes ? It.NewName : Lang.T("stays as it is");
            }
        }
        public Brush NewBrush
        {
            get
            {
                if (It.State == State.Done) return Ink.Go;
                if (It.State == State.Failed || It.Problem.Length > 0) return Ink.Red;
                return It.Changes ? Ink.Bright : Ink.Faint;
            }
        }
        public FontWeight NewWeight { get { return Goes ? FontWeights.Bold : FontWeights.Normal; } }
        public string Note
        {
            get
            {
                if (It.State == State.Done) return Lang.T("renamed");
                if (It.State == State.Failed) return Lang.F("not renamed: {0}", It.Error);
                string changed = WasShown.Length > 0 && WasShown != New ? Lang.F("changed: the list said '{0}'", WasShown) : WasShown.Length > 0 ? Lang.T("changed") : "";
                if (It.Problem.Length > 0) return changed.Length > 0 ? It.Problem + "  ·  " + changed : It.Problem;
                return changed.Length > 0 ? changed : It.Note;
            }
        }
        public string WasShown = "";        // RENAME found the line changed since it was shown: what it showed then
        public Brush NoteBrush { get { return It.State == State.Done ? Ink.Dim : It.State == State.Failed || It.Problem.Length > 0 ? Ink.Red : Ink.Amber; } }
        public string Gap { get { return Note.Length > 0 ? "    " : ""; } }
        public Visibility InsideVisibility { get { return It.IsFolder && It.State == State.Fresh ? Visibility.Visible : Visibility.Collapsed; } }
        public string Tip { get { return It.Full; } }
        public string NewTip { get { return Note.Length > 0 ? New + "\n" + Note : New; } }
    }

    public partial class MainWindow : Window
    {
        public ObservableCollection<Row> Rows { get; } = new ObservableCollection<Row>();
        internal Rules rules = new Rules();
        internal Settings set;
        internal bool busy;
        string busyWhat = Lang.K("[ renaming ]");     // what the tag says while busy (the English; shown with Lang.T)
        bool testing, more, demoUndo;
        bool syncing = true;                // while the window is being built, and while the controls are being set: their events are not choices
        int seq;
        internal string sort = "added";
        string undoAsked = "", latestUndo = "";
        internal readonly HashSet<string> mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // the renames this window made (their records)
        readonly Dictionary<string, HashSet<string>> names = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        internal Func<string, ICollection<string>> fakeNames;      // pictures of the window: a made-up folder
        internal Func<Pasted> clip;                                 // what the clipboard holds (a test gives its own)
        internal Action<string> copyText;                           // puts text on the clipboard (a test gives its own)
        internal Action<string> reveal;                             // shows a file in Explorer (a test gives its own)
        internal int logBreakAfter = -1;                            // tests: the undo list "fails" after this many renames
        // the real keyboard state; a test gives its own, so what he does on the PC meanwhile cannot change a test
        internal Func<ModifierKeys> modifiersNow = () => Keyboard.Modifiers;
        internal Func<bool> typingNow = () => Keyboard.FocusedElement is TextBox;
        internal Func<bool> boxHasKeys;
        internal Func<bool> onBox;                                  // the name box has the keyboard (for up / down)
        internal Func<KeyEventArgs, bool> isRepeat = e => e.IsRepeat;     // a key held down repeats: never a second press
        internal Action<string> open;                               // opens a file with its program (a test gives its own)
        string showPath = "";                                       // the end line can be clicked to show this file

        // what a paste brings: real paths (files copied in Explorer) or typed text (Typed: spaces around it are not part of it)
        internal sealed class Pasted { public List<string> Paths = new List<string>(); public bool Typed; }

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            SizeForWords();
            DataContext = this;
            set = Settings.Load();
            more = set.More;
            sort = "added";         // the order changes the numbers: never applied by itself at a start (F6)
            clip = () =>
            {
                var l = new Pasted();
                if (Clipboard.ContainsFileDropList()) l.Paths.AddRange(Clipboard.GetFileDropList().Cast<string>());
                else if (Clipboard.ContainsText()) { l.Typed = true; l.Paths.AddRange(Clipboard.GetText().Split('\n').Where(x => x.Trim().Trim('"').Length > 2)); }
                return l;
            };
            copyText = t => Clipboard.SetText(t);
            boxHasKeys = () => PatternBox.IsKeyboardFocusWithin;
            onBox = () => PatternBox.IsKeyboardFocusWithin;
            reveal = p => Process.Start("explorer.exe", "/select,\"" + p + "\"");
            open = p => Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
            ShowRules();
            latestUndo = UndoLog.Latest();
            Buttons();
            Loaded += (s, e) => { if (!testing) PatternBox.Focus(); };       // typing works at once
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
            if (!testing && !RestorePlace())
            {
                Rect work = Native.WorkArea(new WindowInteropHelper(this).Handle);
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                if (work.Width > 0) FitToWork(new Rect(work.Left * m.M11, work.Top * m.M22, work.Width * m.M11, work.Height * m.M22));
            }
        }

        // The first window is never bigger than the usable part of its screen (F4): when it has to shrink, it is
        // centred in it. work: in the window's own units.
        internal void FitToWork(Rect work)
        {
            if (work.Width < 100 || work.Height < 100) return;
            double w = Math.Min(double.IsNaN(Width) ? ActualWidth : Width, work.Width), h = Math.Min(double.IsNaN(Height) ? ActualHeight : Height, work.Height);
            MinWidth = Math.Min(MinWidth, w);
            MinHeight = Math.Min(MinHeight, h);
            Width = w;
            Height = h;
            // centred in the usable part (the window has no remembered place when this is called)
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = work.Left + (work.Width - w) / 2;
            Top = work.Top + (work.Height - h) / 2;
        }

        // ---- the window comes back where it was, if that place still fits a screen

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
            if (set == null || set.Frozen) return;
            set.More = more;
            if (testing) return;
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 200 || b.Height < 200) return;
            set.WinLeft = b.Left; set.WinTop = b.Top; set.WinWidth = b.Width; set.WinHeight = b.Height;
            set.WinMax = WindowState == WindowState.Maximized;
        }

        // 0 = a remark, 1 = good news, 2 = something went wrong
        internal void Say(int level, string text, string show = "")
        {
            showPath = show ?? "";
            LastLine.Cursor = showPath.Length > 0 ? Cursors.Hand : null;
            LastLine.Text = text;
            LastLine.Foreground = level == 2 ? Ink.Red : level == 1 ? Ink.Go : Ink.Dim;
            LastLine.ToolTip = text.Length > 90 ? text : null;
        }

        // the end line after a rename: a click shows the first renamed file in Explorer
        void OnLastLine(object sender, MouseButtonEventArgs e)
        {
            if (showPath.Length == 0) return;
            e.Handled = true;
            if (!Native.Exists(showPath)) { Say(0, Lang.F("'{0}' is not there any more", Paths.Name(showPath))); return; }
            try { reveal(showPath); } catch (Exception ex) { Say(2, Lang.F("explorer could not be opened: {0}", ex.Message)); }
        }

        // The tag of the header keeps one width in every state (F1): 200, or what the longest of its words needs in
        // this language when that is more. Measured with the tag's own font.
        internal static readonly string[] TagWords = { Lang.K("[ idle ]"), Lang.K("[ renaming ]"), Lang.K("[ putting back ]"), Lang.K("[ done ]"), Lang.K("[ done, with problems ]") };

        void SizeForWords()
        {
            double widest = 0;
            var tf = new Typeface(StateTag.FontFamily, StateTag.FontStyle, FontWeights.Bold, StateTag.FontStretch);
            foreach (string w in TagWords)
            {
                var ft = new FormattedText(Lang.T(w), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, StateTag.FontSize, Brushes.White, 1.0);
                widest = Math.Max(widest, ft.WidthIncludingTrailingWhitespace);
            }
            StateTag.Width = Math.Max(200, Math.Ceiling(widest) + 4);
        }

        // ------------------------------------------------------------------------------------------------ the choices

        static readonly string[] Sorts = { "added", "name", "old", "new", "small", "big" };
        static readonly string[] SortLabels = { Lang.K("as added"), Lang.K("by name"), Lang.K("oldest first"), Lang.K("newest first"), Lang.K("smallest first"), Lang.K("biggest first") };     // shown with Lang.T

        sealed class Pick { public string[] Labels; public Func<int> Get; public Action<int> Set; }

        Pick PickOf(string what)
        {
            switch (what)
            {
                case "randomkind":
                    {
                        string[] v = { "mixed", "letters", "numbers" };
                        return new Pick { Labels = new[] { Lang.T("letters and digits"), Lang.T("letters only"), Lang.T("digits only") }, Get = () => Math.Max(0, Array.IndexOf(v, rules.RandomKind)), Set = i => rules.RandomKind = v[i] };
                    }
                case "digits":
                    {
                        // what each choice gives for this list (or for 30 lines while it is empty or has one line)
                        int n = Rows.Count > 1 ? Rows.Count : 30;
                        Func<int, string> span = d =>
                        {
                            var r = new Rules { NumberStart = rules.NumberStart, NumberDigits = d };
                            return Namer.Number(0, n, r) + " \u2026 " + Namer.Number(n - 1, n, r);
                        };
                        int[] v = { 0, Rules.NoZeros, 2, 3, 4, 5, 6 };
                        return new Pick
                        {
                            Labels = new[] { Lang.F("as many as needed  ({0})", span(0)), Lang.F("no zeros  ({0})", span(Rules.NoZeros)), "2  (" + span(2) + ")", "3  (" + span(3) + ")", "4  (" + span(4) + ")", "5  (" + span(5) + ")", "6  (" + span(6) + ")" },
                            Get = () => Math.Max(0, Array.IndexOf(v, rules.NumberDigits)),
                            Set = i => rules.NumberDigits = v[i]
                        };
                    }
                case "dateof":
                    {
                        string[] v = { "changed", "made", "taken" };
                        return new Pick { Labels = new[] { Lang.T("the day it was changed"), Lang.T("the day it was made"), Lang.T("the day the photo was taken") }, Get = () => Math.Max(0, Array.IndexOf(v, rules.DateOf)), Set = i => rules.DateOf = v[i] };
                    }
                case "dateform":
                    {
                        DateTime sample = DateTime.Today.AddHours(14).AddMinutes(30);
                        return new Pick
                        {
                            Labels = Namer.DateForms.Select(f => sample.ToString(f, System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
                            Get = () => Math.Max(0, Array.IndexOf(Namer.DateForms, rules.DateForm)),
                            Set = i => rules.DateForm = Namer.DateForms[i]
                        };
                    }
                case "letters":
                    return new Pick { Labels = new[] { Lang.T("as they are"), Lang.T("all lower case"), Lang.T("ALL UPPER CASE"), Lang.T("Every Word Starts Big") }, Get = () => (int)rules.Letters, Set = i => rules.Letters = (Letters)i };
                case "spaces":
                    return new Pick { Labels = new[] { Lang.T("as they are"), Lang.T("spaces become _"), Lang.T("spaces become -"), Lang.T("_ becomes a space"), Lang.T("no spaces") }, Get = () => (int)rules.Spaces, Set = i => rules.Spaces = (Spaces)i };
                case "ending":
                    return new Pick { Labels = new[] { Lang.T("as it is"), Lang.T("lower case  .jpg"), Lang.T("upper case  .JPG") }, Get = () => (int)rules.Ending, Set = i => rules.Ending = (Ending)i };
                case "sort":
                    return new Pick { Labels = SortLabels.Select(Lang.T).ToArray(), Get = () => Array.IndexOf(Sorts, sort), Set = i => { sort = Sorts[i]; ApplySort(); } };
            }
            return null;
        }

        string LabelOf(string what)
        {
            Pick p = PickOf(what);
            int i = p.Get();
            return (i < 0 ? Lang.T("by hand") : p.Labels[i]) + "  \u25BE";
        }

        // every control shows what the rules say
        void ShowRules()
        {
            syncing = true;
            CaseBox.IsChecked = rules.CaseMatters;
            Put(PatternBox, rules.Pattern);
            Put(FindBox, rules.Find);
            Put(WithBox, rules.With);
            Put(RandomLen, rules.RandomLength.ToString());
            Put(StartBox, rules.NumberStart.ToString());
            Put(CutFrontBox, rules.CutFront.ToString());
            Put(CutBackBox, rules.CutBack.ToString());
            RandomKindBtn.Content = LabelOf("randomkind");
            DigitsBtn.Content = LabelOf("digits");
            DateOfBtn.Content = LabelOf("dateof");
            DateFormBtn.Content = LabelOf("dateform");
            LettersBtn.Content = LabelOf("letters");
            SpacesBtn.Content = LabelOf("spaces");
            EndingBtn.Content = LabelOf("ending");
            SortBtn.Content = LabelOf("sort");
            syncing = false;
            ShowNotes();
        }

        // a box that is being typed in is never rewritten under the fingers
        static void Put(TextBox box, string text)
        {
            if (box.IsKeyboardFocusWithin || box.Text == text) return;
            box.Text = text;
        }

        // What follows from the typed name: which of the small lines show (only the ones it uses), the "more" line,
        // and under the box either a warning or an example of what one file becomes.
        void ShowNotes()
        {
            int count = Rows.Count;
            bool auto = rules.AutoNumber(count);
            DigitsBtn.Content = LabelOf("digits");          // it says what it gives for this many lines
            NumberRow.Visibility = rules.Has(Rules.Number) || auto ? Visibility.Visible : Visibility.Collapsed;
            NumberNote.Text = auto ? Lang.T("added at the end by itself, so each file gets its own name") : "";
            RandomRow.Visibility = rules.Has(Rules.Random) ? Visibility.Visible : Visibility.Collapsed;
            DateRow.Visibility = rules.Has(Rules.Date) ? Visibility.Visible : Visibility.Collapsed;

            int hidden = (rules.Find.Length > 0 ? 1 : 0) + (rules.CutFront > 0 || rules.CutBack > 0 ? 1 : 0)
                       + (rules.Letters != Letters.AsIs ? 1 : 0) + (rules.Spaces != Spaces.AsIs ? 1 : 0) + (rules.Ending != Ending.AsIs ? 1 : 0);
            MoreRows.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            MoreText.Text = more ? Lang.T("less \u25B4") : hidden > 0 ? Lang.F("more \u25BE   ({0} in use)", hidden) : Lang.T("more \u25BE");
            MoreText.Foreground = !more && hidden > 0 ? Ink.Accent : Ink.Dim;

            string note = "", odd = Namer.OddPiece(rules.Pattern);
            if (odd.Length > 1) note = Lang.F("'{0}' is not a piece. the pieces are   <name>   <number>   <random>   <date>", odd);
            else if (odd.Length == 1) note = Lang.F("a name cannot hold  {0}   (it is only for the pieces:  <name>  <number>  <random>  <date>)", odd);
            else if (Namer.BadIn(Namer.Plain(rules.Pattern)).Length > 0) note = Lang.F("a name cannot hold  {0}", Namer.BadIn(Namer.Plain(rules.Pattern)));
            else if (rules.Find.Length > 0 && Namer.BadIn(rules.With).Length > 0) note = Lang.F("a name cannot hold  {0}   (typed in 'with')", Namer.BadIn(rules.With));
            FieldNote.Text = note;
            FieldNote.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Example.Visibility = note.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (note.Length == 0) ShowExample();
        }

        // one file, before and after: the first line of the list, or a made-up one while the list is empty
        void ShowExample()
        {
            Example.Inlines.Clear();
            if (rules.Nothing)
            {
                Example.Inlines.Add(new Run(Lang.T("for example    ")) { Foreground = Ink.Faint });
                Example.Inlines.Add(new Run(Lang.T("holiday_<number>")) { Foreground = Ink.Dim });
                Example.Inlines.Add(new Run(Lang.T("     or     ")) { Foreground = Ink.Faint });
                Example.Inlines.Add(new Run("<date> <name>") { Foreground = Ink.Dim });
                Example.Inlines.Add(new Run(Lang.T("     or     ")) { Foreground = Ink.Faint });
                Example.Inlines.Add(new Run(Lang.T("<name> final")) { Foreground = Ink.Dim });
                return;
            }
            Row row = Rows.FirstOrDefault(r => r.It.State == State.Fresh);
            string was, becomes;
            if (row != null) { was = row.It.Name; becomes = row.It.NewName; }
            else
            {
                var sample = new Item { Full = @"C:\x\IMG_2041.JPG", Changed = DateTime.Now, Made = DateTime.Now, Random = Dice.Roll(Math.Max(1, Math.Min(32, rules.RandomLength)), rules.RandomKind) };
                string stem;
                was = sample.Name;
                becomes = Namer.Compose(sample, 0, 3, rules, out stem);
            }
            Example.Inlines.Add(new Run(Lang.T("for example    ")) { Foreground = Ink.Faint });
            Example.Inlines.Add(new Run(was) { Foreground = Ink.Dim });
            Example.Inlines.Add(new Run("   ->   ") { Foreground = Ink.Faint });
            Example.Inlines.Add(new Run(becomes.Length > 0 ? becomes : Lang.T("(no name)")) { Foreground = Ink.Bright, FontWeight = FontWeights.Bold });
        }

        internal string CountWords { get { return string.Concat(CountText.Inlines.OfType<Run>().Select(r => r.Text)); } }

        internal string ExampleText { get { return string.Concat(Example.Inlines.OfType<Run>().Select(r => r.Text)); } }

        void OnText(object sender, TextChangedEventArgs e)
        {
            if (sender == PatternBox)
            {
                caretHis = keyed;
                keyed = false;
                // a piece typed the French way (<nom>, <numéro>, <aléatoire>) becomes the stored spelling at once
                int caret = PatternBox.CaretIndex;
                string spelled = Namer.Spell(PatternBox.Text, ref caret);
                if (!busy && spelled != PatternBox.Text)
                {
                    bool his = caretHis;
                    PatternBox.Text = spelled;          // comes back here, with nothing left to change
                    PatternBox.CaretIndex = caret;
                    caretHis = his;
                    return;
                }
            }
            if (syncing || busy) return;
            rules.Pattern = PatternBox.Text;
            rules.Find = FindBox.Text;
            rules.With = WithBox.Text;
            rules.RandomLength = Num(RandomLen.Text, 8, 1, 32);
            rules.NumberStart = Num(StartBox.Text, 1, 0, 9999999);
            rules.CutFront = Num(CutFrontBox.Text, 0, 0, 200);
            rules.CutBack = Num(CutBackBox.Text, 0, 0, 200);
            Replan();
        }

        static int Num(string text, int fallback, int min, int max)
        {
            int n;
            return int.TryParse((text ?? "").Trim(), out n) ? Math.Max(min, Math.Min(max, n)) : fallback;
        }

        void OnDigits(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(char.IsDigit);
        }

        void OnCheck(object sender, RoutedEventArgs e) { if (syncing || busy) return; rules.CaseMatters = CaseBox.IsChecked == true; Replan(); }

        void OnPiece(object sender, RoutedEventArgs e) { AddPiece((string)((FrameworkElement)sender).Tag); }

        // Where the cursor of the big box is counts only when he put it there: by typing, the arrow keys or a click in
        // the box, after the text last changed. A text set from outside (another program, start over) leaves the cursor
        // at the start without him choosing it.
        bool keyed, caretHis;
        void OnBoxKeyed(object sender, RoutedEventArgs e)
        {
            keyed = true;
            caretHis = true;
            // a text change caused by this key comes before this is run; one from outside comes after it
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => keyed = false));
        }

        // A piece goes in where his cursor is while the box has the keyboard (the piece buttons never take it), and at
        // the END otherwise: "holiday" + a number is "holiday <number>", never "<number> holiday" by accident. Next to a
        // letter, a digit or another piece it gets a joiner that fits the name: image_building32_<number>.
        internal void AddPiece(string piece)
        {
            if (busy) return;
            string text = PatternBox.Text;
            bool here = boxHasKeys() && caretHis;
            int at = here ? Math.Min(PatternBox.SelectionStart, text.Length) : text.Length;
            int len = here ? Math.Min(PatternBox.SelectionLength, text.Length - at) : 0;
            string before = text.Substring(0, at), after = text.Substring(at + len), join = Namer.AutoJoin(text), add = piece;
            if (before.Length > 0 && Namer.Touches(before[before.Length - 1])) add = join + add;
            if (after.Length > 0 && Namer.Touches(after[0])) add = add + join;
            PatternBox.Text = before + add + after;
            PatternBox.CaretIndex = before.Length + add.Length;
            if (!testing) PatternBox.Focus();
        }

        void OnReroll(object sender, RoutedEventArgs e) { Reroll(); }

        internal void Reroll()
        {
            if (busy) return;
            foreach (Row r in Rows) r.It.Random = "";
            Replan();
        }

        void OnMore(object sender, RoutedEventArgs e)
        {
            more = !more;
            ShowNotes();
        }

        void OnReset(object sender, RoutedEventArgs e) { StartOver(); }

        internal void StartOver()
        {
            if (busy) return;
            rules = new Rules();
            Keyboard.ClearFocus();              // so that every box, also the one being typed in, shows the fresh start
            ShowRules();
            Replan();
            Say(0, Lang.T("everything is back to 'the names stay as they are'"));
            if (!testing) PatternBox.Focus();
        }

        void OnPick(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var at = (Button)sender;
            if (FillPick(at).Count == 0) return;
            PickPop.PlacementTarget = at;
            if (!testing) PickPop.IsOpen = true;
        }

        // the choices under a button, as buttons in the choice list
        internal List<Button> FillPick(Button at)
        {
            var made = new List<Button>();
            string what = (string)at.Tag;
            Pick p = PickOf(what);
            if (p == null) return made;
            int cur = p.Get();
            PickHost.Children.Clear();
            for (int i = 0; i < p.Labels.Length; i++)
            {
                int index = i;
                var b = new Button
                {
                    Style = (Style)FindResource("Btn"), BorderBrush = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Left, MinWidth = Math.Max(170, at.ActualWidth), Padding = new Thickness(8, 3, 14, 3),
                    Content = new TextBlock { Text = (i == cur ? "> " : "  ") + p.Labels[i], Foreground = i == cur ? Ink.Accent : Ink.Text, FontWeight = i == cur ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Left }
                };
                b.Click += (s, ev) => { PickPop.IsOpen = false; Choose(what, index); };
                PickHost.Children.Add(b);
                made.Add(b);
            }
            return made;
        }

        // While RENAME or UNDO runs, the plan must not change under it: no choice is taken then.
        internal void Choose(string what, int index)
        {
            if (busy) { PickPop.IsOpen = false; return; }
            Pick p = PickOf(what);
            if (p == null || index < 0 || index >= p.Labels.Length) return;
            p.Set(index);
            ShowRules();
            Replan();
        }

        // ------------------------------------------------------------------------------------------------ the plan

        // the new name of every line, worked out again from what is on the disk and what is chosen
        internal void Replan()
        {
            if (busy) return;           // the run reads the names this would rewrite: it plans again when it is over
            foreach (Row r in Rows) r.WasShown = "";        // a mark from a refused RENAME lasts until the list changes
            // ("unseen" is NOT cleared here: only a refusal that was shown clears it)
            List<Item> items = Rows.Select(r => r.It).ToList();
            if (rules.Has(Rules.Date) && rules.DateOf == "taken" && fakeNames == null) ReadTaken(items);
            Func<string, ICollection<string>> src = fakeNames ?? (d =>
            {
                HashSet<string> s;
                if (!names.TryGetValue(d, out s)) names[d] = s = Paths.NamesIn(d);
                return s;
            });
            Planner.Plan(items, rules, src);
            foreach (Row r in Rows) r.Refresh();
            Buttons();
            ShowNotes();
        }

        // the list looked at afresh: what the folders hold may have changed while the window was not in front
        // away: the window just came back to the front. If the list changes then, he has not seen it yet: the changed
        // lines are marked, and the next RENAME is refused once with the reason (it would not be the plan he looked at).
        internal void LookAgain(bool away = false)
        {
            if (busy) return;
            var shown = Rows.ToDictionary(r => r, r => Shown(r.It));
            var said = Rows.ToDictionary(r => r, r => r.New);
            names.Clear();
            List<string> gone = DropGone();
            latestUndo = UndoLog.Latest();
            Replan();
            if (!away) return;
            List<Row> changed = Rows.Where(r => shown.ContainsKey(r) && Shown(r.It) != shown[r]).ToList();
            if (gone.Count == 0 && changed.Count == 0)
            {
                if (unseen.Length > 0) Say(2, Lang.F("{0}: look at the list before RENAME", unseen));      // still not looked at
                return;
            }
            foreach (Row r in changed) { r.WasShown = said[r]; r.Refresh(); }
            unseen = Describe(gone, changed);
            unseenNames = changed.Count > 0;
            Say(2, Lang.F("{0}: look at the list before RENAME", unseen));
        }

        string unseen = "";                 // what changed while the window was away, not yet looked at ("" = nothing), in words
        bool unseenNames;                   // ... and whether new names were among it (not only files gone)

        static string Describe(List<string> gone, List<Row> changed)
        {
            string what = gone.Count == 1 ? Lang.F("1 file is no longer there ({0})", gone[0])
                        : gone.Count > 1 ? Lang.F("{0} files are no longer there ({1})", Lang.Count(gone.Count), string.Join(", ", gone.Take(3)) + (gone.Count > 3 ? " …" : ""))
                        : Lang.N(changed.Count, "1 line changed since the list was made", "{0} lines changed since the list was made", Lang.Count(changed.Count));
            if (gone.Count == 0 && changed.Any(r => r.It.Problem.Length > 0)) what = Lang.F("{0} (a name is taken now)", what);
            return changed.Count > 0 ? Lang.F("{0}: the names changed", what) : what;
        }

        void ReadTaken(List<Item> items)
        {
            List<Item> todo = items.Where(i => i.State == State.Fresh && !i.TakenRead && !i.IsFolder).ToList();
            if (todo.Count == 0) return;
            if (todo.Count > 400) Mouse.OverrideCursor = Cursors.Wait;
            try { foreach (Item i in todo) { i.OnlineOnly = Reader.OnlineOnly(i.Full); i.Taken = Reader.Taken(i.Full); i.TakenRead = true; } }
            finally { Mouse.OverrideCursor = null; }
        }

        // lines whose file is gone leave the list (nothing on the disk is touched)
        internal List<string> DropGone(bool quiet = false)
        {
            if (fakeNames != null) return new List<string>();
            List<Row> gone = Rows.Where(r => r.It.State == State.Fresh && !Native.Exists(r.It.Full)).ToList();
            foreach (Row r in gone) Rows.Remove(r);
            if (gone.Count > 0 && !quiet) Say(0, gone.Count == 1 ? Lang.F("'{0}' is no longer there: its line left the list", gone[0].It.Name) : Lang.F("{0} lines left the list: their files are no longer there", Lang.Count(gone.Count)));
            return gone.Select(r => r.It.Name).ToList();
        }

        // what a line shows: if any of it differs when RENAME is pressed, the list is not what he looked at
        static string Shown(Item i) { return i.State + "|" + i.Full + "|" + i.NewName + "|" + i.Problem + "|" + i.Changes; }

        void Buttons()
        {
            int will = 0, stay = 0, probs = 0, done = 0, failed = 0, folders = 0;
            bool twins = false;
            foreach (Row r in Rows)
            {
                Item i = r.It;
                if (i.IsFolder) folders++;
                if (i.State == State.Done) done++;
                else if (i.State == State.Failed) failed++;
                else if (i.Problem.Length > 0) { probs++; if (i.Why == Planner.TwiceId) twins = true; }
                else if (i.Changes) will++;
                else stay++;
            }
            GoBtn.Content = will > 0 ? Lang.F("[ RENAME {0} ]", Lang.Count(will)) : Lang.T("[ RENAME ]");
            GoBtn.IsEnabled = !busy && will > 0;
            UndoBtn.IsEnabled = !busy && (latestUndo.Length > 0 || demoUndo);
            AgainBtn.Visibility = done + failed > 0 && !busy ? Visibility.Visible : Visibility.Collapsed;
            HeadBtns.IsEnabled = Options.IsEnabled = Strip.IsEnabled = !busy;
            UpBtn.IsEnabled = DownBtn.IsEnabled = List.SelectedItems.Count > 0;
            EmptyHint.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Strip.Visibility = Rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string n = Lang.Count(Rows.Count);
            ListLegend.Text = Rows.Count == 0 ? Lang.T("files") : folders == 0 ? Lang.F("files ({0})", n) : folders == Rows.Count ? Lang.F("folders ({0})", n) : Lang.F("files and folders ({0})", n);
            // the tag: what is going on, or how the last run ended while its lines are on the list
            StateTag.Text = busy ? Lang.T(busyWhat) : failed > 0 ? Lang.T("[ done, with problems ]") : done > 0 ? Lang.T("[ done ]") : Lang.T("[ idle ]");
            StateTag.Foreground = busy ? Ink.Accent : failed > 0 ? Ink.Amber : done > 0 ? Ink.Go : Ink.Dim;

            // the count line: each part in its own colour (amber only for what cannot go)
            CountText.Inlines.Clear();
            Action<string, Brush> part = (text, ink) =>
            {
                if (CountText.Inlines.Count > 0) CountText.Inlines.Add(new Run("  \u00B7  ") { Foreground = Ink.Faint });
                CountText.Inlines.Add(new Run(text) { Foreground = ink });
            };
            if (will > 0) part(CountGets(will), Ink.Dim);
            if (stay > 0) part(Lang.N(stay, "{0} stays as it is", "{0} stay as they are", Lang.Count(stay)), Ink.Dim);
            if (probs > 0) part(Lang.F("{0} cannot be renamed", Lang.Count(probs)), Ink.Amber);
            if (done > 0) part(CountRenamed(done), Ink.Go);
            if (failed > 0) part(Lang.F("{0} not renamed", Lang.Count(failed)), Ink.Amber);
            if (twins && !rules.Numbered(Rows.Count) && !rules.Has(Rules.Random)) Say(0, Lang.T("several lines would get the same name: add <number>, and each gets its own"));
        }

        // parts of the count line (also what a test expects)
        internal static string CountGets(int n) { return Lang.N(n, "{0} gets a new name", "{0} get a new name", Lang.Count(n)); }
        internal static string CountRenamed(int n) { return Lang.F("{0} renamed", Lang.Count(n)); }

        void OnSelection(object sender, SelectionChangedEventArgs e)
        {
            UpBtn.IsEnabled = DownBtn.IsEnabled = List.SelectedItems.Count > 0 && !busy;
        }

        // ------------------------------------------------------------------------------------------------ the list

        // typed: the paths come from text (pasted): spaces around them are not part of them. Dropped, picked and
        // listed paths are taken exactly as they are (a name can end in a space).
        public int AddPaths(IEnumerable<string> paths, bool typed = false)
        {
            if (busy) return 0;
            var known = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
            foreach (Row r in Rows) known[r.It.Full] = r;
            var fresh = new List<Item>();
            int twice = 0, gone = 0, back = 0;
            string lastGone = "";
            foreach (string raw in paths ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("--")) continue;
                string p = Paths.Clean(raw, typed);
                Row old;
                if (p.Length > 0 && known.TryGetValue(p, out old))
                {
                    if (old == null) { twice++; continue; }
                    if (old.It.State == State.Fresh) twice++;
                    else { old.It.State = State.Fresh; old.It.Was = ""; old.It.Error = ""; back++; }
                    continue;
                }
                Item it = p.Length > 0 ? Reader.Read(p) : null;
                if (it == null) { gone++; lastGone = raw.Trim().Trim('"'); continue; }
                known[p] = null;
                fresh.Add(it);
            }
            // a new batch begins: the lines that are done leave the list
            if (fresh.Count > 0) foreach (Row r in Rows.Where(r => r.It.State == State.Done).ToList()) Rows.Remove(r);
            fresh.Sort((a, b) => Native.StrCmpLogicalW(a.Name, b.Name));
            foreach (Item it in fresh) Rows.Add(new Row(it) { Seq = ++seq });
            if (fresh.Count > 0 && sort != "added" && sort != "hand") ApplySort(false);
            names.Clear();
            Replan();

            var said = new List<string>();
            if (fresh.Count > 0) said.Add(Lang.N(fresh.Count, "added {0} line", "added {0} lines", Lang.Count(fresh.Count)));
            if (back > 0) said.Add(Lang.N(back, "{0} line is ready to be renamed again", "{0} lines are ready to be renamed again", Lang.Count(back)));
            if (twice > 0) said.Add(Lang.N(twice, "{0} was already in the list", "{0} were already in the list", Lang.Count(twice)));
            if (gone > 0) said.Add(gone == 1 ? Lang.F("not found, or not something to rename: {0}", lastGone) : Lang.F("{0} were not found", Lang.Count(gone)));
            if (said.Count > 0) Say(gone > 0 && fresh.Count == 0 ? 2 : 0, string.Join("  \u00B7  ", said));
            return fresh.Count;
        }

        public void AddFromCommandLine(string[] args)
        {
            if (args != null && args.Length > 0) AddPaths(args);
        }

        void ApplySort(bool replan = true)
        {
            Comparer<string> natural = Comparer<string>.Create((a, b) => Native.StrCmpLogicalW(a, b));
            IEnumerable<Row> sorted;
            switch (sort)
            {
                case "name": sorted = Rows.OrderBy(r => r.It.Name, natural).ThenBy(r => r.It.Folder, natural); break;
                case "old": sorted = Rows.OrderBy(r => r.It.Changed).ThenBy(r => r.It.Name, natural); break;
                case "new": sorted = Rows.OrderByDescending(r => r.It.Changed).ThenBy(r => r.It.Name, natural); break;
                case "small": sorted = Rows.OrderBy(r => r.It.Size).ThenBy(r => r.It.Name, natural); break;
                case "big": sorted = Rows.OrderByDescending(r => r.It.Size).ThenBy(r => r.It.Name, natural); break;
                default: sorted = Rows.OrderBy(r => r.Seq); break;
            }
            List<Row> list = sorted.ToList();
            if (!list.SequenceEqual(Rows))
            {
                Rows.Clear();
                foreach (Row r in list) Rows.Add(r);
            }
            if (replan) Replan();
        }

        void OnUp(object sender, RoutedEventArgs e) { MoveSelected(-1); }
        void OnDown(object sender, RoutedEventArgs e) { MoveSelected(1); }

        // the selected lines one place up or down: the numbers follow the list
        internal void MoveSelected(int by)
        {
            if (busy) return;
            List<Row> sel = List.SelectedItems.Cast<Row>().ToList();
            if (sel.Count == 0) return;
            List<int> idx = sel.Select(r => Rows.IndexOf(r)).OrderBy(i => i).ToList();
            if (by < 0)
            {
                if (idx[0] == 0) return;
                foreach (int i in idx) Rows.Move(i, i - 1);
            }
            else
            {
                if (idx[idx.Count - 1] == Rows.Count - 1) return;
                for (int k = idx.Count - 1; k >= 0; k--) Rows.Move(idx[k], idx[k] + 1);
            }
            foreach (Row r in sel) if (!List.SelectedItems.Contains(r)) List.SelectedItems.Add(r);
            sort = "hand";
            SortBtn.Content = LabelOf("sort");
            Replan();
            List.ScrollIntoView(sel[by < 0 ? 0 : sel.Count - 1]);
        }

        void OnRemove(object sender, RoutedEventArgs e)
        {
            var row = ((FrameworkElement)sender).DataContext as Row;
            if (row == null || busy) return;
            Rows.Remove(row);
            Replan();
        }

        internal void RemoveSelected()
        {
            if (busy) return;
            List<Row> sel = List.SelectedItems.Cast<Row>().ToList();
            if (sel.Count == 0) return;
            foreach (Row r in sel) Rows.Remove(r);
            Replan();
            Say(0, sel.Count == 1 ? Lang.T("1 line off the list (its file is not touched)") : Lang.F("{0} lines off the list (their files are not touched)", Lang.Count(sel.Count)));
        }

        void OnInside(object sender, RoutedEventArgs e)
        {
            var row = ((FrameworkElement)sender).DataContext as Row;
            if (row != null) Inside(row);
        }

        // a folder's line is swapped for the files right inside it
        internal void Inside(Row row)
        {
            if (busy || !row.It.IsFolder) return;
            List<string> files = Reader.FilesIn(row.It.Full);
            if (files.Count == 0) { Say(0, Lang.F("there are no files right inside '{0}' (only folders, or nothing)", row.It.Name)); return; }
            var known = new HashSet<string>(Rows.Select(r => r.It.Full), StringComparer.OrdinalIgnoreCase);
            int at = Rows.IndexOf(row), added = 0;
            Rows.Remove(row);
            foreach (string f in files)
            {
                if (known.Contains(f)) continue;
                Item it = Reader.Read(f);
                if (it == null) continue;
                Rows.Insert(at + added, new Row(it) { Seq = ++seq });
                added++;
            }
            names.Clear();
            Replan();
            Say(0, Lang.N(added, "'{1}' was swapped for the {0} file inside it", "'{1}' was swapped for the {0} files inside it", Lang.Count(added), row.It.Name));
        }

        void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Lang.T("files to rename"), CheckFileExists = true };
            if (d.ShowDialog(this) == true) AddPaths(d.FileNames);
        }

        void OnAddFolder(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = Lang.T("folders to rename (a folder's line can be swapped for the files inside it)") };
            if (d.ShowDialog(this) == true) AddPaths(d.FolderNames);
        }

        void OnPaste(object sender, RoutedEventArgs e) { Paste(); }

        internal void Paste()
        {
            if (busy) return;
            try
            {
                Pasted got = clip();
                if (got == null || got.Paths.Count == 0) { Say(0, Lang.T("nothing to paste: copy files or folders in Explorer first, or copy a path")); return; }
                AddPaths(got.Paths, got.Typed);
            }
            catch (Exception ex) { Say(2, Lang.F("could not read the clipboard: {0}", ex.Message)); }
        }

        void OnClear(object sender, RoutedEventArgs e) { Clear(); }

        internal void Clear()
        {
            if (busy) return;
            List<Row> done = Rows.Where(r => r.It.State == State.Done).ToList();
            if (done.Count > 0 && done.Count < Rows.Count) foreach (Row r in done) Rows.Remove(r);
            else Rows.Clear();
            Replan();
            Say(0, Rows.Count == 0 ? "" : Lang.T("the finished lines are off the list"));
        }

        void OnFilesDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnFilesDrop(object sender, DragEventArgs e)
        {
            if (busy) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) AddPaths(paths);
            e.Handled = true;
        }

        // ------------------------------------------------------------------------------------------------ doing it

        void OnGo(object sender, RoutedEventArgs e) { var _ = Go(); }
        void OnUndo(object sender, RoutedEventArgs e) { var _ = UndoLast(); }
        void OnAgain(object sender, RoutedEventArgs e) { Again(); }

        // A press on RENAME or UNDO that did something (a refusal, a question, a run) makes that button deaf for 1 s:
        // the second click of a double-click, or a key held down, must never do what the first one refused or asked.
        DateTime goQuiet = DateTime.MinValue, undoQuiet = DateTime.MinValue;
        internal Func<DateTime> clock = () => DateTime.UtcNow;      // a test gives its own

        internal async Task<RunResult> Go()
        {
            if (busy || clock() < goQuiet) return null;
            try { return await GoNow(); }
            finally { goQuiet = clock().AddSeconds(1); }
        }

        async Task<RunResult> GoNow()
        {
            PickPop.IsOpen = false;
            // RENAME only ever carries out exactly the plan on screen. It is made again from what the disk holds this
            // very moment; if anything differs (a file gone, a name taken meanwhile, a number that got shorter ...),
            // nothing is renamed: the changed lines are marked and he looks again.
            string away = unseen;
            bool awayNames = unseenNames;
            var shown = Rows.ToDictionary(r => r, r => Shown(r.It));
            var said = Rows.ToDictionary(r => r, r => r.New);
            names.Clear();
            List<string> gone = DropGone(true);
            Replan();
            List<Row> changed = Rows.Where(r => shown.ContainsKey(r) && Shown(r.It) != shown[r]).ToList();
            if (gone.Count > 0 || changed.Count > 0)
            {
                foreach (Row r in changed) { r.WasShown = said[r]; r.Refresh(); }
                unseen = "";            // this refusal is shown: what changed is in front of him now
                Say(2, Refused(Describe(gone, changed), changed.Count > 0));
                return null;
            }
            if (away.Length > 0)
            {
                // the list changed while the window was away and this is the first press since: he has not seen it
                unseen = "";
                Say(2, Refused(away, awayNames));
                return null;
            }
            List<Item> items = Rows.Select(r => r.It).ToList();
            int will = items.Count(i => i.State == State.Fresh && i.Changes && i.Problem.Length == 0);
            if (will == 0) { Say(0, Rows.Count == 0 ? Lang.T("nothing in the list yet") : Lang.T("no line gets a new name")); return null; }
            busy = true;
            busyWhat = Lang.K("[ renaming ]");
            Buttons();
            ShowProgress(0, will);
            RunResult res = null;
            string err = "", made = "";
            int breakAfter = logBreakAfter, every = Math.Max(1, will / 200);
            await Task.Run(() =>
            {
                try
                {
                    // no record of the renames = no undo: then nothing is renamed at all
                    using (UndoLog log = UndoLog.Start())
                    {
                        made = log.File;
                        log.BreakAfter = breakAfter;
                        res = Runner.Apply(items, log, (n, of) =>
                        {
                            if (n % every != 0 && n != of) return;
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!busy) return;
                                ShowProgress(n, of);
                                if (of >= 100) Say(0, Lang.F("renaming {0} of {1}", Lang.Count(n), Lang.Count(of)));
                            }));
                        });
                    }
                }
                catch (Exception ex) { err = ex.Message; }
            });
            busy = false;
            ShowProgress(-1, 0);
            if (made.Length > 0) mine.Add(made);
            names.Clear();
            undoAsked = "";
            latestUndo = UndoLog.Latest();
            Replan();
            Flash();
            if (res == null) { Say(2, Lang.F("nothing was renamed and no file was touched: the undo list could not be saved ({0}). free some space on the drive, then press RENAME again", err)); return null; }
            string first = items.Where(i => i.State == State.Done).Select(i => i.Full).FirstOrDefault() ?? "";
            string text;
            if (res.LogProblem.Length > 0)
            {
                // the record broke in mid-run: what was renamed before it is written down and can be undone
                text = res.Done == 0 ? Lang.F("nothing was renamed: the undo list could not be saved ({0})", res.LogProblem)
                     : Lang.F("the undo list could not be saved ({0}): {1} renamed before it stopped, UNDO puts those back", res.LogProblem, Lang.Count(res.Done));
                Say(2, text + (first.Length > 0 ? "  \u00B7  " + Lang.T("click to show") : ""), first);
                return res;
            }
            if (res.Done > 0) Remember(rules.Pattern);
            text = FilesRenamed(res.Done);
            if (res.Failed > 0) text += "  \u00B7  " + Lang.F("{0} could not be renamed: their lines say why", Lang.Count(res.Failed));
            if (res.Done > 0) text += "  \u00B7  " + Lang.T("click to show") + "  \u00B7  " + Lang.T("UNDO puts the old names back");
            Say(res.Failed > 0 ? 2 : 1, text, first);
            return res;
        }

        internal static string FilesRenamed(int n) { return Lang.N(n, "{0} file renamed", "{0} files renamed", Lang.Count(n)); }

        // RENAME refused because the list is not what he looked at. what: Describe(...); names: new names are among it
        static string Refused(string what, bool names)
        {
            return names ? Lang.F("{0}, so nothing was renamed: check the new names, then press RENAME again", what)
                         : Lang.F("{0}, so nothing was renamed: check the list, then press RENAME again", what);
        }

        // the taskbar button shows how far a long rename is (-1 = no more)
        internal void ShowProgress(int n, int of)
        {
            try
            {
                if (n < 0 || of <= 0) { Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None; return; }
                Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal;
                Taskbar.ProgressValue = Math.Max(0, Math.Min(1, n / (double)of));
            }
            catch { }
        }

        // the end of a run while the window is not in front: its taskbar button blinks until it is looked at
        void Flash()
        {
            if (testing) return;
            try { if (!IsActive) Native.FlashUntilFront(new WindowInteropHelper(this).Handle); } catch { }
        }

        // sure = the question about an older rename was answered (a second press)
        internal async Task<UndoResult> UndoLast(bool sure = false)
        {
            if (busy || clock() < undoQuiet) return null;
            try { return await UndoNow(sure); }
            finally { undoQuiet = clock().AddSeconds(1); }
        }

        async Task<UndoResult> UndoNow(bool sure)
        {
            PickPop.IsOpen = false;
            string file = UndoLog.Latest();
            latestUndo = file;
            if (file.Length == 0) { Buttons(); Say(0, Lang.T("nothing to undo")); return null; }
            DateTime when;
            List<Step> steps;
            try { steps = UndoLog.Read(file, out when); }
            catch (Exception ex) { Say(2, Lang.F("the undo list of the last rename could not be read ({0}): nothing was touched", ex.Message)); return null; }
            int count = steps.Count(s => !Paths.Name(s.To).Contains(Runner.SpareTag));
            // a rename from before this window was opened: say which one it is, and do it on the second press
            if (!mine.Contains(file) && undoAsked != file && !sure)
            {
                undoAsked = file;
                // plainly whose run it is: not this window's
                Say(1, UndoQuestion(count, when));
                return null;
            }
            busy = true;
            busyWhat = Lang.K("[ putting back ]");
            Buttons();
            List<Item> items = Rows.Select(r => r.It).ToList();
            UndoResult res = null;
            string err = "";
            await Task.Run(() => { try { res = Runner.Undo(steps, items); } catch (Exception ex) { err = ex.Message; } });
            busy = false;
            undoAsked = "";
            // all back: the record is marked undone. Some not back: the record keeps only those, so UNDO offers them again
            bool kept = res == null || UndoLog.Settle(file, res, when);
            names.Clear();
            latestUndo = UndoLog.Latest();
            Replan();
            if (res == null) { Say(2, Lang.F("undo stopped: {0}", err)); return null; }
            // whatever did not go back is said, never dropped in silence
            string text = NamesBack(res.Back);
            Func<List<string>, string> some = l => string.Join(", ", l.Take(3).Select(x => "'" + x + "'")) + (l.Count > 3 ? " \u2026" : "");
            if (res.Replaced.Count == 1) text += "  \u00B7  " + Lang.F("{0} was saved again or replaced since: press UNDO again to put its old name back too", some(res.Replaced));
            else if (res.Replaced.Count > 1) text += "  \u00B7  " + Lang.F("{0} were saved again or replaced since ({1}): press UNDO again to put their old names back too", Lang.Count(res.Replaced.Count), some(res.Replaced));
            if (res.Gone.Count > 0) text += "  \u00B7  " + Lang.N(res.Gone.Count, "{0} is no longer there: {1}", "{0} are no longer there: {1}", Lang.Count(res.Gone.Count), string.Join(", ", res.Gone.Take(3)) + (res.Gone.Count > 3 ? " \u2026" : ""));
            if (res.Waiting > 0)
            {
                text += "  \u00B7  " + Lang.N(res.Waiting, "{0} could not go back yet: press UNDO again when it is free", "{0} could not go back yet: press UNDO again when they are free", Lang.Count(res.Waiting));
                string why = res.WaitNotes.FirstOrDefault() ?? res.Notes.FirstOrDefault();
                if (why != null) text += "  (" + why + ")";
            }
            if (res.Left.Count > 0 && !kept) text += "  \u00B7  " + Lang.T("the undo list could not be changed");
            Say(res.Left.Count + res.Gone.Count + res.NotBack > 0 ? 2 : 1, text);
            return res;
        }

        internal static string NamesBack(int n) { return Lang.N(n, "{0} old name is back", "{0} old names are back", Lang.Count(n)); }

        // the question before undoing a run this window did not make: whose run, and when (month names in the language)
        internal static string UndoQuestion(int count, DateTime when)
        {
            string hm = when.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            return when.Date == DateTime.Today
                ? Lang.N(count, "UNDO would put back {0} name that another Renamer window changed at {1}: press UNDO again", "UNDO would put back {0} names that another Renamer window changed at {1}: press UNDO again", Lang.Count(count), hm)
                : Lang.N(count, "UNDO would put back {0} name that another Renamer window changed on {2} at {1}: press UNDO again", "UNDO would put back {0} names that another Renamer window changed on {2} at {1}: press UNDO again", Lang.Count(count), hm, when.ToString("d MMM", Lang.Culture));
        }

        // the lines that are done (or failed) become lines to rename again, under the names they have now
        internal void Again()
        {
            if (busy) return;
            foreach (Row r in Rows) if (r.It.State != State.Fresh) { r.It.State = State.Fresh; r.It.Was = ""; r.It.Error = ""; r.It.Random = ""; }
            names.Clear();
            DropGone();
            Replan();
        }

        // the window came back to the front: the list is looked at again (a test calls this itself)
        internal void CameToFront() { LookAgain(true); }

        // ---- the last names used, brought back with up / down in the name box (recall only: nothing is renamed)
        int recallAt = -1;

        void Remember(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) || set == null) return;
            set.Recent.RemoveAll(x => x == pattern);
            set.Recent.Insert(0, pattern);
            if (set.Recent.Count > 20) set.Recent.RemoveRange(20, set.Recent.Count - 20);
            recallAt = -1;
            set.Save();
        }

        // step 1 = an older name, -1 = a newer one (past the newest: the box empties)
        internal void Recall(int step)
        {
            if (busy || set == null || set.Recent.Count == 0) return;
            int at = Math.Max(-1, Math.Min(set.Recent.Count - 1, recallAt + step));
            recallAt = at;
            PatternBox.Text = at < 0 ? "" : set.Recent[at];
            PatternBox.CaretIndex = PatternBox.Text.Length;
            Say(0, at < 0 ? "" : Lang.F("an earlier name ({0} of {1}): nothing is renamed until RENAME", at + 1, set.Recent.Count));
        }

        // ---- a line: double-click opens the file, right-click has the same lines as in every tool

        static Row RowOf(object sender) { return (sender as FrameworkElement)?.DataContext as Row; }

        void OnRowDouble(object sender, MouseButtonEventArgs e)
        {
            Row row = RowOf(sender);
            if (row == null) return;
            e.Handled = true;
            OpenRow(row);
        }

        internal void OpenRow(Row row)
        {
            if (!Native.Exists(row.It.Full)) { Say(0, Lang.F("'{0}' is no longer there", row.It.Name)); return; }
            try { open(row.It.Full); }
            catch (Exception ex) { Say(2, Lang.F("'{0}' could not be opened ({1}): open it from its folder", row.It.Name, ex.Message)); }
        }

        internal void ShowInFolder(Row row)
        {
            if (!Native.Exists(row.It.Full)) { Say(0, Lang.F("'{0}' is no longer there", row.It.Name)); return; }
            try { reveal(row.It.Full); } catch (Exception ex) { Say(2, Lang.F("explorer could not be opened ({0})", ex.Message)); }
        }

        void OnRowRight(object sender, MouseButtonEventArgs e)
        {
            Row row = RowOf(sender);
            if (row == null) return;
            if (!List.SelectedItems.Contains(row)) { List.SelectedItems.Clear(); List.SelectedItems.Add(row); }
            LineMenu(row).IsOpen = true;
            e.Handled = true;
        }

        // right-click on a line, the same in every tool: show in folder, copy path, remove, then the Renamer's own line
        internal ContextMenu LineMenu(Row row)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("Menu"), PlacementTarget = List, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            Func<string, string, Action, bool, MenuItem> item = (text, keys, act, on) =>
            {
                var mi = new MenuItem { Header = text, InputGestureText = keys, IsEnabled = on, Style = (Style)FindResource("MenuLine") };
                mi.Click += (s, ev) => act();
                menu.Items.Add(mi);
                return mi;
            };
            item(Lang.T("open"), Lang.T("double-click"), () => OpenRow(row), true);
            item(Lang.T("show in folder"), "shift+enter", () => ShowInFolder(row), true);
            item(Lang.T("copy path"), "ctrl+c", CopySelected, true);
            item(Lang.T("remove from the list"), "del", RemoveSelected, !busy);
            if (row.It.IsFolder && row.It.State == State.Fresh)
            {
                menu.Items.Add(new Separator { Style = (Style)FindResource("MenuGap") });
                item(Lang.T("the files inside"), "", () => Inside(row), !busy);
            }
            return menu;
        }

        // ---- the list shows whole lines only (F2): its height is cut to a whole number of lines
        internal const double LineHeight = 32;

        void OnListArea(object sender, SizeChangedEventArgs e)
        {
            double room = ListArea.ActualHeight - (Strip.Visibility == Visibility.Visible ? Strip.ActualHeight : 0);
            if (room <= 0) return;
            List.Height = Math.Max(LineHeight, Math.Floor(room / LineHeight) * LineHeight);
        }

        // ------------------------------------------------------------------------------------------------ keys, closing

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = typingNow();
            ModifierKeys m = modifiersNow();
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.Escape) { if (PickPop.IsOpen) PickPop.IsOpen = false; else if (!typing) List.UnselectAll(); return; }
            if (busy) return;
            if (m == ModifierKeys.None && (k == Key.Up || k == Key.Down) && onBox()) { Recall(k == Key.Up ? 1 : -1); e.Handled = true; return; }
            if (m == ModifierKeys.Shift && k == Key.Enter && !typing && List.SelectedItems.Count > 0) { ShowInFolder(List.SelectedItems.Cast<Row>().First()); e.Handled = true; return; }
            if (m == ModifierKeys.None && k == Key.F5) { int had = Rows.Count; LookAgain(); if (Rows.Count == had) Say(0, Lang.T("the files were read again")); e.Handled = true; }
            else if (m == ModifierKeys.Control && k == Key.O) { OnAddFiles(null, null); e.Handled = true; }
            else if (m == (ModifierKeys.Control | ModifierKeys.Shift) && k == Key.O) { OnAddFolder(null, null); e.Handled = true; }
            else if (m == ModifierKeys.Control && k == Key.Enter) { if (!isRepeat(e)) { var _ = Go(); } e.Handled = true; }
            else if (m == ModifierKeys.Alt && k == Key.Up) { MoveSelected(-1); e.Handled = true; }
            else if (m == ModifierKeys.Alt && k == Key.Down) { MoveSelected(1); e.Handled = true; }
            else if (typing) return;
            else if (m == ModifierKeys.Control && k == Key.V) { Paste(); e.Handled = true; }
            else if (m == ModifierKeys.Control && k == Key.Z) { if (!isRepeat(e)) { var _ = UndoLast(); } e.Handled = true; }
            else if (m == ModifierKeys.Control && k == Key.A) { List.SelectAll(); e.Handled = true; }
            else if (m == ModifierKeys.Control && k == Key.C && List.SelectedItems.Count > 0) { CopySelected(); e.Handled = true; }
            else if (m == ModifierKeys.None && k == Key.Delete) { RemoveSelected(); e.Handled = true; }
        }

        // ctrl+c on the list: the paths of the selected lines, in the order of the list
        internal void CopySelected()
        {
            var sel = new HashSet<Row>(List.SelectedItems.Cast<Row>());
            List<string> paths = Rows.Where(sel.Contains).Select(r => r.It.Full).ToList();
            if (paths.Count == 0) return;
            try
            {
                copyText(string.Join("\r\n", paths));
                Say(0, paths.Count == 1 ? Lang.T("copied the path of 1 line") : Lang.F("copied the paths of {0} lines", Lang.Count(paths.Count)));
            }
            catch (Exception ex) { Say(2, Lang.F("could not copy: {0}", ex.Message)); }
        }

        void OnActivated(object sender, EventArgs e)
        {
            if (testing || busy || !IsLoaded) return;
            CameToFront();
        }

        internal void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (busy) { e.Cancel = true; Say(0, Lang.T("the renaming is being finished first: one moment")); return; }
            if (set == null) return;
            RememberPlace();
            set.Save();
        }

        // ------------------------------------------------------------------------------------------------ pictures of the window, tests

        void OffScreen()
        {
            testing = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
            // a window that can never come to the front, nor be reached with alt+tab: whatever he does on the PC
            // meanwhile, the test window gets no keyboard focus and takes none from him
            Native.NeverActive(new WindowInteropHelper(this).Handle);
            // the keys a test sends are judged on what the TEST says, not on the real keyboard (he may hold alt)
            modifiersNow = () => ModifierKeys.None;
            typingNow = () => false;
            boxHasKeys = () => false;
            onBox = () => false;
            DateTime t0 = DateTime.UtcNow;
            int ticks = 0;
            clock = () => t0.AddSeconds(2 * ++ticks);
        }

        // made-up lines: a picture of the window must not show anything from this PC
        void LoadDemo(string state)
        {
            set = new Settings { Frozen = true };
            const string dir = @"D:\Photos\2024 summer";
            var made = new List<string>();
            Action<string, long, int> add = (name, size, day) =>
            {
                made.Add(name);
                Rows.Add(new Row(new Item { Full = dir + "\\" + name, Size = size, Changed = new DateTime(2024, 7, day, 10 + day % 9, 12 + day, 0), Made = new DateTime(2024, 7, day) }) { Seq = ++seq });
            };
            for (int i = 0; i < 9; i++) add("IMG_" + (2041 + i) + ".JPG", 4200000 + i * 310000, 3 + i);
            add("clip at the beach.MOV", 184000000, 6);
            add("MVI_0007.MP4", 96000000, 9);
            add("list of places.txt", 3100, 12);
            fakeNames = d => made.Concat(new[] { "beach_03.jpg", "old" }).ToList();
            if (state == "more")
            {
                more = true;
                rules = new Rules { Pattern = "<date> <name>", Find = "IMG_", With = "", Letters = Letters.Lower, Ending = Ending.Lower };
                Say(0, Lang.N(12, "added {0} line", "added {0} lines", Lang.Count(12)));
            }
            else
            {
                rules = new Rules { Pattern = "beach_<number>", NumberDigits = 2, Ending = Ending.Lower };
                Say(0, Lang.N(12, "added {0} line", "added {0} lines", Lang.Count(12)));
            }
            ShowRules();
            Replan();
            if (state == "done")
            {
                foreach (Row r in Rows)
                {
                    Item i = r.It;
                    if (!(i.Changes && i.Problem.Length == 0)) continue;
                    i.Was = i.Name;
                    i.Full = i.Target;
                    i.State = State.Done;
                }
                demoUndo = true;
                Replan();
                Say(1, FilesRenamed(11) + "  \u00B7  " + Lang.T("click to show") + "  \u00B7  " + Lang.T("UNDO puts the old names back"));
            }
        }

        public void Shot(string png, string state)
        {
            OffScreen();
            if (state != "empty") LoadDemo(state);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 0;
                try
                {
                    UpdateLayout();
                    const double scale = 1.25;
                    var bmp = new RenderTargetBitmap((int)(Root.ActualWidth * scale), (int)(Root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(Root);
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

        static string Listing(string dir)
        {
            return string.Join("|", Directory.GetFileSystemEntries(dir).Select(Paths.Name).Where(n => n != TestFolder.Mark).OrderBy(n => n, StringComparer.Ordinal));
        }

        // Renamer.exe --uitest <folder> <resultFile> : the real window, off screen, with real files
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            Func<string> news = () => string.Join("|", Rows.Select(r => r.New));
            Action<ButtonBase> click = b => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Func<UIElement, bool> shown = e => e.Visibility == Visibility.Visible;
            // the texts a test expects go through Lang, so the same steps prove the window in every language
            Func<string, bool> pressAgain = s => s.EndsWith(Refused("", true)) || s.EndsWith(Refused("", false));
            try
            {
                string W = Path.GetFullPath(folder);
                TestFolder.Fresh(W);
                Func<string, string> P = n => Path.Combine(W, n);
                AppPaths.Use(P("data"));
                set = Settings.Load();
                OffScreen();
                latestUndo = UndoLog.Latest();
                Buttons();
                string A = P("photos");
                Directory.CreateDirectory(A);
                for (int i = 1; i <= 6; i++) File.WriteAllText(Path.Combine(A, "IMG_" + (2040 + i) + ".JPG"), new string('x', i * 100));
                File.WriteAllText(Path.Combine(A, "notes.txt"), "notes");
                await Task.Delay(50);

                check("an empty window: one box to type in, four pieces to add, a few examples under it; nothing else on top, nothing to rename, nothing to undo",
                    shown(EmptyHint) && !GoBtn.IsEnabled && !UndoBtn.IsEnabled && !shown(MoreRows) && !shown(NumberRow) && !shown(RandomRow) && !shown(DateRow) && !shown(Strip) && !shown(FieldNote)
                    && (string)GoBtn.Content == Lang.T("[ RENAME ]") && PatternBox.Text == "" && ExampleText.Contains(Lang.T("holiday_<number>")), ExampleText);

                int added = AddPaths(Directory.GetFiles(A));
                check("files dropped in: one line each, in the order Explorer shows them, and with nothing typed every line 'stays as it is'",
                    added == 7 && Rows.Count == 7 && Rows[0].Old == "IMG_2041.JPG" && Rows[6].Old == "notes.txt" && Rows.All(r => r.New == Lang.T("stays as it is")) && !GoBtn.IsEnabled && ListLegend.Text == Lang.F("files ({0})", 7)
                    && !shown(EmptyHint) && CountWords.Contains(Lang.N(7, "{0} stays as it is", "{0} stay as they are", Lang.Count(7))), news() + " " + CountWords);

                PatternBox.Text = "image_building32";
                bool typed = Rows[0].New == "image_building32_1.JPG" && Rows[6].New == "image_building32_7.txt" && shown(NumberRow) && NumberNote.Text == Lang.T("added at the end by itself, so each file gets its own name") && (string)GoBtn.Content == Lang.F("[ RENAME {0} ]", 7);
                PatternBox.Text = "";
                PatternBox.Text = "image_building32";
                click(PieceNumber);
                check("his example: typing image_building32 gives image_building32_1 ... _7 at once (the number comes by itself, joined the way the name is written); 'a number' puts the piece in the box",
                    typed && PatternBox.Text == "image_building32_<number>" && Rows[0].New == "image_building32_1.JPG" && Rows[6].New == "image_building32_7.txt" && NumberNote.Text == ""
                    && ExampleText.Contains("IMG_2041.JPG") && ExampleText.Contains("image_building32_1.JPG") && CountWords.Contains(CountGets(7)), PatternBox.Text + " | " + news() + " | " + ExampleText);

                PatternBox.Text = "";
                click(PieceName);
                bool one = PatternBox.Text == "<name>" && Rows.All(r => r.New == Lang.T("stays as it is"));
                click(PieceDate);
                bool twoPieces = PatternBox.Text == "<name> <date>" && shown(DateRow);
                PatternBox.Text = "trip <name>";
                check("the pieces go in with a click, with a joiner between them; what is typed around 'the old name' goes around every name",
                    one && twoPieces && Rows[0].New == "trip IMG_2041.JPG" && Rows[6].New == "trip notes.txt" && !shown(DateRow) && !shown(NumberRow), PatternBox.Text + " | " + news());

                PatternBox.Text = "beach <number>";
                Choose("digits", 2);
                Choose("ending", 1);
                check("the small lines only show for what the name uses: digits for the number here; the ending is under 'more', whose line says one hidden choice is in use",
                    Rows[0].New == "beach 01.jpg" && Rows[6].New == "beach 07.txt" && ((string)DigitsBtn.Content).StartsWith("2  (01") && shown(NumberRow) && !shown(RandomRow) && !shown(MoreRows) && MoreText.Text == Lang.F("more \u25BE   ({0} in use)", 1), news() + " | " + MoreText.Text);

                File.WriteAllText(Path.Combine(A, "beach 03.jpg"), "already here");
                LookAgain();
                check("a name that is taken in the folder stops only its own line, in plain words; the others still go",
                    Rows[2].Note.Contains(Lang.T(Planner.Taken)) && Rows[2].NewBrush == Ink.Red && (string)GoBtn.Content == Lang.F("[ RENAME {0} ]", 6) && CountWords.Contains(Lang.F("{0} cannot be renamed", 1)), Rows[2].Note + " | " + CountWords);

                RunResult run = await Go();
                check("RENAME: six files have their new names on the disk, the taken name was not touched, the lines say 'renamed'",
                    run != null && run.Done == 6 && run.Failed == 0 && Listing(A) == "IMG_2043.JPG|beach 01.jpg|beach 02.jpg|beach 03.jpg|beach 04.jpg|beach 05.jpg|beach 06.jpg|beach 07.txt"
                    && File.ReadAllText(Path.Combine(A, "beach 03.jpg")) == "already here" && Rows.Count(r => r.Note == Lang.T("renamed")) == 6 && Rows[0].Old == "IMG_2041.JPG" && Rows[0].New == "beach 01.jpg"
                    && UndoBtn.IsEnabled && shown(AgainBtn) && LastLine.Text.Contains(FilesRenamed(6)) && LastLine.Text.Contains(Lang.T("click to show")) && LastLine.Text.Contains(Lang.T("UNDO puts the old names back")), Listing(A) + " | " + LastLine.Text);
                check("after it, the line that could not go is still there with its reason and the number it was shown with, and nothing is left to rename",
                    Rows[2].It.State == State.Fresh && Rows[2].Note.Contains(Lang.T(Planner.Taken)) && Rows[2].New == "beach 03.jpg" && !GoBtn.IsEnabled, Rows[2].New + " " + Rows[2].Note);

                UndoResult un = await UndoLast();
                check("UNDO: the old names are back on the disk and the lines are ready again",
                    un != null && un.Back == 6 && un.NotBack == 0 && Listing(A) == "IMG_2041.JPG|IMG_2042.JPG|IMG_2043.JPG|IMG_2044.JPG|IMG_2045.JPG|IMG_2046.JPG|beach 03.jpg|notes.txt"
                    && Rows.All(r => r.It.State == State.Fresh) && Rows[0].Old == "IMG_2041.JPG" && !UndoBtn.IsEnabled && LastLine.Text.Contains(NamesBack(6)) && (string)GoBtn.Content == Lang.F("[ RENAME {0} ]", 6), Listing(A) + " | " + LastLine.Text);
                File.Delete(Path.Combine(A, "beach 03.jpg"));
                LookAgain();

                PatternBox.Text = "";
                click(PieceRandom);
                List<string> r1 = Rows.Select(r => r.New).ToList();
                Reroll();
                List<string> r2 = Rows.Select(r => r.New).ToList();
                RandomLen.Text = "4";
                check("'random letters': eight letters and numbers each, no two alike; 'new ones' rolls others; the length can be set, on a line that only shows now",
                    PatternBox.Text == "<random>" && shown(RandomRow) && !shown(NumberRow) && r1.Distinct().Count() == 7 && r1.All(n => Path.GetFileNameWithoutExtension(n).Length == 8) && !r1.SequenceEqual(r2)
                    && Rows.All(r => Path.GetFileNameWithoutExtension(r.New).Length == 4), r1[0] + " " + r2[0] + " " + Rows[0].New);

                StartOver();
                check("'start over' empties the box and every other choice: the names stay as they are",
                    rules.Nothing && PatternBox.Text == "" && Rows.All(r => r.New == Lang.T("stays as it is")) && StartBox.Text == "1" && RandomLen.Text == "8" && !shown(RandomRow) && !shown(NumberRow) && ExampleText.Contains(Lang.T("holiday_<number>")), news());

                click(MoreBtn);
                FindBox.Text = "img_";
                WithBox.Text = "";
                bool replaced = Rows[0].New == "2041.JPG";
                CaseBox.IsChecked = true;
                click(CaseBox);
                bool exact = Rows[0].New == Lang.T("stays as it is");
                CaseBox.IsChecked = false;
                click(CaseBox);
                CutFrontBox.Text = "2";
                string afterCut = Rows[0].New;
                CutFrontBox.Text = "0";
                Choose("letters", 1);
                Choose("spaces", 1);
                PatternBox.Text = "<date> <name>";
                Choose("dateform", 2);
                string stamp = File.GetLastWriteTime(Path.Combine(A, "notes.txt")).ToString("yyyyMMdd");
                check("'more' opens the rest: replace (A and a alike unless asked), letters taken off, lower case, spaces; the date is a piece like the others",
                    shown(MoreRows) && replaced && exact && afterCut == "G_2041.JPG" && Rows[6].New == stamp + "_notes.txt" && Rows[0].New == stamp + "_2041.JPG" && shown(DateRow),
                    replaced + " " + exact + " " + afterCut + " " + Rows[6].New + " " + Rows[0].New);
                click(MoreBtn);
                check("with 'more' closed, its line says how many of the hidden choices are in use", !shown(MoreRows) && MoreText.Text == Lang.F("more \u25BE   ({0} in use)", 3), MoreText.Text);
                click(MoreBtn);

                StartOver();
                PatternBox.Text = "what? <name>";
                bool badLetter = shown(FieldNote) && !shown(Example) && FieldNote.Text == Lang.F("a name cannot hold  {0}", "?") && Rows.All(r => r.Note == Lang.T("a name cannot hold  \\ / : * ? \" < > |")) && !GoBtn.IsEnabled;
                PatternBox.Text = "<nmae> x";
                bool badPiece = FieldNote.Text == Lang.F("'{0}' is not a piece. the pieces are   <name>   <number>   <random>   <date>", "<nmae>") && !GoBtn.IsEnabled;
                PatternBox.Text = "";
                check("a letter a name cannot hold, or a piece that does not exist, is pointed out under the box in plain words, and RENAME stays off",
                    badLetter && badPiece && !shown(FieldNote) && shown(Example), FieldNote.Text);

                // the order of the list is the order of the numbers
                PatternBox.Text = "<number> <name>";
                Choose("sort", 5);
                bool biggest = Rows[0].Old == "IMG_2046.JPG" && Rows[0].New == "1 IMG_2046.JPG" && Rows[6].Old == "notes.txt";
                List.SelectedItems.Clear();
                List.SelectedItems.Add(Rows[6]);
                MoveSelected(-1);
                MoveSelected(-1);
                check("the list can be put in order (biggest first here) and lines moved by hand: the numbers follow the list",
                    biggest && Rows[4].Old == "notes.txt" && Rows[4].New == "5 notes.txt" && Rows[6].New == "7 IMG_2041.JPG" && ((string)SortBtn.Content).StartsWith(Lang.T("by hand")) && List.SelectedItems.Count == 1, news());
                Choose("sort", 1);
                StartOver();

                // folders
                string T = P("trip");
                Directory.CreateDirectory(Path.Combine(T, "deeper"));
                File.WriteAllText(Path.Combine(T, "b 10.txt"), "10");
                File.WriteAllText(Path.Combine(T, "b 2.txt"), "2");
                File.WriteAllText(Path.Combine(T, "deeper", "c.txt"), "c");
                Clear();
                AddPaths(new[] { T });
                Row tripRow = Rows.Single();
                bool asFolder = tripRow.Kind == "FOLDER" && tripRow.Tag == Lang.T("FOLDER") && tripRow.InsideVisibility == Visibility.Visible && ListLegend.Text == Lang.F("folders ({0})", 1);
                PatternBox.Text = "<name> 2026";
                bool folderName = tripRow.New == "trip 2026";
                Inside(tripRow);
                check("a folder is a line of its own (it gets the new name), and its line can be swapped for the files right inside it",
                    asFolder && folderName && Rows.Count == 2 && Rows[0].Old == "b 2.txt" && Rows[1].Old == "b 10.txt" && Rows[0].New == "b 2 2026.txt" && LastLine.Text == Lang.N(2, "'{1}' was swapped for the {0} file inside it", "'{1}' was swapped for the {0} files inside it", Lang.Count(2), "trip"), news() + " | " + LastLine.Text);
                int again = AddPaths(new[] { Path.Combine(T, "b 2.txt"), "\"" + Path.Combine(T, "b 10.txt") + "\"", P("nothing here.txt") });
                check("what is already in the list is not added twice, and something that is not there is said", again == 0 && Rows.Count == 2 && LastLine.Text.Contains(Lang.N(2, "{0} was already in the list", "{0} were already in the list", Lang.Count(2))) && LastLine.Text.Contains(Lang.F("not found, or not something to rename: {0}", P("nothing here.txt"))), LastLine.Text);

                // paste, remove, clear
                clip = () => new Pasted { Paths = new List<string> { Path.Combine(A, "notes.txt"), "  " + Path.Combine(A, "IMG_2041.JPG") + "  \r" }, Typed = true };
                Paste();
                bool pasted = Rows.Count == 4;
                clip = () => new Pasted();
                Paste();
                bool nothing = LastLine.Text == Lang.T("nothing to paste: copy files or folders in Explorer first, or copy a path");
                List.SelectedItems.Clear();
                List.SelectedItems.Add(Rows[0]);
                List.SelectedItems.Add(Rows[1]);
                var del = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                Keyboard.ClearFocus();
                RaiseEvent(del);
                check("paste adds what was copied (and says so when there is nothing); Delete takes the selected lines off the list, never a file",
                    pasted && nothing && Rows.Count == 2 && File.Exists(Path.Combine(T, "b 2.txt")) && File.Exists(Path.Combine(T, "b 10.txt")), Rows.Count + " " + LastLine.Text);

                // done lines, a new batch, "use these again"
                StartOver();
                PatternBox.Text = "x <name>";
                run = await Go();
                bool two = run != null && run.Done == 2 && File.Exists(Path.Combine(A, "x notes.txt"));
                Again();
                bool fresh = Rows.All(r => r.It.State == State.Fresh) && Rows.Any(r => r.Old == "x notes.txt") && Rows.Any(r => r.New == "x x notes.txt");
                PatternBox.Text = "<name> y";
                run = await Go();
                AddPaths(new[] { Path.Combine(T, "b 2.txt") });
                check("lines that are done wait as 'renamed'; 'use these again' makes them lines again under their new names; a new batch takes the done ones off the list",
                    two && fresh && run != null && run.Done == 2 && Rows.Count == 1 && Rows[0].Old == "b 2.txt" && File.Exists(Path.Combine(A, "x notes y.txt")), news() + " " + Rows.Count);

                // undo of a rename from an earlier session asks first
                mine.Clear();           // as if those renames had been made by an earlier window
                string before = Listing(A);
                DateTime whenAsked;
                UndoLog.Read(UndoLog.Latest(), out whenAsked);
                UndoResult asked = await UndoLast();
                bool askedFirst = asked == null && LastLine.Text == UndoQuestion(2, whenAsked) && Listing(A) == before;
                UndoResult second = await UndoLast();
                check("UNDO of a rename made before this window was opened says which one it is first, and does it on the second press",
                    askedFirst && second != null && second.Back == 2 && File.Exists(Path.Combine(A, "x notes.txt")), LastLine.Text + " | " + Listing(A));

                // a file that vanished behind the window's back
                Clear();
                AddPaths(new[] { Path.Combine(T, "b 2.txt"), Path.Combine(T, "b 10.txt") });
                File.Delete(Path.Combine(T, "b 10.txt"));
                LookAgain();
                check("a file deleted elsewhere: its line leaves the list and the window says so", Rows.Count == 1 && LastLine.Text == Lang.F("'{0}' is no longer there: its line left the list", "b 10.txt"), LastLine.Text);

                // ---- after the second review (2026-12-12)
                string U = P("second");
                Directory.CreateDirectory(U);
                foreach (string n in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Combine(U, n), n);
                Action<Key> press = key =>
                {
                    Keyboard.ClearFocus();
                    RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                };
                StartOver();
                Clear();
                AddPaths(Directory.GetFiles(U));

                // the plan cannot change while a run reads it
                PatternBox.Text = "r <name>";
                busy = true;
                Choose("letters", 2);
                Choose("sort", 5);
                PatternBox.Text = "changed while busy";
                AddPiece(Rules.Number);
                bool held = rules.Letters == Letters.AsIs && sort == "name" && rules.Pattern == "r <name>" && Rows[0].New == "r a.txt";
                busy = false;
                PatternBox.Text = "r <name>";
                check("while RENAME runs no choice is taken (the choice list, the box, a piece): the plan the run reads cannot change",
                    held && rules.Pattern == "r <name>", rules.Letters + " " + sort + " " + rules.Pattern + " " + Rows[0].New);

                // the end line shows the first renamed file; the taskbar shows the progress and is cleared at the end
                ShowProgress(5, 10);
                bool bar = Taskbar.ProgressState == System.Windows.Shell.TaskbarItemProgressState.Normal && Math.Abs(Taskbar.ProgressValue - 0.5) < 0.001;
                string revealed = "";
                reveal = p => revealed = p;
                run = await Go();
                LastLine.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                check("after RENAME the end line says 'renamed 3 · click to show', and a click shows the first renamed file; the taskbar showed the progress and is clear again",
                    run != null && run.Done == 3 && LastLine.Text.StartsWith(FilesRenamed(3)) && LastLine.Text.Contains(Lang.T("click to show")) && revealed == Path.Combine(U, "r a.txt") && bar
                    && Taskbar.ProgressState == System.Windows.Shell.TaskbarItemProgressState.None, LastLine.Text + " | " + revealed);

                // a partial undo: the record keeps the rest, the next UNDO puts it back
                UndoResult part;
                using (new FileStream(Path.Combine(U, "r b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    part = await UndoLast();
                bool partOk = part != null && part.Back == 2 && part.Left.Count == 1 && LastLine.Text.Contains(NamesBack(2)) && LastLine.Text.Contains(Lang.N(1, "{0} could not go back yet: press UNDO again when it is free", "{0} could not go back yet: press UNDO again when they are free", Lang.Count(1))) && UndoBtn.IsEnabled;
                UndoResult rest = await UndoLast();
                check("UNDO with one file open in another program: the others go back, the line says to undo again; the next UNDO puts back the rest",
                    partOk && rest != null && rest.Back == 1 && Listing(U) == "a.txt|b.txt|c.txt" && Rows.All(r => r.It.State == State.Fresh), (part == null ? "" : part.Back + "/" + part.Left.Count) + " | " + LastLine.Text + " | " + Listing(U));

                // the undo record breaks in mid-run: what went before can be undone, the window says so
                PatternBox.Text = "s <name>";
                logBreakAfter = 1;
                run = await Go();
                logBreakAfter = -1;
                bool brokeSaid = run != null && run.Done == 1 && run.Failed == 2 && LastLine.Text.Contains(Lang.F("the undo list could not be saved ({0}): {1} renamed before it stopped, UNDO puts those back", Lang.T("there is not enough space on the drive"), 1)) && Listing(U) == "b.txt|c.txt|s a.txt";
                rest = await UndoLast();
                check("the record for undo cannot be written in mid-run: the window says how many were renamed before it, and UNDO puts those back",
                    brokeSaid && rest != null && rest.Back == 1 && Listing(U) == "a.txt|b.txt|c.txt", LastLine.Text + " | " + Listing(U));
                Again();

                // ctrl+c copies the paths of the selected lines; F5 reads the files again
                StartOver();
                string copied = "";
                copyText = t => copied = t;
                List.SelectedItems.Clear();
                List.SelectedItems.Add(Rows[2]);
                List.SelectedItems.Add(Rows[0]);
                CopySelected();
                File.Delete(Path.Combine(U, "c.txt"));
                press(Key.F5);
                check("ctrl+c copies the paths of the selected lines (in the order of the list); F5 reads the files again",
                    copied == Path.Combine(U, "a.txt") + "\r\n" + Path.Combine(U, "c.txt") && Rows.Count == 2 && LastLine.Text == Lang.F("'{0}' is no longer there: its line left the list", "c.txt"), copied.Replace("\r\n", " / ") + " | " + Rows.Count);

                // a dropped name ending in a space is that file, not another
                File.WriteAllText(Native.Long(Path.Combine(U, "photo ")), "with a space");
                File.WriteAllText(Path.Combine(U, "photo"), "without");
                Clear();
                AddPaths(new[] { Path.Combine(U, "photo ") });
                check("a dropped file whose name ends in a space is listed as itself (not the file without the space)", Rows.Count == 1 && Rows[0].It.Name == "photo " && Rows[0].It.Full.EndsWith("photo "), Rows.Count == 0 ? "none" : "'" + Rows[0].It.Name + "'");
                Clear();
                File.Delete(Native.Long(Path.Combine(U, "photo ")));       // tools that do not use \\?\ cannot remove it

                // the labels of "more" stand in one grid
                if (!shown(MoreRows)) click(MoreBtn);
                PatternBox.Text = "<date> <number>";
                UpdateLayout();
                Func<FrameworkElement, double> x = el => el.TranslatePoint(new Point(0, 0), Options).X;
                double[] xs = { x(LblDigits), x(LblWritten), x(LblWith), x(LblSpaces) };
                check("the second labels of the lines ('digits', 'written', 'with', 'spaces') start at the same place", xs.All(v => Math.Abs(v - xs[0]) < 0.5) && xs[0] > 0, string.Join(" ", xs.Select(v => v.ToString("0"))));
                StartOver();

                // ---- the real-use test (2026-12-12)
                // A. the tester's case: 10 photos, holiday_<number>, one deleted outside before RENAME is pressed
                string H = P("realuse");
                Directory.CreateDirectory(H);
                for (int i = 1; i <= 10; i++) File.WriteAllText(Path.Combine(H, "IMG_" + (2040 + i) + ".JPG"), "photo " + i);
                Clear();
                AddPaths(Directory.GetFiles(H));
                PatternBox.Text = "holiday_<number>";
                bool tenShown = Rows[3].New == "holiday_04.JPG" && Rows[9].New == "holiday_10.JPG";
                string listed = Listing(H);
                File.Delete(Path.Combine(H, "IMG_2043.JPG"));
                RunResult refused = await Go();
                bool nothingDone = refused == null && Listing(H) == listed.Replace("IMG_2043.JPG|", "")
                    && LastLine.Text == Refused(Lang.F("{0}: the names changed", Lang.F("1 file is no longer there ({0})", "IMG_2043.JPG")), true)
                    && Rows.Count == 9 && Rows[2].New == "holiday_3.JPG" && Rows[2].Note.Contains(Lang.F("changed: the list said '{0}'", "holiday_04.JPG"));
                List<string> nowShown = Rows.Select(r => r.New).ToList();
                run = await Go();
                check("RENAME carries out only the plan on screen: a photo deleted outside makes it rename nothing, mark the changed lines and say so; the next press renames exactly what is shown then",
                    tenShown && nothingDone && run != null && run.Done == 9 && Rows.Select(r => r.New).SequenceEqual(nowShown) && File.Exists(Path.Combine(H, "holiday_3.JPG")) && File.ReadAllText(Path.Combine(H, "holiday_3.JPG")) == "photo 4",
                    LastLine.Text + " | " + Listing(H));
                await UndoLast();

                // A. a name taken between the list and the press
                Again();
                PatternBox.Text = "t <name>";
                listed = Listing(H);
                File.WriteAllText(Path.Combine(H, "t IMG_2041.JPG"), "made meanwhile");
                refused = await Go();
                bool takenSaid = refused == null && Listing(H) == string.Join("|", (listed + "|t IMG_2041.JPG").Split('|').OrderBy(n => n, StringComparer.Ordinal))
                    && LastLine.Text == Refused(Lang.F("{0}: the names changed", Lang.F("{0} (a name is taken now)", Lang.N(1, "1 line changed since the list was made", "{0} lines changed since the list was made", Lang.Count(1)))), true)
                    && Rows[0].Note.Contains(Lang.T(Planner.Taken));
                run = await Go();
                check("a name taken between the list and the press: nothing is renamed, the line says it and the end line too; the next press renames the others",
                    takenSaid && run != null && run.Done == 8 && File.ReadAllText(Path.Combine(H, "t IMG_2041.JPG")) == "made meanwhile", LastLine.Text);
                await UndoLast();
                File.Delete(Path.Combine(H, "t IMG_2041.JPG"));

                // A. the list changed while the window was away: the first press after it is refused, with the reason
                Again();
                PatternBox.Text = "w_<number>";
                File.Delete(Path.Combine(H, "IMG_2050.JPG"));
                CameToFront();
                bool marked = Rows.Any(r => r.Note.StartsWith(Lang.T("changed"))) || LastLine.Text.Contains(Lang.F("1 file is no longer there ({0})", "IMG_2050.JPG"));
                listed = Listing(H);
                refused = await Go();
                bool once = refused == null && Listing(H) == listed && pressAgain(LastLine.Text);
                run = await Go();
                check("the list changed while the window was away (a file gone): the first RENAME after it renames nothing and says why; the next one renames",
                    marked && once && run != null && run.Done == 8, LastLine.Text);
                await UndoLast();

                // B. an editor saved a renamed photo again (File.Replace): said, and the second UNDO puts its name back too
                Again();
                PatternBox.Text = "e_<number>";
                run = await Go();
                string ed2 = Path.Combine(H, "e_2.JPG");
                File.WriteAllText(ed2 + ".tmp", "edited");
                File.Replace(ed2 + ".tmp", ed2, null);
                UndoResult u1 = await UndoLast();
                bool saidIt = u1 != null && u1.Back == 7 && LastLine.Text.Contains(NamesBack(7)) && LastLine.Text.Contains(Lang.F("{0} was saved again or replaced since: press UNDO again to put its old name back too", "'e_2.JPG'")) && UndoBtn.IsEnabled;
                UndoResult u2 = await UndoLast();
                check("UNDO when an editor saved one of the files again: the line names it and says to press UNDO again; the second press puts its old name back too",
                    run != null && run.Done == 8 && saidIt && u2 != null && u2.Back == 1 && File.ReadAllText(Path.Combine(H, "IMG_2042.JPG")) == "edited" && !Directory.GetFiles(H).Any(f => Paths.Name(f).StartsWith("e_")),
                    LastLine.Text + " | " + Listing(H));

                // E. a piece goes at the END when the box does not have the keyboard, even if it had it once and its cursor is at the start
                boxHasKeys = () => true;           // the box has the keyboard, as it nearly always has
                PatternBox.Text = "holiday";
                PatternBox.CaretIndex = 0;
                PatternBox.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, PatternBox) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
                click(PieceNumber);
                string setFromOutside = PatternBox.Text;
                // ... but where he puts the cursor himself (Home), there it goes
                PatternBox.Text = "holiday";
                boxHasKeys = () => true;           // as when he works in the box
                PatternBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Home) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                PatternBox.CaretIndex = 0;
                click(PieceNumber);
                string hisCursor = PatternBox.Text;
                boxHasKeys = () => false;
                check("a piece goes at the END of a name set from outside (its cursor at the start, not put there by him), and where he put the cursor himself; the piece buttons do not take the keyboard",
                    setFromOutside == "holiday <number>" && hisCursor == "<number> holiday" && !PieceNumber.Focusable, setFromOutside + " | " + hisCursor);
                StartOver();

                // ================================================================ round 3 (2026-12-12)
                // presses: the second click of a double-click, a key held down, coming back to the front twice
                DateTime fixedT = DateTime.UtcNow.AddHours(1);
                Func<DateTime> autoClock = clock;
                clock = () => fixedT;
                Func<Task> settle = async () => { await Task.Delay(30); for (int i = 0; i < 400 && busy; i++) await Task.Delay(25); };
                Again();
                PatternBox.Text = "q_<number>";
                File.Delete(Path.Combine(H, "IMG_2049.JPG"));
                listed = Listing(H);
                refused = await Go();
                string firstSay = LastLine.Text;
                RunResult secondClick = await Go();
                bool deaf = refused == null && secondClick == null && Listing(H) == listed && LastLine.Text == firstSay;
                fixedT = fixedT.AddSeconds(1.2);
                run = await Go();
                // the tag keeps one width (200 in English; wider only when the language needs it) and every one of its words fits
                Func<string, double> tagWidth = w => { var tb = new TextBlock { Text = Lang.T(w), FontFamily = StateTag.FontFamily, FontSize = StateTag.FontSize, FontWeight = FontWeights.Bold }; tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return tb.DesiredSize.Width; };
                bool tagFits = (Lang.IsEnglish ? StateTag.Width == 200 : StateTag.Width >= 200) && TagWords.All(w => tagWidth(w) <= StateTag.Width);
                bool tagDone = StateTag.Text == Lang.T("[ done ]") && StateTag.Foreground == Ink.Go && tagFits && StateTag.TextAlignment == TextAlignment.Right
                    && CountText.Inlines.OfType<Run>().Any(x => x.Text == CountRenamed(7) && x.Foreground == Ink.Go) && !CountText.Inlines.OfType<Run>().Any(x => x.Foreground == Ink.Amber);
                check("a double-click on RENAME that is refused: the second click does nothing (the button is deaf for 1 s after a refusal); a press after that renames what is shown",
                    deaf && run != null && run.Done == 7, firstSay + " | " + (secondClick == null ? "second ignored" : "second renamed " + secondClick.Done));
                check("after renaming the tag says '[ done ]' in green (fixed width, right-aligned) and '7 renamed' is not amber",
                    tagDone, StateTag.Text + " | " + string.Join("", CountText.Inlines.OfType<Run>().Select(x => x.Text)));

                // UNDO: a double-click on a run of another window asks, and the second click does NOT do it
                mine.Clear();
                fixedT = fixedT.AddSeconds(2);
                listed = Listing(H);
                DateTime whenRun;
                UndoLog.Read(UndoLog.Latest(), out whenRun);
                UndoResult ask = await UndoLast();
                UndoResult quick = await UndoLast();
                bool undoDeaf = ask == null && quick == null && Listing(H) == listed && LastLine.Text == UndoQuestion(7, whenRun);
                fixedT = fixedT.AddSeconds(1.2);
                UndoResult meant = await UndoLast();
                check("a double-click on UNDO: the first click asks about another window's run, the second click (at once) does nothing; a press after 1 s does it",
                    undoDeaf && meant != null && meant.Back == 7, LastLine.Text);

                // a key held down repeats: a repeat never counts as a press (ctrl+enter, ctrl+z)
                Again();
                PatternBox.Text = "k_<number>";
                modifiersNow = () => ModifierKeys.Control;
                isRepeat = e => true;
                fixedT = fixedT.AddSeconds(2);
                listed = Listing(H);
                press(Key.Enter);
                await settle();
                bool heldIgnored = Listing(H) == listed;
                isRepeat = e => e.IsRepeat;
                fixedT = fixedT.AddSeconds(2);
                press(Key.Enter);
                await settle();
                bool pressedOnce = Directory.GetFiles(H).Count(f => Paths.Name(f).StartsWith("k_")) == 7;
                isRepeat = e => true;
                fixedT = fixedT.AddSeconds(2);
                press(Key.Z);
                await settle();
                bool undoHeldIgnored = Directory.GetFiles(H).Count(f => Paths.Name(f).StartsWith("k_")) == 7;
                isRepeat = e => e.IsRepeat;
                fixedT = fixedT.AddSeconds(2);
                press(Key.Z);
                await settle();
                modifiersNow = () => ModifierKeys.None;
                check("a held key (ctrl+enter, ctrl+z): its repeats never count; a real press does",
                    heldIgnored && pressedOnce && undoHeldIgnored && Listing(H) == listed, Listing(H));

                // coming back to the front twice: the second time, with nothing new, does not clear 'not looked at yet'
                Again();
                PatternBox.Text = "c_<number>";
                File.Delete(Path.Combine(H, "IMG_2048.JPG"));
                CameToFront();
                CameToFront();
                fixedT = fixedT.AddSeconds(2);
                listed = Listing(H);
                refused = await Go();
                bool stillRefused = refused == null && Listing(H) == listed && pressAgain(LastLine.Text);
                fixedT = fixedT.AddSeconds(2);
                run = await Go();
                check("back to the front twice (the list changed the first time, nothing new the second): the first RENAME is still refused with the reason; the next renames",
                    stillRefused && run != null && run.Done == 6, LastLine.Text);
                fixedT = fixedT.AddSeconds(2);
                await UndoLast();
                clock = autoClock;
                goQuiet = undoQuiet = DateTime.MinValue;        // the made-up clock above ran ahead of this one

                // the choice lists, through their real buttons (the popup itself is not opened in a test): digits with "no zeros"
                string Z = P("digits");
                Directory.CreateDirectory(Z);
                for (int i = 1; i <= 12; i++) File.WriteAllText(Path.Combine(Z, "scan " + i.ToString("00") + ".txt"), "page " + i);
                Clear();
                AddPaths(Directory.GetFiles(Z));
                PatternBox.Text = "holiday_<number>";
                List<Button> digitChoices = FillPick(DigitsBtn);
                Func<Button, string> label = b => ((TextBlock)b.Content).Text.Trim().TrimStart('>').Trim();
                bool saysWhat = digitChoices.Count == 7 && label(digitChoices[0]) == Lang.F("as many as needed  ({0})", "01 \u2026 12") && label(digitChoices[1]) == Lang.F("no zeros  ({0})", "1 \u2026 12") && label(digitChoices[2]) == "2  (01 \u2026 12)";
                bool zerosFirst = Rows[0].New == "holiday_01.txt";
                click(digitChoices[1]);
                List<string> noZeros = Rows.Select(r => r.New).ToList();
                run = await Go();
                bool asShown = run != null && run.Done == 12 && Directory.GetFiles(Z).Select(Paths.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(noZeros.OrderBy(n => n, StringComparer.Ordinal))
                    && File.ReadAllText(Path.Combine(Z, "holiday_1.txt")) == "page 1" && File.ReadAllText(Path.Combine(Z, "holiday_12.txt")) == "page 12";
                check("digits: the choices say what they give ('as many as needed  (01 … 12)'); 'no zeros' gives holiday_1 … holiday_12, and RENAME does exactly that",
                    saysWhat && zerosFirst && noZeros[0] == "holiday_1.txt" && noZeros[11] == "holiday_12.txt" && ((string)DigitsBtn.Content).StartsWith(Lang.F("no zeros  ({0})", "1 \u2026 12")) && asShown,
                    string.Join(" / ", digitChoices.Select(label)) + " | " + string.Join(",", noZeros.Take(3)) + " | " + (run == null ? "not run: " + LastLine.Text : run.Done + " done"));
                await UndoLast();
                Again();
                click(FillPick(LettersBtn)[2]);
                click(FillPick(SpacesBtn)[1]);
                click(FillPick(EndingBtn)[2]);
                click(FillPick(SortBtn)[1]);
                click(FillPick(RandomKindBtn)[2]);
                click(FillPick(DateOfBtn)[1]);
                click(FillPick(DateFormBtn)[2]);
                check("every other choice list works through its own buttons: letters, spaces, ending, order, random kind, which date, how it is written",
                    rules.Letters == Letters.Upper && rules.Spaces == Spaces.ToUnderscore && rules.Ending == Ending.Upper && sort == "name" && rules.RandomKind == "numbers" && rules.DateOf == "made" && rules.DateForm == Namer.DateForms[2],
                    rules.Letters + " " + rules.Spaces + " " + rules.Ending + " " + sort + " " + rules.RandomKind + " " + rules.DateOf + " " + rules.DateForm);
                StartOver();

                // up in the name box brings back the last names (recall only: nothing is renamed)
                listed = Listing(Z);
                Recall(1);
                string recalled = PatternBox.Text;
                Recall(-1);
                check("up in the name box brings back the last name used; it only fills the box (nothing is renamed); down past the newest empties it",
                    recalled == "holiday_<number>" && PatternBox.Text == "" && Listing(Z) == listed, recalled);

                // French (2026-12-13): a piece typed the French way becomes the stored spelling in the box at once; the
                // names are exactly those of the stored spelling
                PatternBox.Text = "vacances_<number>";
                List<string> stored = Rows.Select(r => r.New).ToList();
                PatternBox.Text = "";
                PatternBox.Text = "vacances_<numéro>";
                bool frSpelled = PatternBox.Text == "vacances_<number>" && rules.Pattern == "vacances_<number>" && Rows.Select(r => r.New).SequenceEqual(stored);
                PatternBox.Text = "<Nom> <aleatoire>";
                bool frSpelled2 = PatternBox.Text == "<name> <random>" && rules.Pattern == "<name> <random>" && shown(RandomRow) && !shown(FieldNote);
                PatternBox.Text = "<nomb>";
                bool notAPiece = PatternBox.Text == "<nomb>" && shown(FieldNote) && !GoBtn.IsEnabled;
                StartOver();
                check("a piece typed the French way (<numéro>, <Nom>, <aleatoire>) becomes <number> <name> <random> in the box at once, same names; '<nomb>' stays and is pointed out",
                    frSpelled && frSpelled2 && notAPiece && Listing(Z) == listed, string.Join(",", stored.Take(2)) + " | " + PatternBox.Text);

                // a line: double-click opens it, the right-click menu has open, show in folder, copy path, remove
                string opened = "", shownAt = "", copiedPath = "";
                open = x => opened = x;
                reveal = x => shownAt = x;
                copyText = x => copiedPath = x;
                List.SelectedItems.Clear();
                List.SelectedItems.Add(Rows[0]);
                ContextMenu menu = LineMenu(Rows[0]);
                Func<string, MenuItem> entry = h => menu.Items.OfType<MenuItem>().First(x => (string)x.Header == h);
                entry(Lang.T("open")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                entry(Lang.T("show in folder")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                entry(Lang.T("copy path")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                string first0 = Rows[0].It.Full;
                opened = "";
                OpenRow(Rows[0]);
                check("a line opens with a double-click; its right-click menu: open, show in folder (shift+enter), copy path, remove",
                    opened == first0 && shownAt == first0 && copiedPath == first0 && menu.Items.OfType<MenuItem>().Select(x => (string)x.Header).SequenceEqual(new[] { Lang.T("open"), Lang.T("show in folder"), Lang.T("copy path"), Lang.T("remove from the list") }),
                    opened + " | " + shownAt + " | " + copiedPath);

                // whole lines only, the scrollbar's room always kept
                UpdateLayout();
                double listRoom = ListArea.ActualHeight - Strip.ActualHeight;
                check("the list shows whole lines only and always keeps the scrollbar's room",
                    List.Height % LineHeight == 0 && List.Height <= listRoom && listRoom - List.Height < LineHeight && ScrollViewer.GetVerticalScrollBarVisibility(List) == ScrollBarVisibility.Visible,
                    List.Height + " in " + listRoom.ToString("0"));

                // the first window fits a small screen (a 1080p screen at 125 %, a laptop at 150 %), bottom bar included
                var fits = new List<string>();
                foreach (Rect work in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672) })
                {
                    var w3 = new MainWindow();
                    w3.FitToWork(work);
                    var body3 = (FrameworkElement)w3.Content;
                    const double chromeW = 16, chromeH = 39;
                    body3.Measure(new Size(w3.Width - chromeW, w3.Height - chromeH));
                    body3.Arrange(new Rect(0, 0, w3.Width - chromeW, w3.Height - chromeH));
                    double goBottom = w3.GoBtn.TranslatePoint(new Point(0, w3.GoBtn.ActualHeight), body3).Y;
                    bool inside = w3.Width <= work.Width && w3.Height <= work.Height && w3.MinHeight <= 600 && w3.MinWidth <= 900
                        && w3.Left >= work.Left && w3.Top >= work.Top && w3.Left + w3.Width <= work.Right && w3.Top + w3.Height <= work.Bottom
                        && goBottom <= w3.Height - chromeH && goBottom > 0;
                    fits.Add(work.Width + "x" + work.Height + (inside ? " fits" : " DOES NOT FIT (" + w3.Width + "x" + w3.Height + ", bottom bar at " + goBottom.ToString("0") + ")"));
                    w3.Close();
                }
                check("the first window fits the usable part of a small screen (1536x816 and 1280x672), centred when it had to shrink, bottom bar inside",
                    fits.All(f => f.EndsWith(" fits")), string.Join(" / ", fits));

                // French (2026-12-13): rename in this language, close, and undo in the other one from a new window (the undo
                // list read back from the disk); the check runs in each language, so both ways round are proven
                string X = P("across");
                Directory.CreateDirectory(X);
                foreach (string n in new[] { "one.txt", "two.txt", "three.txt" }) File.WriteAllText(Path.Combine(X, n), "was " + n);
                StartOver();
                Clear();
                AddPaths(Directory.GetFiles(X));
                PatternBox.Text = "lang <name>";
                run = await Go();
                string renamedX = Listing(X);
                OnWindowClosing(this, new CancelEventArgs());
                string here = Lang.Current, other = here == "fr" ? "en" : "fr";
                string otherSaid = "", otherAsked = "";
                UndoResult otherUndo = null;
                DateTime whenX;
                UndoLog.Read(UndoLog.Latest(), out whenX);
                Lang.Set(other);
                try
                {
                    var w4 = new MainWindow();
                    DateTime t4 = DateTime.UtcNow;
                    int ticks4 = 0;
                    w4.clock = () => t4.AddSeconds(2 * ++ticks4);
                    await w4.UndoLast();                        // another window's run: it asks first, in its own language
                    otherAsked = w4.LastLine.Text;
                    otherUndo = await w4.UndoLast();
                    otherSaid = w4.LastLine.Text;
                    bool askOk = otherAsked == UndoQuestion(3, whenX);
                    bool saidOk = otherSaid == NamesBack(3);
                    otherAsked = askOk ? "" : otherAsked;
                    otherSaid = saidOk ? "" : otherSaid;
                    w4.Close();
                }
                finally { Lang.Set(here); }
                check("undo across a change of language: renamed in this language, closed, then undone from a new window in the other one (it asks and answers in its own words)",
                    run != null && run.Done == 3 && renamedX == "lang one.txt|lang three.txt|lang two.txt" && otherUndo != null && otherUndo.Back == 3 && otherAsked == "" && otherSaid == ""
                    && Listing(X) == "one.txt|three.txt|two.txt" && File.ReadAllText(Path.Combine(X, "two.txt")) == "was two.txt",
                    here + " -> " + other + ": " + renamedX + " | " + Listing(X) + " | " + otherAsked + " | " + otherSaid);
                Clear();

                // what is remembered
                if (!shown(MoreRows)) click(MoreBtn);
                Choose("sort", 1);
                PatternBox.Text = "never remembered";
                OnWindowClosing(this, new CancelEventArgs());
                Settings saved = Settings.Load();
                var w2 = new MainWindow();
                check("remembered for next time: 'more' open, and the last names (only offered: up in the box). NOT applied at a start: the typed name and the order of the list (they change the result)",
                    saved.More && saved.Recent.Count > 0 && w2.rules.Nothing && w2.PatternBox.Text == "" && w2.MoreRows.Visibility == Visibility.Visible && w2.sort == "added", saved.More + " " + w2.sort + " " + saved.Recent.Count);
                w2.Close();
            }
            catch (Exception ex)
            {
                bad++;
                lines.Add("FAIL  the test itself stopped: " + ex.GetType().Name + ": " + ex.Message + "   [" + (ex.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("UiTest")) + "]");
            }
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count + " checks)" : "UITEST FAIL (" + bad + " failed, " + (lines.Count - bad) + " passed)");
            try { File.WriteAllLines(Path.GetFullPath(resultFile.Trim('"')), lines, new UTF8Encoding(false)); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }
    }
}
