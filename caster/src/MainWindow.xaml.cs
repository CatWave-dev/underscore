using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Caster
{
    // What is remembered between runs. Nothing captured from a screen is ever in here.
    public sealed class Settings
    {
        public double WinLeft { get; set; }
        public double WinTop { get; set; }
        public double WinWidth { get; set; }
        public double WinHeight { get; set; }
        public bool WinMax { get; set; }
        public string View { get; set; } = Views.All;
        public string Chosen { get; set; } = "";
        public MyLayout Mine { get; set; }
        public List<string> Hidden { get; set; } = new List<string>();
        public List<string> Known { get; set; } = new List<string>();       // every screen seen before (a stranger starts hidden, see Welcome)
        public bool Keys { get; set; } = true;          // "keys work everywhere"
        public bool Follow { get; set; }                // in "one big": the big one follows the pointer
        public string Picture { get; set; } = "1920x1080";      // the size of the stream window (what viewers get)
        public string StreamPlace { get; set; } = "away";       // "away" = off every screen; "behind" = behind every window on the main screen (no button: edit this file)
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Frozen;                             // made-up settings (pictures of the window): never written to disk

        public static string FilePath { get { return Path.Combine(AppPaths.Data, "settings.json"); } }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    Settings s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                    if (!Views.Known(s.View)) s.View = Views.All;
                    if (s.Hidden == null) s.Hidden = new List<string>();
                    if (s.Known == null) s.Known = new List<string>();
                    if (!Pictures.Contains(s.Picture)) s.Picture = "1920x1080";        // an old "window" (as the window is) too
                    if (s.StreamPlace != "behind") s.StreamPlace = "away";
                    return s;
                }
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            if (Frozen) return;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        public static readonly string[] Pictures = { "1280x720", "1920x1080", "2560x1440", "3840x2160" };
    }

    static class Ink
    {
        public static readonly Brush Text = Make("#D7E3F3"), Bright = Make("#EDF4FF"), Dim = Make("#7F93AD"), Faint = Make("#47566A"), Accent = Make("#6BA8FF"),
                                     Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E"), Line = Make("#1E2A3A"), Dark = Make("#0A0D12");

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // one screen in the stream
    internal sealed class Tile
    {
        public Screen S;
        public IntPtr Hwnd;                  // its child window in the stream window (the picture thread draws into it)
        public FrameworkElement Demo;        // made-up picture (pictures for the docs)
        public TextBlock DemoLabel;
        public Spot Spot;
        public TileWish Sent;
        public bool Waiting;                 // placed, but shown only once the picture thread has drawn for its wish
        public int PendingSeq;
        public long ShownStamp, ReadyStamp;  // tests: when it was made visible, when its picture was ready
    }

    // THE CONTROL WINDOW ("caster"): header, views, the screens' switches, a live preview of the stream window, the bottom
    // line. What he sees in the preview is exactly what viewers get; nothing he does to this window changes the stream.
    public partial class MainWindow : Window
    {
        internal Settings set;
        internal List<Screen> screens = new List<Screen>();
        internal readonly List<Tile> tiles = new List<Tile>();
        internal Engine engine;
        internal StreamWindow stream;
        internal string view = Views.All, chosen = "", backView = Views.All;
        internal bool arranging, overPreview, testing, demo, quitNow;
        IntPtr hwnd, thumb;
        HwndSource source;
        DispatcherTimer tickTimer, rateTimer, screensTimer;
        IntPtr trayIcon;
        bool trayAdded, closing;
        internal OverlayWindow overlay;
        string markId = "";
        int taskbarCreated, screensGen;
        DateTime sayUntil = DateTime.MinValue;
        internal DateTime closeAskedUntil = DateTime.MinValue;
        string said = "";
        int sayLevel;
        readonly Dictionary<string, long> shownBefore = new Dictionary<string, long>();
        internal int rate;
        internal Native.Rect32[] coverSent = new Native.Rect32[0];
        // "follow"
        internal string followShown, followUnder;
        DateTime followSince;
        internal bool onHiddenNote;

        // hooks: a test gives its own clock, pointer and key registration (no real global keys are taken in a test)
        internal Func<DateTime> now = () => DateTime.UtcNow;
        internal Func<Native.Pt> pointer = () => { Native.Pt p; Native.GetCursorPos(out p); return p; };
        internal Func<bool> previewHover;
        internal Func<ModifierKeys> modifiers = () => Keyboard.Modifiers;
        internal Func<int, uint, uint, bool> register;
        internal Action<int> unregister;
        internal readonly List<string> keysNotSet = new List<string>();

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            set = Settings.Load();
            previewHover = () => overPreview || menuOpen;
            register = (id, mods, vk) => Native.RegisterHotKey(hwnd, id, mods, vk);
            unregister = id => Native.UnregisterHotKey(hwnd, id);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            hwnd = new WindowInteropHelper(this).Handle;
            try { int on = 1; Native.DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }
            source = HwndSource.FromHwnd(hwnd);
            source.AddHook(WndProc);
            taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            if (!testing && !RestorePlaceDone()) FitTo(SystemParameters.WorkArea);
            Begin();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);

        // everything starts here (after the window has its handle)
        void Begin()
        {
            screens = demo ? DemoScreens() : ReadScreens();
            Welcome(screens);
            chosen = set.Chosen ?? "";
            if (Layout.Index(screens, chosen) >= 0) chosen = screens[Layout.Index(screens, chosen)].Id;
            view = set.View;
            if (view == Views.Mine && !Layout.Fits(set.Mine, screens) && set.Mine != null && set.Mine.Places.Count > 0)
                Say(0, Lang.T("your layout is for other screens: showing all of them until they are back"));
            KeysBox.IsChecked = set.Keys;
            FollowBox.IsChecked = set.Follow;
            if (!demo)
            {
                trayIcon = LoadIcon();
                int[] px = PicturePx();
                stream = StreamWindow.Make(px[0], px[1], set.StreamPlace, trayIcon);
                stream.Activated = () => Dispatcher.BeginInvoke(new Action(StreamActivated));
                stream.CloseAsked = () => Dispatcher.BeginInvoke(new Action(StreamCloseAsked));
                engine = new Engine();
                engine.WindowSpent = (id, h) => Dispatcher.BeginInvoke(new Action(() => NewWindowFor(id, h)));
                engine.TileReady = (id, h, seq) => Dispatcher.BeginInvoke(new Action(() => TileIsReady(id, h, seq)));
                engine.SetScreens(screens, set.Hidden);
                engine.Start();
                ReThumb();
                overlay = OverlayWindow.Make(hwnd);
            }
            BuildTiles();
            Buttons();
            if (!demo) RegisterKeys();
            if (!demo && !testing) AddTray();
            tickTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
            tickTimer.Tick += (s, e) => FollowTick();
            rateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            rateTimer.Tick += (s, e) => RateTick();
            screensTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
            screensTimer.Tick += (s, e) => { ScreensMaybeChanged(); StreamWatch(); if (thumb == IntPtr.Zero && stream != null) ReThumb(); };
            if (!demo) { tickTimer.Start(); rateTimer.Start(); screensTimer.Start(); }
            LocationChanged += (s, e) => { SendCover(); DrawOverlay(); };
            SizeChanged += (s, e) => { SendCover(); UpdateThumb(); DrawOverlay(); };
            StateChanged += (s, e) => { if (WindowState == WindowState.Minimized) controlMinimizedAt = DateTime.UtcNow; SendCover(); DrawOverlay(); };
            Win10Line.Visibility = WindowsBuild() < 22000 ? Visibility.Visible : Visibility.Collapsed;
            Relayout();
            ShowSize();
            Line();
        }

        // ------------------------------------------------------------------------------------------------ the screens

        static List<Screen> ReadScreens()
        {
            return Layout.Number(Native.Monitors().Select(m => new Screen { Device = m.Device, Key = m.Key, X = m.X, Y = m.Y, W = m.W, H = m.H, Main = m.Main, Handle = m.Handle }));
        }

        // made-up screens for the pictures in the docs: same shapes as a desk with four screens, nothing real
        internal static List<Screen> DemoScreens()
        {
            return Layout.Number(new[]
            {
                new Screen { Device = "demo-a", X = 0, Y = 0, W = 3440, H = 1440, Main = true },
                new Screen { Device = "demo-b", X = 926, Y = -1440, W = 3440, H = 1440 },
                new Screen { Device = "demo-c", X = 3440, Y = 0, W = 2560, H = 1440 },
                new Screen { Device = "demo-d", X = -1440, Y = -936, W = 1440, H = 2560 },
            });
        }

        // Remembered names (hidden, chosen, his layout) turned into today's screens' names; then FAIL CLOSED: when a hidden
        // screen cannot be found and a screen nobody knows is here, that stranger starts hidden (it may be the same one).
        internal void Welcome(List<Screen> list)
        {
            set.Hidden = Layout.Adopt(set.Hidden, list);
            set.Known = Layout.Adopt(set.Known, list);
            Layout.Adopt(set.Mine, list);
            Screen c = Layout.Match(list, set.Chosen);
            if (c != null) set.Chosen = c.Id;
            var known = set.Known.Concat(set.Mine != null ? set.Mine.Places.Select(p => p.Id) : new string[0]).Concat(new[] { set.Chosen ?? "" }).ToList();
            List<Screen> strangers = Layout.Strangers(set.Hidden, known, list);
            foreach (Screen s in strangers) set.Hidden.Add(s.Id);
            if (strangers.Count > 0)
                Say(2, StrangersText(strangers.Count, string.Join(", ", strangers.Select(s => s.Number))));
            set.Known.RemoveAll(Layout.IsDeviceName);
            foreach (Screen s in list) if (!string.IsNullOrEmpty(s.Key) && !set.Known.Contains(s.Id)) set.Known.Add(s.Id);    // a DISPLAY number is never "seen before"
            if (!demo) set.Save();
        }

        internal static string StrangersText(int count, string numbers)
        {
            return Lang.N(count, "screen {0} is new here: hidden until you show it", "screens {0} are new here: hidden until you show them", numbers);
        }

        // a screen's name as shown (the overlay, menus, tool tips): "2 · main" in English
        internal static string NameOf(Screen s)
        {
            return s.Main ? Lang.F("{0} · main", s.Number) : s.Number.ToString(CultureInfo.InvariantCulture);
        }

        void ScreensMaybeChanged()
        {
            if (demo || closing) return;
            List<Screen> now2 = ReadScreens();
            // a screen's handle changes when Windows makes it again (the same size and place): its capture is made again too
            if (string.Join(";", now2.Select(s => s.Id + s.Geo + s.Handle)) == string.Join(";", screens.Select(s => s.Id + s.Geo + s.Handle))) return;
            ScreensChanged(now2);
        }

        // a screen plugged in, unplugged, or changed: its capture is made again (the picture thread drops the old one first)
        internal async void ScreensChanged(List<Screen> fresh)
        {
            int gen = ++screensGen;
            Welcome(fresh);
            screens = fresh;
            if (engine != null)
            {
                engine.SetScreens(screens, set.Hidden);
                await engine.Release("");             // waits until the picture thread has let go of the screens that went
            }
            if (gen != screensGen) return;            // a newer change came meanwhile: that one finishes the job
            foreach (Tile t in tiles) t.Sent = null;  // the picture thread may have made a screen's feed anew: tell it every tile again
            foreach (Tile t in tiles.Where(t => !screens.Any(s => s.Id == t.S.Id)).ToList())
            {
                if (t.Hwnd != IntPtr.Zero) Native.DestroyWindow(t.Hwnd);
                if (t.Demo != null) DemoBoard.Children.Remove(t.Demo);
                tiles.Remove(t);
            }
            BuildTiles();
            // "my layout" stays chosen: it shows "all" while the screens differ and comes back with them
            if (view == Views.Mine && !Layout.Fits(set.Mine, screens)) { arranging = false; Say(0, Lang.T("the screens changed: showing all of them until your layout fits again")); }
            if (stream != null) stream.Size(stream.W, stream.H);     // "off every screen" depends on where the screens are
            Buttons();
            if (!demo) RegisterKeys();
            Relayout();
        }

        // the picture thread gave a tile's window back (its swap chain had to go): it is destroyed, the tile gets a new one
        internal int windowsRenewed;
        int wishSeq;

        // the picture thread drew for a wish: the tile may now be shown (never before)
        void TileIsReady(string id, IntPtr h, int seq)
        {
            Tile t = TileOf(id);
            if (t == null || t.Hwnd != h) return;
            t.ReadyStamp = Stopwatch.GetTimestamp();
            if (t.Waiting && seq >= t.PendingSeq && t.Spot != null && t.Spot.Shown)
            {
                Native.ShowWindow(t.Hwnd, 8);       // SW_SHOWNA
                t.Waiting = false;
                t.ShownStamp = Stopwatch.GetTimestamp();
            }
        }
        void NewWindowFor(string id, IntPtr spent)
        {
            Tile t = TileOf(id);
            if (stream == null || closing) { if (!tiles.Any(x => x.Hwnd == spent)) Native.DestroyWindow(spent); return; }
            if (t != null && t.Hwnd == spent)
            {
                t.Hwnd = stream.NewTile();
                t.Sent = null;
                windowsRenewed++;
            }
            if (!tiles.Any(x => x.Hwnd == spent)) Native.DestroyWindow(spent);
            Relayout();
        }

        void BuildTiles()
        {
            foreach (Screen s in screens)
            {
                Tile t = tiles.FirstOrDefault(x => x.S.Id == s.Id);
                if (t != null) { t.S = s; continue; }
                t = new Tile { S = s };
                if (demo) { t.Demo = DemoTile(s, out t.DemoLabel); DemoBoard.Children.Add(t.Demo); }
                else t.Hwnd = stream.NewTile();
                tiles.Add(t);
            }
            tiles.Sort((a, b) => a.S.Number.CompareTo(b.S.Number));
            NoScreen.Visibility = screens.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ScreenSwitches();
        }

        // ------------------------------------------------------------------------------------------------ where the tiles go

        // the stream's stage: the whole stream window, in real pixels
        internal Area StageArea { get { int[] p = PicturePx(); return new Area(0, 0, p[0], p[1]); } }
        internal double Dpi { get { try { return VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { return 1; } } }

        internal string Shown { get { return view == Views.Mine && !Layout.Fits(set.Mine, screens) ? Views.All : view; } }
        string ChosenNow { get { return view == Views.Follow ? (followShown ?? chosen) : chosen; } }

        internal List<Spot> Spots() { return Layout.Make(screens, StageArea, Shown, ChosenNow, set.Mine, set.Hidden); }

        internal void Relayout()
        {
            if (screens.Count == 0) return;
            List<Spot> spots = Spots();
            bool labels = true;
            Screen alone = Layout.Alone(screens, ChosenNow, set.Hidden);
            string mark = (Shown == Views.One || Shown == Views.Follow || Shown == Views.Big) && alone != null ? alone.Id : chosen;
            markId = mark;
            foreach (Tile t in tiles)
            {
                Spot p = spots.FirstOrDefault(x => x.S.Id == t.S.Id);
                t.Spot = p;
                bool on = p != null && p.Shown && !p.A.Empty;
                int x = 0, y = 0, w = 0, h = 0;
                if (on)
                {
                    x = (int)Math.Round(p.A.X); y = (int)Math.Round(p.A.Y);
                    w = (int)Math.Round(p.A.Right) - x; h = (int)Math.Round(p.A.Bottom) - y;
                }
                if (t.Hwnd != IntPtr.Zero)
                {
                    if (!on) { StreamWindow.Put(t.Hwnd, 0, 0, 0, 0, false); t.Waiting = false; }
                    else
                    {
                        // a tile that is not on screen yet is placed but shown only when the picture thread has drawn for this
                        // wish (TileIsReady): its window never shows a picture from before (a hidden screen, minutes ago)
                        Native.SetWindowPos(t.Hwnd, IntPtr.Zero, x, y, w, h, Native.NoActivate | Native.NoZOrder);
                        if (!Native.Visible(t.Hwnd)) t.Waiting = true;
                    }
                }
                bool hidden = set.Hidden.Contains(t.S.Id);
                if (t.Demo != null) PlaceDemo(t, on, p, labels, t.S.Id == mark);
                var wish = new TileWish
                {
                    Hwnd = t.Hwnd,
                    W = on ? w : 0,
                    H = on ? h : 0,
                    Hidden = hidden,
                    Label = t.S.Label + (t.S.Id == mark ? " · chosen" : ""),
                    HiddenText = t.S.Number + " · hidden",
                    Outline = t.S.Id == mark ? 2 : 1
                };
                bool same = t.Sent != null && t.Sent.Hwnd == wish.Hwnd && t.Sent.W == wish.W && t.Sent.H == wish.H && t.Sent.Hidden == wish.Hidden && t.Sent.Label == wish.Label && t.Sent.Outline == wish.Outline;
                if (!same && engine != null && wish.Hwnd != IntPtr.Zero) { wish.Seq = ++wishSeq; engine.SetTile(t.S.Id, wish); t.Sent = wish; }
                if (t.Waiting && t.Sent != null) t.PendingSeq = t.Sent.Seq;
            }
            // the child windows' own order follows the tiles' order (the front one last)
            foreach (Tile t in tiles.Where(x => x.Hwnd != IntPtr.Zero && x.Spot != null).OrderBy(x => x.Spot.Z))
                Native.SetWindowPos(t.Hwnd, Native.Top, 0, 0, 0, 0, Native.NoMove | Native.NoSize | Native.NoActivate);
            if (engine != null) engine.Refresh();
            UpdateThumb();
            DrawOverlay();
            ScreenSwitches();
            Line();
        }

        void OnPreviewSize(object sender, SizeChangedEventArgs e) { UpdateThumb(); if (demo) Relayout(); else DrawOverlay(); }

        // The overlay over the preview (in this window only, never in the stream): each tile's frame, its name, the handles
        // while arranging, "screen n gives no picture" where that is so; scaled to the preview.
        internal void DrawOverlay()
        {
            if (overlay == null) return;
            Area f = PreviewPicture();
            if (closing || WindowState == WindowState.Minimized || !IsVisible || f.Empty || PresentationSource.FromVisual(Preview) == null) { overlay.Hide(); return; }
            double d = Dpi;
            Point o = Preview.PointToScreen(new Point(f.X, f.Y));
            int w = Math.Max(1, (int)Math.Round(f.W * d)), h = Math.Max(1, (int)Math.Round(f.H * d));
            int[] pic = PicturePx();
            double k = w / (double)pic[0];
            var drawn = new List<Area>();
            var problems = engine != null ? engine.State.Where(x => x.Problem.Length > 0).Select(x => x.Id).ToList() : new List<string>();
            var tf = new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                foreach (Tile t in tiles.Where(x => x.Spot != null && x.Spot.Shown && !x.Spot.A.Empty).OrderBy(x => x.Spot.Z))
                {
                    var r = new Rect(t.Spot.A.X * k, t.Spot.A.Y * k, t.Spot.A.W * k, t.Spot.A.H * k);
                    drawn.Add(new Area(r.X, r.Y, r.Width, r.Height));
                    bool mark = t.S.Id == markId;
                    double th = mark ? 2 : 1;
                    dc.DrawRectangle(null, new Pen(mark ? Ink.Accent : Ink.Faint, th), new Rect(r.X + th / 2, r.Y + th / 2, Math.Max(0, r.Width - th), Math.Max(0, r.Height - th)));
                    var ft = new FormattedText(" " + TileName(t.S, mark) + " ", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 11 * d, Ink.Bright, d);
                    var box = new Rect(r.X + 6 * d, r.Y + 6 * d, ft.WidthIncludingTrailingWhitespace + 2 * d, ft.Height + 2 * d);
                    dc.DrawRectangle(Ink.Dark, new Pen(Ink.Accent, 1), box);
                    dc.DrawText(ft, new Point(box.X + d, box.Y + d));
                    if (problems.Contains(t.S.Id))
                    {
                        var p = new FormattedText(Lang.F("screen {0} gives no picture", t.S.Number),CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 13 * d, Ink.Red, d);
                        dc.DrawText(p, new Point(r.X + (r.Width - p.Width) / 2, r.Y + (r.Height - p.Height) / 2));
                    }
                    if (arranging)
                    {
                        double s = 8 * d;
                        foreach (Point c in new[] { new Point(r.X, r.Y), new Point(r.Right - s, r.Y), new Point(r.Right - s, r.Bottom - s), new Point(r.X, r.Bottom - s) })
                            dc.DrawRectangle(Ink.Accent, null, new Rect(c.X, c.Y, s, s));
                    }
                }
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new byte[w * h * 4];
            bmp.CopyPixels(px, w * 4, 0);
            overlay.Drawn = drawn;
            overlay.Put((int)Math.Round(o.X), (int)Math.Round(o.Y), w, h, px);
        }

        // a tile's name on the overlay: "2 · main · chosen" in English
        internal static string TileName(Screen s, bool mark) { return mark ? Lang.F("{0} · chosen", NameOf(s)) : NameOf(s); }

        // the stream window drawn by Windows into the preview, in the picture's shape (black beside it)
        internal Area PreviewPicture()
        {
            int[] p = PicturePx();
            return Layout.PreviewFit(Preview.ActualWidth, Preview.ActualHeight, p[0], p[1]);
        }

        internal void UpdateThumb()
        {
            if (thumb == IntPtr.Zero || hwnd == IntPtr.Zero || !Preview.IsLoaded) return;
            try
            {
                Point o = Preview.TransformToAncestor(this).Transform(new Point(0, 0));
                Area f = PreviewPicture();
                double d = Dpi;
                var props = new Native.ThumbProps
                {
                    Flags = 0x1 | 0x4 | 0x8 | 0x10,       // destination, opacity, visible, client area only
                    Dest = new Native.Rect32 { Left = (int)Math.Round((o.X + f.X) * d), Top = (int)Math.Round((o.Y + f.Y) * d), Right = (int)Math.Round((o.X + f.Right) * d), Bottom = (int)Math.Round((o.Y + f.Bottom) * d) },
                    Opacity = 255,
                    Visible = 1,
                    ClientOnly = 1
                };
                Native.DwmUpdateThumbnailProperties(thumb, ref props);
            }
            catch { }
        }

        Tile TileOf(string id) { return tiles.FirstOrDefault(t => t.S.Id == id); }

        // the tile under a point of the stage (the front one first)
        internal Tile TileAt(Point p)
        {
            return tiles.Where(t => t.Spot != null && t.Spot.Shown && t.Spot.A.Has(p.X, p.Y)).OrderByDescending(t => t.Spot.Z).FirstOrDefault();
        }

        // ------------------------------------------------------------------------------------------------ views

        void OnView(object sender, RoutedEventArgs e) { SetView((string)((FrameworkElement)sender).Tag); }

        internal void SetView(string v)
        {
            if (!Views.Known(v)) return;
            if (v == Views.Mine && !Layout.Fits(set.Mine, screens))
            {
                // the first time: his layout starts as the screens are now, and he can move them at once
                set.Mine = Layout.From(Layout.Make(screens, StageArea, Views.All, chosen, null, null), StageArea);
                arranging = true;
                // (what to do is said in the line under the views)
            }
            if (v != Views.Mine) arranging = false;
            if (v == Views.Follow)
            {
                Screen under = PointerScreen(true);
                followShown = under != null && !set.Hidden.Contains(under.Id) ? under.Id : (followShown ?? chosen);
                followUnder = under != null ? under.Id : null;
                followSince = now();
            }
            if (v != view && view != Views.One && view != Views.Follow) backView = view;
            view = v;
            set.View = v;
            Buttons();
            Relayout();
            set.Save();
        }

        void Buttons()
        {
            AllBtn.IsChecked = view == Views.All;
            OneBtn.IsChecked = view == Views.One;
            FollowBtn.IsChecked = view == Views.Follow;
            BigBtn.IsChecked = view == Views.Big;
            MineBtn.IsChecked = view == Views.Mine;
            ArrangeBtn.Visibility = view == Views.Mine ? Visibility.Visible : Visibility.Collapsed;
            ArrangeBtn.Content = arranging ? Lang.T("done") : Lang.T("arrange");
            if (ViewHint != null) ViewHint.Text = ViewText();
            FollowBox.Visibility = view == Views.Big ? Visibility.Visible : Visibility.Collapsed;
            if (!arranging) Preview.Cursor = null;
        }

        // one small switch per screen in the header: click = hide / show; the chosen one underlined
        internal void ScreenSwitches()
        {
            if (ScreenBox.Children.Count != screens.Count) ScreenBox.Children.Clear();
            for (int i = 0; i < screens.Count; i++)
            {
                Screen s = screens[i];
                CheckBox b;
                if (ScreenBox.Children.Count <= i)
                {
                    b = new CheckBox { Style = (Style)FindResource("Check"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    b.Click += (o, e) => { string id = (string)((FrameworkElement)o).Tag; ToggleHide(id); };
                    ScreenBox.Children.Add(b);
                }
                b = (CheckBox)ScreenBox.Children[i];
                bool hidden = set.Hidden.Contains(s.Id);
                b.Tag = s.Id;
                b.IsChecked = !hidden;
                b.Content = new TextBlock { Text = hidden ? Lang.F("{0} hidden", s.Number) : s.Number.ToString(CultureInfo.InvariantCulture), FontWeight = s.Id == chosen ? FontWeights.Bold : FontWeights.Normal };
                b.ToolTip = SwitchTip(s, hidden, s.Id == chosen);
            }
        }

        internal static string SwitchTip(Screen s, bool hidden, bool isChosen)
        {
            string tip = hidden ? Lang.F("screen {0}: hidden (viewers do not see it). click to show it", NameOf(s)) : Lang.F("screen {0}: shown. click to hide it", NameOf(s));
            return isChosen ? Lang.F("{0}  ·  the chosen one", tip) : tip;
        }

        void OnArrange(object sender, RoutedEventArgs e) { Arrange(!arranging); }

        internal void Arrange(bool on)
        {
            if (on && view != Views.Mine) SetView(Views.Mine);
            arranging = on && view == Views.Mine;
            if (!arranging) set.Save();
            Buttons();
            Relayout();
        }

        internal void Choose(string id)
        {
            if (Layout.Index(screens, id) < 0) return;
            chosen = id;
            set.Chosen = id;
            Relayout();
        }

        // a double-click: that screen alone; again: back to what it was
        internal void Focus(string id)
        {
            if ((view == Views.One || view == Views.Follow) && ChosenNow == id) { SetView(backView == Views.One || backView == Views.Follow ? Views.All : backView); return; }
            chosen = id;
            set.Chosen = id;
            SetView(Views.One);
        }

        internal void ToggleHide(string id)
        {
            if (Layout.Index(screens, id) < 0) return;
            Tile t = TileOf(id);
            if (set.Hidden.Contains(id)) { set.Hidden.Remove(id); Say(0, Lang.F("screen {0} is shown again", t != null ? t.S.Number : 0)); }
            else { set.Hidden.Add(id); Say(0, Lang.F("screen {0} is hidden: viewers do not see it, the others close up", t != null ? t.S.Number : 0)); }
            if (engine != null) engine.SetHidden(id, set.Hidden.Contains(id));
            set.Save();
            Relayout();
        }

        internal void ToFront(string id, bool front)
        {
            if (set.Mine == null || !Layout.Fits(set.Mine, screens)) return;
            Layout.Order(set.Mine, id, front);
            Relayout();
        }

        // ------------------------------------------------------------------------------------------------ the mouse on the preview

        Tile dragTile;
        int dragCorner = -1;
        Point dragFrom;
        Area dragStart;
        bool dragged;

        // a point of the preview -> the stream's stage (null: in the black beside the picture)
        internal Point? ToStage(Point p)
        {
            int[] pic = PicturePx();
            double sx, sy;
            if (!Layout.ToStage(p.X, p.Y, Preview.ActualWidth, Preview.ActualHeight, pic[0], pic[1], out sx, out sy)) return null;
            return new Point(sx, sy);
        }

        // while dragging: the same mapping without the limit (the pointer may leave the picture)
        Point ToStageFree(Point raw)
        {
            int[] pic = PicturePx();
            Area f = PreviewPicture();
            return new Point((raw.X - f.X) / Math.Max(1, f.W) * pic[0], (raw.Y - f.Y) / Math.Max(1, f.H) * pic[1]);
        }

        void OnPreviewDown(object sender, MouseButtonEventArgs e)
        {
            Point? s = ToStage(e.GetPosition(Preview));
            if (s == null) return;
            Press(s.Value, e.ClickCount);
            if (dragTile != null) Preview.CaptureMouse();
            e.Handled = true;
        }

        void OnPreviewMove(object sender, MouseEventArgs e)
        {
            Point p = ToStageFree(e.GetPosition(Preview));
            if (dragTile != null && e.LeftButton == MouseButtonState.Pressed) { Drag(p); return; }
            if (!arranging) { if (Preview.Cursor != null) Preview.Cursor = null; return; }
            Tile t = TileAt(p);
            int c = t == null ? -1 : Layout.Corner(t.Spot.A, p.X, p.Y);
            Preview.Cursor = c == 0 || c == 2 ? Cursors.SizeNWSE : c == 1 || c == 3 ? Cursors.SizeNESW : t != null ? Cursors.SizeAll : null;
        }

        void OnPreviewUp(object sender, MouseButtonEventArgs e)
        {
            Lift(ToStageFree(e.GetPosition(Preview)));
            Preview.ReleaseMouseCapture();
        }

        void OnPreviewRight(object sender, MouseButtonEventArgs e)
        {
            Point? s = ToStage(e.GetPosition(Preview));
            if (s != null) TileMenu(s.Value);
            e.Handled = true;
        }

        void OnPreviewEnter(object sender, MouseEventArgs e)
        {
            overPreview = true;

        }

        void OnPreviewLeave(object sender, MouseEventArgs e) { overPreview = false; }

        internal void Press(Point p, int clicks)
        {
            dragTile = null;
            Tile t = TileAt(p);
            if (t == null) return;
            if (arranging)
            {
                dragTile = t;
                dragCorner = Layout.Corner(t.Spot.A, p.X, p.Y);
                dragFrom = p;
                dragStart = t.Spot.A;
                dragged = false;
                chosen = t.S.Id;
                set.Chosen = chosen;
                Layout.Order(set.Mine, t.S.Id, true);       // what is picked up comes to the front
                Relayout();
                return;
            }
            if (clicks >= 2) { Focus(t.S.Id); return; }
            Choose(t.S.Id);
        }

        internal void Drag(Point p)
        {
            if (dragTile == null || !arranging || dragTile.Spot == null) return;
            double dx = p.X - dragFrom.X, dy = p.Y - dragFrom.Y;
            if (!dragged && Math.Abs(dx) < 2 && Math.Abs(dy) < 2) return;
            dragged = true;
            var others = tiles.Where(t => t != dragTile && t.Spot != null && t.Spot.Shown).Select(t => t.Spot.A).ToList();
            Area a = dragCorner >= 0
                ? Layout.Resize(dragStart, dragCorner, dx, dy, others, StageArea, dragTile.S.Aspect)
                : Layout.Move(dragStart, dx, dy, others, StageArea, dragTile.S.Aspect);
            Layout.Put(set.Mine, dragTile.S.Id, a, StageArea);
            Relayout();
        }

        internal void Lift(Point p)
        {
            if (dragTile != null && dragged) { Drag(p); set.Save(); }
            dragTile = null;
            dragCorner = -1;
        }

        // ------------------------------------------------------------------------------------------------ right-click menus

        bool menuOpen;

        internal List<KeyValuePair<string, Action>> TileItems(Tile t)
        {
            var l = new List<KeyValuePair<string, Action>>();
            if (t == null) return l;
            string id = t.S.Id;
            l.Add(new KeyValuePair<string, Action>(view == Views.One || view == Views.Follow ? Lang.T("show them all again") : Lang.T("show only this one"), () => Focus(id)));
            l.Add(new KeyValuePair<string, Action>(Lang.T("hide it (viewers do not see it)"), () => ToggleHide(id)));
            if (view == Views.Mine)
            {
                l.Add(new KeyValuePair<string, Action>(Lang.T("to the front"), () => ToFront(id, true)));
                l.Add(new KeyValuePair<string, Action>(Lang.T("to the back"), () => ToFront(id, false)));
                l.Add(new KeyValuePair<string, Action>(Lang.T("put them all back as they stand"), () => { set.Mine = null; SetView(Views.Mine); }));
            }
            return l;
        }

        void TileMenu(Point p)
        {
            Tile t = TileAt(p);
            if (t == null) return;
            if (view != Views.Mine || !arranging) Choose(t.S.Id);
            OpenMenu(TileItems(t), Lang.F("screen {0}", NameOf(t.S)));
        }

        void OpenMenu(List<KeyValuePair<string, Action>> items, string title)
        {
            var m = new ContextMenu { Placement = PlacementMode.MousePoint };
            if (title != null) { m.Items.Add(new MenuItem { Header = title, IsEnabled = false }); m.Items.Add(new Separator()); }
            foreach (var kv in items)
            {
                if (kv.Value == null) { m.Items.Add(new Separator()); continue; }
                var mi = new MenuItem { Header = kv.Key };
                Action go = kv.Value;
                mi.Click += (s, e) => go();
                m.Items.Add(mi);
            }
            menuOpen = true;
            m.Closed += (s, e) => { menuOpen = false; Relayout(); };
            m.IsOpen = true;
        }

        // ------------------------------------------------------------------------------------------------ keys

        void OnKey(object sender, KeyEventArgs e)
        {
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys m = modifiers();
            if (k == Key.Escape) { if (arranging) { Arrange(false); e.Handled = true; } return; }      // not swallowed when nothing is being arranged
            if (m != ModifierKeys.None) return;
            string what = null;
            if (k >= Key.D0 && k <= Key.D9) what = ((int)(k - Key.D0)).ToString(CultureInfo.InvariantCulture);
            else if (k >= Key.NumPad0 && k <= Key.NumPad9) what = ((int)(k - Key.NumPad0)).ToString(CultureInfo.InvariantCulture);
            else if (k == Key.B) what = "b";
            else if (k == Key.H) what = "h";
            else if (k == Key.F) what = "f";
            if (what != null) { Press(what); e.Handled = true; }
        }

        // the same for a key pressed in the window and a key that works everywhere
        internal void Press(string what)
        {
            int n;
            if (what == "0") SetView(Views.All);
            else if (what == "b") SetView(Views.Big);
            else if (what == "f") SetView(Views.Follow);
            else if (what == "h") { Screen s = PointerScreen(false); if (s != null) ToggleHide(s.Id); }
            else if (what == "home") ShowControl();
            else if (int.TryParse(what, out n) && n >= 1 && n <= screens.Count)
            {
                chosen = screens[n - 1].Id;
                set.Chosen = chosen;
                SetView(Views.One);
            }
        }

        // the screen the pointer is on (or, over the preview, the tile it is over unless deskOnly)
        internal Screen PointerScreen(bool deskOnly)
        {
            Native.Pt p = pointer();
            if (!deskOnly && hwnd != IntPtr.Zero && previewHover())
            {
                try
                {
                    Point? s = ToStage(Preview.PointFromScreen(new Point(p.X, p.Y)));
                    Tile t = s == null ? null : TileAt(s.Value);
                    if (t != null) return t.S;
                }
                catch { }
            }
            return screens.FirstOrDefault(s => p.X >= s.X && p.X < s.X + s.W && p.Y >= s.Y && p.Y < s.Y + s.H);
        }

        internal static readonly int[] KeyIds = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 };

        // The keys that work everywhere: FUNCTION-STYLE KEYS ONLY (2026-12-12). Never Ctrl+Alt + a letter or a digit: on
        // Swiss, German, French, Polish, Nordic... keyboards AltGr IS Ctrl+Alt, and AltGr+2 types "@", AltGr+3 "#",
        // AltGr+7 "|": taking those keys would stop him typing them in every program.
        // (id, virtual key, name). 1..9 = that screen alone, 10 = all, 11 = one big, 12 = hide / show, 13 = this window, 14 = follow.
        internal static List<Tuple<int, uint, string>> GlobalKeys(int screenCount)
        {
            var l = new List<Tuple<int, uint, string>>();
            for (int i = 1; i <= Math.Min(9, screenCount); i++) l.Add(Tuple.Create(i, (uint)(0x70 + i - 1), "ctrl+alt+F" + i));   // VK_F1..VK_F9
            l.Add(Tuple.Create(10, 0x79u, "ctrl+alt+F10"));     // VK_F10
            l.Add(Tuple.Create(11, 0x7Au, "ctrl+alt+F11"));     // VK_F11
            l.Add(Tuple.Create(12, 0x7Bu, "ctrl+alt+F12"));     // VK_F12
            l.Add(Tuple.Create(13, 0x24u, "ctrl+alt+Home"));    // VK_HOME
            l.Add(Tuple.Create(14, 0x23u, "ctrl+alt+End"));     // VK_END
            return l;
        }

        bool keysOn;

        internal void RegisterKeys()
        {
            if (keysOn) foreach (int id in KeyIds) { try { unregister(id); } catch { } }
            keysOn = false;
            keysNotSet.Clear();
            if (!set.Keys) return;
            keysOn = true;
            uint mods = Native.ModCtrl | Native.ModAlt | Native.ModNoRepeat;
            foreach (var w in GlobalKeys(screens.Count))
            {
                bool ok;
                try { ok = register(w.Item1, mods, w.Item2); } catch { ok = false; }
                if (!ok) keysNotSet.Add(w.Item3);
            }
            if (keysNotSet.Count > 0) Say(2, TakenText(keysNotSet));
        }

        // "ctrl+alt+F12 is taken by another program: ..." (key names are never translated)
        internal static string TakenText(List<string> keys)
        {
            return Lang.N(keys.Count, "{0} is taken by another program: not set (the rest work)", "{0} are taken by another program: not set (the rest work)", string.Join(", ", keys));
        }

        // what a key that works everywhere does (WM_HOTKEY lands here)
        internal void OnHotKey(int id)
        {
            if (id >= 1 && id <= 9) Press(id.ToString(CultureInfo.InvariantCulture));
            else if (id == 10) Press("0");
            else if (id == 11) Press("b");
            else if (id == 12) Press("h");
            else if (id == 13) Press("home");
            else if (id == 14) Press("f");
        }

        void OnKeys(object sender, RoutedEventArgs e) { SetKeys(KeysBox.IsChecked == true); }

        internal void SetKeys(bool on)
        {
            set.Keys = on;
            KeysBox.IsChecked = on;
            RegisterKeys();
            if (on && keysNotSet.Count == 0) Say(1, Lang.T("the keys work in every program now (hover the box to see them)"));
            else if (!on) Say(0, Lang.T("the keys work only while this window has the keyboard"));
            set.Save();
        }

        void OnFollow(object sender, RoutedEventArgs e) { set.Follow = FollowBox.IsChecked == true; set.Save(); FollowTick(); }

        // "follow" (and "one big" with its tick): the screen the pointer rests on for 0.15 s; never a hidden one
        internal void FollowTick()
        {
            if (engine != null)
                foreach (Tile t in tiles.Where(x => x.Waiting))
                {
                    FeedState f = engine.State.FirstOrDefault(x => x.Id == t.S.Id);
                    if (f != null && f.Hwnd == t.Hwnd && f.ReadySeq >= t.PendingSeq && t.PendingSeq > 0) TileIsReady(t.S.Id, t.Hwnd, f.ReadySeq);
                }
            bool bigFollows = view == Views.Big && set.Follow;
            if (view != Views.Follow && !bigFollows) { if (onHiddenNote) { onHiddenNote = false; Line(); } return; }
            Screen under = PointerScreen(true);
            string u = under != null ? under.Id : null;
            if (u != followUnder) { followUnder = u; followSince = now(); }
            string cur = view == Views.Follow ? (followShown ?? chosen) : chosen;
            bool onH;
            string next = Layout.FollowStep(cur, u, (now() - followSince).TotalSeconds, set.Hidden, out onH);
            if (onH != onHiddenNote) { onHiddenNote = onH; Line(); }
            if (next != cur)
            {
                if (view == Views.Follow) followShown = next; else { chosen = next; set.Chosen = next; }
                Relayout();
            }
        }

        // ------------------------------------------------------------------------------------------------ the bottom line

        internal void Say(int level, string text)
        {
            said = text;
            sayLevel = level;
            sayUntil = now().AddSeconds(level == 2 ? 12 : 6);
            Line();
        }

        internal string Problem()
        {
            if (engine == null) return "";
            if (engine.GpuProblem.Length > 0) return engine.GpuProblem;
            foreach (FeedState f in engine.State)
                if (f.Problem.Length > 0 && !set.Hidden.Contains(f.Id)) return f.Problem;
            return "";
        }

        // the settings window's title in English (the layout's Title; Lang.Apply gives it the language's words). The stream
        // window's title ("caster · stream") is never translated: it is what he picks in Discord's list.
        internal const string SettingsTitle = "caster · settings (not this one)";

        // every title the settings window can have, one per language (a second Caster looks for the first one by its title,
        // and the two may have started in different languages)
        internal static List<string> SettingsTitles()
        {
            var all = new List<string> { SettingsTitle };
            foreach (string code in Lang.All)
                foreach (var p in Lang.Table(code))
                    if (p.Key == SettingsTitle && !all.Contains(p.Value)) all.Add(p.Value);
            return all;
        }

        internal static string Hint { get { return Lang.T("in Discord: share → applications → caster · stream"); } }
        internal static string HintMore { get { return Lang.T("in Discord: share → applications → caster · stream  ·  this window can be minimized: viewers only see the picture"); } }
        internal static string AskStream { get { return Lang.T("closing ends the picture for viewers: press x on this window to quit  ·  minimize this window instead"); } }
        internal static string AskX { get { return Lang.T("closing ends the picture for viewers: press x again to quit · minimize this window instead, the picture goes on"); } }
        internal static string OnHidden { get { return Lang.T("the pointer is on a hidden screen: the picture stays where it was"); } }
        internal static string Win10Words { get { return Lang.T("Windows 10 draws a yellow frame round each shared screen: Caster cannot turn it off there"); } }

        // one line under the views: what the chosen one does
        internal string ViewText()
        {
            if (view == Views.All) return Lang.T("all: every screen, as they stand on your desk");
            if (view == Views.One) return Lang.T("one: the chosen screen alone. click a screen to choose it, double-click to show it alone");
            if (view == Views.Follow) return Lang.T("follow: shows the screen your mouse is on");
            if (view == Views.Big) return Lang.T("one big: the chosen screen big, the others small");
            return arranging ? Lang.T("my layout: drag to move, pull a corner to size, right-click for more") : Lang.T("my layout: the screens where you put them  ·  arrange to change it");
        }

        // Windows' build number (10 = below 22000: no way to turn off the yellow capture frame); a test can pretend
        internal Func<int> WindowsBuild = () => Environment.OSVersion.Version.Build;

        internal void Line()
        {
            if (LastLine == null) return;
            string p = Problem();
            Screen want = Layout.Match(screens, ChosenNow), alone = Layout.Alone(screens, ChosenNow, set.Hidden);
            string note = onHiddenNote ? OnHidden
                        : (Shown == Views.One || Shown == Views.Big) && want != null && alone != null && want != alone ? Lang.F("screen {0} is hidden: showing screen {1}", want.Number, alone.Number) : "";
            bool hint = false;      // the line shows the hint (its tool tip then says more): a state, not a comparison of words
            if (now() < sayUntil && said.Length > 0) { LastLine.Text = said; LastLine.Foreground = sayLevel == 2 ? Ink.Red : sayLevel == 1 ? Ink.Go : Ink.Text; }
            else if (p.Length > 0) { LastLine.Text = p; LastLine.Foreground = Ink.Red; }
            else if (note.Length > 0) { LastLine.Text = note; LastLine.Foreground = Ink.Amber; }
            else { LastLine.Text = Hint; LastLine.Foreground = Ink.Dim; hint = true; }
            LastLine.ToolTip = hint ? HintMore : LastLine.Text;
            if (ViewHint != null) ViewHint.Text = ViewText();
            StateTag.Text = p.Length > 0 ? Lang.T("[ no picture ]") : Lang.T("[ live ]");
            StateTag.Foreground = p.Length > 0 ? Ink.Red : Ink.Accent;
        }

        internal void RateTick()
        {
            if (engine == null) return;
            int best = 0;
            foreach (FeedState f in engine.State)
            {
                long before;
                shownBefore.TryGetValue(f.Id, out before);
                best = Math.Max(best, (int)Math.Max(0, f.Shown - before));
                shownBefore[f.Id] = f.Shown;
            }
            rate = best;
            RateText.Text = RateWords(best);
            Line();
            DrawOverlay();          // "gives no picture" comes and goes
        }

        internal static string RateWords(int n) { return Lang.N(n, "{0} picture a second", "{0} pictures a second", Lang.Count(n)); }

        // ------------------------------------------------------------------------------------------------ the picture size viewers get

        internal static string Nice(string pic) { return pic.Replace("x", " × "); }

        internal static string SizeWords(string pic) { return Lang.F("quality: {0} ▾", Nice(pic)); }

        internal void ShowSize()
        {
            if (SizeText == null) return;
            SizeText.Text = SizeWords(set.Picture);
        }

        void OnSize(object sender, RoutedEventArgs e)
        {
            var items = Settings.Pictures.Select(p => new KeyValuePair<string, Action>((p == set.Picture ? "• " : "  ") + Nice(p), (Action)(() => SetPicture(p)))).ToList();
            OpenMenu(items, Lang.T("quality (the picture viewers get)"));
        }

        // a choice applies at once: the stream window takes that size
        internal void SetPicture(string p)
        {
            if (!Settings.Pictures.Contains(p)) return;
            set.Picture = p;
            set.Save();
            if (stream != null) { int[] px = PicturePx(); stream.Size(px[0], px[1]); }
            foreach (Tile t in tiles) t.Sent = null;
            Relayout();
            ShowSize();
        }

        internal int[] PicturePx()
        {
            string[] a = (Settings.Pictures.Contains(set.Picture) ? set.Picture : "1920x1080").Split('x');
            return new[] { int.Parse(a[0], CultureInfo.InvariantCulture), int.Parse(a[1], CultureInfo.InvariantCulture) };
        }

        // ------------------------------------------------------------------------------------------------ window messages

        const int WM_HOTKEY = 0x312, WM_DISPLAYCHANGE = 0x7E;

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY) { OnHotKey((int)wParam); handled = true; return IntPtr.Zero; }
            if (msg == 0x031E) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ReThumb));     // WM_DWMCOMPOSITIONCHANGED: the preview again
            if (msg == WM_DISPLAYCHANGE) { Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScreensMaybeChanged)); }
            if (msg == Native.TrayMessage) { Tray((int)lParam & 0xFFFF); handled = true; return IntPtr.Zero; }
            if (taskbarCreated != 0 && msg == taskbarCreated && trayAdded) { trayAdded = false; AddTray(); }
            return IntPtr.Zero;
        }

        // the preview (a DWM thumbnail of the stream window): registered again whenever the compositor restarted or it failed
        internal int thumbRegistrations;
        internal void ReThumb()
        {
            if (stream == null || hwnd == IntPtr.Zero || closing) return;
            if (thumb != IntPtr.Zero) { Native.DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            IntPtr t;
            if (Native.DwmRegisterThumbnail(hwnd, stream.Hwnd, out t) == 0) { thumb = t; thumbRegistrations++; UpdateThumb(); }
        }

        // the stream window must never stay minimized (a minimized window gives a window share no picture)
        internal int streamRestored;
        internal void StreamWatch()
        {
            if (stream == null || closing) return;
            if (Native.Minimized(stream.Hwnd))
            {
                Native.ShowWindow(stream.Hwnd, 4);      // SW_SHOWNOACTIVATE
                stream.Size(stream.W, stream.H);
                streamRestored++;
            }
        }

        // the stream window's taskbar button (or alt-tab) brings the control window; not when Windows itself handed it the
        // keyboard because this window was just minimized (that would undo the minimize)
        DateTime controlMinimizedAt = DateTime.MinValue;
        internal void StreamActivated()
        {
            if ((DateTime.UtcNow - controlMinimizedAt).TotalMilliseconds < 700) return;
            ShowControl();
        }

        // a close sent to the stream window (its taskbar button, "close all windows") only asks: it never counts as the x
        internal void StreamCloseAsked()
        {
            Say(2, AskStream);
            ShowControl();
        }

        // this window to the front (from the stream window's taskbar button, the icon near the clock, ctrl+alt+Home)
        internal void ShowControl()
        {
            if (closing) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!testing) { Activate(); Native.ComeForward(hwnd); }
        }

        // ------------------------------------------------------------------------------------------------ the icon near the clock

        IntPtr LoadIcon()
        {
            try
            {
                byte[] ico = null;
                using (Stream s = typeof(MainWindow).Assembly.GetManifestResourceStream("caster.ico"))
                    if (s != null) { var ms = new MemoryStream(); s.CopyTo(ms); ico = ms.ToArray(); }
                return Native.IconFrom(ico, Dpi > 1.4 ? 32 : 16);
            }
            catch { return IntPtr.Zero; }
        }

        internal void AddTray()
        {
            try
            {
                if (trayIcon == IntPtr.Zero) trayIcon = LoadIcon();
                trayAdded = Native.TrayAdd(hwnd, trayIcon, Lang.T("caster: double-click to show, right-click for more"));
            }
            catch { }
        }

        internal bool TrayAdded { get { return trayAdded; } }
        internal IntPtr TrayIcon { get { return trayIcon; } }

        internal void RemoveTray()
        {
            if (trayAdded) { Native.TrayRemove(hwnd); trayAdded = false; }
        }

        internal void Tray(int mouse)
        {
            if (mouse == 0x203) ShowControl();                     // double-click: show
            else if (mouse == 0x205) TrayMenu();                   // right-click: the menu
        }

        internal List<KeyValuePair<string, Action>> TrayItems()
        {
            var l = new List<KeyValuePair<string, Action>>();
            l.Add(new KeyValuePair<string, Action>(Lang.T("show caster"), ShowControl));
            l.Add(new KeyValuePair<string, Action>("-", null));
            l.Add(new KeyValuePair<string, Action>(Lang.T("all screens"), () => SetView(Views.All)));
            l.Add(new KeyValuePair<string, Action>(Lang.T("follow the pointer"), () => SetView(Views.Follow)));
            foreach (Screen s in screens)
            {
                int n = s.Number;
                l.Add(new KeyValuePair<string, Action>(Lang.F("screen {0} alone", NameOf(s)), () => Press(n.ToString(CultureInfo.InvariantCulture))));
            }
            l.Add(new KeyValuePair<string, Action>("-", null));
            l.Add(new KeyValuePair<string, Action>(Lang.T("quit"), () => { quitNow = true; Close(); }));
            return l;
        }

        void TrayMenu()
        {
            Native.SetForegroundWindow(hwnd);         // so the menu closes when he clicks elsewhere
            OpenMenu(TrayItems(), null);
        }

        // ------------------------------------------------------------------------------------------------ no caster inside caster

        internal void SendCover()
        {
            if (hwnd == IntPtr.Zero || engine == null) return;
            coverSent = WindowState == WindowState.Minimized ? new Native.Rect32[0] : new[] { Native.VisibleRect(hwnd) };
            engine.SetCover(coverSent);
        }

        // ------------------------------------------------------------------------------------------------ words on the tiles

        internal static Words DrawWords(string key, string text, double q)
        {
            var tf = new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 12 * q, Ink.Bright, 1);
            int w = (int)Math.Ceiling(ft.WidthIncludingTrailingWhitespace + 14 * q), h = (int)Math.Ceiling(ft.Height + 6 * q);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0A, 0x0D, 0x12)), new Pen(Ink.Accent, Math.Max(1, q)), new Rect(0.5, 0.5, w - 1, h - 1));
                dc.DrawText(ft, new Point(7 * q, 3 * q));
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new byte[w * h * 4];
            bmp.CopyPixels(px, w * 4, 0);
            return new Words { Key = key, Bgra = px, W = w, H = h };
        }

        // ------------------------------------------------------------------------------------------------ the window place

        // F4: the window fits the usable area (work area) of the screen; centred in it when it had to shrink
        internal void FitTo(Rect work)
        {
            double w = Math.Min(Width, work.Width), h = Math.Min(Height, work.Height);
            bool shrank = w < Width || h < Height;
            Width = Math.Max(Math.Min(MinWidth, work.Width), w);
            Height = Math.Max(Math.Min(MinHeight, work.Height), h);
            if (shrank || double.IsNaN(Left) || Left < work.Left || Top < work.Top || Left + Width > work.Right || Top + Height > work.Bottom)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = work.Left + (work.Width - Width) / 2;
                Top = work.Top + (work.Height - Height) / 2;
            }
        }

        bool RestorePlaceDone() { RestorePlace(); return WindowStartupLocation == WindowStartupLocation.Manual && !double.IsNaN(Left) && set.WinWidth >= 200; }

        void RestorePlace()
        {
            try
            {
                if (set == null || set.WinWidth < 200 || set.WinHeight < 200) return;
                Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                // a place on no screen (an old "out of sight" spot, an unplugged screen) is not used again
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
            if (set == null || set.Frozen) return;
            set.View = view;
            set.Chosen = chosen;
            if (testing) return;
            Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 200 || b.Height < 200) return;
            set.WinLeft = b.Left; set.WinTop = b.Top; set.WinWidth = b.Width; set.WinHeight = b.Height;
            set.WinMax = WindowState == WindowState.Maximized;
        }

        // the x asks once (closing ends the picture for viewers); a second x within 6 s quits; "quit" in the icon's menu never asks
        internal bool CloseNeedsAsk()
        {
            if (quitNow || demo) return false;
            if (now() < closeAskedUntil) return false;
            closeAskedUntil = now().AddSeconds(6);
            Say(2, AskX);
            return true;
        }

        internal void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (set == null) return;
            if (!closing && CloseNeedsAsk()) { e.Cancel = true; if (!testing) ShowControl(); return; }
            RememberPlace();
            set.Save();
            Shutdown();
        }

        // closing lets go of everything: the keys, the icon near the clock, the preview, the picture thread, the stream window
        internal void Shutdown()
        {
            closing = true;
            foreach (DispatcherTimer t in new[] { tickTimer, rateTimer, screensTimer }) if (t != null) t.Stop();
            if (keysOn) foreach (int id in KeyIds) { try { unregister(id); } catch { } }
            keysOn = false;
            RemoveTray();
            if (thumb != IntPtr.Zero) { Native.DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            if (overlay != null) { overlay.Dispose(); overlay = null; }
            if (engine != null) { engine.Dispose(); engine = null; }
            if (stream != null) { stream.Dispose(); stream = null; }
            if (trayIcon != IntPtr.Zero) { Native.DestroyIcon(trayIcon); trayIcon = IntPtr.Zero; }
        }

        // ------------------------------------------------------------------------------------------------ made-up tiles (pictures for the docs)

        static readonly string[] DemoColors = { "#1B3A5C", "#3A2A55", "#1F4A3A", "#4A3320" };

        // a made-up tile placed in the preview where the stream would show it
        void PlaceDemo(Tile t, bool on, Spot p, bool labels, bool mark)
        {
            t.Demo.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) return;
            Area f = PreviewPicture();
            int[] pic = PicturePx();
            double k = f.W / pic[0];
            Canvas.SetLeft(t.Demo, f.X + p.A.X * k); Canvas.SetTop(t.Demo, f.Y + p.A.Y * k);
            t.Demo.Width = p.A.W * k; t.Demo.Height = p.A.H * k;
            Panel.SetZIndex(t.Demo, p.Z);
            var g = (Grid)t.Demo;
            t.DemoLabel.Text = " " + TileName(t.S, mark) + " ";
            var frame = g.Children.OfType<Border>().First(b => (b.Tag as string) == "frame");
            frame.BorderBrush = mark ? Ink.Accent : Ink.Faint;
            frame.Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
            var lb = g.Children.OfType<Border>().First(b => (b.Tag as string) == "label");
            lb.Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
            foreach (Rectangle r in g.Children.OfType<Rectangle>().ToList()) g.Children.Remove(r);
            if (arranging)
                foreach (var al in new[] { Tuple.Create(HorizontalAlignment.Left, VerticalAlignment.Top), Tuple.Create(HorizontalAlignment.Right, VerticalAlignment.Top), Tuple.Create(HorizontalAlignment.Right, VerticalAlignment.Bottom), Tuple.Create(HorizontalAlignment.Left, VerticalAlignment.Bottom) })
                    g.Children.Add(new Rectangle { Width = 8, Height = 8, Fill = Ink.Accent, HorizontalAlignment = al.Item1, VerticalAlignment = al.Item2 });
        }

        FrameworkElement DemoTile(Screen s, out TextBlock label)
        {
            var g = new Grid { ClipToBounds = true };
            Color c = (Color)ColorConverter.ConvertFromString(DemoColors[(s.Number - 1) % DemoColors.Length]);
            g.Background = new LinearGradientBrush(c, Color.FromRgb((byte)(c.R / 3), (byte)(c.G / 3), (byte)(c.B / 3)), 45);
            var canvas = new Canvas();
            var rnd = new Random(s.Number * 7);
            // a few made-up windows on the made-up screen
            for (int i = 0; i < 3; i++)
            {
                double x = 0.06 + rnd.NextDouble() * 0.4, y = 0.1 + rnd.NextDouble() * 0.35, w = 0.3 + rnd.NextDouble() * 0.25, h = 0.25 + rnd.NextDouble() * 0.25;
                var win = new Border { Background = new SolidColorBrush(Color.FromArgb(235, 0x10, 0x14, 0x1C)), BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x2A, 0x36, 0x48)), BorderThickness = new Thickness(1), Tag = new Rect(x, y, w, h) };
                win.Child = new Border { Background = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x2C, 0x3C)), Height = 6, VerticalAlignment = VerticalAlignment.Top };
                canvas.Children.Add(win);
            }
            canvas.SizeChanged += (o, e) =>
            {
                foreach (Border b in canvas.Children.OfType<Border>())
                {
                    var r = (Rect)b.Tag;
                    Canvas.SetLeft(b, r.X * canvas.ActualWidth); Canvas.SetTop(b, r.Y * canvas.ActualHeight);
                    b.Width = r.Width * canvas.ActualWidth; b.Height = r.Height * canvas.ActualHeight;
                }
            };
            g.Children.Add(canvas);
            g.Children.Add(new Border { BorderThickness = new Thickness(2), BorderBrush = Ink.Faint, Tag = "frame" });
            label = new TextBlock { Text = " " + NameOf(s) + " ", Foreground = Ink.Bright, Background = Ink.Dark, FontWeight = FontWeights.Bold, FontSize = 11, Padding = new Thickness(3, 0, 3, 0) };
            g.Children.Add(new Border { BorderBrush = Ink.Accent, BorderThickness = new Thickness(1), Child = label, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(7), Tag = "label" });
            return g;
        }

        // ------------------------------------------------------------------------------------------------ pictures of the window, tests

        void OffScreen(double w, double h)
        {
            testing = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            Width = w; Height = h;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
        }

        // Caster.exe --shot <png> [all|one|follow|big|arrange]: the control window with MADE-UP tiles in its preview
        public void Shot(string png, string state)
        {
            demo = true;
            set = new Settings { Frozen = true };
            OffScreen(1180, 720);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 0;
                try
                {
                    chosen = screens.First(s => s.Main).Id;
                    if (state == "one") SetView(Views.One);
                    else if (state == "follow") { followShown = screens.First(s => s.Number == 3).Id; view = Views.Follow; Buttons(); }
                    else if (state == "big") SetView(Views.Big);
                    else if (state == "arrange")
                    {
                        set.Hidden.Add(screens.First(s => s.Aspect < 1).Id);         // screen 1 hidden: it takes no room
                        SetView(Views.Mine);
                        Area st = StageArea;
                        Screen main = screens.First(s => s.Main);
                        var rest = screens.Where(s => !s.Main && s.Aspect >= 1).ToList();
                        Layout.Put(set.Mine, main.Id, new Area(0, 0, st.W * 0.62, st.W * 0.62 / main.Aspect), st);
                        double y = 0;
                        foreach (Screen s in rest) { double w = st.W * 0.38; Layout.Put(set.Mine, s.Id, new Area(st.W * 0.62, y, w, w / s.Aspect), st); y += w / s.Aspect; }
                        arranging = true;
                        Buttons();

                    }
                    else SetView(Views.All);
                    if (state != "arrange") { said = ""; sayUntil = DateTime.MinValue; }
                    RateText.Text = RateWords(60);
                    Relayout();
                    Line();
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

        static async System.Threading.Tasks.Task Until(Func<bool> ok, double seconds)
        {
            var w = Stopwatch.StartNew();
            while (!ok() && w.Elapsed.TotalSeconds < seconds) await System.Threading.Tasks.Task.Delay(50);
        }

        // a tile's child window, in the stream window's client pixels
        Area ChildArea(Tile t)
        {
            Native.Rect32 r;
            Native.GetWindowRect(t.Hwnd, out r);
            var o = new Native.Pt();
            Native.ClientToScreen(stream.Hwnd, ref o);
            return new Area(r.Left - o.X, r.Top - o.Y, r.Right - r.Left, r.Bottom - r.Top);
        }

        // the tiles' windows are shown only once the picture thread has drawn for them: wait for that (never a fixed sleep)
        async System.Threading.Tasks.Task Settle()
        {
            await Until(() => { List<Spot> want = Spots(); return tiles.All(t => { Spot p = want.FirstOrDefault(x => x.S.Id == t.S.Id); bool on = p != null && p.Shown && !p.A.Empty; return on == Native.Visible(t.Hwnd); }); }, 2);
        }

        // Caster.exe --uitest <folder> <resultFile>: the real windows (the control window off screen, the stream window where
        // it always is), the real screens, real pictures
        public async void UiTest(string folder, string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            void check(string name, bool ok, string detail = "") { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); }
            Action<string> info = t => lines.Add("INFO  " + t);
            Func<Area, Area, bool> near = (a, b) => Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1 && Math.Abs(a.W - b.W) <= 1.5 && Math.Abs(a.H - b.H) <= 1.5;
            Func<Tile, Point> middle = t => new Point(t.Spot.A.X + t.Spot.A.W / 2, t.Spot.A.Y + t.Spot.A.H / 2);
            try
            {
                string W = Path.GetFullPath(folder);
                TestFolder.Fresh(W);
                AppPaths.Use(Path.Combine(W, "data"));
                set = Settings.Load();
                DateTime clock = new DateTime(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);
                bool hover = false;
                Native.Pt at = new Native.Pt { X = -30000, Y = -30000 };
                now = () => clock;
                previewHover = () => hover;
                pointer = () => at;
                modifiers = () => ModifierKeys.None;       // the real keyboard (someone may hold ctrl right now) is not part of the test
                var registered = new List<string>();
                var unregistered = new List<int>();
                register = (id, mods, vk) => { registered.Add(id + ":" + mods + ":" + vk); return id != 12; };      // ctrl+alt+F12 "taken by another program"
                unregister = id => unregistered.Add(id);
                OffScreen(1180, 720);
                await Until(() => engine != null && engine.State.Length == screens.Count && engine.State.All(f => f.Shown > 0), 10);
                // On an invisible test desktop (ondesk) Windows gives no window capture and takes no icon near the clock:
                // those checks are SKIPPED there (with this reason) and only run on the real desktop.
                string desk = Native.DesktopName();
                WindowGrab probe = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(stream.Hwnd, 0.4, true));
                bool captureOk = probe.Problem.Length == 0 && probe.Width > 0;
                bool realDesk = desk.Equals("Default", StringComparison.OrdinalIgnoreCase);
                string whyNot = "this desktop (\"" + desk + "\") gives no window capture" + (probe.Problem.Length > 0 ? " (" + probe.Problem + ")" : "") + ": it runs on the real desktop only";
                void checkCap(string name, bool ok, string detail = "") { if (captureOk) check(name, ok, detail); else lines.Add("SKIP  " + name + "   [" + whyNot + "]"); }
                bool onScreen = Environment.GetEnvironmentVariable("CASTER_ONSCREEN") == "1";     // the stream window on a real screen for a moment: only when asked (the owner may be at the PC)
                info("desktop: " + desk + "; window capture " + (captureOk ? "works" : "does not work here") + "; the stream window shown on a real screen: " + (onScreen ? "yes (CASTER_ONSCREEN=1)" : "no"));
                List<Native.Mon> mons = Native.Monitors();
                Func<Native.Rect32, bool> offAll = r => mons.All(m => r.Right <= m.X || r.Left >= m.X + m.W || r.Bottom <= m.Y || r.Top >= m.Y + m.H);
                Native.Rect32 sr;
                Native.GetWindowRect(stream.Hwnd, out sr);

                // ---- the two windows
                Native.Rect32 sc = stream.Client();
                check("the stream window \"caster · stream\": a window of its own (not WPF); the control window is \"caster · settings (not this one)\"; exactly 1920 x 1080 real pixels, off every screen, with a taskbar button",
                    Native.FindOwn(StreamWindow.Title) == stream.Hwnd && Title == Lang.T("caster · settings (not this one)") && sc.Right == 1920 && sc.Bottom == 1080 && offAll(sr) && (Native.WindowLong(stream.Hwnd, -20) & 0x40000) != 0 && Native.Visible(stream.Hwnd),
                    sc.Right + "x" + sc.Bottom + " at " + sr.Left + "," + sr.Top);
                check("one tile per screen, each a child window of the stream window", tiles.Count == screens.Count && tiles.All(t => t.Hwnd != IntPtr.Zero && Native.GetAncestor(t.Hwnd, 1) == stream.Hwnd), tiles.Count + " tiles, " + screens.Count + " screens");
                check("pictures arrive on every tile", engine.State.All(f => f.Shown > 0), string.Join(" ", engine.State.Select(f => f.Shown)));

                // ---- keys
                check("the keys that work everywhere are asked for: ctrl+alt+F1..F" + Math.Min(9, screens.Count) + ", F10, F11, F12, Home, End (through the hook: no real key is taken in a test)",
                    registered.Count == Math.Min(9, screens.Count) + 5 && registered.All(r => r.Contains(":16387:")) && registered.Contains("1:16387:112") && registered.Contains("13:16387:36") && registered.Contains("14:16387:35"), string.Join(" ", registered));
                bool typeable = registered.Any(r => { uint vk = uint.Parse(r.Split(':')[2]); return (vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A) || (vk >= 0x60 && vk <= 0x69) || (vk >= 0xBA && vk <= 0xE2); })
                    || GlobalKeys(9).Any(k => (k.Item2 >= 0x30 && k.Item2 <= 0x39) || (k.Item2 >= 0x41 && k.Item2 <= 0x5A) || (k.Item2 >= 0x60 && k.Item2 <= 0x69) || (k.Item2 >= 0xBA && k.Item2 <= 0xE2));
                check("NO global key is Ctrl+Alt (= AltGr on Swiss and many other keyboards) plus a letter, a digit or a sign: AltGr+2 must still type @, AltGr+3 #, AltGr+7 |",
                    !typeable && GlobalKeys(9).All(k => (k.Item2 >= 0x70 && k.Item2 <= 0x7B) || k.Item2 == 0x24 || k.Item2 == 0x23));
                check("a key taken by another program: the line says which one, the others still work", keysNotSet.SequenceEqual(new[] { "ctrl+alt+F12" }) && LastLine.Text == TakenText(new List<string> { "ctrl+alt+F12" }) && LastLine.Text.Contains("ctrl+alt+F12"), LastLine.Text);
                clock = clock.AddSeconds(13);
                Line();
                check("the bottom line says what to share and that this window may be minimized; the state tag says [ live ]; the picker says what viewers get",
                    LastLine.Text == Hint && (string)LastLine.ToolTip == HintMore && StateTag.Text == Lang.T("[ live ]") && SizeText.Text == SizeWords("1920x1080") && ViewHint.Text == ViewText(), LastLine.Text + " / " + SizeText.Text);

                // ---- every view: the child windows exactly where the layout maths puts them
                string where = "";
                foreach (string v in new[] { Views.All, Views.One, Views.Follow, Views.Big })
                {
                    SetView(v);
                    await Settle();
                    List<Spot> want = Spots();
                    bool ok = tiles.All(t => { Spot p = want.First(x => x.S.Id == t.S.Id); return p.Shown ? Native.Visible(t.Hwnd) && near(ChildArea(t), p.A) : !Native.Visible(t.Hwnd); });
                    bool sizes = tiles.All(t => t.Sent != null && (!want.First(x => x.S.Id == t.S.Id).Shown || Math.Abs(t.Sent.W - want.First(x => x.S.Id == t.S.Id).A.W) <= 1.5));
                    check("view \"" + v + "\": every tile where the layout maths puts it in the stream, the picture thread told its size in pixels", ok && sizes, string.Join(" ", tiles.Select(t => ChildArea(t).ToString())));
                    where += v + ": " + string.Join(" ", tiles.Select(t => Native.Visible(t.Hwnd) ? ChildArea(t).ToString() : "-")) + "  ";
                }
                info(where.Trim());
                SetView(Views.All);
                List<Spot> allNow = Spots();
                info("\"all\" covers " + (Layout.Coverage(allNow.Where(p => p.Shown).Select(p => p.A), StageArea) * 100).ToString("0") + " % of the 1920 x 1080 stream with all " + screens.Count + " screens");

                // ---- nothing but black outside the tiles, as a window share sees the STREAM window (every tile in test colours)
                async System.Threading.Tasks.Task<string> stageClean(string where2, string png)
                {
                    engine.SetPulse(null, true);
                    foreach (string pic in new[] { "1280x720", "2560x1440", "1920x1080" })
                        foreach (string v in new[] { Views.Big, Views.One, Views.All })
                        {
                            SetPicture(pic); SetView(v);
                            hover = !hover; Relayout();
                            await System.Threading.Tasks.Task.Delay(80);
                        }
                    ToggleHide(screens[0].Id);
                    hover = false; Relayout();
                    await System.Threading.Tasks.Task.Delay(700);
                    WindowGrab g = await System.Threading.Tasks.Task.Run(() => WindowGrab.Snap(stream.Hwnd, 1.0));
                    List<Spot> sp = Spots();
                    ToggleHide(screens[0].Id);
                    engine.SetPulse(null, false);
                    if (g.Pixels == null) return "no picture (" + g.Problem + ")";
                    var allowed = sp.Where(p => p.Shown && !p.A.Empty).Select(p => new Area(p.A.X - 1, p.A.Y - 1, p.A.W + 2, p.A.H + 2)).ToList();
                    int badPx = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, white = 0;
                    for (int y = 0; y < g.PixH; y++)
                        for (int x = 0; x < g.PixW; x++)
                        {
                            if (allowed.Any(a => a.Has(x, y))) continue;
                            int i = (y * g.PixW + x) * 4;
                            byte B = g.Pixels[i], G = g.Pixels[i + 1], R = g.Pixels[i + 2];
                            if (Math.Max(B, Math.Max(G, R)) <= 24) continue;
                            badPx++;
                            if (R > 200 && G > 200 && B > 200) white++;
                            minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                        }
                    // no picture is ever saved: a tile may hold a real screen's picture (review round 3, finding 4)
                    return (g.PixW == 1920 && g.PixH == 1080 ? "" : "picture " + g.PixW + "x" + g.PixH + " ") + (badPx == 0 ? "" : where2 + ": " + badPx + " pixels not black outside the tiles (" + white + " white), from " + minX + "," + minY + " to " + maxX + "," + maxY);
                }
                string dirtyOff = captureOk ? await stageClean("off every screen", null) : "";
                checkCap("the STREAM window, captured like Discord does, is plain black outside the tiles after 9 size and view changes, names on and off, a screen hidden: off every screen", dirtyOff.Length == 0, dirtyOff);
                Screen top = screens.Where(x => !x.Main).OrderBy(x => x.Y < 0 ? 0 : 1).ThenByDescending(x => x.W * x.H).FirstOrDefault();
                if (captureOk && onScreen && top != null && top.W >= 1920 && top.H >= 1080)
                {
                    Native.SetWindowPos(stream.Hwnd, Native.Bottom, top.X, top.Y, 1920, 1080, Native.NoActivate);
                    string dirtyOn = await stageClean("on screen " + top.Number, null);
                    stream.Size(1920, 1080);
                    check("... the same with the stream window on a real screen (screen " + top.Number + ", behind every window, a few seconds)", dirtyOn.Length == 0, dirtyOn);
                }

                // ---- the preview: Windows draws the stream window into the control window
                engine.SetPulse(null, true);
                WindowGrab gp = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(hwnd, 2));
                WindowGrab gs = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(stream.Hwnd, 2));
                engine.SetPulse(null, false);
                info("the off-screen stream window in 2 s: Windows' own capture gave " + gs.Frames + " pictures, " + gs.Changes + " changed; the control window (with the preview, a DWM thumbnail of it) gave " + gp.Frames + ", " + gp.Changes + " changed");
                checkCap("Windows' capture of the off-screen stream window gets new pictures, and the preview (a DWM thumbnail) shows them live", gs.Changes >= 20 && gp.Changes >= 20, gs.Changes + " / " + gp.Changes);
                Area pf = PreviewPicture();
                Point? outside = ToStage(new Point(pf.X > 3 ? 1 : pf.Right - 1 + 3, Preview.ActualHeight / 2));
                double ksx, ksy;
                bool corner0 = Layout.ToStage(pf.X, pf.Y, Preview.ActualWidth, Preview.ActualHeight, 1920, 1080, out ksx, out ksy) && ksx == 0 && ksy == 0;
                check("the preview keeps the picture's shape with black beside it; its corner is the stream's corner; a click in the black does nothing", Math.Abs(pf.W / pf.H - 16.0 / 9) < 0.01 && corner0 && (pf.X <= 3 || outside == null), pf.ToString());

                // ---- the stream keeps its size whatever the control window does
                async System.Threading.Tasks.Task<string> streamOk(string what)
                {
                    engine.SetPulse(null, true);
                    WindowGrab g = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(stream.Hwnd, 1.5));
                    engine.SetPulse(null, false);
                    Native.Rect32 c = stream.Client();
                    return c.Right == 1920 && c.Bottom == 1080 && g.Width == 1920 && g.Height == 1080 && g.Changes >= 15 ? "" : what + ": " + c.Right + "x" + c.Bottom + ", capture " + g.Width + "x" + g.Height + ", " + g.Changes + " changed";
                }
                Width = 700; Height = 500; UpdateLayout();
                string r1 = await streamOk("control window resized");
                Left = -31000; Top = -29000; UpdateLayout();
                string r2 = await streamOk("control window moved");
                WindowState = WindowState.Minimized;
                await System.Threading.Tasks.Task.Delay(200);
                string r3 = await streamOk("control window minimized");
                WindowState = WindowState.Normal;
                Left = -30000; Top = -30000; Width = 1100; Height = 720; UpdateLayout();
                string r4 = await streamOk("control window back");
                IntPtr rc = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);
                System.Runtime.InteropServices.Marshal.StructureToPtr(new Native.Rect32 { Left = sr.Left, Top = sr.Top, Right = sr.Left + 2880, Bottom = sr.Top + 1620 }, rc, false);
                Native.SendMessage(stream.Hwnd, 0x02E0, new IntPtr(144 | (144 << 16)), rc);      // WM_DPICHANGED: "150 % here"
                System.Runtime.InteropServices.Marshal.FreeHGlobal(rc);
                string r5 = await streamOk("asked to change its scale");
                checkCap("the stream stays exactly 1920 x 1080 and keeps getting new pictures when the control window is resized, moved, minimized and brought back, and when Windows asks it to change its scale",
                    r1 + r2 + r3 + r4 + r5 == "" && stream.DpiAsked > 0, r1 + r2 + r3 + r4 + r5);
                lines.Add("SKIP  the control window moved to a screen with another scale   [every screen of this PC is at 100 %: the scale message was sent to the stream window instead]");
                SetPicture("2560x1440");
                Native.Rect32 c2 = stream.Client();
                WindowGrab g25 = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(stream.Hwnd, 1));
                check("a choice in the picker applies at once: the stream window is 2560 x 1440, the line says \"quality: 2560 × 1440\"", c2.Right == 2560 && c2.Bottom == 1440 && SizeText.Text == SizeWords("2560x1440"),c2.Right + "x" + c2.Bottom);
                checkCap("... and what a window capture gets is 2560 x 1440", g25.Width == 2560 && g25.Height == 1440, g25.Width + "x" + g25.Height);
                SetPicture("1280x720");
                check("... and 1280 x 720", stream.Client().Right == 1280 && stream.Client().Bottom == 720);
                SetPicture("1920x1080");

                // ---- click, double-click (stage points, as the preview hands them over)
                Func<Tile, Point> viaPreview = t =>
                {
                    Area f = PreviewPicture();
                    Point m = middle(t);
                    Point? s = ToStage(new Point(f.X + m.X / 1920 * f.W, f.Y + m.Y / 1080 * f.H));
                    return s ?? new Point(-1, -1);
                };
                Tile t1 = tiles[1];
                Press(viaPreview(t1), 1);
                hover = true; Relayout();
                check("a click on a tile in the preview chooses its screen: its switch is in bold, the overlay marks it",
                    chosen == t1.S.Id && markId == t1.S.Id && ((TextBlock)((CheckBox)ScreenBox.Children[1]).Content).FontWeight == FontWeights.Bold);
                // the overlay: over the preview, in the control window only, the tiles' rectangles scaled to the preview
                {
                    Area pf2 = PreviewPicture();
                    Point po = Preview.PointToScreen(new Point(pf2.X, pf2.Y));
                    Native.Rect32 orc;
                    Native.GetWindowRect(overlay.Hwnd, out orc);
                    double k2 = overlay.W / 1920.0;
                    var wantRects = Spots().Where(p => p.Shown).OrderBy(p => p.Z).Select(p => new Area(p.A.X * k2, p.A.Y * k2, p.A.W * k2, p.A.H * k2)).ToList();
                    int oex = Native.WindowLong(overlay.Hwnd, -20);
                    check("the overlay sits exactly over the preview's picture, owned by this window, click-through, never activated, not a window anyone lists; its frames are the layout scaled to the preview",
                        Math.Abs(orc.Left - po.X) <= 1 && Math.Abs(orc.Top - po.Y) <= 1 && Math.Abs(overlay.W - pf2.W * Dpi) <= 1 && Native.Owner(overlay.Hwnd, 4) == hwnd && (oex & 0x20) != 0 && (oex & 0x08000000) != 0 && (oex & 0x80) != 0
                        && overlay.Drawn.Count == wantRects.Count && overlay.Drawn.Zip(wantRects, (a, b) => near(a, b)).All(x => x) && Native.Visible(overlay.Hwnd),
                        orc.Left + "," + orc.Top + " vs " + po.X + "," + po.Y + "; " + overlay.Drawn.Count + " frames");
                    WindowState = WindowState.Minimized;
                    await System.Threading.Tasks.Task.Delay(150);
                    bool hiddenMin = !Native.Visible(overlay.Hwnd);
                    WindowState = WindowState.Normal;
                    Left = -30000; Top = -30000;
                    await System.Threading.Tasks.Task.Delay(150);
                    check("... it hides when this window is minimized and comes back with it", hiddenMin && Native.Visible(overlay.Hwnd));
                }
                Press(viaPreview(t1), 2);
                await Settle();
                check("a double-click shows that screen alone", view == Views.One && chosen == t1.S.Id && tiles.Count(t => Native.Visible(t.Hwnd)) == 1);
                Press(viaPreview(t1), 2);
                await Settle();
                check("a double-click again goes back", view == Views.All && tiles.All(t => Native.Visible(t.Hwnd)));
                SetView(Views.Big);
                Tile small = tiles.First(t => t.S.Id != chosen);
                Press(middle(small), 1);
                check("\"one big\": a click on a small one makes it the big one", chosen == small.S.Id && Spots().First(p => p.S.Id == small.S.Id).A.W >= Spots().Max(p => p.A.W) - 0.01);
                SetView(Views.All);


                // ---- a hidden screen takes no room and is not captured
                Tile th = tiles[0];
                ToggleHide(th.S.Id);
                await Until(() => !engine.State.First(f => f.Id == th.S.Id).Started, 3);
                List<Spot> hs = Spots();
                var sw0 = (CheckBox)ScreenBox.Children[0];
                check("hide: that screen takes no room (the others close up), its child window is gone, it is NOT captured at all, its switch says hidden",
                    !hs.First(p => p.S.Id == th.S.Id).Shown && hs.Count(p => p.Shown) == screens.Count - 1 && !Native.Visible(th.Hwnd) && !engine.State.First(f => f.Id == th.S.Id).Started
                    && sw0.IsChecked == false && (string)sw0.ToolTip == SwitchTip(th.S, true, th.S.Id == chosen) && ((TextBlock)sw0.Content).Text == Lang.F("{0} hidden", th.S.Number),string.Join(" ", hs.Where(p => p.Shown).Select(p => p.A.ToString())));
                sw0.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Settle();
                await Until(() => engine.State.First(f => f.Id == th.S.Id).Fw > 0, 4);
                check("its switch in the header shows it again: back in the layout, captured again", !set.Hidden.Contains(th.S.Id) && Native.Visible(th.Hwnd) && engine.State.First(f => f.Id == th.S.Id).Fw > 0);
                chosen = th.S.Id;
                ToggleHide(th.S.Id);
                SetView(Views.One);
                Screen nextVisible = Layout.Alone(screens, th.S.Id, set.Hidden);
                await Settle();
                clock = clock.AddSeconds(13); Line();
                check("\"one\" with the chosen screen hidden: the next screen is shown, the line says so", nextVisible != th.S && Native.Visible(tiles.First(t => t.S == nextVisible).Hwnd) && LastLine.Text == Lang.F("screen {0} is hidden: showing screen {1}", th.S.Number, nextVisible.Number), LastLine.Text);
                ToggleHide(th.S.Id);
                SetView(Views.All);

                // ---- his layout (in the stream's pixels, as the preview hands them over)
                SetView(Views.Mine);
                check("\"my layout\" the first time: made from what the stream shows, ready to arrange, names and handles on", Layout.Fits(set.Mine, screens) && arranging && ArrangeBtn.Visibility == Visibility.Visible && overlay.Drawn.Count > 0);
                Tile ta = tiles.OrderBy(t => t.Spot.A.W * t.Spot.A.H).First();
                Area a0 = ta.Spot.A;
                Point p0 = middle(ta);
                Press(p0, 1); Drag(new Point(p0.X + 25, p0.Y + 15)); Drag(new Point(p0.X + 61, p0.Y + 37)); Lift(new Point(p0.X + 61, p0.Y + 37));
                Area a1 = ta.Spot.A;
                check("drag a tile: it moves, keeps its size and shape, its child window follows", Math.Abs(a1.W - a0.W) < 0.01 && (Math.Abs(a1.X - a0.X) > 20 || Math.Abs(a1.Y - a0.Y) > 20) && near(ChildArea(ta), a1), a0 + " -> " + a1);
                p0 = middle(ta);
                Press(p0, 1); Drag(new Point(p0.X + 9000, p0.Y + 9000)); Lift(new Point(p0.X + 9000, p0.Y + 9000));
                Area a2 = ta.Spot.A;
                check("dragged far away: it stops at the stream's corner, never leaves it", a2.Inside(StageArea) && Math.Abs(a2.Right - 1920) < 0.6 && Math.Abs(a2.Bottom - 1080) < 0.6, a2.ToString());
                Tile tb = tiles.Where(t => t != ta).OrderByDescending(t => t.Spot.A.W * t.Spot.A.H).First();
                Area b = tb.Spot.A;
                p0 = middle(ta);
                double wantX = b.X - 6 - ta.Spot.A.W, wantY = b.Y + 4;
                if (wantX < 0) wantX = b.Right + 6;
                Point drop = new Point(p0.X + (wantX - ta.Spot.A.X), p0.Y + (wantY - ta.Spot.A.Y));
                Press(p0, 1); Drag(drop); Lift(drop);
                Area a3 = ta.Spot.A;
                var xs = tiles.Where(t => t != ta).SelectMany(t => new[] { t.Spot.A.X, t.Spot.A.Right }).Concat(new[] { 0.0, 1920.0 }).ToList();
                var ys = tiles.Where(t => t != ta).SelectMany(t => new[] { t.Spot.A.Y, t.Spot.A.Bottom }).Concat(new[] { 0.0, 1080.0 }).ToList();
                bool meets = xs.Any(x => Math.Abs(a3.X - x) < 0.6 || Math.Abs(a3.Right - x) < 0.6) && ys.Any(y => Math.Abs(a3.Y - y) < 0.6 || Math.Abs(a3.Bottom - y) < 0.6);
                check("dropped a few pixels off another tile's edges: it sticks to the nearest edges (both ways)", meets && (Math.Abs(a3.X - wantX) > 0.5 || Math.Abs(a3.Y - wantY) > 0.5), a3.ToString());
                Area c0 = ta.Spot.A;
                Point corner = new Point(c0.Right - 3, c0.Bottom - 3);
                int which = Layout.Corner(c0, corner.X, corner.Y);
                Press(corner, 1); Drag(new Point(corner.X - 60, corner.Y)); Lift(new Point(corner.X - 60, corner.Y));
                Area c1 = ta.Spot.A;
                check("pull a corner: the size changes, the shape stays, the opposite corner stays", which == 2 && Math.Abs(c1.W - c0.W) > 30 && Math.Abs(c1.W / c1.H - ta.S.Aspect) < 0.01 * ta.S.Aspect && Math.Abs(c1.X - c0.X) < 0.6 && Math.Abs(c1.Y - c0.Y) < 0.6, c0 + " -> " + c1);
                Press(new Point(ta.Spot.A.X + 2, ta.Spot.A.Y + 2), 1);
                Drag(new Point(-9000, -9000)); Lift(new Point(-9000, -9000));
                check("a corner pulled past the stream: limited by it, every tile stays inside", tiles.All(t => t.Spot.A.Inside(StageArea)), ta.Spot.A.ToString());
                List<KeyValuePair<string, Action>> menu = TileItems(tb);
                menu.First(kv => kv.Key == Lang.T("to the back")).Value();
                check("right-click \"to the back\"", set.Mine.Places.First(p => p.Id == tb.S.Id).Z == 0);
                menu.First(kv => kv.Key == Lang.T("to the front")).Value();
                check("... \"to the front\" (its child window last in the stream's order)", set.Mine.Places.First(p => p.Id == tb.S.Id).Z == screens.Count - 1 && tb.Spot.Z == screens.Count - 1);
                Arrange(false);
                check("arrange off: no handles, the layout stays", !arranging && Layout.Fits(set.Mine, screens) && view == Views.Mine);
                string mineNow = string.Join(" ", tiles.Select(t => t.Spot.A.ToString()));

                // ---- tiles nobody sees get no copies
                SetView(Views.One);
                await System.Threading.Tasks.Task.Delay(300);
                var copied0 = engine.State.ToDictionary(f => f.Id, f => f.Copied);
                await System.Threading.Tasks.Task.Delay(1500);
                string seenId = Layout.Alone(screens, chosen, set.Hidden).Id;
                check("in \"one\" the screens not shown still have their newest picture kept (a switch shows it at once)", engine.State.All(f => f.Fw > 0 && f.Started),
                    string.Join(" ", engine.State.Select(f => (f.Copied - copied0[f.Id]).ToString())));
                SetView(Views.Mine);
                await Until(() => engine.State.All(f => f.Fw > 0), 4);
                check("... and when they come into view their picture is there again", engine.State.All(f => f.Fw > 0));

                // ---- screens changing twice in a row; his layout comes back with the screens
                List<Screen> all4 = screens.ToList();
                ScreensChanged(all4.Take(all4.Count - 1).ToList());
                bool mineDuring = view == Views.Mine && Shown == Views.All;
                ScreensChanged(all4);
                await System.Threading.Tasks.Task.Delay(800);
                await Until(() => engine.State.Length == all4.Count && engine.State.All(f => f.Started && f.Fw > 0), 5);
                info("tile windows given anew after their swap chain had to go (a screen went and came back): " + windowsRenewed);
                check("a screen going and coming back quickly (two changes overlapping): one tile per screen, each with its child window and pictures",
                    tiles.Count == all4.Count && tiles.All(t => t.Hwnd != IntPtr.Zero && Native.IsWindow(t.Hwnd)) && engine.State.All(f => f.Started && f.Fw > 0));
                check("... \"my layout\" stays chosen meanwhile (\"all\" is shown) and comes back with the screens, his places kept", mineDuring && view == Views.Mine && Shown == Views.Mine
                    && string.Join(" ", tiles.Select(t => t.Spot.A.ToString())) == mineNow);

                // ---- FAIL CLOSED in the window
                List<string> hiddenBefore = set.Hidden.ToList(), knownBefore = set.Known.ToList();
                set.Hidden = new List<string> { "a screen that is not here" };
                var strangeList = screens.Select(x => new Screen { Key = x == screens[screens.Count - 1] ? "a stranger" : x.Key, Device = x.Device, X = x.X, Y = x.Y, W = x.W, H = x.H, Main = x.Main, Handle = x.Handle, Number = x.Number }).ToList();
                Welcome(strangeList);
                check("a hidden screen that cannot be found and a screen nobody knows: that one starts hidden, the line says so", set.Hidden.Contains("a stranger") && LastLine.Text == StrangersText(1, screens.Count.ToString(CultureInfo.InvariantCulture)), LastLine.Text);
                set.Hidden = hiddenBefore; set.Known = knownBefore;
                said = ""; sayUntil = DateTime.MinValue;
                SetView(Views.All);

                // ---- the keys (the same code the keys that work everywhere call)
                Press("1");
                check("1 (ctrl+alt+F1): screen 1 alone", view == Views.One && chosen == screens[0].Id);
                if (screens.Count > 1) { OnHotKey(2); check("ctrl+alt+F2 (WM_HOTKEY id 2): screen 2 alone", view == Views.One && chosen == screens[1].Id); }
                OnHotKey(11);
                check("ctrl+alt+F11: one big, the others small", view == Views.Big);
                OnHotKey(10);
                check("ctrl+alt+F10: all", view == Views.All);
                Screen ps = screens[screens.Count - 1];
                at = new Native.Pt { X = ps.X + 10, Y = ps.Y + 10 };
                OnHotKey(12);
                check("ctrl+alt+F12: the screen the pointer is on is hidden; again: shown", set.Hidden.Contains(ps.Id));
                OnHotKey(12);
                check("... shown again", !set.Hidden.Contains(ps.Id));
                var kd = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.D1) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                OnKey(this, kd);
                var kb = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.B) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                OnKey(this, kb);
                check("the same keys without ctrl+alt work while this window has the keyboard (1, then b)", view == Views.Big && chosen == screens[0].Id && kd.Handled && kb.Handled,
                    view + " " + (chosen == screens[0].Id) + " " + kd.Handled + " " + kb.Handled + " modifiers " + Keyboard.Modifiers);
                unregistered.Clear();
                SetKeys(false);
                check("keys everywhere off: every key given back", KeyIds.All(unregistered.Contains) && !set.Keys);
                registered.Clear();
                SetKeys(true);
                check("... and on again", registered.Count == Math.Min(9, screens.Count) + 5);

                // ---- follow the pointer
                Screen sa = screens[0], sb = screens[screens.Count > 1 ? 1 : 0], sh = screens[screens.Count > 2 ? 2 : 0];
                at = new Native.Pt { X = sa.X + 5, Y = sa.Y + 5 };
                OnHotKey(14);
                await Settle();
                check("ctrl+alt+End: \"follow\", showing the screen the pointer is on", view == Views.Follow && followShown == sa.Id && FollowBtn.IsChecked == true && Native.Visible(tiles.First(t => t.S == sa).Hwnd));
                at = new Native.Pt { X = sb.X + 5, Y = sb.Y + 5 };
                FollowTick();
                clock = clock.AddSeconds(0.1);
                FollowTick();
                bool stayed = followShown == sa.Id;
                clock = clock.AddSeconds(0.06);
                FollowTick();
                check("follow: a quick trip over another screen (0.1 s) changes nothing; a rest of 0.16 s does", stayed && followShown == sb.Id);
                ToggleHide(sh.Id);
                at = new Native.Pt { X = sh.X + 5, Y = sh.Y + 5 };
                FollowTick(); clock = clock.AddSeconds(2); FollowTick();
                await Settle();
                clock = clock.AddSeconds(13); Line();
                check("follow, the pointer on a HIDDEN screen: it is never shown, the picture stays where it was, the line says so", followShown == sb.Id && !Native.Visible(tiles.First(t => t.S == sh).Hwnd) && LastLine.Text == OnHidden, LastLine.Text);
                ToggleHide(sh.Id);
                WindowState = WindowState.Minimized;
                at = new Native.Pt { X = sa.X + 5, Y = sa.Y + 5 };
                FollowTick(); clock = clock.AddSeconds(0.2); FollowTick();
                await Settle();
                check("follow works while this window is minimized", followShown == sa.Id && Native.Visible(tiles.First(t => t.S == sa).Hwnd));
                WindowState = WindowState.Normal;
                Left = -30000; Top = -30000;
                SetView(Views.Big);
                check("\"one big\" has the quiet tick \"the big one follows the pointer\"; \"one\" has none", FollowBox.Visibility == Visibility.Visible);
                set.Follow = true;
                at = new Native.Pt { X = sb.X + 5, Y = sb.Y + 5 };
                FollowTick(); clock = clock.AddSeconds(0.4); FollowTick();
                check("... ticked: the big one is the screen the pointer rests on", chosen == sb.Id);
                set.Follow = false;
                SetView(Views.One);
                check("... (\"one\": no tick)", FollowBox.Visibility == Visibility.Collapsed);
                SetView(Views.All);

                // ---- no caster inside caster
                SendCover();
                Native.Rect32 vr = Native.VisibleRect(hwnd);
                check("the cover box sent to the picture thread is the control window's own place", coverSent.Length == 1 && coverSent[0].Left == vr.Left && coverSent[0].Top == vr.Top && coverSent[0].Right == vr.Right);

                // ---- the stream window's taskbar button / close
                WindowState = WindowState.Minimized;
                await System.Threading.Tasks.Task.Delay(800);       // a click on its taskbar button (not Windows' own hand-over right after a minimize)
                stream.Activated();
                await System.Threading.Tasks.Task.Delay(100);
                check("activating the stream window (its taskbar button, alt-tab) brings the control window back", WindowState == WindowState.Normal);
                Left = -30000; Top = -30000;
                Native.SendMessage(stream.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);       // WM_CLOSE on the stream window
                await Until(() => LastLine.Text == AskStream, 3);
                check("closing the stream window from its taskbar button asks, like the x (nothing closes)", stream != null && Native.IsWindow(stream.Hwnd) && LastLine.Text == AskStream, LastLine.Text);
                clock = clock.AddSeconds(7);

                // ---- tray
                List<KeyValuePair<string, Action>> tray = TrayItems();
                tray.First(kv => kv.Key == Lang.F("screen {0} alone", NameOf(screens[0]))).Value();
                check("the icon's menu: \"screen 1 alone\"", view == Views.One && chosen == screens[0].Id);
                tray.First(kv => kv.Key == Lang.T("follow the pointer")).Value();
                check("... \"follow the pointer\"", view == Views.Follow);
                tray.First(kv => kv.Key == Lang.T("all screens")).Value();
                check("... \"all screens\", and it has \"show caster\" and \"quit\"", view == Views.All && tray.Any(kv => kv.Key == Lang.T("quit") && kv.Value != null) && tray.Any(kv => kv.Key == Lang.T("show caster")));
                bool added = false;
                if (realDesk && onScreen) { AddTray(); added = TrayAdded; RemoveTray(); }       // an icon near his clock, even for a moment: only when asked
                if (!realDesk || !onScreen) lines.Add("SKIP  the icon near the clock: Windows accepts it and takes it away again   [" + (realDesk ? "it would show near his clock for a moment: only with CASTER_ONSCREEN=1" : "this desktop (\"" + desk + "\") has no taskbar: it runs on the real desktop only") + "]"); else
                check("the icon near the clock: Windows accepts it (made from caster.ico) and takes it away again", added && TrayIcon != IntPtr.Zero);

                // ---- what it costs
                SetView(Views.All);
                await System.Threading.Tasks.Task.Delay(1000);
                using (Process me = Process.GetCurrentProcess())
                {
                    me.Refresh();
                    TimeSpan cpu0 = me.TotalProcessorTime;
                    var shown0 = engine.State.ToDictionary(f => f.Id, f => f.Shown);
                    var swc = Stopwatch.StartNew();
                    await System.Threading.Tasks.Task.Delay(10000);
                    me.Refresh();
                    double secs = swc.Elapsed.TotalSeconds, cpu = (me.TotalProcessorTime - cpu0).TotalSeconds;
                    info("10 s with all " + screens.Count + " screens in a 1920 x 1080 stream (names off): processor " + (100 * cpu / secs / Environment.ProcessorCount).ToString("0.00") + " % of the whole PC (" + (100 * cpu / secs).ToString("0") + " % of one core); pictures a second per tile: "
                        + string.Join("  ", screens.Select(x => x.Label + ": " + ((engine.State.First(f => f.Id == x.Id).Shown - shown0[x.Id]) / secs).ToString("0.0"))));
                    check("10 s with every screen showing: never more than about 60 pictures a second on a tile", screens.All(x => (engine.State.First(f => f.Id == x.Id).Shown - shown0[x.Id]) / secs < 63));
                }
                // all four captured (their newest pictures copied and kept), ONE shown
                SetView(Views.One);
                await System.Threading.Tasks.Task.Delay(1000);
                using (Process me = Process.GetCurrentProcess())
                {
                    me.Refresh();
                    TimeSpan cpu0 = me.TotalProcessorTime;
                    var kept0 = engine.State.ToDictionary(f => f.Id, f => f.Copied);
                    long ticks0 = engine.Ticks;
                    var swc = Stopwatch.StartNew();
                    await System.Threading.Tasks.Task.Delay(10000);
                    me.Refresh();
                    double secs = swc.Elapsed.TotalSeconds, cpu = (me.TotalProcessorTime - cpu0).TotalSeconds;
                    info("10 s in \"one\" (all " + screens.Count + " captured and kept, one shown): processor " + (100 * cpu / secs / Environment.ProcessorCount).ToString("0.00") + " % of the whole PC (" + (100 * cpu / secs).ToString("0") + " % of one core); pictures copied a second: "
                        + string.Join("  ", screens.Select(x => x.Label + ": " + ((engine.State.First(f => f.Id == x.Id).Copied - kept0[x.Id]) / secs).ToString("0.0"))) + "; the picture thread turned " + ((engine.Ticks - ticks0) / secs).ToString("0.0") + " times a second");
                    check("... never more copies than turns of the picture thread (about 60 a second)", screens.All(x => (engine.State.First(f => f.Id == x.Id).Copied - kept0[x.Id]) / secs < 63));
                }
                SetView(Views.All);
                engine.SetPulse(null, true);
                await System.Threading.Tasks.Task.Delay(500);
                using (Process me = Process.GetCurrentProcess())
                {
                    me.Refresh();
                    TimeSpan cpu0 = me.TotalProcessorTime;
                    long shownAll = engine.State.Sum(f => f.Shown);
                    var swc = Stopwatch.StartNew();
                    await System.Threading.Tasks.Task.Delay(10000);
                    me.Refresh();
                    double secs = swc.Elapsed.TotalSeconds, cpu = (me.TotalProcessorTime - cpu0).TotalSeconds;
                    double per = (engine.State.Sum(f => f.Shown) - shownAll) / secs / screens.Count;
                    info("10 s with every tile changing every picture: processor " + (100 * cpu / secs / Environment.ProcessorCount).ToString("0.00") + " % of the whole PC (" + (100 * cpu / secs).ToString("0") + " % of one core), " + per.ToString("0.0") + " pictures a second per tile");
                    check("the busiest case stays at about 60 pictures a second per tile, never more", per > 40 && per < 63, per.ToString("0.0"));
                }
                engine.SetPulse(null, false);

                // ---- THE STREAM IS ALWAYS CLEAN: only tile pictures (here test colours) and black, in every state
                async System.Threading.Tasks.Task<string> onlyPictures(string state)
                {
                    engine.SetPulse(null, true);
                    await System.Threading.Tasks.Task.Delay(500);
                    WindowGrab g = await System.Threading.Tasks.Task.Run(() => WindowGrab.Snap(stream.Hwnd, 0.6));
                    engine.SetPulse(null, false);
                    if (g.Pixels == null) return state + ": no picture";
                    int odd = 0, firstX = -1, firstY = -1;
                    for (int i = 0; i < g.Pixels.Length; i += 4)
                    {
                        int B = g.Pixels[i], G = g.Pixels[i + 1], R = g.Pixels[i + 2];
                        bool black = Math.Max(B, Math.Max(G, R)) <= 24;
                        bool c1 = Math.Abs(R - 0x6B) <= 8 && Math.Abs(G - 0xA8) <= 8 && Math.Abs(B - 0xFF) <= 8;      // the two test colours
                        bool c2 = Math.Abs(R - 0xFF) <= 8 && Math.Abs(G - 0xC8) <= 8 && Math.Abs(B - 0x3C) <= 8;
                        if (black || c1 || c2) continue;
                        if (odd++ == 0) { firstX = (i / 4) % g.PixW; firstY = (i / 4) / g.PixW; }
                    }
                    return odd == 0 ? "" : state + ": " + odd + " pixels that are neither a picture nor black (first at " + firstX + "," + firstY + "); feeds: "
                        + string.Join(" | ", engine.State.Select(f => f.Id.Substring(Math.Max(0, f.Id.Length - 12)) + " pulse " + f.Pulse + " swap " + f.HasSwap + " " + f.Bw + "x" + f.Bh + " shown " + f.Shown + " broken " + f.Broken + " starts " + f.Starts + " last break: " + f.LastBreak));
                }
                var cleanFails = new List<string>();
                hover = true;
                SetView(Views.All); cleanFails.Add(await onlyPictures("all, pointer over the preview"));
                SetView(Views.Mine); Arrange(true); cleanFails.Add(await onlyPictures("my layout, arranging"));
                Arrange(false);
                at = new Native.Pt { X = screens[0].X + 5, Y = screens[0].Y + 5 };
                SetView(Views.Follow); cleanFails.Add(await onlyPictures("follow"));
                SetView(Views.All);
                engine.SimulateGone(screens[screens.Count - 1].Id);
                cleanFails.Add(await onlyPictures("all, a screen that gives no picture for a moment"));
                hover = false;
                await Until(() => engine.State.All(f => f.Started && !f.Broken), 4);
                string cf = string.Join("; ", cleanFails.Where(x => x.Length > 0));
                checkCap("the stream holds ONLY the screens' pictures and black: no frame, no name, no handle, no word, in \"all\" with the pointer over the preview, while arranging, in \"follow\", with a screen giving no picture", cf.Length == 0, cf);

                // ---- would a window picker list it? (Discord's own list cannot be seen from here)
                string awayPick = Native.PickerSays(stream.Hwnd);
                bool awayOk = Native.PickerLists(stream.Hwnd);
                string behindPick = "not measured";
                bool behindOk = false;
                Screen topS = screens.Where(x => !x.Main).OrderBy(x => x.Y < 0 ? 0 : 1).ThenByDescending(x => x.W * x.H).FirstOrDefault();
                if (onScreen && topS != null)
                {
                    Native.SetWindowPos(stream.Hwnd, Native.Bottom, topS.X, topS.Y, 1920, 1080, Native.NoActivate);      // behind every window (on screen 3, not the main one)
                    behindPick = Native.PickerSays(stream.Hwnd);
                    behindOk = Native.PickerLists(stream.Hwnd);
                    stream.Size(1920, 1080);
                }
                info("what a window picker checks, for \"caster \u00B7 stream\": off every screen: " + awayPick + "; behind every window: " + behindPick);
                check("\"caster \u00B7 stream\" passes every test a window picker usually makes, off every screen (and behind every window when that was tried)", awayOk && (!onScreen || topS == null || behindOk), awayPick);

                // ---- smoothness: what a window capture of the STREAM gets while one screen plays moving pictures
                async System.Threading.Tasks.Task<WindowGrab> smooth(string v, double secs)
                {
                    SetView(v);
                    string movingId = Layout.Alone(screens, chosen, set.Hidden).Id;
                    engine.SetPulse(movingId, true);
                    await System.Threading.Tasks.Task.Delay(300);
                    engine.ResetStep();
                    WindowGrab g = await System.Threading.Tasks.Task.Run(() => WindowGrab.Measure(stream.Hwnd, secs, true));
                    engine.SetPulse(null, false);
                    return g;
                }
                double soakSecs = captureOk ? 10 : 0.5;
                WindowGrab sAll = await smooth(Views.All, soakSecs);
                double stepAll = engine.MaxStepMs;
                WindowGrab sOne = await smooth(Views.One, soakSecs);
                double stepOne = engine.MaxStepMs;
                string sm = "off every screen: all " + (sAll.Frames / sAll.Seconds).ToString("0.0") + " a second, longest gap " + sAll.MaxGapMs.ToString("0") + " ms; one " + (sOne.Frames / sOne.Seconds).ToString("0.0") + " a second, longest gap " + sOne.MaxGapMs.ToString("0") + " ms; the picture thread's longest turn " + Math.Max(stepAll, stepOne).ToString("0.0") + " ms";
                if (captureOk && onScreen && topS != null)
                {
                    stream.Where = "behind";
                    Native.SetWindowPos(stream.Hwnd, Native.Bottom, topS.X, topS.Y, 1920, 1080, Native.NoActivate);
                    WindowGrab bAll = await smooth(Views.All, 5);
                    stream.Where = "away";
                    stream.Size(1920, 1080);
                    sm += "; behind every window on screen " + topS.Number + ": all " + (bAll.Frames / bAll.Seconds).ToString("0.0") + " a second, longest gap " + bAll.MaxGapMs.ToString("0") + " ms";
                }
                info("a window capture of the stream, one screen changing every picture, " + soakSecs + " s: " + sm);
                checkCap("the stream off every screen is smooth: about 60 pictures a second (at least 55) and no gap over 50 ms, in \"all\" and in \"one\"; nothing waits for a screen's refresh (the picture thread's longest turn under 16 ms)",
                    sAll.Frames / sAll.Seconds >= 55 && sOne.Frames / sOne.Seconds >= 55 && sAll.MaxGapMs <= 50 && sOne.MaxGapMs <= 50 && Math.Max(stepAll, stepOne) < 16, sm);
                SetView(Views.All);

                // ---- the switch: from the key (or the pointer's rest) to the new screen's picture in the stream
                double Ms(long from, long to) { return (to - from) * 1000.0 / Stopwatch.Frequency; }
                var keyTimes = new List<double>();
                var parts = new List<string>();
                for (int round = 0; round < 6; round++)
                {
                    Screen target = screens[round % screens.Count];
                    if (set.Hidden.Contains(target.Id)) continue;
                    Press(((round + 1) % screens.Count + 1).ToString(CultureInfo.InvariantCulture));       // somewhere else first
                    await System.Threading.Tasks.Task.Delay(250);
                    long t0 = Stopwatch.GetTimestamp();
                    OnHotKey(target.Number);
                    await Until(() => engine.State.First(f => f.Id == target.Id).FirstShownAt > t0, 2);
                    FeedState kf = engine.State.First(f => f.Id == target.Id);
                    long t1s = kf.FirstShownAt;
                    keyTimes.Add(t1s > t0 ? Ms(t0, t1s) : 9999);
                    parts.Add("taken " + Ms(t0, kf.WishAt).ToString("0") + ", put " + kf.ShowMs.ToString("0"));
                }
                var followTimes = new List<double>();
                SetView(Views.Follow);
                for (int round = 0; round < 6; round++)
                {
                    Screen target = screens[(round + 1) % screens.Count];
                    if (target.Id == followShown) target = screens[(round + 2) % screens.Count];
                    at = new Native.Pt { X = target.X + 7, Y = target.Y + 7 };
                    FollowTick();                                   // the pointer arrives (and does not move any more)
                    clock = clock.AddSeconds(Layout.FollowRest);    // it rests 0.15 s
                    long t0 = Stopwatch.GetTimestamp();
                    FollowTick();                                   // the switch
                    await Until(() => engine.State.First(f => f.Id == target.Id).FirstShownAt > t0, 2);
                    long t1s = engine.State.First(f => f.Id == target.Id).FirstShownAt;
                    followTimes.Add(t1s > t0 ? Ms(t0, t1s) : 9999);
                    await System.Threading.Tasks.Task.Delay(150);
                }
                info("the switch, from the key to the new screen's picture in the stream: " + string.Join(", ", keyTimes.Select(x => x.ToString("0"))) + " ms; from the pointer's 0.15 s rest (pointer still): " + string.Join(", ", followTimes.Select(x => x.ToString("0"))) + " ms (key: " + string.Join("; ", parts) + ")");
                check("a switch shows the new screen's picture within two turns of the picture thread (35 ms), from a key and from the pointer's rest, with the pointer not moving",
                    keyTimes.Count > 0 && keyTimes.All(x => x <= 35) && followTimes.All(x => x <= 35), keyTimes.Max().ToString("0") + " / " + followTimes.Max().ToString("0") + " ms");
                SetView(Views.All);

                // ---- soak: a switch every half second (CASTER_SOAK seconds, 30 by default)
                {
                    double soak = 30;
                    double envSoak;
                    if (double.TryParse(Environment.GetEnvironmentVariable("CASTER_SOAK") ?? "", NumberStyles.Float, CultureInfo.InvariantCulture, out envSoak) && envSoak > 0) soak = envSoak;
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    uint h0 = Native.Handles(), g0 = Native.GdiUser();
                    long managed0 = GC.GetTotalMemory(true);
                    long m0;
                    using (Process me = Process.GetCurrentProcess()) { me.Refresh(); m0 = me.PrivateMemorySize64; }
                    var sw = Stopwatch.StartNew();
                    int switches = 0, missed = 0, wrong = 0;
                    double worst = 0;
                    var rnd = new Random(7);
                    string lastMiss = "";
                    while (sw.Elapsed.TotalSeconds < soak)
                    {
                        int pick = rnd.Next(4);
                        Screen target = screens[rnd.Next(screens.Count)];
                        // a screen already shown alone would not change: take the next one (a real switch every time)
                        await Settle();
                        if (tiles.Count(t => Native.Visible(t.Hwnd)) == 1 && Native.Visible(tiles.First(t => t.S == target).Hwnd)) target = screens[target.Number % screens.Count];
                        long t0 = Stopwatch.GetTimestamp();
                        if (pick == 0) { if (view == Views.One && chosen == target.Id) target = screens[(target.Number) % screens.Count]; OnHotKey(target.Number); }
                        else if (pick == 1)
                        {
                            if (view != Views.Follow) SetView(Views.Follow);
                            if (followShown == target.Id) target = screens[(target.Number) % screens.Count];
                            at = new Native.Pt { X = target.X + 9, Y = target.Y + 9 };
                            FollowTick(); clock = clock.AddSeconds(Layout.FollowRest); t0 = Stopwatch.GetTimestamp(); FollowTick();
                        }
                        else if (pick == 2) { SetView(view == Views.All ? Views.Big : Views.All); target = null; }
                        else { SetView(view == Views.Big ? Views.All : Views.Big); target = null; }
                        switches++;
                        if (target != null)
                        {
                            await Until(() => engine.State.First(f => f.Id == target.Id).FirstShownAt > t0, 1);
                            long t1s = engine.State.First(f => f.Id == target.Id).FirstShownAt;
                            if (t1s <= t0) { missed++; lastMiss = view + " " + target.Label; }
                            else worst = Math.Max(worst, Ms(t0, t1s));
                            await Settle();
                            Tile shownT = tiles.FirstOrDefault(t => Native.Visible(t.Hwnd));
                            if (tiles.Count(t => Native.Visible(t.Hwnd)) != 1 || shownT == null || shownT.S.Id != target.Id) wrong++;
                        }
                        else
                        {
                            await Settle();
                            List<Spot> want = Spots();
                            if (!tiles.All(t => { Spot p = want.First(x => x.S.Id == t.S.Id); return p.Shown == Native.Visible(t.Hwnd); })) wrong++;
                        }
                        await System.Threading.Tasks.Task.Delay(500);
                    }
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    await System.Threading.Tasks.Task.Delay(300);
                    uint h1 = Native.Handles(), g1 = Native.GdiUser();
                    long managed1 = GC.GetTotalMemory(true);
                    long m1;
                    using (Process me = Process.GetCurrentProcess()) { me.Refresh(); m1 = me.PrivateMemorySize64; }
                    string soakInfo = (int)sw.Elapsed.TotalSeconds + " s, " + switches + " switches, " + missed + " missed, " + wrong + " showing the wrong screen, slowest " + worst.ToString("0") + " ms; handles " + h0 + " -> " + h1 + ", window objects " + g0 + " -> " + g1
                        + ", managed memory " + (managed0 >> 20) + " -> " + (managed1 >> 20) + " MB, private memory " + (m0 >> 20) + " -> " + (m1 >> 20) + " MB (the graphics driver's share of it swings by 100 MB and more)" + (lastMiss.Length > 0 ? ", last miss: " + lastMiss : "");
                    info("soak: " + soakInfo);
                    // leaks show as handles, window objects and managed memory that grow; private memory only for a big jump
                    check("soak: a switch every half second, each one shows the right screen's picture, none missed, no growth in handles, window objects or memory",
                        missed == 0 && wrong == 0 && (int)h1 - (int)h0 < 80 && (int)g1 - (int)g0 < 20 && managed1 - managed0 < 20L * 1024 * 1024 && m1 - m0 < 200L * 1024 * 1024, soakInfo);
                }
                SetView(Views.All);

                // ==== round 3 (review): privacy, lost window, cost ====
                SetView(Views.All);
                await Settle();

                // 1. a hidden screen shows nothing old when it comes back
                {
                    Tile tu = tiles[tiles.Count - 1];
                    IntPtr before = tu.Hwnd;
                    ToggleHide(tu.S.Id);
                    await Until(() => tu.Hwnd != before, 2);
                    long t0 = Stopwatch.GetTimestamp();
                    ToggleHide(tu.S.Id);
                    await Settle();
                    double unhideMs = tu.ShownStamp > t0 ? (tu.ShownStamp - t0) * 1000.0 / Stopwatch.Frequency : -1;
                    info("un-hide: the screen's tile was on view " + unhideMs.ToString("0") + " ms after it was shown again (a new capture, its first picture drawn first)");
                    check("a hidden screen that is shown again gets a NEW window, the old one (which showed the picture from before) is gone, and its tile is made visible only after the new picture was drawn",
                        tu.Hwnd != before && !Native.IsWindow(before) && Native.Visible(tu.Hwnd) && tu.ShownStamp >= tu.ReadyStamp && tu.ReadyStamp > t0, unhideMs.ToString("0") + " ms");
                    if (captureOk)
                    {
                        // the same as a window share sees it: the tile shows test colours, is hidden, the colours stop, it comes back:
                        // no picture captured during the comeback may show the test colours (= the picture from before the hide)
                        engine.SetPulse(tu.S.Id, true);
                        await Until(() => engine.State.First(f => f.Id == tu.S.Id).Pulse, 2);
                        await System.Threading.Tasks.Task.Delay(300);
                        ToggleHide(tu.S.Id);
                        await Until(() => !Native.Visible(tu.Hwnd) || tu.Hwnd == IntPtr.Zero, 2);
                        engine.SetPulse(null, false);
                        await System.Threading.Tasks.Task.Delay(200);
                        Spot sp = Layout.Make(screens, StageArea, Shown, ChosenNow, set.Mine, new HashSet<string>(set.Hidden.Where(h => h != tu.S.Id))).First(p => p.S == tu.S);
                        WindowGrab watch = WindowGrab.Watch(stream.Hwnd, (int)(sp.A.X + sp.A.W / 2), (int)(sp.A.Y + sp.A.H / 2), 5);
                        await System.Threading.Tasks.Task.Delay(400);
                        ToggleHide(tu.S.Id);
                        await Settle();
                        await System.Threading.Tasks.Task.Delay(800);
                        watch.Finish();
                        Func<int, bool> testColour = c => { int r = (c >> 16) & 255, g2 = (c >> 8) & 255, b = c & 255; return (Math.Abs(r - 0x6B) <= 8 && Math.Abs(g2 - 0xA8) <= 8 && Math.Abs(b - 0xFF) <= 8) || (Math.Abs(r - 0xFF) <= 8 && Math.Abs(g2 - 0xC8) <= 8 && Math.Abs(b - 0x3C) <= 8); };
                        int old = watch.Probed.Count(testColour);
                        info("un-hide seen by a window capture: " + watch.Probed.Count + " pictures read at the tile's middle, " + old + " of them with the picture from before the hide");
                        check("as a window share sees it: the FIRST picture of a screen shown again is never the one from before the hide", watch.Probed.Count > 0 && old == 0, watch.Probed.Count + " pictures, " + old + " old");
                    }
                    else lines.Add("SKIP  as a window share sees it: the first picture of a screen shown again is never the one from before the hide   [" + whyNot + "]");
                }

                // 5. a close sent to the stream window only asks; it never counts as the second x ("close all windows")
                {
                    clock = clock.AddSeconds(20);
                    Native.SendMessage(stream.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    await Until(() => LastLine.Text == AskStream, 2);
                    var xa = new CancelEventArgs();
                    OnWindowClosing(this, xa);
                    bool firstAsks = xa.Cancel;
                    Native.SendMessage(stream.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);       // the stream after the x (the other order)
                    await System.Threading.Tasks.Task.Delay(200);
                    check("\"close all windows\": a close sent to the stream window only asks; the x afterwards still asks; a stream close after the x never quits",
                        firstAsks && stream != null && engine != null && Native.IsWindow(stream.Hwnd), firstAsks + "");
                    clock = clock.AddSeconds(20);
                }

                // 6. the stream window cannot stay minimized; Windows handing it the keyboard right after a minimize is not a click
                {
                    int refused0 = stream.MinimizeRefused;
                    Native.SendMessage(stream.Hwnd, 0x0112, new IntPtr(0xF020), IntPtr.Zero);       // SC_MINIMIZE
                    bool refused = stream.MinimizeRefused > refused0 && !Native.Minimized(stream.Hwnd);
                    Native.ShowWindow(stream.Hwnd, 7);                                               // minimized anyway (SW_SHOWMINNOACTIVE)
                    bool wasMin = Native.Minimized(stream.Hwnd);
                    StreamWatch();                                                                   // what the 3 s look does
                    Native.Rect32 cMin = stream.Client();
                    check("the stream window refuses to be minimized, and when something minimizes it anyway the 3 s look puts it back, the same size, without taking the keyboard",
                        refused && wasMin && !Native.Minimized(stream.Hwnd) && cMin.Right == stream.W && cMin.Bottom == stream.H, refused + " " + wasMin + " " + cMin.Right + "x" + cMin.Bottom);
                    WindowState = WindowState.Minimized;
                    StreamActivated();                       // what Windows does when it hands the stream window the keyboard
                    bool stayedMin = WindowState == WindowState.Minimized;
                    await System.Threading.Tasks.Task.Delay(800);
                    StreamActivated();                       // his click on its taskbar button, later
                    check("minimizing this window really minimizes it (Windows passing the keyboard to the stream window does not bring it back); a later click on the stream's taskbar button does",
                        stayedMin && WindowState == WindowState.Normal);
                    Left = -30000; Top = -30000;
                }

                // 7. the preview comes back after the compositor restarted
                {
                    int regBefore = thumbRegistrations;
                    Native.SendMessage(hwnd, 0x031E, IntPtr.Zero, IntPtr.Zero);              // WM_DWMCOMPOSITIONCHANGED
                    await Until(() => thumbRegistrations > regBefore, 2);
                    check("the desktop compositor restarted: the preview is registered again", thumbRegistrations > regBefore && thumb != IntPtr.Zero, regBefore + " -> " + thumbRegistrations);
                }

                // 8. a window given back is never given a swap chain again, even by a late wish
                {
                    Tile tw = tiles[0];
                    IntPtr gone = await engine.SpendForTest(tw.S.Id);
                    engine.SetTile(tw.S.Id, new TileWish { Hwnd = gone, W = 200, H = 100, Seq = 999999 });
                    await Until(() => tw.Hwnd != gone, 2);
                    await System.Threading.Tasks.Task.Delay(200);
                    await Settle();
                    FeedState fw = engine.State.First(f => f.Id == tw.S.Id);
                    check("a late wish for a window already given back is refused: the screen's pictures go to its new window only", gone != IntPtr.Zero && fw.Hwnd != gone && fw.Hwnd == tw.Hwnd && fw.HasSwap,
                        gone + " / " + fw.Hwnd + " / " + tw.Hwnd);
                }

                // 9. cost: a screen not shown is asked for a picture every 66 ms, a shown one every 8 ms
                {
                    SetView(Views.One);
                    await Settle();
                    await System.Threading.Tasks.Task.Delay(300);
                    string shownId = Layout.Alone(screens, chosen, set.Hidden).Id;
                    var kept1 = engine.State.ToDictionary(f => f.Id, f => f.Copied);
                    var swc = Stopwatch.StartNew();
                    await System.Threading.Tasks.Task.Delay(5000);
                    double secs = swc.Elapsed.TotalSeconds;
                    FeedState[] st = engine.State;
                    info("in \"one\" for 5 s: pictures kept a second: " + string.Join("  ", screens.Select(x => x.Label + (x.Id == shownId ? " (shown)" : "") + ": " + ((st.First(f => f.Id == x.Id).Copied - kept1[x.Id]) / secs).ToString("0.0")))
                        + " (a screen gives pictures only when something on it changes)");
                    check("a shown screen is asked for a picture every 8 ms, the others every 66 ms", st.All(f => f.Id == shownId ? f.Interval == Engine.ShownInterval : f.Interval == Engine.UnseenInterval || f.Interval == 0),
                        string.Join(" ", st.Select(f => f.Interval / 10000 + " ms")));
                    check("... so a screen not shown never gives more than about 15 pictures a second", st.Where(f => f.Id != shownId).All(f => (f.Copied - kept1[f.Id]) / secs <= 16.5),
                        string.Join(" ", st.Select(f => ((f.Copied - kept1[f.Id]) / secs).ToString("0.0"))));
                    SetView(Views.All);
                    await Settle();
                }

                // F4: the window fits a small screen's usable area, bottom line included
                {
                    double w0 = Width, h0 = Height, l0 = Left, t0 = Top;
                    string fit = "";
                    foreach (Rect work in new[] { new Rect(-30000, -30000, 1536, 816), new Rect(-30000, -30000, 1280, 672) })
                    {
                        Width = 1180; Height = 720;
                        FitTo(work);
                        UpdateLayout();
                        Point fb = Footer.TransformToAncestor(this).Transform(new Point(0, Footer.ActualHeight));
                        bool inside = Left >= work.Left - 0.5 && Top >= work.Top - 0.5 && Left + Width <= work.Right + 0.5 && Top + Height <= work.Bottom + 0.5 && fb.Y <= ((FrameworkElement)Content).ActualHeight + 0.5;
                        if (!inside) fit += work.Width + "x" + work.Height + ": " + Left + "," + Top + " " + Width + "x" + Height + " footer " + fb.Y + "; ";
                    }
                    check("F4: in a pretend usable area of 1536 x 816 and of 1280 x 672 the whole window, bottom line included, is inside", fit.Length == 0 && MinHeight <= 600 && MinWidth <= 900, fit);
                    Width = w0; Height = h0; Left = l0; Top = t0;
                }

                // Windows 10: one line about the yellow frame
                {
                    Func<int> real = WindowsBuild;
                    WindowsBuild = () => 19045;
                    Win10Line.Visibility = WindowsBuild() < 22000 ? Visibility.Visible : Visibility.Collapsed;
                    bool shown10 = Win10Line.Visibility == Visibility.Visible && Win10Line.Text == Win10Words;
                    WindowsBuild = real;
                    Win10Line.Visibility = WindowsBuild() < 22000 ? Visibility.Visible : Visibility.Collapsed;
                    check("on Windows 10 one line says Windows draws a yellow frame Caster cannot turn off there; not on Windows 11", shown10 && Win10Line.Visibility == Visibility.Collapsed);
                }

                // the language: every text this run asked for has words; the stream window's title never changes
                {
                    List<string> miss;
                    lock (Lang.Misses) miss = Lang.Misses.ToList();
                    info("language: " + Lang.Current);
                    check("language " + Lang.Current + ": every text shown in this run has words in it (" + miss.Count + " without); the stream window is still \"caster · stream\"; a second Caster finds this window by its title in any language",
                        miss.Count == 0 && StreamWindow.Title == "caster · stream" && Native.FindOwn("caster · stream") == stream.Hwnd && SettingsTitles().Contains(Title) && SettingsTitles().Contains(SettingsTitle),
                        string.Join(" | ", miss.Take(8)));
                }

                // esc is not swallowed when nothing is being arranged
                {
                    var ke = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    OnKey(this, ke);
                    check("esc is left alone when nothing is being arranged", !ke.Handled);
                }

                // ---- the x, what is remembered, closing
                SetView(Views.Mine);
                ToggleHide(screens[0].Id);
                Engine eng = engine;
                IntPtr streamHwnd = stream.Hwnd;
                var reg0 = unregistered.Count;
                var x1 = new CancelEventArgs();
                OnWindowClosing(this, x1);
                check("the x does not close at once: the line says closing ends the picture, and that minimizing keeps it going",
                    x1.Cancel && LastLine.Text == AskX && engine != null, x1.Cancel + " " + (closeAskedUntil - clock).TotalSeconds + " " + LastLine.Text);
                clock = clock.AddSeconds(7);
                bool askedAgain = CloseNeedsAsk();
                quitNow = true;
                bool trayQuits = !CloseNeedsAsk();
                quitNow = false;
                check("... after 6 s the x asks again; \"quit\" in the icon's menu never asks", askedAgain && trayQuits);
                var x2 = new CancelEventArgs();
                OnWindowClosing(this, x2);
                check("... a second x within 6 s quits", !x2.Cancel);
                Settings saved = Settings.Load();
                check("remembered: the view, his layout, the hidden screen, the keys switch, the picture size", saved.View == Views.Mine && Layout.Fits(saved.Mine, screens)
                    && saved.Hidden.SequenceEqual(new[] { screens[0].Id }) && saved.Keys && saved.Picture == "1920x1080", saved.View + " " + saved.Hidden.Count);
                check("closing lets go of everything: the picture thread and every capture, every key, the preview, the stream window",
                    engine == null && eng.State.Length == 0 && unregistered.Count - reg0 == KeyIds.Length && !Native.IsWindow(streamHwnd) && !Native.OwnWindowTitled(StreamWindow.Title) && overlay == null);     // a Caster the user has open at the same time is not ours
            }
            catch (Exception ex)
            {
                bad++;
                lines.Add("FAIL  the test itself stopped: " + ex.GetType().Name + ": " + ex.Message + "   [" + (ex.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("UiTest") || l.Contains("MainWindow")) + "]");
            }
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed, " + lines.Count(l => l.StartsWith("PASS")) + " passed)");
            try { File.WriteAllLines(Path.GetFullPath(resultFile.Trim('"')), lines, new System.Text.UTF8Encoding(false)); } catch { }
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }
    }
}
