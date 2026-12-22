using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SoundTube
{
    public partial class MainWindow
    {
        readonly Dictionary<string, WebView2> _views = new();
        Task<CoreWebView2Environment> _environment;
        string _playerKey, _lastTrack;
        bool _full, _fillingVolume, _ticking;
        WindowState _stateBeforeFull;

        WebView2 Active => IsService(_page) && _views.TryGetValue(_page, out var v) ? v : null;

        // One environment = one browser engine and one profile. Cookies stay separated by domain.
        Task<CoreWebView2Environment> Engine()
        {
            if (_environment == null || _environment.IsFaulted)
                _environment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Root, "WebView2"),
                    new CoreWebView2EnvironmentOptions(_s.HardwareAcceleration ? null : "--disable-gpu"));
            return _environment;
        }

        async Task ShowView(string key, string url)
        {
            foreach (var other in _views.Keys.Where(k => k != key).ToList())
            {
                var view = _views[other];
                view.Visibility = Visibility.Collapsed;
                if (view.CoreWebView2 == null || view.CoreWebView2.IsDocumentPlayingAudio) continue;
                if (_s.UnloadInactive) Unload(other);
                else await view.CoreWebView2.TrySuspendAsync();
            }
            // The user may have switched again while we were waiting.
            if (key == null || key != _page) return;

            if (_views.TryGetValue(key, out var existing))
            {
                existing.Visibility = Visibility.Visible;
                if (url != null) existing.CoreWebView2?.Navigate(url);
                return;
            }
            await Create(key, url ?? (key == "soundcloud" ? _s.LastSoundCloud : _s.LastYouTube));
        }

        async Task Create(string key, string url)
        {
            var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(18, 18, 20) };
            _views[key] = view;
            Web.Children.Add(view);
            Loading.Visibility = Visibility.Visible;
            try
            {
                await view.EnsureCoreWebView2Async(await Engine());
                var core = view.CoreWebView2;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                view.ZoomFactor = _s.Zoom;
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("player.js"))
                using (var reader = new StreamReader(stream))
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(reader.ReadToEnd());

                core.NavigationStarting += (a, e) => { if (view.Visibility == Visibility.Visible) Loading.Visibility = Visibility.Visible; };
                core.NavigationCompleted += (a, e) =>
                {
                    Loading.Visibility = Visibility.Hidden;
                    if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled && _page == key)
                        Fail(view, "Не удалось загрузить страницу. Проверьте подключение к интернету.\n" + e.WebErrorStatus);
                };
                core.SourceChanged += (a, e) =>
                {
                    if (key == "soundcloud" && core.Source.StartsWith("https://soundcloud.com/")) _s.LastSoundCloud = core.Source;
                    if (key == "youtube" && core.Source.StartsWith("https://www.youtube.com/")) _s.LastYouTube = core.Source;
                };
                core.IsDocumentPlayingAudioChanged += (a, e) =>
                {
                    if (!core.IsDocumentPlayingAudio) return;
                    _playerKey = key;
                    foreach (var pair in _views.Where(p => p.Key != key))
                        pair.Value.CoreWebView2?.ExecuteScriptAsync("window.__st && __st.pause()");
                };
                core.NewWindowRequested += NewWindow;
                core.PermissionRequested += (a, e) =>
                {
                    if (e.PermissionKind == CoreWebView2PermissionKind.Notifications && !_s.Notifications)
                        e.State = CoreWebView2PermissionState.Deny;
                };
                core.ContainsFullScreenElementChanged += (a, e) => FullScreen(core.ContainsFullScreenElement);
                core.ProcessFailed += (a, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Store.Log("WebView2 process failed: " + e.ProcessFailedKind);
                    if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                        or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        Unload(key);
                        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) _environment = null;
                        if (_page == key) Fail(null, "Страница аварийно завершилась.");
                    }
                }));
                core.Navigate(url);
                if (_page != key) view.Visibility = Visibility.Collapsed;
                ApplyMemoryLevel();
            }
            catch (Exception ex)
            {
                if (!_views.ContainsKey(key)) return; // unloaded while starting
                Store.Log(ex.ToString());
                Unload(key);
                Loading.Visibility = Visibility.Hidden;
                Fail(null, "Не удалось запустить Microsoft WebView2. Переустановите SoundTube или WebView2 Runtime.\n" + ex.Message);
            }
        }

        void Fail(WebView2 view, string text)
        {
            // WebView2 draws above WPF content, so it has to be hidden first.
            if (view != null) view.Visibility = Visibility.Collapsed;
            ErrorText.Text = text;
            ErrorPage.Visibility = Visibility.Visible;
        }

        void Unload(string key)
        {
            if (!_views.Remove(key, out var view)) return;
            Web.Children.Remove(view);
            view.Dispose();
            if (_playerKey == key) _playerKey = null;
        }

        void NewWindow(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
            // Sign-in pop-ups must stay real pop-ups, otherwise official authorisation breaks.
            string[] auth = { "accounts.google.com", "appleid.apple.com", "www.facebook.com", "secure.soundcloud.com" };
            if (e.WindowFeatures.HasSize || auth.Contains(uri.Host)) return;
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) { e.Handled = true; return; }
            e.Handled = true;
            if (uri.Host.EndsWith("youtube.com") || uri.Host.EndsWith("soundcloud.com"))
                ((CoreWebView2)sender).Navigate(e.Uri);
            else
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
        }

        void FullScreen(bool on)
        {
            if (on == _full) return;
            _full = on;
            var v = on ? Visibility.Collapsed : Visibility.Visible;
            Side.Visibility = TopBar.Visibility = Player.Visibility = Loading.Visibility = v;
            SideColumn.Width = new GridLength(on ? 0 : _s.CompactSidebar ? 62 : 200);
            if (on)
            {
                _stateBeforeFull = WindowState;
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                Loading.Visibility = Visibility.Hidden;
                WindowStyle = WindowStyle.SingleBorderWindow;
                WindowState = _stateBeforeFull;
            }
        }

        void ApplyMemoryLevel()
        {
            var level = WindowState == WindowState.Minimized && _s.LowMemoryMinimized
                ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            foreach (var view in _views.Values)
                if (view.CoreWebView2 != null) view.CoreWebView2.MemoryUsageTargetLevel = level;
        }

        // ---------- player ----------

        WebView2 PlayerView =>
            _playerKey != null && _views.TryGetValue(_playerKey, out var p) ? p
            : Active ?? _views.Values.FirstOrDefault();

        void Command(string name) => PlayerView?.CoreWebView2?.ExecuteScriptAsync($"window.__st && __st.{name}()");

        void Player_Click(object sender, RoutedEventArgs e) => Command((string)((Button)sender).Tag);

        void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_fillingVolume || Volume == null) return;
            var value = Volume.Value.ToString("0.00", CultureInfo.InvariantCulture);
            PlayerView?.CoreWebView2?.ExecuteScriptAsync($"window.__st && __st.setVolume({value})");
        }

        record PlayerState(string title, bool playing, double volume);

        async Task Tick()
        {
            if (_ticking) return;
            _ticking = true;
            try
            {
                PlayerState state = null;
                var core = PlayerView?.CoreWebView2;
                if (core != null && !core.IsSuspended)
                {
                    var json = await core.ExecuteScriptAsync("window.__st ? __st.state() : null");
                    state = JsonSerializer.Deserialize<PlayerState>(json);
                }
                var title = state?.title ?? "";
                Track.Text = title.Length > 0 ? title : "Ничего не играет";
                PlayBtn.Content = state?.playing == true ? "\uE769" : "\uE768";
                PrevBtn.IsEnabled = PlayBtn.IsEnabled = NextBtn.IsEnabled = Volume.IsEnabled = core != null;
                if (state != null && state.volume >= 0 && !Volume.IsMouseCaptureWithin)
                {
                    _fillingVolume = true;
                    Volume.Value = state.volume;
                    _fillingVolume = false;
                }
                if (_s.Notifications && _tray != null && state?.playing == true && title.Length > 0 && title != _lastTrack && !IsActive)
                    _tray.ShowBalloonTip(3000, "Сейчас играет", title, System.Windows.Forms.ToolTipIcon.None);
                if (title.Length > 0) _lastTrack = title;

                if (_s.Diagnostics && _page == "settings") await ShowDiagnostics();
            }
            catch (Exception ex) { Store.Log(ex.Message); }
            finally { _ticking = false; }
        }

        async Task<IEnumerable<int>> BrowserProcesses()
        {
            if (_environment == null) return Enumerable.Empty<int>();
            return (await _environment).GetProcessInfos().Select(p => p.ProcessId);
        }

        async Task ShowDiagnostics()
        {
            var m = _meter.Sample(await BrowserProcesses());
            DiagText.Text =
                $"Память (рабочий набор): {m.workingMb:0} МБ (общие страницы считаются повторно)\n" +
                $"Память (частная):       {m.privateMb:0} МБ\n" +
                $"CPU:                    {m.cpu:0.0} %\n" +
                $"Процессов:              {m.processes}\n" +
                $"Активных WebView:       {_views.Count}\n" +
                $"Запуск до окна:         {_startupMs:0} мс";
        }

        // ---------- data ----------

        async Task Clear(CoreWebView2BrowsingDataKinds kinds, string done)
        {
            // A profile is only reachable through a WebView, so make a temporary one if none is loaded.
            if (!_views.Values.Any(v => v.CoreWebView2 != null)) await Create("youtube", "about:blank");
            var core = _views.Values.FirstOrDefault(v => v.CoreWebView2 != null)?.CoreWebView2;
            if (core == null) return;
            await core.Profile.ClearBrowsingDataAsync(kinds);
            foreach (var key in _views.Keys.ToList()) Unload(key);
            MessageBox.Show(done, "SoundTube");
        }

        async void ClearCache_Click(object sender, RoutedEventArgs e) =>
            await Clear(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage, "Кэш очищен.");

        async void SignOut_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Удалить куки и данные сайтов? Придётся войти заново.", "SoundTube",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await Clear(CoreWebView2BrowsingDataKinds.AllProfile, "Вы вышли из аккаунтов.");
        }

        // ---------- automated check used by the build ----------

        async Task SelfTest(string path)
        {
            var lines = new List<string> { "# Отчёт автоматической проверки", "", $"Версия {Updates.Current}, {Environment.OSVersion}", "" };
            bool ok = true;
            void Result(string name, bool passed, string note = "") =>
                lines.Add($"- {(passed ? "OK" : "НЕ ПРОШЛО")}: {name} {note}");

            var work = Task.Run(async () => { await Task.Delay(120_000); Environment.Exit(2); });
            try
            {
                Result("запуск окна", true, $"({_startupMs:0} мс)");
                foreach (var page in new[] { "youtube", "soundcloud" })
                {
                    await Go(page);
                    await Task.Delay(10_000);
                    var core = Active?.CoreWebView2;
                    bool started = core != null;
                    ok &= started;
                    Result($"WebView2 для {page}", started);
                    if (!started) continue;
                    var bridge = await core.ExecuteScriptAsync("typeof window.__st");
                    Result($"открытие {page} и скрипт плеера (зависит от сети сервера)", bridge == "\"object\"", core.Source);
                    var m = _meter.Sample(await BrowserProcesses());
                    lines.Add($"  - измерено: частная память {m.privateMb:0} МБ, рабочий набор {m.workingMb:0} МБ, процессов {m.processes}, WebView {_views.Count}");
                }
                await Go("settings");
                _s.Zoom = 1.2;
                Store.Save(_s);
                bool saved = Math.Abs(Store.Load().Zoom - 1.2) < 0.001;
                ok &= saved;
                Result("сохранение настроек", saved);
            }
            catch (Exception ex)
            {
                ok = false;
                Result("непредвиденная ошибка", false, ex.Message);
            }
            lines.AddRange(new[] { "", "Вручную не проверялись: вход в аккаунты, звук, полный экран, горячие клавиши, трей, уведомления." });
            File.WriteAllLines(path, lines);
            _exiting = true;
            Application.Current.Shutdown(ok ? 0 : 1);
        }
    }
}
