using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Underscore
{
    public sealed class ToolVm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        void N(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        public ToolInfo Info;
        public string Name { get; set; }
        public string Mark { get; set; }
        public string Tagline { get; set; }
        public string About { get; set; }
        public string OpenTip { get; set; }
        public Brush Brush { get; set; }

        bool desktop, start, canSwitch;
        // always announced, so a tick box that was clicked falls back to what is really on the disk
        public bool Desktop { get { return desktop; } set { desktop = value; N("Desktop"); } }
        public bool Start { get { return start; } set { start = value; N("Start"); } }
        public bool CanSwitch { get { return canSwitch; } set { if (canSwitch != value) { canSwitch = value; N("CanSwitch"); } } }
    }

    // The app: a page of tools, and a settings page (shortcuts, where things are, uninstall).
    // Installing is NOT here: that is the setup program (SetupWindow).
    public partial class HubWindow : Window
    {
        static readonly Brush Text = Make("#D8DEE6"), Dim = Make("#7C8794"), Go = Make("#37F58B"), Amber = Make("#FFC857"), Red = Make("#FF6B5E");

        readonly Installer inst;
        readonly string exe;
        readonly List<ToolVm> tiles = new List<ToolVm>();
        bool testing;
        string demoWhere, demoData;
        // starts a program; replaced in the window test so that nothing really starts
        internal Func<string, string[], bool> launcher = (program, arguments) =>
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (string a in arguments) psi.ArgumentList.Add(a);
            Process.Start(psi);
            return true;
        };
        // puts the setup program's uninstall page on top of the app; replaced in the window test
        internal Action<SetupWindow> showSetup = w => w.ShowDialog();

        static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public HubWindow(Installer installer, string exePath)
        {
            InitializeComponent();
            Lang.Apply(this);
            PreviewKeyDown += (s, e) => { if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None && OnKey(e.Key)) e.Handled = true; };
            Closing += (s, e) => { if (!testing) SavePlace(); };
            inst = installer;
            exe = exePath ?? "";
            foreach (ToolInfo t in Tools.All)
                tiles.Add(new ToolVm
                {
                    Info = t, Name = t.Name.ToLowerInvariant(), Mark = t.Glyph + "_", Tagline = Lang.T(t.Tagline), About = Lang.T(t.About), Brush = Make(t.Color),
                    OpenTip = Lang.F("open {0}", t.Name)
                });
            TileList.ItemsSource = tiles;
            ShortList.ItemsSource = tiles;
            foreach (string code in Lang.All)
            {
                // each language named in its own language; the code is the toggle's id (never its words)
                var b = new RadioButton { Content = Lang.NameOf(code), Tag = code, Style = (Style)FindResource("Pill"), IsChecked = code == Lang.Current };
                b.Click += (s, e) => OnLanguage((string)((FrameworkElement)s).Tag);
                LangPanel.Children.Add(b);
            }
            Refresh();
            Status("");
        }

        // esc closes the app (COMFORT 10); 1, 2, 3... open the tools in the order they are shown
        internal bool OnKey(System.Windows.Input.Key key)
        {
            if (key == System.Windows.Input.Key.Escape) { Close(); return true; }
            if (ToolsView.Visibility != Visibility.Visible) return false;
            int n = key >= System.Windows.Input.Key.D1 && key <= System.Windows.Input.Key.D9 ? key - System.Windows.Input.Key.D1
                  : key >= System.Windows.Input.Key.NumPad1 && key <= System.Windows.Input.Key.NumPad9 ? key - System.Windows.Input.Key.NumPad1 : -1;
            if (n < 0 || n >= tiles.Count) return false;
            Open(tiles[n]);
            return true;
        }

        // ------------------------------------------------------------ where the window is (remembered; never bigger than the screen)

        string PlaceFile() { return Path.Combine(DataRoot(), "hub", "window.txt"); }
        bool placeWanted;

        // the real start asks for it (the tests and pictures never read or write it)
        public void UsePlace() { placeWanted = true; }

        // A window that is too big for the usable part of the screen is made to fit and centred; one that fits stays where
        // it was asked to be, moved inside if it stuck out (family rule F4: a laptop at 150 % has 1280 x 672 to use).
        internal static Rect Fit(double left, double top, double width, double height, Rect work)
        {
            double w = Math.Min(width, work.Width), h = Math.Min(height, work.Height);
            bool shrunk = w < width || h < height;
            if (double.IsNaN(left) || double.IsNaN(top) || shrunk)
                return new Rect(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
            return new Rect(Math.Max(work.Left, Math.Min(work.Right - w, left)), Math.Max(work.Top, Math.Min(work.Bottom - h, top)), w, h);
        }

        // puts the window into a usable area (in the window's own units)
        internal void FitInto(Rect work, double left = double.NaN, double top = double.NaN, double width = double.NaN, double height = double.NaN)
        {
            MinWidth = Math.Min(MinWidth, work.Width);
            MinHeight = Math.Min(MinHeight, work.Height);
            Rect r = Fit(left, top, double.IsNaN(width) ? Width : width, double.IsNaN(height) ? Height : height, work);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        }

        void RestorePlace()
        {
            try
            {
                Rect work = SystemParameters.WorkArea;              // the main screen, in the window's units
                double l = double.NaN, t = double.NaN, w = Width, h = Height;
                bool max = false;
                string file = PlaceFile();
                if (File.Exists(file))
                {
                    string[] p = File.ReadAllText(file).Trim().Split(' ');
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    if (p.Length >= 5 && double.TryParse(p[0], System.Globalization.NumberStyles.Float, inv, out double pl) && double.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out double pt)
                        && double.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out double pw) && double.TryParse(p[3], System.Globalization.NumberStyles.Float, inv, out double ph) && pw > 100 && ph > 100)
                    {
                        w = pw; h = ph; max = p[4] == "max";
                        // the screen that holds its middle (screens are counted in pixels: turned into the window's units)
                        Matrix m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
                        double cx = (pl + pw / 2) * m.M11, cy = (pt + ph / 2) * m.M22;
                        foreach (System.Windows.Forms.Screen sc in System.Windows.Forms.Screen.AllScreens)
                        {
                            System.Drawing.Rectangle a = sc.WorkingArea;
                            if (cx >= a.Left && cx < a.Right && cy >= a.Top && cy < a.Bottom)
                            {
                                work = new Rect(a.Left / m.M11, a.Top / m.M22, a.Width / m.M11, a.Height / m.M22);
                                l = pl; t = pt;
                                break;
                            }
                        }
                    }
                }
                FitInto(work, l, t, w, h);
                if (max) WindowState = WindowState.Maximized;
            }
            catch { }
        }

        void SavePlace()
        {
            if (!placeWanted) return;
            try
            {
                Rect b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (b.IsEmpty || double.IsNaN(b.Left) || b.Width < 100 || b.Height < 100) return;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string file = PlaceFile();
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, string.Join(" ", b.Left.ToString("0", inv), b.Top.ToString("0", inv), b.Width.ToString("0", inv), b.Height.ToString("0", inv), WindowState == WindowState.Maximized ? "max" : "normal"));
            }
            catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (placeWanted && !testing) RestorePlace();
            try
            {
                int on = 1;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
            }
            catch { }
        }

        void Status(string text, Brush brush = null)
        {
            StatusText.Text = string.IsNullOrEmpty(text) ? (TabSettings.IsChecked == true ? "" : Lang.T("pick a tool")) : text;
            StatusText.Foreground = brush ?? (Brush)FindResource("Faint");
        }

        string DataRoot() { return Path.GetDirectoryName(Installer.DataFor(exe, "x")) ?? ""; }

        // everything on screen follows what is really on the disk
        internal void Refresh()
        {
            bool installed = inst.IsInstalled;
            ShortHint.Text = installed
                ? Lang.T("click a box to put a shortcut there, click it again to take it away.")
                : Lang.T("Underscore is not installed: it runs from this file. the tools work; there are just no shortcuts to manage.");
            SetupBtn.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            HubDeskBox.IsEnabled = installed;
            HubDeskBox.IsChecked = installed && inst.HasHubDesktop;
            foreach (ToolVm v in tiles)
            {
                v.CanSwitch = installed;
                v.Desktop = installed && inst.HasToolDesktop(v.Info);
                v.Start = installed && inst.HasToolStart(v.Info);
            }
            VersionText.Text = "underscore " + Installer.Version + (installed ? "" : "     " + Lang.T("(not installed)"));
            WhereText.Text = Lang.F(installed ? Lang.K("program:   {0}") : Lang.K("this copy:   {0}"), demoWhere ?? (installed ? inst.InstallDir : (Path.GetDirectoryName(exe) ?? "")));
            DataText.Text = Lang.F("the tools' settings and reports:   {0}", demoData ?? DataRoot());
            UninstallBtn.IsEnabled = installed;
            FullMenuRow.Visibility = Installer.IsWindows11 ? Visibility.Visible : Visibility.Collapsed;       // Windows 10 shows everything anyway
            FullMenuBox.IsEnabled = installed;
            FullMenuBox.IsChecked = inst.FullMenu;
            bool menu = installed && inst.MenuOn;
            MenuBtn.IsEnabled = installed;
            MenuBtn.Content = Lang.T(menu ? Lang.K("turn the menu off") : Lang.K("turn the menu on"));
            MenuText.Text = Lang.T(!installed ? Lang.K("the right-click menu: needs Underscore to be installed") : menu ? Lang.K("the right-click menu is on") : Lang.K("the right-click menu is off"));
            // on: wanted. It also counts as on when it runs although Task Manager switched its start off (hub review 8)
            bool anyway = installed && inst.WheelRunsAnyway;
            bool wheel = installed && (inst.WheelOn || anyway);
            bool starts = wheel && inst.WheelStarts;
            WheelStartBox.IsEnabled = wheel;
            WheelStartBox.IsChecked = starts;
            WheelStartNote.Text = !wheel || starts ? "" : Lang.T(anyway ? Lang.K("Task Manager switched that off: tick to start it with Windows again") : Lang.K("it starts when you open Underscore"));
            WheelBtn.IsEnabled = installed;
            WheelBtn.Content = Lang.T(wheel ? Lang.K("turn the wheel off") : Lang.K("turn the wheel on"));
            WheelText.Text = Lang.T(!installed ? Lang.K("the wheel: needs Underscore to be installed") : anyway ? Lang.K("the wheel is on, not a startup app") : wheel ? Lang.K("the wheel is on") : Lang.K("the wheel is off"));
            // under the tiles: the two ways in that are not a tile (a first-time user never finds them otherwise), one
            // plain sentence each, each on its own line
            AlsoText.Text = !installed ? ""
                : Lang.T(wheel ? Lang.K("the wheel: hold shift while you drag a file, and a round menu of these tools opens.") : Lang.K("the wheel is off (settings can turn it on)."))
                + "\n" + Lang.T(menu ? Lang.K("the right-click menu: right-click a file or a folder, then \"Underscore\".") : Lang.K("the right-click menu is off (settings can turn it on)."));
            AlsoText.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        }

        // the tiles: as many side by side as fit
        public static readonly DependencyProperty TileColumnsProperty = DependencyProperty.Register("TileColumns", typeof(int), typeof(HubWindow), new PropertyMetadata(2));
        public int TileColumns { get { return (int)GetValue(TileColumnsProperty); } set { SetValue(TileColumnsProperty, value); } }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            int n = Math.Max(1, Math.Min(4, (int)((ActualWidth - 70) / 440)));
            if (n != TileColumns) TileColumns = n;
        }

        internal void OnWheel(object sender, RoutedEventArgs e)
        {
            bool on = !(inst.WheelOn || inst.WheelRunsAnyway);
            Done(inst.SetWheel(on), Lang.T(on ? Lang.K("the wheel is on: hold shift while you drag files") : Lang.K("the wheel is off")));
        }

        internal void OnMenu(object sender, RoutedEventArgs e)
        {
            bool on = !inst.MenuOn;
            Done(inst.SetMenu(on), Lang.T(on ? Lang.K("\"Underscore\" is in the right-click menu of files and folders") : Lang.K("\"Underscore\" is out of the right-click menu")));
        }

        internal void OnFullMenu(object sender, RoutedEventArgs e)
        {
            bool on = FullMenuBox.IsChecked == true;
            Done(inst.SetFullMenu(on), Lang.T(on ? Lang.K("done: the full right-click menu shows after you sign out of Windows and in again")
                                                 : Lang.K("done: Windows' short menu is back after you sign out and in again")));
        }

        internal void OnWheelStart(object sender, RoutedEventArgs e)
        {
            bool start = WheelStartBox.IsChecked == true;
            Done(inst.SetWheelStart(start), Lang.T(start ? Lang.K("the wheel starts with Windows") : Lang.K("the wheel no longer starts with Windows: it starts when you open Underscore")));
        }

        internal void OnView(object sender, RoutedEventArgs e)
        {
            bool settings = TabSettings.IsChecked == true;
            ToolsView.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            SettingsView.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            if (settings) Refresh();
            Status("");
        }

        static ToolVm TileOf(object sender) { return (sender as FrameworkElement)?.DataContext as ToolVm; }

        void OnOpenTool(object sender, RoutedEventArgs e) { Open(TileOf(sender)); }

        internal void Open(ToolVm v)
        {
            if (v == null) return;
            try
            {
                launcher(exe, new[] { "--tool", v.Info.Id });
                Status(Lang.F("{0} is open", v.Info.Name));
            }
            catch (Exception ex) { Status(Lang.F("could not open {0}: {1}", v.Info.Name, ex.Message), Red); }
        }

        void Done(string error, string ok)
        {
            Refresh();
            if (string.IsNullOrEmpty(error)) Status(ok); else Status(error, Amber);
        }

        void OnToolDesktop(object sender, RoutedEventArgs e) { SwitchDesktop(TileOf(sender), (sender as CheckBox)?.IsChecked == true); }
        void OnToolStart(object sender, RoutedEventArgs e) { SwitchStart(TileOf(sender), (sender as CheckBox)?.IsChecked == true); }

        internal void SwitchDesktop(ToolVm v, bool on)
        {
            if (v != null) Done(inst.SetToolDesktop(v.Info, on), Lang.F(on ? Lang.K("{0} is on the desktop") : Lang.K("{0} is off the desktop"), v.Info.Name));
        }

        internal void SwitchStart(ToolVm v, bool on)
        {
            if (v != null) Done(inst.SetToolStart(v.Info, on), Lang.F(on ? Lang.K("{0} is in the Start menu") : Lang.K("{0} is out of the Start menu"), v.Info.Name));
        }

        internal void OnHubDesktop(object sender, RoutedEventArgs e)
        {
            bool on = HubDeskBox.IsChecked == true;
            Done(inst.SetHubDesktop(on), Lang.F(on ? Lang.K("{0} is on the desktop") : Lang.K("{0} is off the desktop"), "Underscore"));
        }

        internal void OnUninstall(object sender, RoutedEventArgs e)
        {
            if (!inst.IsInstalled) return;
            bool wasRunning = inst.RunningInstalled(exe);
            // the uninstaller is the setup program: it asks, does it, and says what it did
            var w = new SetupWindow(inst, exe, true) { testing = testing };
            if (!testing) { w.Owner = this; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            showSetup(w);
            Refresh();
            if (!w.Removed) { Status(""); return; }
            Status(Lang.T("Underscore was removed."), Go);
            if (wasRunning && !testing) Close();        // our own folder goes once we are gone
        }

        // a loose copy: the way to the setup program (the same exe, started as setup)
        internal void OnOpenSetup(object sender, RoutedEventArgs e)
        {
            try
            {
                launcher(exe, new[] { "--setup" });
                if (!testing) Close();
            }
            catch (Exception ex) { Status(Lang.F("could not open the setup: {0}", ex.Message), Red); }
        }

        void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = inst.IsInstalled ? inst.InstallDir : Path.GetDirectoryName(exe);
                if (Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Status(ex.Message, Amber); }
        }

        void OnOpenData(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = DataRoot();
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Status(ex.Message, Amber); }
        }

        // ------------------------------------------------------------ the language
        //
        // A click stores the choice (the same file the setup writes), and the window is drawn again in the new language at
        // once, on the settings page, where it was. A running wheel is started again so that its words change; the
        // right-click menu, when it is on, is written again in the new language. A tool that is open changes at its next
        // start. The code of the toggle is the id; its words are never read back.
        internal HubWindow OnLanguage(string code)
        {
            code = Lang.Clean(code) ?? "en";
            if (code == Lang.Current) return this;
            if (!Lang.Write(inst.LanguageFile, code)) { Status(Lang.F("the language could not be stored in {0}", inst.LanguageFile), Amber); KeepToggles(); return this; }
            Lang.Set(code);
            if (inst.IsInstalled)
            {
                inst.WheelRestart();
                if (inst.MenuOn) inst.SetMenu(true);
            }
            var w = new HubWindow(inst, exe) { testing = testing, launcher = launcher, showSetup = showSetup, demoWhere = demoWhere, demoData = demoData };
            w.TabSettings.IsChecked = true;
            w.OnView(w, null);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Width = Width; w.Height = Height; w.Left = Left; w.Top = Top;
            if (testing) { w.ShowActivated = false; w.ShowInTaskbar = false; }
            if (Application.Current != null && Application.Current.MainWindow == this) Application.Current.MainWindow = w;
            w.Show();
            w.placeWanted = placeWanted;    // set after it is shown: it opens exactly where this one is (not where the file says)
            if (WindowState == WindowState.Maximized) w.WindowState = WindowState.Maximized;
            w.SettingsView.ScrollToVerticalOffset(SettingsView.VerticalOffset);
            w.Status(Lang.F("language: {0}. a tool that is open changes at its next start", Lang.NameOf(code)), Go);
            placeWanted = false;            // the new window keeps the place, and saves it when it closes
            Close();
            return w;
        }

        void KeepToggles()
        {
            foreach (object c in LangPanel.Children) { var b = c as RadioButton; if (b != null) b.IsChecked = (string)b.Tag == Lang.Current; }
        }

        // ------------------------------------------------------------ pictures and self-checks (off screen, in a sandbox)

        void OffScreen()
        {
            testing = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            ShowActivated = false;
            ShowInTaskbar = false;
            Show();
        }

        // Underscore.exe --shot <sandboxFolder> <png> tools | settings
        public void Shot(string png, string state)
        {
            OffScreen();
            inst.Install(exe, new InstallOptions { HubDesktop = true });
            inst.SetToolDesktop(Tools.All[0], true);
            demoWhere = @"C:\Users\you\AppData\Local\Programs\Underscore";
            demoData = @"C:\Users\you\AppData\Local\Underscore\data";
            if (state == "settings") { TabSettings.IsChecked = true; OnView(this, null); }
            Refresh();
            Status("");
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
                    using (var fs = new FileStream(png, FileMode.CreateNew, FileAccess.Write)) enc.Save(fs);
                }
                catch (Exception ex)
                {
                    code = 1;
                    try { File.WriteAllText(png + ".error.txt", ex.ToString()); } catch { }
                }
                if (inst.Sandbox && inst.IsInstalled) inst.Uninstall(exe);
                inst.EndTest();
                Application.Current.Shutdown(code);
            }));
        }

        // Underscore.exe --uitest <sandboxFolder> <resultFile> : the real app window, off screen, against a pretend PC
        public async void UiTest(string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                if (!inst.Sandbox) throw new Exception("the window test only runs against a sandbox");
                OffScreen();
                var started = new List<string>();
                launcher = (program, arguments) => { started.Add(program + " " + string.Join(" ", arguments)); return true; };
                await Task.Delay(50);

                ToolVm hauler = tiles.First(t => t.Info.Id == "hauler"), sizer = tiles.First(t => t.Info.Id == "sizer");
                check("app: opens on the tools, one tile per tool", ToolsView.Visibility == Visibility.Visible && SettingsView.Visibility == Visibility.Collapsed
                    && tiles.Count == Tools.All.Count && hauler.Mark == ">_" && sizer.Mark == "%_", tiles.Count + " tiles");
                Open(hauler);
                check("app: [ OPEN ] starts the tool from this very exe", started.Count == 1 && started[0] == exe + " --tool hauler", string.Join(" | ", started));

                TabSettings.IsChecked = true; OnView(this, null);
                check("app: the settings page", SettingsView.Visibility == Visibility.Visible && ToolsView.Visibility == Visibility.Collapsed && VersionText.Text.Contains(Installer.Version), VersionText.Text);
                check("app: a loose copy says so, and manages nothing", ShortHint.Text == Lang.T("Underscore is not installed: it runs from this file. the tools work; there are just no shortcuts to manage.") && !hauler.CanSwitch && !HubDeskBox.IsEnabled && !UninstallBtn.IsEnabled && VersionText.Text.Contains(Lang.T("(not installed)"))
                    && SetupBtn.Visibility == Visibility.Visible, ShortHint.Text);
                OnOpenSetup(this, null);
                check("app: a loose copy points to the setup program, and installs nothing itself", started.Count == 2 && started[1] == exe + " --setup" && !inst.IsInstalled, string.Join(" | ", started));
                SwitchDesktop(hauler, true);
                check("app: no shortcut while it is not installed", !hauler.Desktop && !File.Exists(Path.Combine(inst.DesktopDir, "Hauler.lnk")) && StatusText.Text == Lang.T("install Underscore first"), StatusText.Text);

                // what the setup program does, then the app looks again
                inst.Install(exe, new InstallOptions { HubDesktop = true });
                Refresh();
                check("app: once installed, the page shows what is there", hauler.CanSwitch && hauler.Start && sizer.Start && !hauler.Desktop && HubDeskBox.IsChecked == true && HubDeskBox.IsEnabled
                    && UninstallBtn.IsEnabled && SetupBtn.Visibility == Visibility.Collapsed && WhereText.Text.Contains(inst.InstallDir), WhereText.Text);
                string alsoInstalled = AlsoText.Text;
                SwitchDesktop(sizer, true);
                string[] link = Installer.ReadShortcut(Path.Combine(inst.DesktopDir, "Sizer.lnk"));
                check("app: a tool on the desktop", sizer.Desktop && !hauler.Desktop && string.Equals(link[0], inst.InstalledExe, StringComparison.OrdinalIgnoreCase) && link[1] == "--tool sizer", link[0] + " " + link[1]);
                SwitchStart(hauler, false);
                check("app: a tool out of the Start menu", !hauler.Start && sizer.Start && !File.Exists(Path.Combine(inst.StartMenuDir, "Hauler.lnk")), "");
                HubDeskBox.IsChecked = false; OnHubDesktop(this, null);
                check("app: itself off the desktop", !inst.HasHubDesktop && HubDeskBox.IsChecked == false, "");
                SwitchDesktop(sizer, false);
                check("app: and the tool off again", !sizer.Desktop && !File.Exists(Path.Combine(inst.DesktopDir, "Sizer.lnk")), "");

                // the wheel: on / off, and whether it is a startup app, are two switches
                Refresh();
                string isOn = Lang.T("the wheel is on");
                bool wheelOn = WheelText.Text == isOn && (string)WheelBtn.Content == Lang.T("turn the wheel off") && WheelStartBox.IsEnabled && WheelStartBox.IsChecked == true && WheelStartNote.Text == "";
                WheelStartBox.IsChecked = false;
                OnWheelStart(WheelStartBox, null);
                bool notStartup = WheelText.Text == isOn && WheelStartBox.IsChecked == false && !inst.WheelStarts && inst.WheelOn && WheelStartNote.Text == Lang.T("it starts when you open Underscore");
                OnWheel(WheelBtn, null);
                bool wheelOff = WheelText.Text == Lang.T("the wheel is off") && !WheelStartBox.IsEnabled && WheelStartBox.IsChecked == false;
                OnWheel(WheelBtn, null);
                bool backOn = WheelText.Text == isOn && WheelStartBox.IsChecked == false && !inst.WheelStarts;
                WheelStartBox.IsChecked = true;
                OnWheelStart(WheelStartBox, null);
                bool menuOn = MenuText.Text == Lang.T("the right-click menu is on") && (string)MenuBtn.Content == Lang.T("turn the menu off") && inst.MenuOn;
                OnMenu(MenuBtn, null);
                bool menuOff = MenuText.Text == Lang.T("the right-click menu is off") && (string)MenuBtn.Content == Lang.T("turn the menu on") && !inst.MenuOn && inst.MenuTurnedOff;
                OnMenu(MenuBtn, null);
                check("app: the right-click menu has its own switch in settings (on after an install, off takes it out, on puts it back)", menuOn && menuOff && inst.MenuOn && !inst.MenuTurnedOff, menuOn + " " + menuOff);
                bool fullOffFirst = FullMenuBox.IsChecked == false && !inst.FullMenu;
                FullMenuBox.IsChecked = true;
                OnFullMenu(FullMenuBox, null);
                bool fullOn = inst.FullMenu && FullMenuBox.IsChecked == true && StatusText.Text == Lang.T("done: the full right-click menu shows after you sign out of Windows and in again");
                FullMenuBox.IsChecked = false;
                OnFullMenu(FullMenuBox, null);
                check("app: 'the full menu at once' on Windows 11 is a tick of its own: off unless ticked, ticked it sets Windows' own setting (for this user) and says to sign out and in, unticked it is gone",
                    fullOffFirst && fullOn && !inst.FullMenu && FullMenuBox.IsChecked == false, fullOffFirst + " " + fullOn);
                check("app: the wheel is switched on and off in settings, and 'start it with Windows' is a tick of its own (off: it starts when Underscore is opened)",
                    wheelOn && notStartup && wheelOff && backOn && inst.WheelStarts && WheelStartBox.IsChecked == true, wheelOn + " " + notStartup + " " + wheelOff + " " + backOn);

                // Task Manager switched the wheel's start off, and the wheel runs anyway: settings must not say "off"
                using (Microsoft.Win32.RegistryKey ap = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(inst.ApprovedKey))
                    ap.SetValue("Underscore Wheel", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);
                string tmText, tmBtn;
                using (var running = new System.Threading.Mutex(true, "Local\\" + inst.WheelName))
                {
                    Refresh();
                    tmText = WheelText.Text; tmBtn = (string)WheelBtn.Content;
                }
                inst.SetWheelStart(true);
                Refresh();
                check("app: the wheel runs while Task Manager has switched its start off: settings say it is on, not a startup app (not 'off')",
                    tmText == Lang.T("the wheel is on, not a startup app") && tmBtn == Lang.T("turn the wheel off") && inst.WheelStarts, tmText + " / " + tmBtn);

                string asked = "";
                showSetup = w => { asked = w.page + " / " + w.MainBtn.Content; };                    // the user looks, then cancels
                OnUninstall(this, null);
                check("app: uninstall is in settings, opens the uninstaller, which asks first", asked == "AskRemove / " + Lang.T("[ UNINSTALL ]") && inst.IsInstalled && sizer.Start, asked);
                showSetup = w => { w.OnMain(this, null); WaitFor(w.Work); };                         // the user says yes (the uninstall runs beside the window)
                OnUninstall(this, null);
                check("app: uninstall", !inst.IsInstalled && !Directory.Exists(inst.InstallDir) && !File.Exists(Path.Combine(inst.StartMenuDir, "Underscore.lnk"))
                    && !hauler.CanSwitch && !sizer.Start && !UninstallBtn.IsEnabled, StatusText.Text);
                TabTools.IsChecked = true; OnView(this, null);
                check("app: back to the tools", ToolsView.Visibility == Visibility.Visible && SettingsView.Visibility == Visibility.Collapsed, "");

                // family rule F4: on a laptop screen (1536 x 816 at 125 %, 1280 x 672 at 150 %) the whole window fits, bottom line included
                var fits = new List<string>();
                foreach (Rect work in new[] { new Rect(0, 0, 1536, 816), new Rect(0, 0, 1280, 672), new Rect(1920, 0, 1280, 672) })
                {
                    FitInto(work);
                    UpdateLayout();
                    Point bottom = StatusText.TranslatePoint(new Point(0, StatusText.ActualHeight), Root);
                    bool inside = Left >= work.Left && Top >= work.Top && Left + ActualWidth <= work.Right + 0.5 && Top + ActualHeight <= work.Bottom + 0.5 && bottom.Y <= Root.ActualHeight + 0.5;
                    if (!inside) fits.Add(work + ": " + Left + "," + Top + " " + ActualWidth + " x " + ActualHeight + " bottom " + bottom.Y + " of " + Root.ActualHeight);
                    Left = -30000; Top = -30000;
                }
                Rect moved = Fit(1500, 600, 1010, 600, new Rect(0, 0, 1536, 816)), kept = Fit(100, 50, 1010, 600, new Rect(0, 0, 1536, 816));
                check("app: the window fits a small screen's usable area whole (bottom line included), is centred when it had to shrink, and is moved inside when it stuck out",
                    fits.Count == 0 && MinHeight <= 600 && MinWidth <= 900 && moved.Right <= 1536 && moved.Bottom <= 816 && kept.Left == 100 && kept.Top == 50, string.Join(" | ", fits) + " | " + moved + " | " + kept);

                // esc closes it (a second app window, so that this test goes on)
                var other = new HubWindow(inst, exe);
                other.OffScreen();
                bool otherOpen = other.IsVisible;
                bool handled = other.OnKey(System.Windows.Input.Key.Escape);
                check("app: esc closes the window", otherOpen && handled && !other.IsVisible, otherOpen + " " + handled);
                check("app: under the tiles, the wheel and the right-click menu in one plain sentence each, on a line of their own",
                    alsoInstalled.Split('\n').Length == 2 && !alsoInstalled.Contains("ring") && !alsoInstalled.Contains("slice")
                    && alsoInstalled.StartsWith(Lang.T("the wheel: hold shift while you drag a file, and a round menu of these tools opens.")), alsoInstalled);

                // the language (2026-12-13): the settings switch, in the sandbox only
                LanguageTest(check);
            }
            catch (Exception ex) { check("window test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed)");
            inst.EndTest();
            if (!Installer.WriteNew(resultFile, lines)) bad++;
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }

        // The language switch in settings (sandbox): it stores the choice in the sandbox's file, draws the app again in the
        // other language at once (the settings page stays open, the window stays where it was), writes the right-click
        // menu's lines again in that language, asks a running wheel to end so that it starts again with its new words,
        // and a second click brings everything back. Runs in either language (the test of each language goes to the other).
        void LanguageTest(Action<string, bool, string> check)
        {
            string was = Lang.Current, other = was == "fr" ? "en" : "fr";
            inst.Install(exe, new InstallOptions());
            Refresh();
            Func<string> menuLine = () =>
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(inst.ClassesKey + @"\*\shell\Underscore\shell\1rename"))
                    return k == null ? null : k.GetValue("MUIVerb") as string;
            };
            string lineBefore = menuLine();
            bool toggles = LangPanel.Children.Count == Lang.All.Length && LangPanel.Children.OfType<RadioButton>().Count(b => b.IsChecked == true && (string)b.Tag == was) == 1
                && LangPanel.Children.OfType<RadioButton>().Select(b => (string)b.Content).SequenceEqual(Lang.All.Select(Lang.NameOf));
            // a running wheel (a test's own name: it is only asked to end, never started in a sandbox)
            HubWindow now;
            bool asked;
            using (var running = new System.Threading.Mutex(true, "Local\\" + inst.WheelName))
            using (var quit = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, "Local\\" + inst.WheelName + ".Quit"))
            {
                double left = Left, top = Top;
                now = OnLanguage(other);
                asked = quit.WaitOne(0);
                check("language: the settings switch stores the choice, draws the app again in that language at once (settings page open, same place), and says a tool that is open changes at its next start",
                    toggles && now != this && !IsVisible && now.IsVisible && Lang.Current == other && Lang.Read(inst.LanguageFile) == other
                    && now.SettingsView.Visibility == Visibility.Visible && now.TabSettings.IsChecked == true && (string)now.TabSettings.Content == Lang.T("settings")
                    && now.Left == left && now.Top == top && now.StatusText.Text.Contains(Lang.NameOf(other))
                    && now.WheelText.Text == Lang.T(now.inst.WheelOn ? "the wheel is on" : "the wheel is off") && now.tiles[0].Tagline == Lang.T(Tools.All[0].Tagline),
                    string.Join(" ", toggles, now != this, !IsVisible, now.IsVisible, now.SettingsView.Visibility, now.Left, left, now.Top, top, now.WheelText.Text, now.tiles[0].Tagline)
                    + " | " + Lang.Current + " | " + Lang.Read(inst.LanguageFile) + " | " + now.StatusText.Text + " | " + now.TabSettings.Content);
            }
            string lineAfter = menuLine();
            check("language: the right-click menu's lines are written again in the new language; a running wheel is asked to end (so that it starts again with its words)",
                lineAfter == Lang.T("rename") && lineAfter != lineBefore && inst.MenuOn && asked,
                lineBefore + " -> " + lineAfter + " | wheel asked " + asked);
            HubWindow back = now.OnLanguage(was);
            check("language: and back", back != now && Lang.Current == was && Lang.Read(inst.LanguageFile) == was && menuLine() == Lang.T("rename") && (string)back.TabSettings.Content == Lang.T("settings"),
                Lang.Current + " | " + menuLine());
            inst.Uninstall(exe);            // the window that is left open goes with the test's end
        }

        // waits for work that runs beside the window, while the window goes on answering (for the window test)
        static void WaitFor(Task work)
        {
            if (work == null || work.IsCompleted) return;
            var frame = new DispatcherFrame();
            work.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
    }
}
