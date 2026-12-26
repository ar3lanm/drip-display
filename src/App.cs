using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;
using GDI = System.Drawing;

[assembly: AssemblyTitle("Drip Display")]
[assembly: AssemblyProduct("Drip Display")]
[assembly: AssemblyDescription("Liquid glass for the Windows 10 and 11 taskbar and desktop icons")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace DripDisplay
{
    static class Program
    {
        const string MutexName = "DripDisplay.Running", ShowName = "DripDisplay.Show", QuitName = "DripDisplay.Quit";

        [STAThread]
        static void Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "";
            if (mode == "--guard") { Guard(args); return; }
            if (mode == "--uninstall") { Installer.Uninstall(AskToQuit); return; }
            if (Installer.IsSetup) { Installer.Install(AskToQuit); return; }

            bool mine;
            using (var mutex = new Mutex(true, MutexName, out mine))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName))
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName))
            {
                if (!mine)
                {
                    if (mode == "--quit") quit.Set(); else show.Set();
                    return;
                }
                if (mode == "--quit") return;
                show.Reset(); quit.Reset();
                try { using (Process.Start(new ProcessStartInfo(Settings.ExePath, "--guard " + Process.GetCurrentProcess().Id) { UseShellExecute = false })) { } }
                catch (Exception x) { Log.Write(x); }
                new Ui().Run(show, quit, mode != "--tray");
            }
        }

        /// <summary>Tells a running copy, if there is one, to put everything back and quit.</summary>
        static void AskToQuit()
        {
            EventWaitHandle quit;
            if (EventWaitHandle.TryOpenExisting(QuitName, out quit)) using (quit) quit.Set();
        }

        /// <summary>A tiny second process: if the main one dies, it gives the normal taskbar and names back.</summary>
        static void Guard(string[] args)
        {
            int pid;
            if (args.Length < 2 || !int.TryParse(args[1], out pid)) return;
            try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(); }
            catch (ArgumentException) { }
            Thread.Sleep(400);
            Mutex m;
            if (Mutex.TryOpenExisting(MutexName, out m)) { m.Dispose(); return; } // already started again
            foreach (IntPtr h in GlassBar.FindTaskbars()) GlassBar.Restore(h);
            DesktopLabels.Apply(false);
        }
    }

    sealed class Ui
    {
        readonly Settings settings = Settings.Load();
        GlassEngine taskbar;
        DesktopGlass desktop;
        Application app;
        Window window;
        WF.NotifyIcon tray;
        WF.ToolStripMenuItem labelsItem, glassItem, settingsItem, quitItem;
        DispatcherTimer saveTimer, namesTimer, keepTimer;
        RegisteredWaitHandle showWait, quitWait; // kept, or the garbage collector may end the waiting
        bool exiting, loading, cleaned;
        DateTime languagesClosed;

        public void Run(EventWaitHandle show, EventWaitHandle quit, bool openWindow)
        {
            app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += delegate(object o, DispatcherUnhandledExceptionEventArgs e) { Log.Write(e.Exception); e.Handled = true; };
            app.SessionEnding += delegate { Cleanup(); };
            Settings.RepairAutostart();

            saveTimer = After(500, delegate { settings.Save(); });
            // Names come back once the tiles have shrunk.
            namesTimer = After(260, delegate { DesktopLabels.Apply(settings.HideLabels); });
            keepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            keepTimer.Tick += delegate { if (!namesTimer.IsEnabled) DesktopLabels.Apply(settings.HideLabels); };
            keepTimer.Start();

            taskbar = new GlassEngine(settings);
            desktop = new DesktopGlass(settings);
            BuildWindow();
            BuildTray();
            Refresh();
            if (settings.Glass) taskbar.Start();
            DesktopLabels.Apply(settings.HideLabels);
            desktop.Show(settings.HideLabels);
            desktop.Start();

            showWait = ThreadPool.RegisterWaitForSingleObject(show, delegate { app.Dispatcher.BeginInvoke(new Action(ShowWindow)); }, null, -1, false);
            quitWait = ThreadPool.RegisterWaitForSingleObject(quit, delegate { app.Dispatcher.BeginInvoke(new Action(Exit)); }, null, -1, true);
            if (openWindow) ShowWindow();
            try { app.Run(); }
            finally
            {
                showWait.Unregister(null); quitWait.Unregister(null);
                Cleanup();
            }
        }

        /// <summary>A timer that runs once each time it is started.</summary>
        static DispatcherTimer After(int ms, Action act)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); act(); };
            return t;
        }

        // ---------------------------------------------------------------- window

        T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        void BuildWindow()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                window = (Window)XamlReader.Load(s);
            using (var icon = AppIcon(new GDI.Size(32, 32)))
                window.Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("head.png"))
                Find<Image>("Logo").Source = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            foreach (var t in Texts.All)
            {
                var choice = t;
                var b = new Button { Content = t.Name, Style = (Style)window.FindResource("Choice"), Language = XmlLanguage.GetLanguage(t.Code) };
                AutomationProperties.SetAutomationId(b, "Language_" + t.Code);
                b.Click += delegate { Find<Popup>("LanguageMenu").IsOpen = false; SetLanguage(choice.Code); };
                Find<StackPanel>("LanguageList").Children.Add(b);
            }
            Find<Button>("LanguageBtn").Click += delegate { OpenLanguages(); };
            // Below the button, with the outer edges in line, so the menu stays inside the window.
            Find<Popup>("LanguageMenu").CustomPopupPlacementCallback = delegate(Size menu, Size button, Point offset)
            {
                double x = window.FlowDirection == FlowDirection.RightToLeft ? -button.Width : button.Width - menu.Width; // Windows counts from the other edge there
                return new[] { new CustomPopupPlacement(new Point(x, button.Height + 6), PopupPrimaryAxis.Horizontal) };
            };
            Find<Popup>("LanguageMenu").Closed += delegate { languagesClosed = DateTime.UtcNow; };
            Find<Popup>("LanguageMenu").PreviewKeyDown += delegate(object o, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key != System.Windows.Input.Key.Escape) return;
                e.Handled = true; Find<Popup>("LanguageMenu").IsOpen = false; Find<Button>("LanguageBtn").Focus();
            };

            if (!Os.WindowBlur)
            {
                // Before Windows 11 22H2: a frameless window, darker because the blur is weaker, with an edge of its own.
                System.Windows.Shell.WindowChrome.SetWindowChrome(window, null);
                window.WindowStyle = WindowStyle.None;
                window.AllowsTransparency = true;
                Find<Grid>("Root").Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x10, 0x10, 0x10));
                Find<Border>("Frame").Visibility = Visibility.Visible;
                window.SourceInitialized += delegate { Native.BlurBehind(new WindowInteropHelper(window).Handle); };
            }
            else window.SourceInitialized += delegate
            {
                // Let Windows blur what is behind the window: real glass, for free.
                var source = (HwndSource)PresentationSource.FromVisual(window);
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
                source.AddHook(KeepGlass);
                // Without a system menu Windows does not draw its own buttons behind ours.
                Native.SetWindowLongPtr(source.Handle, -16, (IntPtr)((long)Native.GetWindowLongPtr(source.Handle, -16) & ~0x80000L));
                int dark = 1, round = 2, acrylic = 3;
                Native.DwmSetWindowAttribute(source.Handle, 20, ref dark, 4);
                Native.DwmSetWindowAttribute(source.Handle, 33, ref round, 4);
                Native.DwmSetWindowAttribute(source.Handle, 38, ref acrylic, 4);
            };
            window.Closing += delegate(object o, System.ComponentModel.CancelEventArgs e) { if (!exiting) { e.Cancel = true; window.Hide(); } };
            window.KeyDown += delegate(object o, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Escape) window.Hide(); };
            Find<Grid>("Header").MouseLeftButtonDown += delegate(object o, System.Windows.Input.MouseButtonEventArgs e) { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) window.DragMove(); };
            Find<Button>("CloseBtn").Click += delegate { window.Hide(); };
            Find<Button>("ExitBtn").Click += delegate { Exit(); };
            OnSwitch("LabelsBtn", ToggleLabels);
            OnSwitch("GlassSwitch", ToggleGlass);
            OnSwitch("AutoSwitch", delegate
            {
                try { Settings.Autostart = Find<ToggleButton>("AutoSwitch").IsChecked == true; }
                catch (Exception x) { Log.Write(x); }
                Refresh();
            });
            Find<RadioButton>("SplitOn").Checked += delegate { SetLook(); };
            Find<RadioButton>("SplitOff").Checked += delegate { SetLook(); };
            foreach (string n in new[] { "Frost", "Shine", "Opacity" }) Find<Slider>(n).ValueChanged += delegate { SetLook(); };
            Find<Grid>("Shape").SizeChanged += delegate { SlidePill(false); };
        }

        /// <summary>Windows turns the blur off for inactive windows. Tell it this one is always active.</summary>
        static IntPtr KeepGlass(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != 0x86 || w != IntPtr.Zero) return IntPtr.Zero; // WM_NCACTIVATE
            handled = true;
            Native.DefWindowProc(h, msg, (IntPtr)1, l);
            return (IntPtr)1;
        }

        /// <summary>Runs when the user flips a switch, not when Refresh() sets it.</summary>
        void OnSwitch(string name, Action act)
        {
            RoutedEventHandler h = delegate { if (!loading) act(); };
            Find<ToggleButton>(name).Checked += h;
            Find<ToggleButton>(name).Unchecked += h;
        }

        void ShowWindow()
        {
            if (!window.IsVisible)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var body = Find<StackPanel>("Body");
                body.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
                body.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
            }
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        // ---------------------------------------------------------------- language

        /// <summary>Opens the language menu, or leaves it closed if this same click just closed it.</summary>
        void OpenLanguages()
        {
            if ((DateTime.UtcNow - languagesClosed).TotalMilliseconds < 250) return;
            Find<Popup>("LanguageMenu").IsOpen = true;
            foreach (Button b in Find<StackPanel>("LanguageList").Children) if ("on".Equals(b.Tag)) b.Focus();
        }

        void SetLanguage(string code)
        {
            settings.Language = code;
            settings.Save();
            Refresh();
        }

        /// <summary>Puts the chosen language into the window and the tray menu.</summary>
        void Translate(Texts t)
        {
            foreach (string key in t.Keys) window.Resources[key] = t[key];
            window.Language = XmlLanguage.GetLanguage(t.Code); // picks the right shapes for Chinese characters
            window.FlowDirection = t.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            Find<TextBlock>("LanguageCode").Text = t.Short;
            for (int i = 0; i < Texts.All.Length; i++) ((Button)Find<StackPanel>("LanguageList").Children[i]).Tag = Texts.All[i] == t ? "on" : null;
            Find<TextBlock>("LabelsState").Text = t[settings.HideLabels ? "namesOn" : "namesOff"];
            Find<TextBlock>("GlassState").Text = t[settings.Glass ? "barOn" : "barOff"];
            labelsItem.Text = t["names"]; glassItem.Text = t["bar"]; settingsItem.Text = t["settings"]; quitItem.Text = t["quit"];
            tray.ContextMenuStrip.RightToLeft = t.RightToLeft ? WF.RightToLeft.Yes : WF.RightToLeft.No;

            // The frame is ours, so the height has to be too; scripts differ in line height.
            var root = Find<FrameworkElement>("Root");
            root.Measure(new Size(window.Width, double.PositiveInfinity));
            window.Height = Math.Ceiling(root.DesiredSize.Height);
        }

        void SlidePill(bool animate)
        {
            var pill = Find<Border>("ShapePill");
            double to = settings.Split ? 0 : pill.ActualWidth;
            pill.RenderTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(animate ? 340 : 0)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        }

        // ---------------------------------------------------------------- tray

        static GDI.Icon AppIcon(GDI.Size size)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")) return new GDI.Icon(s, size);
        }

        void BuildTray()
        {
            labelsItem = new WF.ToolStripMenuItem("", null, delegate { ToggleLabels(); });
            glassItem = new WF.ToolStripMenuItem("", null, delegate { ToggleGlass(); });
            var menu = new WF.ContextMenuStrip { Renderer = new BlackMenu(), ForeColor = GDI.Color.White };
            settingsItem = new WF.ToolStripMenuItem("", null, delegate { ShowWindow(); });
            quitItem = new WF.ToolStripMenuItem("", null, delegate { Exit(); });
            menu.Items.AddRange(new WF.ToolStripItem[] { labelsItem, glassItem, new WF.ToolStripSeparator(), settingsItem, quitItem });
            tray = new WF.NotifyIcon { Icon = AppIcon(WF.SystemInformation.SmallIconSize), Text = "Drip Display", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object o, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) ShowWindow(); };
        }

        sealed class BlackMenu : WF.ToolStripProfessionalRenderer
        {
            sealed class Colors : WF.ProfessionalColorTable
            {
                static readonly GDI.Color black = GDI.Color.FromArgb(18, 18, 18), hover = GDI.Color.FromArgb(58, 58, 58);
                public override GDI.Color ToolStripDropDownBackground { get { return black; } }
                public override GDI.Color ImageMarginGradientBegin { get { return black; } }
                public override GDI.Color ImageMarginGradientMiddle { get { return black; } }
                public override GDI.Color ImageMarginGradientEnd { get { return black; } }
                public override GDI.Color MenuBorder { get { return hover; } }
                public override GDI.Color MenuItemBorder { get { return hover; } }
                public override GDI.Color MenuItemSelected { get { return hover; } }
                public override GDI.Color MenuItemSelectedGradientBegin { get { return hover; } }
                public override GDI.Color MenuItemSelectedGradientEnd { get { return hover; } }
                public override GDI.Color SeparatorDark { get { return hover; } }
                public override GDI.Color SeparatorLight { get { return black; } }
            }
            public BlackMenu() : base(new Colors()) { }
            protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                e.Graphics.SmoothingMode = GDI.Drawing2D.SmoothingMode.AntiAlias;
                using (var pen = new GDI.Pen(GDI.Color.White, r.Width / 8f))
                    e.Graphics.DrawLines(pen, new[] { new GDI.PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f), new GDI.PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f), new GDI.PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.3f) });
            }
        }

        // ---------------------------------------------------------------- actions

        void ToggleLabels()
        {
            settings.HideLabels = !settings.HideLabels;
            desktop.Show(settings.HideLabels);
            namesTimer.Stop();
            if (settings.HideLabels) DesktopLabels.Apply(true); else namesTimer.Start();
            settings.Save();
            Refresh();
        }

        void ToggleGlass()
        {
            settings.Glass = !settings.Glass;
            if (settings.Glass) taskbar.Start(); else taskbar.Stop();
            settings.Save();
            Refresh();
        }

        void SetLook()
        {
            if (loading) return;
            bool split = Find<RadioButton>("SplitOn").IsChecked == true, slide = split != settings.Split;
            settings.Split = split;
            settings.Frost = (int)Math.Round(Find<Slider>("Frost").Value);
            settings.Shine = (int)Math.Round(Find<Slider>("Shine").Value);
            settings.Opacity = (int)Math.Round(Find<Slider>("Opacity").Value);
            settings.Stamp++;
            desktop.LookChanged();
            if (slide) SlidePill(true);
            saveTimer.Stop(); saveTimer.Start();
        }

        void Refresh()
        {
            loading = true;
            Find<ToggleButton>("LabelsBtn").IsChecked = settings.HideLabels;
            Find<ToggleButton>("GlassSwitch").IsChecked = settings.Glass;
            Enable(Find<FrameworkElement>("Shape"), settings.Glass);
            Enable(Find<FrameworkElement>("Look"), settings.Glass || settings.HideLabels);
            Find<RadioButton>("SplitOn").IsChecked = settings.Split;
            Find<RadioButton>("SplitOff").IsChecked = !settings.Split;
            Find<Slider>("Frost").Value = settings.Frost;
            Find<Slider>("Shine").Value = settings.Shine;
            Find<Slider>("Opacity").Value = settings.Opacity;
            Find<ToggleButton>("AutoSwitch").IsChecked = Settings.Autostart;
            labelsItem.Checked = settings.HideLabels;
            glassItem.Checked = settings.Glass;
            Translate(Texts.Find(settings.Language));
            loading = false;
        }

        static void Enable(FrameworkElement e, bool on)
        {
            if (e.IsEnabled == on && e.Opacity == (on ? 1 : 0.4)) return;
            e.IsEnabled = on;
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(on ? 1 : 0.4, TimeSpan.FromMilliseconds(220)));
        }

        void Exit()
        {
            exiting = true;
            Cleanup();
            app.Shutdown();
        }

        void Cleanup()
        {
            if (cleaned) return;
            cleaned = true;
            keepTimer.Stop(); namesTimer.Stop(); saveTimer.Stop();
            settings.Save();
            tray.Visible = false;
            tray.Dispose();
            taskbar.Stop();
            desktop.Stop();
            DesktopLabels.Apply(false);
        }
    }
}
