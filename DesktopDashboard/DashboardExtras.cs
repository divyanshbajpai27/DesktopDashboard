using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopDashboard;

/// <summary>
/// New dashboard features, kept in their own file so the original MainWindow.xaml.cs stays readable:
///  - Overview KPI strip (tasks / mail / projects / cash flow)
///  - Header status chips (CPU, RAM, battery, uptime, weather)
///  - Weather card (Open-Meteo, no API key)
///  - Focus (Pomodoro) timer with sessions-today counter
///  - Autosaving quick notes
///  - Keyboard shortcuts (Ctrl+N, Ctrl+F, F5, Esc)
/// </summary>
public partial class MainWindow
{
    // ------------------------------------------------------------------ settings you may want to change

    // Weather location comes from settings.json (see settings.example.json). Open-Meteo needs no API key.
    private static double WeatherLat => AppSettings.WeatherLatitude;
    private static double WeatherLon => AppSettings.WeatherLongitude;
    private static string WeatherPlace => AppSettings.WeatherPlace;

    // Focus timer lengths in minutes
    private const int FocusMinutes = 25;
    private const int ShortBreakMinutes = 5;
    private const int LongBreakMinutes = 15;

    // ------------------------------------------------------------------ state

    private static readonly HttpClient _http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopDashboard/1.0");
        return client;
    }

    private DispatcherTimer? _overviewTimer;
    private DispatcherTimer? _systemTimer;
    private DispatcherTimer? _weatherTimer;
    private DispatcherTimer? _focusTimer;
    private DispatcherTimer? _notesSaveTimer;
    private bool _notesLoading;
    private int _gmailInitAttempts;

    private int _focusTotalSeconds = FocusMinutes * 60;
    private int _focusRemainingSeconds = FocusMinutes * 60;
    private bool _focusRunning;
    private string _focusMode = "Focus"; // Focus | Short | Long

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpu;

    private static SolidColorBrush Br(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    // ------------------------------------------------------------------ entry point (called from MainWindow_Loaded)

    private void StartDashboardExtras()
    {
        // Notes
        _notesLoading = true;
        NotesBox.Text = _data.Notes ?? "";
        _notesLoading = false;

        // Focus sessions are per day
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (_data.FocusDay != today)
        {
            _data.FocusDay = today;
            _data.FocusSessions = 0;
        }
        SetFocusMode("Focus", FocusMinutes);

        // KPI strip + "next up" refresh every second (cheap in-memory maths)
        RefreshOverview();
        _overviewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _overviewTimer.Tick += (s, e) => RefreshOverview();
        _overviewTimer.Start();

        // System chips
        UpdateSystemStats();
        _systemTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _systemTimer.Tick += (s, e) => UpdateSystemStats();
        _systemTimer.Start();

        // Weather now + every 30 minutes (retry sooner when offline right after boot)
        _ = RefreshWeatherAsync();
        _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _weatherTimer.Tick += async (s, e) => await RefreshWeatherAsync();
        _weatherTimer.Start();

        PreviewKeyDown += OnGlobalShortcut;
    }

    // ------------------------------------------------------------------ keyboard shortcuts / quick add

    private void OnQuickAddClick(object sender, RoutedEventArgs e)
    {
        TodoInput.Focus();
        Keyboard.Focus(TodoInput);
    }

    private async void OnGlobalShortcut(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (ctrl && e.Key == Key.N)
        {
            e.Handled = true;
            OnQuickAddClick(sender, e);
        }
        else if (ctrl && e.Key == Key.F)
        {
            e.Handled = true;
            OnFocusToggleClick(sender, e);
        }
        else if (e.Key == Key.F5)
        {
            e.Handled = true;
            await FetchUnreadMailsAsync();
            await RefreshWeatherAsync();
        }
        else if (e.Key == Key.Escape && FinanceOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            OnCloseFinanceClick(sender, e);
        }
    }

    // ------------------------------------------------------------------ overview KPIs

    private void RefreshOverview()
    {
        // ---- Tasks (today)
        var todayTodos = _data.Todos.Where(t => t.ScheduledDate.Date == DateTime.Today).ToList();
        int total = todayTodos.Count;
        int done = todayTodos.Count(t => t.IsCompleted);
        int open = total - done;
        int urgent = todayTodos.Count(t => !t.IsCompleted && t.Category == "Urgent");
        var next = todayTodos.FirstOrDefault(t => !t.IsCompleted);

        KpiTasksValue.Text = total == 0 ? "0" : $"{done}/{total}";
        KpiTasksBadge.Text = total == 0 ? "Free day" : $"{Math.Round(100.0 * done / total)}%";
        KpiTasksTitle.Text = total == 0 ? "Nothing planned today"
                           : open == 0 ? "All done for today"
                           : $"{open} left today";
        KpiTasksSub.Text = urgent > 0 ? $"{urgent} urgent {(urgent == 1 ? "task" : "tasks")} pending"
                         : next != null ? $"Next: {next.Title}"
                         : total == 0 ? "Press Ctrl+N to plan your day"
                         : "Nice work, everything is checked off";

        ClockNextTaskText.Text = next != null ? $"Next up  ·  {next.Title}"
                               : total == 0 ? "No tasks planned today"
                               : "All of today's tasks are done";

        // task card header: progress for the selected day
        int visDone = _visibleTodos.Count(t => t.IsCompleted);
        TodoProgressText.Text = $"{visDone}/{_visibleTodos.Count} done";

        // ---- Mail
        bool hasMail = _unreadMails.Count > 0;
        KpiMailValue.Text = string.IsNullOrWhiteSpace(UnreadCountText.Text) ? "0" : UnreadCountText.Text;
        KpiMailBadge.Text = "Gmail";
        KpiMailTitle.Text = hasMail ? "Unread in primary inbox"
                          : _gmailService == null ? "Gmail not connected yet"
                          : "Inbox zero";
        KpiMailSub.Text = hasMail ? $"Latest: {_unreadMails[0].Sender}"
                        : _gmailService == null ? MailStatusText.Text
                        : "You're all caught up";

        // ---- Projects
        int projectCount = _projects.Count;
        int projectTasks = _projects.Sum(p => p.Tasks.Count);
        int projectDone = _projects.Sum(p => p.Tasks.Count(t => t.IsDone));
        double avg = projectTasks == 0 ? 0 : 100.0 * projectDone / projectTasks;

        KpiProjValue.Text = projectCount == 0 ? "0" : $"{avg:0}%";
        KpiProjBadge.Text = projectCount == 1 ? "1 project" : $"{projectCount} projects";
        KpiProjTitle.Text = projectCount == 0 ? "No active projects" : $"{projectTasks - projectDone} tasks remaining";
        KpiProjSub.Text = projectCount == 0 ? "Create one in the Projects panel" : $"{projectDone} of {projectTasks} tasks completed";
        ProjectCountText.Text = projectCount.ToString();

        // ---- Cash flow (this month)
        DateTime now = DateTime.Now;
        DateTime prev = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
        double income = _data.Transactions.Where(t => t.IsIncome && t.Date.Year == now.Year && t.Date.Month == now.Month).Sum(t => t.Amount);
        double spent = _data.Transactions.Where(t => !t.IsIncome && t.Date.Year == now.Year && t.Date.Month == now.Month).Sum(t => t.Amount);
        double spentPrev = _data.Transactions.Where(t => !t.IsIncome && t.Date.Year == prev.Year && t.Date.Month == prev.Month).Sum(t => t.Amount);
        double invested = _data.Investments.Sum(i => i.InvestedAmount);
        double net = income - spent;

        KpiCashValue.Text = net < 0 ? $"-₹{Math.Abs(net):N0}" : $"₹{net:N0}";
        if (spentPrev > 0)
        {
            double pct = (spent - spentPrev) / spentPrev * 100.0;
            KpiCashBadge.Text = $"{(pct >= 0 ? "↗ +" : "↘ ")}{pct:0}% spend";
        }
        else
        {
            KpiCashBadge.Text = "This month";
        }
        KpiCashTitle.Text = $"₹{spent:N0} spent this month";
        KpiCashSub.Text = $"₹{income:N0} in  ·  ₹{invested:N0} invested";
    }

    private void RefreshCompactRecent()
    {
        CompactRecentPanel.Children.Clear();

        var recent = _data.Transactions.OrderByDescending(t => t.Date).Take(3).ToList();
        if (recent.Count == 0)
        {
            CompactRecentPanel.Children.Add(new TextBlock
            {
                Text = "No transactions yet. Open the hub to add one.",
                Foreground = Br("#71717A"),
                FontSize = 11.5
            });
            return;
        }

        foreach (var t in recent)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };

            var amount = new TextBlock
            {
                Text = t.AmountLabel,
                Foreground = Br(t.IsIncome ? "#4ADE80" : "#FB7185"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            };
            DockPanel.SetDock(amount, Dock.Right);
            row.Children.Add(amount);

            row.Children.Add(new TextBlock
            {
                Text = t.Title,
                Foreground = Br("#E4E4E7"),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            });

            CompactRecentPanel.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ system chips (CPU / RAM / battery / uptime)

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME idle,
        out System.Runtime.InteropServices.ComTypes.FILETIME kernel,
        out System.Runtime.InteropServices.ComTypes.FILETIME user);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    private static ulong FileTimeToULong(System.Runtime.InteropServices.ComTypes.FILETIME ft)
        => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    private void UpdateSystemStats()
    {
        try
        {
            // CPU %: delta of idle vs. total system time between two samples
            if (GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            {
                ulong idle = FileTimeToULong(idleFt);
                ulong kernel = FileTimeToULong(kernelFt);
                ulong user = FileTimeToULong(userFt);

                if (_hasPrevCpu)
                {
                    ulong idleDelta = idle - _prevIdle;
                    ulong totalDelta = (kernel - _prevKernel) + (user - _prevUser); // kernel time includes idle time
                    if (totalDelta > 0)
                    {
                        double cpu = 100.0 * (1.0 - (double)idleDelta / totalDelta);
                        CpuText.Text = $"{Math.Max(0, Math.Min(100, Math.Round(cpu)))}%";
                    }
                }
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasPrevCpu = true;
            }

            // RAM %
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem))
            {
                RamText.Text = $"{mem.dwMemoryLoad}%";
            }

            // Battery
            if (GetSystemPowerStatus(out var power))
            {
                bool noBattery = (power.BatteryFlag & 128) != 0 || power.BatteryLifePercent == 255;
                if (noBattery)
                {
                    BatteryText.Text = "AC";
                }
                else
                {
                    BatteryText.Text = $"{power.BatteryLifePercent}%{(power.ACLineStatus == 1 ? " ⚡" : "")}";
                }
            }

            // Uptime
            TimeSpan up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            UptimeText.Text = up.TotalHours >= 24
                ? $"{(int)up.TotalDays}d {up.Hours}h"
                : $"{(int)up.TotalHours}h {up.Minutes}m";
        }
        catch
        {
            // system stats are decorative - never let them crash the dashboard
        }
    }

    // ------------------------------------------------------------------ weather (Open-Meteo)

    private static (string icon, string text) DescribeWeather(int code)
    {
        switch (code)
        {
            case 0: return ("☀", "Clear sky");
            case 1: return ("☀", "Mainly clear");
            case 2: return ("⛅", "Partly cloudy");
            case 3: return ("☁", "Overcast");
            case 45:
            case 48: return ("≋", "Fog");
            case 51:
            case 53:
            case 55:
            case 56:
            case 57: return ("☂", "Drizzle");
            case 61:
            case 63:
            case 65:
            case 66:
            case 67: return ("☔", "Rain");
            case 71:
            case 73:
            case 75:
            case 77: return ("❄", "Snow");
            case 80:
            case 81:
            case 82: return ("☂", "Rain showers");
            case 85:
            case 86: return ("❄", "Snow showers");
            case 95:
            case 96:
            case 99: return ("⚡", "Thunderstorm");
            default: return ("☁", "Cloudy");
        }
    }

    private async System.Threading.Tasks.Task RefreshWeatherAsync()
    {
        if (!AppSettings.HasWeatherLocation)
        {
            WeatherPlaceText.Text = "";
            WeatherCondText.Text = "Weather not set up";
            WeatherDetailText.Text = "Add your latitude and longitude in settings.json";
            return;
        }

        try
        {
            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}" +
                "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=4",
                WeatherLat, WeatherLon);

            string json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            JsonElement cur = root.GetProperty("current");

            double temp = cur.GetProperty("temperature_2m").GetDouble();
            double feels = cur.GetProperty("apparent_temperature").GetDouble();
            double humidity = cur.GetProperty("relative_humidity_2m").GetDouble();
            double wind = cur.GetProperty("wind_speed_10m").GetDouble();
            int code = cur.GetProperty("weather_code").GetInt32();
            var (icon, text) = DescribeWeather(code);

            WeatherPlaceText.Text = WeatherPlace;
            WeatherIconText.Text = icon;
            WeatherTempText.Text = $"{Math.Round(temp)}°";
            WeatherCondText.Text = text;
            WeatherDetailText.Text = $"Feels {Math.Round(feels)}°  ·  Humidity {Math.Round(humidity)}%  ·  Wind {Math.Round(wind)} km/h";
            WeatherChipText.Text = $"{icon} {Math.Round(temp)}°C  {text}";

            // Next three days
            JsonElement daily = root.GetProperty("daily");
            JsonElement days = daily.GetProperty("time");
            JsonElement codes = daily.GetProperty("weather_code");
            JsonElement maxes = daily.GetProperty("temperature_2m_max");
            JsonElement mins = daily.GetProperty("temperature_2m_min");

            WeatherForecastGrid.Children.Clear();
            for (int i = 1; i < days.GetArrayLength() && i <= 3; i++)
            {
                string dayName = DateTime.TryParse(days[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d.ToString("ddd", CultureInfo.CurrentCulture)
                    : "—";
                var (dayIcon, _) = DescribeWeather(codes[i].GetInt32());

                var cell = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                cell.Children.Add(new TextBlock { Text = dayName, FontSize = 11, Foreground = Br("#71717A"), HorizontalAlignment = HorizontalAlignment.Center });
                cell.Children.Add(new TextBlock { Text = dayIcon, FontSize = 20, Foreground = Br("#E4E4E7"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) });
                cell.Children.Add(new TextBlock
                {
                    Text = $"{Math.Round(maxes[i].GetDouble())}° / {Math.Round(mins[i].GetDouble())}°",
                    FontSize = 11.5,
                    Foreground = Br("#A1A1AA"),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                WeatherForecastGrid.Children.Add(cell);
            }
        }
        catch
        {
            // Offline (e.g. right after boot) - keep the last values and try again in a minute
            if (WeatherTempText.Text == "--°")
            {
                WeatherCondText.Text = "Weather unavailable";
                WeatherDetailText.Text = "Press F5 to retry when you're online";
            }
            var retry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            retry.Tick += async (s, e) =>
            {
                retry.Stop();
                await RefreshWeatherAsync();
            };
            retry.Start();
        }
    }

    // ------------------------------------------------------------------ focus (pomodoro) timer

    private void OnFocusToggleClick(object sender, RoutedEventArgs e)
    {
        if (_focusRunning)
        {
            PauseFocus();
            return;
        }

        if (_focusRemainingSeconds <= 0)
            _focusRemainingSeconds = _focusTotalSeconds;

        _focusRunning = true;
        FocusStartBtn.Content = "Pause";

        if (_focusTimer == null)
        {
            _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _focusTimer.Tick += OnFocusTick;
        }
        _focusTimer.Start();
    }

    private void PauseFocus()
    {
        _focusRunning = false;
        _focusTimer?.Stop();
        FocusStartBtn.Content = _focusRemainingSeconds < _focusTotalSeconds ? "Resume" : "Start";
    }

    private void OnFocusResetClick(object sender, RoutedEventArgs e)
    {
        PauseFocus();
        _focusRemainingSeconds = _focusTotalSeconds;
        FocusStartBtn.Content = "Start";
        UpdateFocusDisplay();
    }

    private void OnFocusModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            switch (tag)
            {
                case "Short": SetFocusMode("Short", ShortBreakMinutes); break;
                case "Long": SetFocusMode("Long", LongBreakMinutes); break;
                default: SetFocusMode("Focus", FocusMinutes); break;
            }
        }
    }

    private void SetFocusMode(string mode, int minutes)
    {
        PauseFocus();
        _focusMode = mode;
        _focusTotalSeconds = minutes * 60;
        _focusRemainingSeconds = _focusTotalSeconds;
        FocusStartBtn.Content = "Start";

        FocusModeText.Text = mode == "Focus" ? "Focus session" : mode == "Short" ? "Short break" : "Long break";

        StyleFocusModeButton(FocusModeBtnFocus, mode == "Focus");
        StyleFocusModeButton(FocusModeBtnShort, mode == "Short");
        StyleFocusModeButton(FocusModeBtnLong, mode == "Long");

        UpdateFocusDisplay();
    }

    private static void StyleFocusModeButton(Button btn, bool active)
    {
        btn.Background = Br(active ? "#FAFAFA" : "#111113");
        btn.Foreground = Br(active ? "#09090B" : "#A1A1AA");
    }

    private void OnFocusTick(object? sender, EventArgs e)
    {
        _focusRemainingSeconds--;
        if (_focusRemainingSeconds <= 0)
        {
            _focusRemainingSeconds = 0;
            UpdateFocusDisplay();
            CompleteFocusSession();
            return;
        }
        UpdateFocusDisplay();
    }

    private void CompleteFocusSession()
    {
        PauseFocus();
        try { System.Media.SystemSounds.Asterisk.Play(); } catch { /* no sound device */ }

        if (_focusMode == "Focus")
        {
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (_data.FocusDay != today)
            {
                _data.FocusDay = today;
                _data.FocusSessions = 0;
            }
            _data.FocusSessions++;
            _data.Save();

            // every 4th session earns a long break
            if (_data.FocusSessions % 4 == 0) SetFocusMode("Long", LongBreakMinutes);
            else SetFocusMode("Short", ShortBreakMinutes);
        }
        else
        {
            SetFocusMode("Focus", FocusMinutes);
        }
    }

    private void UpdateFocusDisplay()
    {
        int m = _focusRemainingSeconds / 60;
        int s = _focusRemainingSeconds % 60;
        FocusTimeText.Text = $"{m:00}:{s:00}";

        double elapsed = _focusTotalSeconds == 0 ? 0 : 100.0 * (_focusTotalSeconds - _focusRemainingSeconds) / _focusTotalSeconds;
        FocusProgressBar.Value = elapsed;

        int sessions = _data.FocusDay == DateTime.Today.ToString("yyyy-MM-dd") ? _data.FocusSessions : 0;
        int dots = Math.Max(4, ((sessions / 4) + 1) * 4);
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i <= dots && i <= 8; i++)
        {
            sb.Append(i <= sessions ? "●" : "○");
            sb.Append(' ');
        }
        FocusSessionsText.Text = $"{sb.ToString().TrimEnd()}   {sessions} today";
    }

    // ------------------------------------------------------------------ notes (autosave)

    private void OnNotesChanged(object sender, TextChangedEventArgs e)
    {
        if (_notesLoading) return;

        NotesStatusText.Text = "Saving…";
        if (_notesSaveTimer == null)
        {
            _notesSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _notesSaveTimer.Tick += OnNotesSaveTick;
        }
        _notesSaveTimer.Stop();
        _notesSaveTimer.Start();
    }

    private void OnNotesSaveTick(object? sender, EventArgs e)
    {
        _notesSaveTimer?.Stop();
        _data.Notes = NotesBox.Text;
        _data.Save();
        NotesStatusText.Text = "Saved";
    }

    // ------------------------------------------------------------------ Gmail: retry sign-in after a failed start (e.g. offline at boot)

    private void ScheduleGmailRetry()
    {
        if (_gmailService != null || _gmailInitAttempts >= 6) return;

        // Only retry silently: if there is no saved token yet, a retry would pop open the browser sign-in again.
        string tokenPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GmailToken");
        if (!Directory.Exists(tokenPath) || !Directory.EnumerateFileSystemEntries(tokenPath).Any()) return;

        _gmailInitAttempts++;
        var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        retry.Tick += async (s, e) =>
        {
            retry.Stop();
            await InitializeGmailAsync();
        };
        retry.Start();
    }
}
