using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace SoundTube
{
    public partial class App : Application
    {
        Mutex _mutex;
        EventWaitHandle _show;
        public static readonly Stopwatch Startup = Stopwatch.StartNew();

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            string report = null;
            int i = Array.IndexOf(e.Args, "--selftest");
            if (i >= 0 && i + 1 < e.Args.Length) report = e.Args[i + 1];

            if (report == null)
            {
                _mutex = new Mutex(true, "SoundTube.Single", out bool first);
                _show = new EventWaitHandle(false, EventResetMode.AutoReset, "SoundTube.Show");
                if (!first) { _show.Set(); Shutdown(); return; }
            }

            DispatcherUnhandledException += (s, a) =>
            {
                Store.Log(a.Exception.ToString());
                if (report == null) MessageBox.Show("Ошибка: " + a.Exception.Message, "SoundTube");
                a.Handled = true;
            };

            var window = new MainWindow(report);
            MainWindow = window;
            if (_show != null)
                ThreadPool.RegisterWaitForSingleObject(_show,
                    (s, t) => Dispatcher.BeginInvoke(new Action(window.Restore)), null, -1, false);

            window.Show();
            if (Array.IndexOf(e.Args, "--minimized") >= 0) window.WindowState = WindowState.Minimized;
        }
    }
}
