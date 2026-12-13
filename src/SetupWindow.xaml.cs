using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Underscore
{
    // The setup program: what you get when you start "Underscore Setup.exe" (or Windows' own uninstall).
    // It never shows the app. Pages: install (choices) / already installed (update or uninstall) / done /
    // uninstall (asks) / removed.
    public partial class SetupWindow : Window
    {
        internal enum Page { Fresh, Update, Done, AskRemove, Removed }

        static readonly Brush Go = Make("#37F58B"), Red = Make("#FF6B5E"), Amber = Make("#FFC857"), Dim = Make("#7C8794"), Accent = Make("#E8EDF2");

        readonly Installer inst;
        readonly string exe;
        internal Page page;
        internal readonly List<string> steps = new List<string>();
        internal bool testing;
        bool wasUpdate;
        string demoWhere;
        // starts a program; replaced in the window test so that nothing really starts
        internal Func<string, string[], bool> launcher = (program, arguments) =>
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (string a in arguments) psi.ArgumentList.Add(a);
            Process.Start(psi);
            return true;
        };

        static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public SetupWindow(Installer installer, string exePath, bool uninstall)
        {
            InitializeComponent();
            Lang.Apply(this);
            inst = installer;
            exe = exePath ?? "";
            foreach (string code in Lang.All)
            {
                // each language named in its own language; the code is the toggle's id (never its words)
                var b = new System.Windows.Controls.RadioButton { Content = Lang.NameOf(code), Tag = code, Style = (Style)FindResource("Pill"), IsChecked = code == Lang.Current };
                b.Click += (s, e) => OnLanguage((string)((FrameworkElement)s).Tag);
                LangPanel.Children.Add(b);
            }
            if (uninstall) Go_(inst.IsInstalled ? Page.AskRemove : Page.Removed);
            else Go_(inst.IsInstalled ? Page.Update : Page.Fresh);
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
        }

        void Status(string text, Brush brush = null)
        {
            StatusText.Text = text ?? "";
            StatusText.Foreground = brush ?? (Brush)FindResource("Faint");
        }

        // true once this window has really taken Underscore off
        public bool Removed { get { return page == Page.Removed && steps.Count > 0; } }

        internal static string Inside()
        {
            // names only (what each one does is on its tile), on one line
            return string.Join("  \u00B7  ", Tools.All.Select(t => t.Name.ToLowerInvariant()));
        }

        // ------------------------------------------------------------ the work runs beside the window
        // Installing and uninstalling never run on the window's own thread (OTHER PC 4: on a slow drive with a virus
        // scanner the window went "Not responding"). They run on a thread of their own (single-threaded for Windows'
        // shortcut object); the window shows that it works and its buttons are off until it is done.
        internal Task Work = Task.CompletedTask;
        bool busy;

        static Task<T> Beside<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>();
            var t = new Thread(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } }) { IsBackground = true, Name = "setup work" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return done.Task;
        }

        void Busy(bool on, string text = "")
        {
            busy = on;
            MainBtn.IsEnabled = CloseBtn.IsEnabled = RemoveBtn.IsEnabled = !on;
            OptionsPanel.IsEnabled = OptOpen.IsEnabled = !on;
            Status(on ? text : "");
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (busy) { e.Cancel = true; return; }       // never half way through an install or an uninstall
            base.OnClosing(e);
        }

        // shows one page
        internal void Go_(Page p)
        {
            page = p;
            bool intro = p == Page.Fresh || p == Page.Update || p == Page.AskRemove;
            IntroView.Visibility = intro ? Visibility.Visible : Visibility.Collapsed;
            DoneView.Visibility = intro ? Visibility.Collapsed : Visibility.Visible;
            ChoiceGrid.Visibility = p == Page.AskRemove ? Visibility.Collapsed : Visibility.Visible;
            GoesGrid.Visibility = p == Page.AskRemove ? Visibility.Visible : Visibility.Collapsed;
            GoesProgram.Text = demoWhere ?? inst.InstallDir;
            GoesData.Text = demoWhere != null ? @"C:\Users\you\AppData\Local\Underscore" : inst.DataDir;
            WhereText.Text = demoWhere ?? inst.InstallDir;
            RemoveBtn.Visibility = p == Page.Update ? Visibility.Visible : Visibility.Collapsed;
            MainBtn.Visibility = Visibility.Visible;
            MainBtn.Foreground = Accent; MainBtn.BorderBrush = Accent;
            CloseBtn.Content = intro ? Lang.T("[ cancel ]") : Lang.T("[ close ]");
            Status("");
            switch (p)
            {
                case Page.Fresh:
                    PanelLegend.Text = Lang.T("install"); StepTag.Text = Lang.T("[ not installed yet ]"); StepTag.Foreground = Dim;
                    TitleText.Text = "Underscore " + Installer.Version;
                    AboutText.Text = Lang.T("small tools, one place. inside:");
                    ToolsLine.Text = Inside(); ToolsLine.Visibility = Visibility.Visible;
                    OptionsPanel.Visibility = Visibility.Visible; KeptText.Visibility = Visibility.Collapsed;
                    MainBtn.Content = Lang.T("[ INSTALL ]");
                    break;
                case Page.Update:
                    PanelLegend.Text = Lang.T("already installed"); StepTag.Text = Lang.T("[ installed ]"); StepTag.Foreground = Go;
                    TitleText.Text = Lang.T("Underscore is already on this PC");
                    AboutText.Text = Lang.F("installing again replaces it with this copy ({0}). inside:", Installer.Version);
                    ToolsLine.Text = Inside(); ToolsLine.Visibility = Visibility.Visible;
                    OptionsPanel.Visibility = Visibility.Collapsed; KeptText.Visibility = Visibility.Visible;
                    KeptText.Text = Lang.T("your shortcuts stay exactly as they are. change them in the app, under settings.");
                    MainBtn.Content = Lang.T("[ UPDATE ]");
                    break;
                case Page.AskRemove:
                    PanelLegend.Text = Lang.T("uninstall"); StepTag.Text = Lang.T("[ installed ]"); StepTag.Foreground = Go;
                    TitleText.Text = Lang.T("Take Underscore off this PC?");
                    AboutText.Text = Lang.T("this removes the program, the shortcuts it made, and the tools' settings (Renamer's undo lists and the Finder's saved file lists are among them). it cannot be undone.\n\nyour own files are not touched: nothing a tool copied, moved or scanned is affected.");
                    ToolsLine.Visibility = Visibility.Collapsed;
                    MainBtn.Content = Lang.T("[ UNINSTALL ]");
                    MainBtn.Foreground = Red; MainBtn.BorderBrush = Red;
                    break;
                case Page.Done:
                    PanelLegend.Text = wasUpdate ? Lang.T("updated") : Lang.T("installed"); StepTag.Text = Lang.T("[ done ]"); StepTag.Foreground = Go;
                    DoneTitle.Text = wasUpdate ? Lang.T("Underscore is up to date.") : Lang.T("Underscore is installed.");
                    DoneTitle.Foreground = Go;
                    StepList.ItemsSource = steps.Select(s => new KeyValuePair<string, string>(Lang.T("ok"), s)).Concat(new[] { new KeyValuePair<string, string>("", ""), new KeyValuePair<string, string>("", Lang.T("find it in the Start menu. this setup file is no longer needed.")) }).ToList();
                    MainBtn.Content = Lang.T("[ OPEN UNDERSCORE ]");
                    break;
                case Page.Removed:
                    PanelLegend.Text = Lang.T("uninstall"); StepTag.Text = Lang.T("[ not installed ]"); StepTag.Foreground = Dim;
                    DoneTitle.Text = steps.Count > 0 ? Lang.T("Underscore was removed.") : Lang.T("Underscore is not installed.");
                    DoneTitle.Foreground = Accent;
                    StepList.ItemsSource = steps.Select(s => new KeyValuePair<string, string>(Lang.T("ok"), s)).ToList();
                    MainBtn.Visibility = Visibility.Collapsed;
                    break;
            }
        }

        internal void OnMain(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            if (page == Page.Fresh || page == Page.Update) Work = Install();
            else if (page == Page.AskRemove) Work = Remove();
            else if (page == Page.Done) OpenApp();
        }

        async Task Install()
        {
            wasUpdate = inst.IsInstalled;
            steps.Clear();
            var opt = new InstallOptions
            {
                HubDesktop = OptHubDesktop.IsChecked == true, ToolsStart = OptToolsStart.IsChecked == true, ToolsDesktop = OptToolsDesktop.IsChecked == true,
                Language = Lang.Current         // the language chosen on this page is stored (install and update)
            };
            var said = new List<string>();
            Busy(true, wasUpdate ? Lang.T("updating\u2026") : Lang.T("installing\u2026"));
            string err;
            try { err = await Beside(() => inst.Install(exe, opt, s => { lock (said) said.Add(s); })); }
            catch (Exception ex) { err = ex.Message; }
            Busy(false);
            if (err.Length > 0) { Status(wasUpdate ? Lang.F("not updated: {0}", err) : Lang.F("not installed: {0}", err), Red); return; }
            lock (said) steps.AddRange(said);
            Go_(Page.Done);
            if (OptOpen.IsChecked == true && !testing) OpenApp();
        }

        void OpenApp()
        {
            try
            {
                launcher(inst.InstalledExe, new string[0]);
                if (!testing) Close();
            }
            catch (Exception ex) { Status(Lang.F("it is installed, but it did not start: {0}", ex.Message), Amber); }
        }

        // the "removed" page shows only what the uninstall itself said it did (never a line that is not true)
        async Task Remove()
        {
            var said = new List<string>();
            Busy(true, Lang.T("taking it off\u2026"));
            string err;
            try { err = await Beside(() => inst.Uninstall(exe, s => { lock (said) said.Add(s); })); }
            catch (Exception ex) { err = ex.Message; }
            Busy(false);
            if (err.Length > 0) { Status(err, Red); return; }
            steps.Clear();
            lock (said) steps.AddRange(said);
            Go_(Page.Removed);
        }

        internal void OnRemove(object sender, RoutedEventArgs e) { Go_(Page.AskRemove); }

        // A language toggle: the setup is drawn again in that language at once (a new window in the same place, with the
        // same choices ticked). The choice is stored by INSTALL / UPDATE, not by the click.
        internal SetupWindow OnLanguage(string code)
        {
            code = Lang.Clean(code) ?? "en";
            if (busy || code == Lang.Current || (page != Page.Fresh && page != Page.Update)) return this;
            Lang.Set(code);
            var w = new SetupWindow(inst, exe, false) { testing = testing, launcher = launcher, demoWhere = demoWhere };
            w.OptHubDesktop.IsChecked = OptHubDesktop.IsChecked; w.OptToolsStart.IsChecked = OptToolsStart.IsChecked;
            w.OptToolsDesktop.IsChecked = OptToolsDesktop.IsChecked; w.OptOpen.IsChecked = OptOpen.IsChecked;
            w.Go_(page);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = Left; w.Top = Top;
            if (testing) { w.ShowActivated = false; w.ShowInTaskbar = false; }
            else w.Owner = Owner;
            if (Application.Current != null && Application.Current.MainWindow == this) Application.Current.MainWindow = w;
            w.Show();
            Close();
            return w;
        }

        internal void OnClose(object sender, RoutedEventArgs e) { Close(); }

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

        // Underscore.exe --shot <sandboxFolder> <png> setup | setup-done | setup-update | setup-remove
        public void Shot(string png, string state)
        {
            OffScreen();
            demoWhere = @"C:\Users\you\AppData\Local\Programs\Underscore";
            if (state == "setup-done")
            {
                Go_(Page.Fresh);
                wasUpdate = false;
                steps.Clear();
                inst.Install(exe, new InstallOptions { HubDesktop = true }, steps.Add);
                steps[0] = Lang.F("the program is in  {0}", demoWhere);
                Go_(Page.Done);
            }
            else if (state == "setup-update") { inst.Install(exe); Go_(Page.Update); }
            else if (state == "setup-remove") { inst.Install(exe); Go_(Page.AskRemove); }
            else Go_(Page.Fresh);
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

        // what of the page does not fit its window ("" = all of it): the panel's content, measured without a limit, against
        // the room it has; the bottom row's words against theirs
        internal string Fits()
        {
            UpdateLayout();
            var bad = new List<string>();
            foreach (FrameworkElement view in new FrameworkElement[] { IntroView, DoneView })
            {
                if (view.Visibility != Visibility.Visible) continue;
                var room = (FrameworkElement)view.Parent;
                view.Measure(new Size(room.ActualWidth, double.PositiveInfinity));
                if (view.DesiredSize.Height > room.ActualHeight + 0.5) bad.Add(view.Name + " needs " + view.DesiredSize.Height.ToString("0") + " of " + room.ActualHeight.ToString("0"));
                view.InvalidateMeasure();
            }
            foreach (System.Windows.Controls.TextBlock t in new[] { WhereText, ToolsLine, StatusText })
                if (t.IsVisible && t.ActualWidth > 0) { t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); if (t.DesiredSize.Width > t.ActualWidth + 0.5 && t != WhereText) bad.Add(t.Name + " is cut"); t.InvalidateMeasure(); }
            InvalidateMeasure();
            UpdateLayout();
            return string.Join(" | ", bad);
        }

        // Underscore.exe --uitest-setup <sandboxFolder> <resultFile> : the real setup window against a pretend PC
        public async void UiTest(string resultFile)
        {
            var lines = new List<string>();
            int bad = 0;
            Action<string, bool, string> check = (name, ok, detail) => { if (!ok) bad++; lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : "")); };
            try
            {
                if (!inst.Sandbox) throw new Exception("the setup test only runs against a sandbox");
                OffScreen();
                var started = new List<string>();
                launcher = (program, arguments) => { started.Add(program + " " + string.Join(" ", arguments)); return true; };
                await Task.Delay(50);
                ToolInfo hauler = Tools.Find("hauler"), sizer = Tools.Find("sizer");

                UpdateLayout();
                double oneLine = ToolsLine.FontSize * ToolsLine.FontFamily.LineSpacing * 1.4;
                check("setup: first page = install, with the choices", page == Page.Fresh && (string)MainBtn.Content == Lang.T("[ INSTALL ]") && OptionsPanel.Visibility == Visibility.Visible
                    && RemoveBtn.Visibility == Visibility.Collapsed && WhereText.Text == inst.InstallDir && ToolsLine.Text.Contains("hauler") && ToolsLine.Text.Contains("caster")
                    && ToolsLine.ActualHeight < oneLine && ToolsLine.DesiredSize.Width <= ((FrameworkElement)ToolsLine.Parent).ActualWidth
                    && OptHubDesktop.IsChecked == true && OptToolsStart.IsChecked == true && OptToolsDesktop.IsChecked == false, (string)MainBtn.Content);
                check("setup: nothing is installed just by opening it", !inst.IsInstalled && !Directory.Exists(inst.InstallDir), "");
                string fits = Fits();
                check("setup: the first page fits its window whole (nothing cut, nothing under the buttons)", fits == "", fits);

                OptHubDesktop.IsChecked = true; OptToolsStart.IsChecked = false; OptToolsDesktop.IsChecked = true;
                OnMain(this, null);
                // the install runs beside the window, never on its own thread (a slow drive or a virus scanner would
                // make it "Not responding"): right after the click it is still on its page, busy, its buttons off
                bool offThread = page == Page.Fresh && !MainBtn.IsEnabled && !CloseBtn.IsEnabled;
                for (int i = 0; i < 600 && page != Page.Done && !StatusText.Text.StartsWith(Lang.F("not installed: {0}", ""), StringComparison.Ordinal); i++) await Task.Delay(50);
                check("setup: the install runs beside the window (the window stays alive; its buttons are off meanwhile)", offThread, page.ToString());
                check("setup: install does it and shows what was done", page == Page.Done && inst.IsInstalled && steps.Count >= 4 && DoneView.Visibility == Visibility.Visible
                    && DoneTitle.Text == Lang.T("Underscore is installed.") && (string)MainBtn.Content == Lang.T("[ OPEN UNDERSCORE ]") && (string)CloseBtn.Content == Lang.T("[ close ]"), page + " / " + steps.Count + " steps / " + StatusText.Text);
                check("setup: the choices were followed", inst.HasHubDesktop && inst.HasToolDesktop(hauler) && inst.HasToolDesktop(sizer) && !inst.HasToolStart(hauler) && !inst.HasToolStart(sizer)
                    && File.Exists(Path.Combine(inst.StartMenuDir, "Underscore.lnk")), "");
                OnMain(this, null);
                check("setup: the last button opens the installed app", started.Count == 1 && started[0].Trim() == inst.InstalledExe, string.Join(" | ", started));
                check("setup: the window fits the usable part of a small laptop screen (1280 x 672 at 150 %)", Width <= 1280 && Height <= 672 && MinHeight <= 600 && MinWidth <= 900, Width + " x " + Height);

                var again = new SetupWindow(inst, exe, false) { testing = true };
                check("setup again: says it is already installed, offers update and uninstall", again.page == Page.Update && (string)again.MainBtn.Content == Lang.T("[ UPDATE ]")
                    && again.RemoveBtn.Visibility == Visibility.Visible && again.OptionsPanel.Visibility == Visibility.Collapsed && again.KeptText.Visibility == Visibility.Visible, again.page.ToString());
                again.OnMain(this, null);
                await again.Work;
                check("setup again: update keeps the shortcuts as they were", again.page == Page.Done && again.DoneTitle.Text == Lang.T("Underscore is up to date.") && inst.HasHubDesktop && inst.HasToolDesktop(hauler) && !inst.HasToolStart(hauler), again.StatusText.Text);

                var third = new SetupWindow(inst, exe, false) { testing = true };
                third.OnRemove(this, null);
                check("uninstall: asks first, in red", third.page == Page.AskRemove && (string)third.MainBtn.Content == Lang.T("[ UNINSTALL ]") && third.ChoiceGrid.Visibility == Visibility.Collapsed && inst.IsInstalled, third.page.ToString());
                third.OnMain(this, null);
                await third.Work;
                check("uninstall: removes everything it made, and its page says only what was done", third.page == Page.Removed
                    && third.steps.Count == 4 && third.steps[3] == Lang.T("the program folder is gone") && !inst.IsInstalled && !Directory.Exists(inst.InstallDir) && !inst.HasHubDesktop
                    && !File.Exists(Path.Combine(inst.DesktopDir, "Hauler.lnk")) && third.MainBtn.Visibility == Visibility.Collapsed && third.DoneTitle.Text == Lang.T("Underscore was removed."), third.StatusText.Text);

                var fromWindows = new SetupWindow(inst, exe, true) { testing = true };
                check("uninstall when it is not there: says so", fromWindows.page == Page.Removed && fromWindows.DoneTitle.Text == Lang.T("Underscore is not installed."), fromWindows.DoneTitle.Text);

                // the language (2026-12-13): two toggles on the first page, a click draws the setup again in that language at
                // once (the choices kept); INSTALL stores it; an update opens in the stored language, a first install in
                // Windows' own
                string was = Lang.Current, other = was == "fr" ? "en" : "fr";
                var lw = new SetupWindow(inst, exe, false);
                lw.OffScreen();
                lw.launcher = launcher;
                var toggles = lw.LangPanel.Children.OfType<System.Windows.Controls.RadioButton>().ToList();
                bool shown = toggles.Count == Lang.All.Length && toggles.Select(b => (string)b.Content).SequenceEqual(Lang.All.Select(Lang.NameOf))
                    && toggles.Count(b => b.IsChecked == true) == 1 && (string)toggles.First(b => b.IsChecked == true).Tag == was && toggles.All(b => b.IsVisible);
                lw.OptToolsDesktop.IsChecked = true; lw.OptHubDesktop.IsChecked = false;
                double lwLeft = lw.Left;
                SetupWindow lw2 = lw.OnLanguage(other);
                await Task.Delay(50);
                lw2.UpdateLayout();
                string fits2 = lw2.Fits();
                check("setup language: a toggle per language, each named in its own language; a click draws the setup again in that language at once, in the same place, with the choices kept, storing nothing yet",
                    shown && lw2 != lw && !lw.IsVisible && lw2.IsVisible && Lang.Current == other && (string)lw2.MainBtn.Content == Lang.T("[ INSTALL ]") && lw2.PanelLegend.Text == Lang.T("install")
                    && lw2.OptToolsDesktop.IsChecked == true && lw2.OptHubDesktop.IsChecked == false && lw2.Left == lwLeft && Lang.Read(inst.LanguageFile) == null && fits2 == ""
                    && lw2.LangPanel.Children.OfType<System.Windows.Controls.RadioButton>().Count(b => b.IsChecked == true && (string)b.Tag == other) == 1,
                    Lang.Current + " | " + lw2.MainBtn.Content + " | " + fits2);
                lw2.OnMain(this, null);
                await lw2.Work;
                string storedAfter = Lang.Read(inst.LanguageFile);
                bool doneInOther = lw2.page == Page.Done && lw2.DoneTitle.Text == Lang.T("Underscore is installed.");
                string envWas = Environment.GetEnvironmentVariable(Lang.EnvName);
                Environment.SetEnvironmentVariable(Lang.EnvName, null);        // this process only: what a real start decides
                string updateOpens = inst.SetupLanguage();
                inst.Uninstall(exe);
                string freshOpens = inst.SetupLanguage();
                Environment.SetEnvironmentVariable(Lang.EnvName, envWas);
                Lang.Set(was);
                check("setup language: INSTALL stores the choice; the next setup (an update) opens in it; once uninstalled, a setup opens in Windows' own language",
                    doneInOther && storedAfter == other && updateOpens == other && freshOpens == Lang.FromWindows(),
                    storedAfter + " | " + lw2.page + " | " + updateOpens + " | " + freshOpens + " | " + Lang.FromWindows());
            }
            catch (Exception ex) { check("setup test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(bad == 0 ? "UITEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "UITEST FAIL (" + bad + " failed)");
            inst.EndTest();
            if (!Installer.WriteNew(resultFile, lines)) bad++;
            Application.Current.Shutdown(bad == 0 ? 0 : 1);
        }
    }
}
