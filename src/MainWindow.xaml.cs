using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace SoundTube
{
    public partial class MainWindow : Window
    {
        readonly string _report;
        readonly Settings _s;
        readonly Meter _meter = new();
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        readonly Dictionary<string, TextBox> _hotkeyBoxes = new();
        Forms.NotifyIcon _tray;
        IntPtr _handle;
        string _page = "home";
        bool _exiting, _fillingSettings;
        double _startupMs;

        public MainWindow(string report)
        {
            _report = report;
            if (report != null)
                Store.Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SoundTubeTest" + Environment.ProcessId);
            _s = Store.Load();
            InitializeComponent();

            Width = _s.Width;
            Height = _s.Height;
            if (_s.Maximized) WindowState = WindowState.Maximized;

            BuildHotkeyFields();
            FillSettings();
            HookSettings();
            ApplyLook();

            SourceInitialized += (a, b) =>
            {
                _handle = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(_handle).AddHook(WndProc);
                ApplyHotkeys();
            };
            ContentRendered += async (a, b) =>
            {
                _startupMs = App.Startup.Elapsed.TotalMilliseconds;
                if (_report != null) { await SelfTest(_report); return; }
                var start = _s.StartPage == "last" ? _s.LastPage : _s.StartPage;
                await Go(start);
            };
            StateChanged += (a, b) => ApplyMemoryLevel();
            _timer.Tick += async (a, b) => await Tick();
            _timer.Start();
        }

        // ---------- navigation ----------

        static bool IsService(string page) => page == "soundcloud" || page == "youtube";

        async System.Threading.Tasks.Task Go(string page, string url = null)
        {
            _page = page;
            _s.LastPage = page;
            Heading.Text = page switch
            {
                "soundcloud" => "SoundCloud",
                "youtube" => "YouTube",
                "library" => "Медиатека",
                "settings" => "Настройки",
                _ => "Главная"
            };
            HomePage.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
            LibraryPage.Visibility = page == "library" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
            ErrorPage.Visibility = Visibility.Collapsed;
            SaveBtn.IsEnabled = BackBtn.IsEnabled = ForwardBtn.IsEnabled = ReloadBtn.IsEnabled = IsService(page);
            foreach (var b in new[] { NavHome, NavSc, NavYt, NavLib, NavSet })
                b.SetResourceReference(ForegroundProperty, (string)b.Tag == page ? "Accent" : "Fg");
            if (page == "library") RefreshBookmarks();

            var shown = page == "home" ? HomePage : page == "library" ? (FrameworkElement)LibraryPage
                      : page == "settings" ? SettingsPage : null;
            if (shown != null && _s.Animations)
                shown.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));

            await ShowView(IsService(page) ? page : null, url);
        }

        async void Nav_Click(object sender, RoutedEventArgs e) => await Go((string)((Button)sender).Tag);

        async void Link_Click(object sender, RoutedEventArgs e) => await Open((string)((Button)sender).Tag);

        System.Threading.Tasks.Task Open(string url) =>
            Go(url.Contains("soundcloud.com") ? "soundcloud" : "youtube", url);

        void Back_Click(object sender, RoutedEventArgs e) { var v = Active; if (v?.CoreWebView2?.CanGoBack == true) v.CoreWebView2.GoBack(); }
        void Forward_Click(object sender, RoutedEventArgs e) { var v = Active; if (v?.CoreWebView2?.CanGoForward == true) v.CoreWebView2.GoForward(); }
        void Reload_Click(object sender, RoutedEventArgs e) => Active?.CoreWebView2?.Reload();

        async void Retry_Click(object sender, RoutedEventArgs e)
        {
            ErrorPage.Visibility = Visibility.Collapsed;
            if (!IsService(_page)) return;
            if (Active?.CoreWebView2 != null) { Active.Visibility = Visibility.Visible; Active.CoreWebView2.Reload(); }
            else await ShowView(_page, null);
        }

        async void Search_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) await Search(); }
        async void Search_Click(object sender, RoutedEventArgs e) => await Search();

        async System.Threading.Tasks.Task Search()
        {
            var text = SearchBox.Text.Trim();
            if (text.Length == 0) return;
            var q = Uri.EscapeDataString(text);
            var service = IsService(_page) ? _page : "youtube";
            await Go(service, service == "soundcloud"
                ? "https://soundcloud.com/search?q=" + q
                : "https://www.youtube.com/results?search_query=" + q);
        }

        // ---------- library ----------

        void Save_Click(object sender, RoutedEventArgs e)
        {
            var core = Active?.CoreWebView2;
            if (core == null || _s.Bookmarks.Any(b => b.Url == core.Source)) return;
            _s.Bookmarks.Add(new Bookmark { Title = core.DocumentTitle, Url = core.Source });
            Store.Save(_s);
        }

        void RefreshBookmarks()
        {
            Bookmarks.ItemsSource = null;
            Bookmarks.ItemsSource = _s.Bookmarks;
        }

        async void Bookmark_Open(object sender, MouseButtonEventArgs e)
        {
            if (Bookmarks.SelectedItem is Bookmark b) await Open(b.Url);
        }

        void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (Bookmarks.SelectedItem is not Bookmark b) return;
            _s.Bookmarks.Remove(b);
            Store.Save(_s);
            RefreshBookmarks();
        }

        // ---------- settings ----------

        void FillSettings()
        {
            _fillingSettings = true;
            AutostartBox.IsChecked = Autostart.Enabled;
            StartBox.SelectedValue = _s.StartPage;
            NotifyBox.IsChecked = _s.Notifications;
            TrayBox.IsChecked = _s.CloseToTray;
            AccentBox.SelectedValue = _s.Accent;
            AnimationBox.IsChecked = _s.Animations;
            CompactBox.IsChecked = _s.CompactSidebar;
            ZoomSlider.Value = _s.Zoom;
            UnloadBox.IsChecked = _s.UnloadInactive;
            LowMemoryBox.IsChecked = _s.LowMemoryMinimized;
            GpuBox.IsChecked = _s.HardwareAcceleration;
            DiagBox.IsChecked = _s.Diagnostics;
            VersionText.Text = "SoundTube " + Updates.Current.ToString(3) + " — неофициальный клиент";
            _fillingSettings = false;
        }

        void HookSettings()
        {
            RoutedEventHandler changed = (a, b) => ReadSettings();
            foreach (var box in new[] { AutostartBox, NotifyBox, TrayBox, AnimationBox, CompactBox, UnloadBox, LowMemoryBox, GpuBox, DiagBox })
            {
                box.Checked += changed;
                box.Unchecked += changed;
            }
            StartBox.SelectionChanged += (a, b) => ReadSettings();
            AccentBox.SelectionChanged += (a, b) => ReadSettings();
            ZoomSlider.ValueChanged += (a, b) => ReadSettings();
        }

        void ReadSettings()
        {
            if (_fillingSettings) return;
            if (AutostartBox.IsChecked != Autostart.Enabled) Autostart.Enabled = AutostartBox.IsChecked == true;
            _s.StartPage = (string)StartBox.SelectedValue ?? "home";
            _s.Notifications = NotifyBox.IsChecked == true;
            _s.CloseToTray = TrayBox.IsChecked == true;
            _s.Accent = (string)AccentBox.SelectedValue ?? "#FF7A1A";
            _s.Animations = AnimationBox.IsChecked == true;
            _s.CompactSidebar = CompactBox.IsChecked == true;
            _s.Zoom = ZoomSlider.Value;
            _s.UnloadInactive = UnloadBox.IsChecked == true;
            _s.LowMemoryMinimized = LowMemoryBox.IsChecked == true;
            _s.HardwareAcceleration = GpuBox.IsChecked == true;
            _s.Diagnostics = DiagBox.IsChecked == true;
            Store.Save(_s);
            ApplyLook();
        }

        void ApplyLook()
        {
            var color = (Color)ColorConverter.ConvertFromString(_s.Accent);
            Application.Current.Resources["Accent"] = new SolidColorBrush(color);

            bool c = _s.CompactSidebar;
            SideColumn.Width = new GridLength(c ? 62 : 200);
            Brand.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
            var items = new[] { (NavHome, "\uE80F", "Главная"), (NavSc, "\uE8D6", "SoundCloud"), (NavYt, "\uE714", "YouTube"),
                                (NavLib, "\uE8F1", "Медиатека"), (NavSet, "\uE713", "Настройки") };
            foreach (var (button, glyph, label) in items)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
                if (!c) row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(12, 0, 0, 0) });
                button.Content = row;
                button.ToolTip = label;
            }
            foreach (var v in _views.Values)
                if (v.CoreWebView2 != null) v.ZoomFactor = _s.Zoom;
            if (!_s.Diagnostics) DiagText.Text = "";
            UpdateTray();
        }

        // ---------- hotkeys ----------

        void BuildHotkeyFields()
        {
            var labels = new[] { "Играть / пауза", "Предыдущий", "Следующий", "Громче", "Тише" };
            for (int i = 0; i < Hotkeys.Names.Length; i++)
            {
                var name = Hotkeys.Names[i];
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                row.Children.Add(new TextBlock { Text = labels[i], Width = 140, VerticalAlignment = VerticalAlignment.Center });
                var box = new TextBox { IsReadOnly = true, Width = 220, HorizontalAlignment = HorizontalAlignment.Left,
                    Text = _s.Hotkeys.GetValueOrDefault(name, "") };
                box.PreviewKeyDown += (a, e) => CaptureHotkey(name, e);
                box.GotKeyboardFocus += (a, e) => Hotkeys.Unregister(_handle);
                box.LostKeyboardFocus += (a, e) => ApplyHotkeys();
                _hotkeyBoxes[name] = box;
                row.Children.Add(box);
                HotkeyPanel.Children.Add(row);
            }
        }

        void CaptureHotkey(string name, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) return;
            e.Handled = true;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            string text = "";
            if (key != Key.Delete)
            {
                var m = Keyboard.Modifiers;
                if ((m & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
                {
                    HotkeyStatus.Text = "Добавьте Ctrl или Alt, чтобы не перехватывать обычный набор текста.";
                    return;
                }
                if (m.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
                if (m.HasFlag(ModifierKeys.Alt)) text += "Alt+";
                if (m.HasFlag(ModifierKeys.Shift)) text += "Shift+";
                text += key.ToString();
            }
            _s.Hotkeys[name] = text;
            _hotkeyBoxes[name].Text = text;
            Store.Save(_s);
            HotkeyStatus.Text = "Сохранено. Действует после выхода из поля.";
        }

        void ApplyHotkeys()
        {
            if (_handle == IntPtr.Zero || _report != null) return;
            var failed = Hotkeys.Register(_handle, _s.Hotkeys);
            HotkeyStatus.Text = failed.Count == 0 ? "" : "Заняты другой программой: " + string.Join(", ", failed);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312)
            {
                int id = wParam.ToInt32() - 1;
                if (id >= 0 && id < 3) Command(Hotkeys.Names[id]);
                else if (id == 3) Volume.Value += 0.1;
                else if (id == 4) Volume.Value -= 0.1;
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ---------- tray and window ----------

        void UpdateTray()
        {
            bool needed = _report == null && (_s.CloseToTray || _s.Notifications);
            if (needed && _tray == null)
            {
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Открыть", null, (a, b) => Restore());
                menu.Items.Add("Играть / пауза", null, (a, b) => Command("toggle"));
                menu.Items.Add("Выход", null, (a, b) => { _exiting = true; Close(); });
                _tray = new Forms.NotifyIcon
                {
                    Icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath),
                    Text = "SoundTube",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _tray.DoubleClick += (a, b) => Restore();
            }
            else if (!needed && _tray != null)
            {
                _tray.Dispose();
                _tray = null;
            }
        }

        public void Restore()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_s.CloseToTray && !_exiting && _report == null)
            {
                e.Cancel = true;
                WindowState = WindowState.Minimized;
                Hide();
                return;
            }
            if (!_full)
            {
                _s.Maximized = WindowState == WindowState.Maximized;
                if (WindowState == WindowState.Normal) { _s.Width = Width; _s.Height = Height; }
            }
            Store.Save(_s);
            _timer.Stop();
            Hotkeys.Unregister(_handle);
            _tray?.Dispose();
            foreach (var key in _views.Keys.ToList()) Unload(key);
            base.OnClosing(e);
        }

        // ---------- other ----------

        async void Update_Click(object sender, RoutedEventArgs e)
        {
            var (message, url) = await Updates.Check();
            if (url == null) MessageBox.Show(message, "SoundTube");
            else if (MessageBox.Show(message + "\nОткрыть страницу загрузки?", "SoundTube", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
