using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Win32;

namespace SoundTube
{
    public class Bookmark
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public override string ToString() => Title;
    }

    public class Settings
    {
        public string StartPage { get; set; } = "home";
        public string LastPage { get; set; } = "home";
        public string LastSoundCloud { get; set; } = "https://soundcloud.com/";
        public string LastYouTube { get; set; } = "https://www.youtube.com/";
        public bool Notifications { get; set; }
        public bool CloseToTray { get; set; }
        public bool UnloadInactive { get; set; } = true;
        public bool LowMemoryMinimized { get; set; } = true;
        public bool HardwareAcceleration { get; set; } = true;
        public bool Animations { get; set; } = true;
        public bool CompactSidebar { get; set; }
        public bool Diagnostics { get; set; }
        public string Accent { get; set; } = "#FF7A1A";
        public double Zoom { get; set; } = 1.0;
        public double Width { get; set; } = 1200;
        public double Height { get; set; } = 760;
        public bool Maximized { get; set; }
        public Dictionary<string, string> Hotkeys { get; set; } = new()
        {
            ["toggle"] = "Ctrl+Alt+Space",
            ["prev"] = "Ctrl+Alt+Left",
            ["next"] = "Ctrl+Alt+Right",
            ["volup"] = "Ctrl+Alt+Up",
            ["voldown"] = "Ctrl+Alt+Down"
        };
        public List<Bookmark> Bookmarks { get; set; } = new();
    }

    public static class Store
    {
        public static string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTube");
        static string FilePath => Path.Combine(Root, "settings.json");

        public static Settings Load()
        {
            try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { return new Settings(); }
        }

        public static void Save(Settings s)
        {
            try
            {
                Directory.CreateDirectory(Root);
                File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(s));
                File.Move(FilePath + ".tmp", FilePath, true);
            }
            catch (Exception ex) { Log(ex.Message); }
        }

        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Root);
                var log = Path.Combine(Root, "log.txt");
                if (File.Exists(log) && new FileInfo(log).Length > 500_000) File.Delete(log);
                File.AppendAllText(log, $"{DateTime.Now:s} {text}{Environment.NewLine}");
            }
            catch { }
        }
    }

    public static class Autostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Enabled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("SoundTube") != null; }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                if (value) k.SetValue("SoundTube", $"\"{Environment.ProcessPath}\" --minimized");
                else k.DeleteValue("SoundTube", false);
            }
        }
    }

    public static class Hotkeys
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        public static readonly string[] Names = { "toggle", "prev", "next", "volup", "voldown" };

        /// Returns the combinations Windows refused to register.
        public static List<string> Register(IntPtr window, Dictionary<string, string> map)
        {
            var failed = new List<string>();
            Unregister(window);
            for (int i = 0; i < Names.Length; i++)
            {
                if (!map.TryGetValue(Names[i], out var text) || string.IsNullOrEmpty(text)) continue;
                uint mod = 0x4000; // no auto-repeat
                Key key = Key.None;
                foreach (var part in text.Split('+'))
                {
                    if (part == "Ctrl") mod |= 2;
                    else if (part == "Alt") mod |= 1;
                    else if (part == "Shift") mod |= 4;
                    else Enum.TryParse(part, out key);
                }
                if (key == Key.None || !RegisterHotKey(window, i + 1, mod, (uint)KeyInterop.VirtualKeyFromKey(key)))
                    failed.Add(text);
            }
            return failed;
        }

        public static void Unregister(IntPtr window)
        {
            for (int i = 0; i < Names.Length; i++) UnregisterHotKey(window, i + 1);
        }
    }

    public class Meter
    {
        TimeSpan _cpu;
        DateTime _at = DateTime.MinValue;

        /// Sums the app process and the WebView2 processes belonging to it.
        public (double workingMb, double privateMb, double cpu, int processes) Sample(IEnumerable<int> webViewPids)
        {
            long working = 0, priv = 0;
            var cpu = TimeSpan.Zero;
            int count = 0;
            foreach (var id in webViewPids.Append(Environment.ProcessId).Distinct())
            {
                try
                {
                    using var p = Process.GetProcessById(id);
                    working += p.WorkingSet64;
                    priv += p.PrivateMemorySize64;
                    cpu += p.TotalProcessorTime;
                    count++;
                }
                catch { }
            }
            var now = DateTime.UtcNow;
            double percent = _at == DateTime.MinValue ? 0 :
                Math.Max(0, (cpu - _cpu).TotalMilliseconds / (now - _at).TotalMilliseconds / Environment.ProcessorCount * 100);
            _cpu = cpu;
            _at = now;
            return (working / 1048576.0, priv / 1048576.0, percent, count);
        }
    }

    public static class Updates
    {
        public static Version Current => Assembly.GetExecutingAssembly().GetName().Version;

        public static string Repo => Assembly.GetExecutingAssembly()
            .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "RepoSlug")?.Value;

        public static async Task<(string message, string url)> Check()
        {
            if (string.IsNullOrEmpty(Repo)) return ("Источник обновлений не задан в этой сборке.", null);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SoundTube");
                using var doc = JsonDocument.Parse(
                    await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
                var tag = doc.RootElement.GetProperty("tag_name").GetString();
                var url = doc.RootElement.GetProperty("html_url").GetString();
                var latest = Version.Parse(tag.TrimStart('v'));
                var mine = new Version(Current.Major, Current.Minor, Current.Build);
                return latest > mine ? ($"Доступна версия {tag}.", url) : ("Установлена последняя версия.", null);
            }
            catch (Exception ex)
            {
                return ("Не удалось проверить (нет сети, нет релизов или репозиторий закрыт): " + ex.Message, null);
            }
        }
    }
}
