using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace Wheel
{
    static class Win
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);

        public const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_SHIFT = 0x10, VK_ESCAPE = 0x1B;

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

        // The key that answers for the button that drags. GetAsyncKeyState reads the PHYSICAL button; with a left-handed
        // mouse (buttons swapped in Windows' settings) the one that drags is the physical right one (OTHER PC 8).
        public static int PrimaryButton(bool swapped) { return swapped ? VK_RBUTTON : VK_LBUTTON; }
        public static int PrimaryButton() { return PrimaryButton(GetSystemMetrics(23) != 0); }      // 23 = SM_SWAPBUTTON

        public static string ProgramOf(IntPtr window)
        {
            try
            {
                if (window == IntPtr.Zero) return "";
                uint pid;
                GetWindowThreadProcessId(window, out pid);
                if (pid == 0) return "";
                using (Process pr = Process.GetProcessById((int)pid)) return pr.ProcessName;
            }
            catch { return ""; }
        }

        public static bool Down(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

        // the program whose window is under the pointer ("explorer", "chrome"...), "" when it cannot be told
        public static string ProgramUnder(POINT p)
        {
            try
            {
                IntPtr h = WindowFromPoint(p);
                if (h == IntPtr.Zero) return "";
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return "";
                using (Process pr = Process.GetProcessById((int)pid)) return pr.ProcessName;
            }
            catch { return ""; }
        }

        // a window that never takes the keyboard and has no button in the taskbar
        public static void Quiet(Window w)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            const int GWL_EXSTYLE = -20;
            const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        }

        // puts the middle of a window at a point of the screen (in screen dots), kept inside that screen; on top, not active
        public static void Centre(Window w, int x, int y)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            PresentationSource src = PresentationSource.FromVisual(w);
            double scale = src != null && src.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1;
            // the screen the pointer is on decides how big the window is in screen dots (screens can differ)
            IntPtr monitor = MonitorFromPoint(new POINT { X = x, Y = y }, 2);
            try
            {
                uint dx, dy;
                if (GetDpiForMonitor(monitor, 0, out dx, out dy) == 0 && dx >= 48) scale = dx / 96.0;
            }
            catch { }
            int ww = (int)Math.Round(w.ActualWidth * scale), wh = (int)Math.Round(w.ActualHeight * scale);
            int left = x - ww / 2, top = y - wh / 2;
            var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (GetMonitorInfo(monitor, ref info))
            {
                left = Math.Max(info.Work.Left, Math.Min(info.Work.Right - ww, left));
                top = Math.Max(info.Work.Top, Math.Min(info.Work.Bottom - wh, top));
            }
            SetWindowPos(h, new IntPtr(-1), left, top, 0, 0, 0x0001 | 0x0010 | 0x0040);      // no size, no activate, show
        }
    }

    static class Look
    {
        public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas, Courier New");
        public static readonly Typeface Bold = new Typeface(Mono, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        public static readonly Typeface Plain = new Typeface(Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        public static readonly Color Bright = Color.FromRgb(0xEC, 0xF2, 0xF6), Dim = Color.FromRgb(0x8B, 0x99, 0xA6), Panel = Color.FromRgb(0x0A, 0x0E, 0x12), Line = Color.FromRgb(0x2A, 0x34, 0x3E);

        public static Color Of(string hex) { try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return Bright; } }
        public static Color Mix(Color c, double with, double alpha) { return Color.FromArgb((byte)Math.Round(255 * alpha), (byte)Math.Round(c.R * with), (byte)Math.Round(c.G * with), (byte)Math.Round(c.B * with)); }
        public static Brush Fill(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    }

    // the ring itself, drawn by hand: slices, their words, the filling of the one the pointer stays on, the middle
    sealed class WheelFace : FrameworkElement
    {
        public WheelLogic Logic;
        public string Middle = "", Under = "";         // two lines in the middle
        public bool LetGo;                             // an action was chosen while the files are still held

        static Point At(double cx, double cy, double r, double deg)
        {
            double a = deg * Math.PI / 180;
            return new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
        }

        // A slice of the ring between two angles. 'half' = half the width of the gap to the next slice: each side is moved
        // in by that much, PARALLEL to itself, so the gap is as wide near the middle as at the rim.
        static Geometry Sector(double cx, double cy, double inner, double outer, double from, double to, double half)
        {
            double inO = Math.Asin(Math.Min(1, half / outer)) * 180 / Math.PI, inI = Math.Asin(Math.Min(1, half / inner)) * 180 / Math.PI;
            var g = new StreamGeometry();
            bool large = to - from - 2 * inO > 180;
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(At(cx, cy, outer, from + inO), true, true);
                c.ArcTo(At(cx, cy, outer, to - inO), new Size(outer, outer), 0, large, SweepDirection.Clockwise, true, true);
                c.LineTo(At(cx, cy, inner, to - inI), true, true);
                c.ArcTo(At(cx, cy, inner, from + inI), new Size(inner, inner), 0, to - from - 2 * inI > 180, SweepDirection.Counterclockwise, true, true);
            }
            g.Freeze();
            return g;
        }

        void Words(DrawingContext dc, string text, Typeface face, double size, Color color, double x, double y, double maxWidth = 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Look.Fill(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            // words longer than their room ("Téléchargements") are made a little smaller before anything is cut
            if (maxWidth > 0 && f.Width > maxWidth)
                f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Max(size * 0.65, size * maxWidth / f.Width), Look.Fill(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (maxWidth > 0) { f.MaxTextWidth = maxWidth; f.MaxLineCount = 1; f.Trimming = TextTrimming.CharacterEllipsis; f.TextAlignment = TextAlignment.Center; x -= maxWidth / 2; }
            else x -= f.Width / 2;
            dc.DrawText(f, new Point(x, y - f.Height / 2));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double cx = ActualWidth / 2, cy = ActualHeight / 2, outer = WheelLogic.Outer, inner = WheelLogic.Inner;
            // a plate that can hardly be seen but can be touched: the files being dragged must find the window under them
            dc.DrawRectangle(Look.Fill(Color.FromArgb(1, 0, 0, 0)), null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (Logic == null || Logic.Slices.Count == 0) return;
            // nothing behind the ring: only the slices and the middle are seen
            const double half = 3;
            for (int i = 0; i < Logic.Slices.Count; i++)
            {
                Slice s = Logic.Slices[i];
                double from, to;
                Logic.Angles(i, out from, out to);
                bool on = i == Logic.Hover && !LetGo;
                Color c = Look.Of(s.Color);
                // a slice is its colour made dark (it lies on anything: the desktop, a window), lighter under the pointer;
                // the slice that opens the program is a little darker than the others
                double tone = (s.Dark ? 0.22 : 0.30) + (on ? 0.10 : 0) - (LetGo ? 0.08 : 0);
                double edge = s.Dark ? 0.75 : 1;
                Geometry whole = Sector(cx, cy, inner + 4, outer, from, to, half);
                dc.DrawGeometry(Look.Fill(Look.Mix(c, tone, 0.95)), new Pen(Look.Fill(Look.Mix(c, edge, on ? 1 : 0.75)), on ? 2 : 1.2), whole);
                if (on && Logic.Dwell > 0.01)
                    dc.DrawGeometry(Look.Fill(Look.Mix(c, s.Dark ? 0.46 : 0.60, 0.97)), null, Sector(cx, cy, inner + 4, inner + 4 + (outer - inner - 4) * Logic.Dwell, from, to, half));
                Point mid = At(cx, cy, (inner + outer) / 2 + 4, (from + to) / 2);
                double room = Logic.Slices.Count > 5 ? 100 : 112;
                // the words stay white whatever is under them: the filling is kept dark enough for that
                Words(dc, s.ShownLabel, Look.Bold, Logic.Slices.Count > 5 ? 14 : 16, Look.Bright, mid.X, mid.Y - (s.Sub.Length > 0 ? 8 : 0), room);
                Words(dc, s.ShownSub, Look.Plain, 10.5, on ? Look.Bright : Color.FromRgb((byte)(c.R / 2 + 127), (byte)(c.G / 2 + 127), (byte)(c.B / 2 + 127)), mid.X, mid.Y + 10, room);
            }
            // the middle: what is held, or the way back
            bool back = Logic.Ring == "second" && Logic.Hover == -2 && !LetGo;
            dc.DrawEllipse(Look.Fill(Color.FromArgb(0xF7, 0x0D, 0x12, 0x17)), new Pen(Look.Fill(back ? Look.Bright : Color.FromRgb(0x3A, 0x46, 0x52)), back ? 1.6 : 1.2), new Point(cx, cy), inner - 4, inner - 4);
            if (back && Logic.Dwell > 0.01) dc.DrawEllipse(Look.Fill(Color.FromArgb(0x55, 0xEC, 0xF2, 0xF6)), null, new Point(cx, cy), (inner - 6) * Logic.Dwell, (inner - 6) * Logic.Dwell);
            Words(dc, Middle, Look.Bold, 14, Look.Bright, cx, cy - (Under.Length > 0 ? 9 : 0), (inner - 10) * 2);
            Words(dc, Under, Look.Plain, 10.5, Color.FromRgb(0xB4, 0xC0, 0xCC), cx, cy + 10, (inner - 10) * 2);
        }
    }

    // The window of the wheel. It is put under the pointer when Shift is pressed during a drag, and is at first almost
    // invisible: only when files really come over it (the drag "enters") does the ring show.
    public sealed class WheelWindow : Window
    {
        public readonly WheelLogic Logic = new WheelLogic();
        public event Action<Slice, string[]> Chosen;        // an action was chosen (the files may still be held)
        public event Action Gone;                           // the wheel closed after that
        public int CentreX, CentreY;                        // where it is, in screen dots

        readonly WheelFace face = new WheelFace();
        readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        readonly Stopwatch clock = Stopwatch.StartNew();
        Point last;
        bool waiting, held, byMouse, chosen;
        double shownAt, leftAt;

        public WheelWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Focusable = false;
            Width = Height = 2 * (WheelLogic.Outer + 26);
            AllowDrop = true;
            face.Logic = Logic;
            Content = face;
            tick.Tick += (s, e) => Step();
            DragEnter += OnEnter;
            DragOver += OnOver;
            DragLeave += (s, e) => { held = false; leftAt = clock.Elapsed.TotalSeconds; };
            Drop += OnDropped;
            MouseMove += (s, e) => { if (byMouse) last = Rel(e.GetPosition(face)); };
            MouseLeftButtonDown += (s, e) => { if (byMouse) { Logic.Release(last.X, last.Y); After(); } };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Win.Quiet(this);
        }

        Point Rel(Point p) { return new Point(p.X - face.ActualWidth / 2, p.Y - face.ActualHeight / 2); }
        public bool Busy { get { return IsVisible; } }

        // under the pointer, waiting a moment for files to come over it
        public void ShowAt(int x, int y)
        {
            if (IsVisible) return;
            Logic.Start(new Dragged());
            waiting = true; held = false; byMouse = false; chosen = false;
            face.LetGo = false;
            face.Middle = face.Under = "";
            CentreX = x; CentreY = y;
            Show();
            Win.Centre(this, x, y);
            shownAt = clock.Elapsed.TotalSeconds;
            face.InvalidateVisual();
            tick.Start();
        }

        // for tests and pictures: the ring as if these files had come over it
        internal void Feed(IEnumerable<string> paths)
        {
            Logic.Start(Dragged.Of(paths));
            waiting = false;
            Label();
        }

        internal void Paint() { Label(); face.InvalidateVisual(); }
        internal void Pump() { if (IsVisible) Step(); }
        internal bool NoHand;           // the test drags without a real button held down

        void Label()
        {
            if (chosen) { face.Middle = Lang.T("let go"); face.Under = Logic.Picked != null ? Logic.Picked.ShownLabel : ""; return; }
            face.Middle = Logic.What.Shown;
            if (Logic.Ring == "first") face.Under = Logic.Hover == -2 ? Lang.T("let go: nothing") : Lang.T("stay on a choice");
            else face.Under = Logic.Hover == -2 ? Lang.T("going back\u2026") : Lang.T("middle: back");
        }

        void OnEnter(object sender, DragEventArgs e)
        {
            // whatever goes wrong here must not reach Explorer, which is waiting for the answer
            try { Enter(e); }
            catch { try { e.Effects = DragDropEffects.None; e.Handled = true; } catch { } }
        }

        // the ring grows into place when it shows
        void Appear()
        {
            var scale = new ScaleTransform(1, 1);
            face.RenderTransformOrigin = new Point(0.5, 0.5);
            face.RenderTransform = scale;
            var grow = new System.Windows.Media.Animation.DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = new System.Windows.Media.Animation.CubicEase() };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            face.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(110)));
        }

        void Enter(DragEventArgs e)
        {
            e.Handled = true;
            string[] paths = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            if (paths == null || paths.Length == 0) { e.Effects = DragDropEffects.None; return; }
            held = true;
            if (waiting || Logic.What.Paths.Length == 0)
            {
                Logic.Start(Dragged.Of(paths));
                waiting = false;
                Appear();
            }
            last = Rel(e.GetPosition(face));
            e.Effects = DragDropEffects.Copy;
            Label();
            face.InvalidateVisual();
        }

        void OnOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = waiting ? DragDropEffects.None : DragDropEffects.Copy;
            held = true;
            last = Rel(e.GetPosition(face));
        }

        void OnDropped(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;           // nothing happens to the files themselves by letting go here
            held = false;
            if (waiting) { Close(false); return; }
            last = Rel(e.GetPosition(face));
            if (!chosen)
            {
                Logic.Release(last.X, last.Y);
                byMouse = true;                         // a second ring goes on with the plain mouse
            }
            After();
        }

        void Step()
        {
            try { StepOnce(); }
            catch { Close(false); }
        }

        void StepOnce()
        {
            double now = clock.Elapsed.TotalSeconds;
            if (!waiting && !chosen && Win.Down(Win.VK_ESCAPE)) Logic.Cancelled = true;       // Esc closes it
            if (waiting)
            {
                // no files came over it (it was not a drag of files), or the button was let go: away, at once
                if (now - shownAt > 3 || (!NoHand && !Win.Down(Win.PrimaryButton()))) Close(false);
                return;
            }
            if (!chosen)
            {
                if (held || byMouse) Logic.Point(last.X, last.Y, now);
                if (byMouse && !IsMouseOver) { if (leftAt <= 0) leftAt = now; else if (now - leftAt > 0.9) Logic.Cancelled = true; }
                else if (byMouse) leftAt = 0;
                if (!held && !byMouse && now - leftAt > 0.45) Logic.Cancelled = true;       // the files were taken away from the wheel
            }
            After();
            Label();
            face.InvalidateVisual();
        }

        void After()
        {
            if (Logic.Cancelled) { Close(false); return; }
            if (Logic.Picked != null && !chosen)
            {
                chosen = true;
                face.LetGo = true;
                if (Chosen != null) Chosen(Logic.Picked, Logic.What.Paths);
            }
            // once something is chosen the wheel stays only as a safe place to let go of the files
            if (chosen && (!held || byMouse)) Close(true);
        }

        void Close(bool done)
        {
            tick.Stop();
            Hide();
            if (done && Gone != null) Gone();
        }
    }

    // The small window that holds what a quick action made: it can be dragged out of it, to wherever it belongs.
    // Closing the window throws away what was not taken (the user's rule).
    public sealed class ResultWindow : Window
    {
        readonly QuickRun run;
        readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly TextBlock state = new TextBlock { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly TextBlock hint = new TextBlock { FontSize = 10.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly Border fill = new Border { Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        readonly Grid track = new Grid { Height = 4, Margin = new Thickness(0, 8, 0, 0) };
        readonly StackPanel tiles = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly Color color;
        bool built;
        Point? pressed;
        internal bool Taken;
        internal readonly TextBlock CloseX;
        internal string Hint { get { return hint.Text; } }

        public ResultWindow(QuickRun run, string title)
        {
            this.run = run;
            color = Look.Of(run.What.Color);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 380;
            SizeToContent = SizeToContent.Height;
            FontFamily = Look.Mono;

            // The x keeps its own press: the head around it moves the window on a press, and that swallowed the
            // release, so the x never closed anything. Its box is also bigger than the letter, easier to hit.
            CloseX = new TextBlock { Text = "x", Foreground = Look.Fill(Look.Dim), Background = Brushes.Transparent, FontSize = 15, FontWeight = FontWeights.Bold, Padding = new Thickness(12, 0, 8, 8), Margin = new Thickness(0, -2, -8, -4), Cursor = Cursors.Hand, ToolTip = Lang.T("close (what was not taken is thrown away)") };
            bool armed = false;
            CloseX.MouseLeftButtonDown += (s, e) => { armed = true; e.Handled = true; };
            CloseX.MouseLeftButtonUp += (s, e) => { e.Handled = true; bool go = armed; armed = false; if (go) Close(); };
            // it answers the pointer like a button (a bare letter did not look like one)
            CloseX.MouseEnter += (s, e) => { CloseX.Foreground = Look.Fill(Look.Bright); CloseX.Background = Look.Fill(Look.Line); };
            CloseX.MouseLeave += (s, e) => { armed = false; CloseX.Foreground = Look.Fill(Look.Dim); CloseX.Background = Brushes.Transparent; };
            var head = new DockPanel();
            DockPanel.SetDock(CloseX, Dock.Right);
            head.Children.Add(CloseX);
            head.Children.Add(new TextBlock { Text = title, Foreground = Look.Fill(color), FontSize = 14, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
            head.Background = Brushes.Transparent;
            head.MouseLeftButtonDown += (s, e) => { try { DragMove(); } catch { } };

            track.Background = Look.Fill(Look.Line);
            fill.Background = Look.Fill(color);
            track.Children.Add(fill);
            state.Foreground = Look.Fill(Look.Bright);
            hint.Foreground = Look.Fill(Color.FromRgb(0xA4, 0xB1, 0xBD));

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(state);
            stack.Children.Add(track);
            stack.Children.Add(tiles);
            stack.Children.Add(hint);
            Content = new Border { Background = Look.Fill(Color.FromArgb(0xF4, Look.Panel.R, Look.Panel.G, Look.Panel.B)), BorderBrush = Look.Fill(Look.Mix(color, 1, 0.8)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 12, 12), Child = stack };

            tick.Tick += (s, e) => Refresh();
            Closed += (s, e) =>
            {
                tick.Stop();
                if (!run.Done) run.Cancel();                    // closing it while it works stops the work
                if (run.Opened) return;
                // a copy that Windows may still be making from it gets a few seconds before the rest is thrown away
                bool wait = Taken && run.Results.Any(r => File.Exists(r) || Directory.Exists(r));
                System.Threading.Tasks.Task.Run(() =>
                {
                    for (int i = 0; i < 600 && !run.Done; i++) System.Threading.Thread.Sleep(100);
                    if (wait) System.Threading.Thread.Sleep(4000);
                    if (!run.Copied) run.Discard();
                });
            };
            Refresh();
            tick.Start();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Win.Quiet(this);
        }

        internal void Refresh()
        {
            if (!run.Done)
            {
                state.Text = Lang.T("working\u2026") + "  " + Lang.Pct((run.Progress * 100).ToString("0", CultureInfo.InvariantCulture));
                fill.Width = Math.Max(0, (Width - 28) * run.Progress);
                hint.Text = Lang.T("the original is not touched");
                return;
            }
            if (built) return;
            built = true;
            track.Visibility = Visibility.Collapsed;
            if (run.Error.Length > 0)
            {
                state.Text = Lang.F("it did not work: {0}", run.Error);
                state.Foreground = Look.Fill(Color.FromRgb(0xFF, 0x6B, 0x5E));
                hint.Text = Lang.T("nothing was made");
                return;
            }
            if (run.Opened) { state.Text = run.Said; hint.Text = ""; return; }
            state.Text = Lang.T("done") + "  ·  " + run.Said;
            if (run.Copied)
            {
                var show = new TextBlock { Text = Lang.T("[ show ]"), Foreground = Look.Fill(color), FontWeight = FontWeights.Bold, Cursor = Cursors.Hand, Margin = new Thickness(0, 2, 0, 0) };
                show.MouseLeftButtonUp += (s, e) => { try { Process.Start("explorer.exe", "\"" + run.CopiedTo + "\""); } catch { } Close(); };
                tiles.Children.Add(show);
                hint.Text = Lang.T("the original is where it was");
                return;
            }
            foreach (string path in run.Results) tiles.Children.Add(Tile(path));
            hint.Text = Lang.T("drag it where you want it") + "  ·  " + Lang.T("closing throws it away");
        }

        FrameworkElement Tile(string path)
        {
            bool dir = Directory.Exists(path);
            string ext = dir ? Lang.T("folder") : IOPath.GetExtension(path).TrimStart('.').ToLowerInvariant();
            FrameworkElement icon;
            BitmapSource thumb = dir ? null : Thumb(path);
            if (thumb != null) icon = new Image { Source = thumb, Width = 48, Height = 48, Stretch = Stretch.UniformToFill };
            else icon = new Border { Width = 48, Height = 48, Background = Look.Fill(Look.Mix(color, 1, 0.22)), Child = new TextBlock { Text = ext.Length > 5 ? ext.Substring(0, 5) : ext, Foreground = Look.Fill(color), FontWeight = FontWeights.Bold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            string size = "";
            try
            {
                if (!dir) size = Morpher.Fmt.Size(new FileInfo(path).Length);
                else
                {
                    string[] inside = Directory.GetFiles(path, "*", SearchOption.AllDirectories);
                    size = Lang.T("a folder") + "  ·  " + Lang.N(inside.Length, "{0} file", "{0} files") + "  ·  " + Morpher.Fmt.Size(inside.Sum(f => new FileInfo(f).Length));
                }
            }
            catch { }
            var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = IOPath.GetFileName(path.TrimEnd('\\')), Foreground = Look.Fill(Look.Bright), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = size, Foreground = Look.Fill(Look.Dim), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
            var row = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(text);
            var tile = new Border { Background = Look.Fill(Color.FromRgb(0x12, 0x19, 0x20)), BorderBrush = Look.Fill(Look.Line), BorderThickness = new Thickness(1), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.Hand, Child = row, ToolTip = Lang.T("drag it where you want it") };
            tile.MouseLeftButtonDown += (s, e) => pressed = e.GetPosition(this);
            tile.MouseLeftButtonUp += (s, e) => pressed = null;
            tile.MouseMove += (s, e) =>
            {
                if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
                Point p = e.GetPosition(this);
                if (Math.Abs(p.X - pressed.Value.X) < 4 && Math.Abs(p.Y - pressed.Value.Y) < 4) return;
                pressed = null;
                DragOut();
            };
            return tile;
        }

        static BitmapSource Thumb(string path)
        {
            try
            {
                if (Morpher.Formats.GuessKind(path) != Morpher.Kind.Picture) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new BitmapImage();
                    b.BeginInit();
                    b.CacheOption = BitmapCacheOption.OnLoad;
                    b.DecodePixelHeight = 96;
                    b.StreamSource = fs;
                    b.EndInit();
                    b.Freeze();
                    return b;
                }
            }
            catch { return null; }
        }

        // everything that was made goes out in one drag; what Windows moved away is gone from here
        void DragOut()
        {
            string[] there = run.Results.Where(r => File.Exists(r) || Directory.Exists(r)).ToArray();
            if (there.Length == 0) return;
            try { DragDrop.DoDragDrop(this, new DataObject(DataFormats.FileDrop, there), DragDropEffects.Copy | DragDropEffects.Move); } catch { }
            AfterDrag();
        }

        internal void AfterDrag()
        {
            bool left = run.Results.Any(r => File.Exists(r) || Directory.Exists(r));
            Taken = true;
            if (!left) { Close(); return; }
            // what is still here, said plainly (a drag that was called off leaves it as it was)
            int still = run.Results.Count(r => File.Exists(r) || Directory.Exists(r));
            hint.Text = Lang.N(still, "it is still here: drag it again for another copy", "{0} are still here: drag it again for another copy") + "  \u00B7  " + Lang.T("closing throws it away");
        }
    }
}
