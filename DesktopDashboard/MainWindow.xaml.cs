using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Windows.Media.Animation;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Threading;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace DesktopDashboard;

public partial class MainWindow : Window
{
    // Slot 10: Unread Gmail State
    private GmailService? _gmailService;
    private ObservableCollection<UnreadMailItem> _unreadMails = new();
    private DispatcherTimer? _mailTimer;
    private bool _isFetchingMail = false;
    private readonly Dictionary<string, UnreadMailItem> _mailCache = new();
    private DashboardData _data = new();
    private ObservableCollection<TodoItem> _visibleTodos = new();
    private ObservableCollection<ProjectItem> _projects = new();

    private readonly string[] _filterCategories = { "All", "Work", "Personal", "Study", "Urgent" };
    private int _currentFilterIndex = 0;

    private DateTime _selectedDate = DateTime.Today;
    private DateTime _displayedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

    // Slot 5: Greeting & Quotes State
    private int _greetingStage = 0;
    private readonly Random _rng = new();
    // Slot 4: Finance & Investment Hub State
    private ObservableCollection<FinanceTransaction> _transactions = new();
    private ObservableCollection<InvestmentItem> _investments = new();
    private FinanceTransaction? _editingTxn = null;
    private bool _chartMonthlyMode = false;
    private ObservableCollection<string> _expenseCategories = new();
    private int _txnSortMode = 0; // 0: Newest, 1: Oldest, 2: Amount High-Low, 3: Amount Low-High
    private readonly string[] _multilingualHellos =
    {
        $"Hi {AppSettings.UserName}!",
        $"Hola, {AppSettings.UserName}!",
        $"Namaste {AppSettings.UserName}!",
        $"Bonjour, {AppSettings.UserName}!",
        $"Konnichiwa, {AppSettings.UserName}!",
        $"Ciao, {AppSettings.UserName}!"
    };
    private readonly string[] _motivationalQuotes =
    {
        "Small daily progress compounds into massive results.",
        "Build things that make your future self proud.",
        "Focus on shipping—perfection comes in iteration.",
        "Discipline beats motivation when the alarm goes off.",
        "Turn complex problems into clean, simple systems.",
        "Consistency is the real superpower."
    };

    // Slot 6: Slideshow State
    private readonly string _slideshowFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Slideshow");
    private List<string> _slideshowFiles = new();
    private int _currentSlideIndex = 0;
        // Slot 11: YouTube Music Player State
    private int _currentTrackIndex = 0;
    private bool _isPlaying = false;
    private bool _isShuffle = false;
    private bool _isRepeat = false;
    private bool _isDraggingSlider = false;
    private bool _isPlayerReady = false;
    // Slot 7: Web Shortcuts State
    private ObservableCollection<WebShortcutItem> _webShortcuts = new();
    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;

        StateChanged += (s, e) =>
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
        };

        PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.System && e.SystemKey == Key.F4)
                e.Handled = true;
        };

        StartClock();
        StartGreetingCycle();
        StartSlideshow();
        InitializeDashboardData();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        DesktopPinner.PinToDesktop(this);
        DatePopupToggle.ApplyTemplate();
        SetSelectedDate(DateTime.Today);
        StartDashboardExtras();
        await InitializeMusicPlayerAsync();
        UnreadMailListControl.ItemsSource = _unreadMails;
        await InitializeGmailAsync();
    }

    private void InitializeDashboardData()
    {
        _data = DashboardData.Load();
        TodoListControl.ItemsSource = _visibleTodos;
        _projects = new ObservableCollection<ProjectItem>(_data.Projects);
        ProjectListControl.ItemsSource = _projects;
        _webShortcuts = new ObservableCollection<WebShortcutItem>(_data.WebShortcuts);
        ShortcutListControl.ItemsSource = _webShortcuts;
        UpdateShortcutEmptyState();
        _transactions = new ObservableCollection<FinanceTransaction>(_data.Transactions.OrderByDescending(t => t.Date));
        TxnListControl.ItemsSource = _transactions;

        _investments = new ObservableCollection<InvestmentItem>(_data.Investments);
        InvestmentListControl.ItemsSource = _investments;
        if (_data.ExpenseCategories == null || _data.ExpenseCategories.Count == 0)
            _data.ExpenseCategories = new List<string> { "Food", "PG / Rent", "Travel", "Shopping", "Bills", "Salary", "Other" };

        _expenseCategories = new ObservableCollection<string>(_data.ExpenseCategories);
        TxnCategoryBox.ItemsSource = _expenseCategories;
        TxnCategoryBox.SelectedIndex = 0;
        RefreshFinanceVisuals();
    }

    // ================= COLUMN 1: TODO & CUSTOM DATE PICKER =================

    private void SetSelectedDate(DateTime date)
    {
        _selectedDate = date.Date;
        _displayedMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);

        if (DatePopupToggle.Template?.FindName("SelectedDateLabel", DatePopupToggle) is TextBlock lbl)
        {
            lbl.Text = _selectedDate == DateTime.Today
                ? $"Today, {_selectedDate:dd MMM}"
                : _selectedDate.ToString("dd MMM yyyy");
        }

        BuildCalendarGrid();
        RefreshVisibleTodos();
    }

    private void BuildCalendarGrid()
    {
        CalendarMonthLabel.Text = _displayedMonth.ToString("MMMM yyyy");
        CalendarDaysGrid.Children.Clear();

        int offset = (int)_displayedMonth.DayOfWeek;
        int daysInMonth = DateTime.DaysInMonth(_displayedMonth.Year, _displayedMonth.Month);

        for (int i = 0; i < offset; i++)
            CalendarDaysGrid.Children.Add(new Border());

        for (int day = 1; day <= daysInMonth; day++)
        {
            DateTime cellDate = new DateTime(_displayedMonth.Year, _displayedMonth.Month, day);
            bool isSelected = cellDate == _selectedDate;
            bool isToday = cellDate == DateTime.Today;

            var btn = new Button
            {
                Content = day.ToString(),
                Foreground = isSelected
                    ? (SolidColorBrush)new BrushConverter().ConvertFromString("#09090B")!
                    : Brushes.White,
                Background = isSelected
                    ? (SolidColorBrush)new BrushConverter().ConvertFromString("#FAFAFA")!
                    : Brushes.Transparent,
                BorderBrush = isToday && !isSelected
                    ? (SolidColorBrush)new BrushConverter().ConvertFromString("#71717A")!
                    : Brushes.Transparent,
                BorderThickness = new Thickness(isToday && !isSelected ? 1 : 0),
                Margin = new Thickness(2),
                Padding = new Thickness(0, 6, 0, 6),
                Cursor = Cursors.Hand,
                FontSize = 12,
                FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal
            };

            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentFactory);

            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
            btn.Click += (s, e) =>
            {
                SetSelectedDate(cellDate);
                DatePopupToggle.IsChecked = false;
            };

            CalendarDaysGrid.Children.Add(btn);
        }
    }

    private void OnPrevDayClick(object sender, RoutedEventArgs e) => SetSelectedDate(_selectedDate.AddDays(-1));
    private void OnNextDayClick(object sender, RoutedEventArgs e) => SetSelectedDate(_selectedDate.AddDays(1));
    private void OnPrevMonthClick(object sender, RoutedEventArgs e) { _displayedMonth = _displayedMonth.AddMonths(-1); BuildCalendarGrid(); }
    private void OnNextMonthClick(object sender, RoutedEventArgs e) { _displayedMonth = _displayedMonth.AddMonths(1); BuildCalendarGrid(); }

    private void RefreshVisibleTodos()
    {
        string activeCategory = _filterCategories[_currentFilterIndex];

        _visibleTodos.Clear();
        var filtered = _data.Todos.Where(t =>
            t.ScheduledDate.Date == _selectedDate.Date &&
            (activeCategory == "All" || t.Category == activeCategory));

        foreach (var item in filtered)
        {
            _visibleTodos.Add(item);
        }
    }

    private void OnCategoryFilterClick(object sender, RoutedEventArgs e)
    {
        _currentFilterIndex = (_currentFilterIndex + 1) % _filterCategories.Length;
        string selected = _filterCategories[_currentFilterIndex];
        CategoryFilterBtn.Content = $"Filter: {selected}";

        string hex = selected switch
        {
            "Work" => "#1E3A8A",
            "Personal" => "#065F46",
            "Study" => "#5B21B6",
            "Urgent" => "#9F1239",
            _ => "#111113"
        };
        CategoryFilterBtn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

        RefreshVisibleTodos();
    }

    private void OnTodoInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnAddTodoClick(sender, e);
        }
    }

    private void OnAddTodoClick(object sender, RoutedEventArgs e)
    {
        string title = TodoInput.Text.Trim();
        if (string.IsNullOrEmpty(title)) return;

        string category = (TodoCategoryBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "General";

        var newTodo = new TodoItem
        {
            Title = title,
            Category = category,
            ScheduledDate = _selectedDate.Date
        };

        _data.Todos.Add(newTodo);
        _data.Save();

        TodoInput.Clear();
        RefreshVisibleTodos();
    }

    private void OnTodoCheckChanged(object sender, RoutedEventArgs e) { _data.Save(); RefreshOverview(); }

    private void OnDeleteTodoClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is TodoItem item)
        {
            _data.Todos.Remove(item);
            _data.Save();
            RefreshVisibleTodos();
        }
    }

    // ================= COLUMN 2: PROJECT TRACKER =================

    private void OnAddProjectClick(object sender, RoutedEventArgs e)
    {
        string name = ProjectNameInput.Text.Trim();
        if (string.IsNullOrEmpty(name)) return;

        var project = new ProjectItem { Name = name };
        _data.Projects.Add(project);
        _projects.Add(project);
        _data.Save();

        ProjectNameInput.Clear();
    }

    private void OnDeleteProjectClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ProjectItem project)
        {
            _data.Projects.Remove(project);
            _projects.Remove(project);
            _data.Save();
        }
    }

    private void OnAddProjectTaskClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ProjectItem project)
        {
            if (VisualTreeHelper.GetParent(btn) is Grid parentGrid)
            {
                var textBox = parentGrid.Children.OfType<TextBox>().FirstOrDefault();
                if (textBox != null && !string.IsNullOrWhiteSpace(textBox.Text))
                {
                    project.Tasks.Add(new ProjectTask { Title = textBox.Text.Trim() });
                    project.RefreshProgress();
                    _data.Save();
                    textBox.Clear();
                }
            }
        }
    }

    private void OnProjectTaskCheckChanged(object sender, RoutedEventArgs e)
    {
        foreach (var project in _projects)
            project.RefreshProgress();

        _data.Save();
    }

    // ================= SLOT 5: GREETING & QUOTES (WITH FADE) =================

    private void StartGreetingCycle()
    {
        GreetingTagText.Text = "WELCOME";
        GreetingMainText.FontSize = 20;
        GreetingMainText.Text = _multilingualHellos[_rng.Next(_multilingualHellos.Length)];

        DispatcherTimer greetingTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };

        greetingTimer.Tick += (s, e) =>
        {
            _greetingStage++;

            FadeSwapGreeting(() =>
            {
                if (_greetingStage == 1)
                {
                    int hour = DateTime.Now.Hour;
                    string timeGreeting = hour < 12 ? "Good Morning"
                                        : hour < 17 ? "Good Afternoon"
                                        : "Good Evening";

                    GreetingTagText.Text = DateTime.Now.ToString("dddd").ToUpper();
                    GreetingMainText.FontSize = 20;
                    GreetingMainText.Text = timeGreeting;
                }
                else
                {
                    GreetingTagText.Text = "DAILY SPARK";
                    GreetingMainText.FontSize = 15;
                    GreetingMainText.Text = _motivationalQuotes[(_greetingStage - 2) % _motivationalQuotes.Length];
                }
            });
        };

        greetingTimer.Start();
    }

    private void FadeSwapGreeting(Action updateText)
    {
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350));

        fadeOut.Completed += (s, e) =>
        {
            updateText();
            GreetingMainText.BeginAnimation(OpacityProperty, fadeIn);
            GreetingTagText.BeginAnimation(OpacityProperty, fadeIn);
        };

        GreetingMainText.BeginAnimation(OpacityProperty, fadeOut);
        GreetingTagText.BeginAnimation(OpacityProperty, fadeOut);
    }

    // ================= SLOT 6: FOLDER IMAGE SLIDESHOW (WITH FADE) =================

    private void StartSlideshow()
    {
        Directory.CreateDirectory(_slideshowFolder);
        RefreshSlideshowFiles();

        DispatcherTimer slideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };

        slideTimer.Tick += (s, e) =>
        {
            if (_slideshowFiles.Count > 1)
            {
                _currentSlideIndex = (_currentSlideIndex + 1) % _slideshowFiles.Count;
                ShowCurrentSlide(animate: true);
            }
        };

        slideTimer.Start();
    }

    private void RefreshSlideshowFiles()
    {
        string[] extensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
        _slideshowFiles = Directory.GetFiles(_slideshowFolder)
            .Where(f => extensions.Contains(Path.GetExtension(f).ToLower()))
            .OrderBy(f => f)
            .ToList();

        if (_currentSlideIndex >= _slideshowFiles.Count)
            _currentSlideIndex = 0;

        ShowCurrentSlide();
    }

    private void ShowCurrentSlide(bool animate = false)
    {
        if (_slideshowFiles.Count == 0)
        {
            SlideshowBrush.ImageSource = null;
            SlideshowEmptyText.Visibility = Visibility.Visible;
            return;
        }

        SlideshowEmptyText.Visibility = Visibility.Collapsed;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(_slideshowFiles[_currentSlideIndex], UriKind.Absolute);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();

        if (!animate || SlideshowBrush.ImageSource == null)
        {
            SlideshowBrush.ImageSource = bitmap;
            SlideshowBrush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));
            return;
        }

        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(400));

        fadeOut.Completed += (s, e) =>
        {
            SlideshowBrush.ImageSource = bitmap;
            SlideshowBrush.BeginAnimation(Brush.OpacityProperty, fadeIn);
        };

        SlideshowBrush.BeginAnimation(Brush.OpacityProperty, fadeOut);
    }

    private void OnAddSlideshowImageClick(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Title = "Select Images for Slideshow",
            Filter = "Image Files|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
            Multiselect = true
        };

        if (dialog.ShowDialog() == true)
        {
            foreach (string file in dialog.FileNames)
            {
                string destPath = Path.Combine(_slideshowFolder, Path.GetFileName(file));
                File.Copy(file, destPath, overwrite: true);
            }

            RefreshSlideshowFiles();
            _currentSlideIndex = _slideshowFiles.Count - 1;
            ShowCurrentSlide();
        }
    }

    private void OnRemoveSlideshowImageClick(object sender, RoutedEventArgs e)
    {
        if (_slideshowFiles.Count == 0) return;

        string fileToRemove = _slideshowFiles[_currentSlideIndex];
        SlideshowBrush.ImageSource = null;

        if (File.Exists(fileToRemove))
        {
            File.Delete(fileToRemove);
        }

        RefreshSlideshowFiles();
    }

    // ================= LIVE CLOCK =================

    private void StartClock()
    {
        UpdateTime();
        DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (sender, e) => UpdateTime();
        timer.Start();
    }

    private void UpdateTime()
    {
        DateTime now = DateTime.Now;
        HourMinText.Text = now.ToString("HH:mm");
        SecondsText.Text = now.ToString("ss");
        DateText.Text = now.ToString("dddd, MMMM dd");

        double percentOfDay = (now.TimeOfDay.TotalSeconds / 86400.0) * 100.0;
        DayProgressBar.Value = percentOfDay;
        DayProgressText.Text = $"{Math.Round(percentOfDay)}% elapsed";
    }
    // ================= SLOT 11: YOUTUBE MUSIC PLAYER =================

    private async System.Threading.Tasks.Task InitializeMusicPlayerAsync()
    {
        string playerDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PlayerHost");
        Directory.CreateDirectory(playerDir);
        string htmlPath = Path.Combine(playerDir, "player.html");

        string html = """
        <!DOCTYPE html>
        <html>
        <head>
        <style>
            html, body {
                margin: 0; padding: 0; width: 100%; height: 100%;
                background: #09090B; overflow: hidden;
            }
            #frameWrap {
                width: 100%; height: 100%;
                border-radius: 14px; overflow: hidden;
                background: #000000;
            }
            #player { width: 100%; height: 100%; border: none; }
        </style>
        </head>
        <body>
            <div id="frameWrap"><div id="player"></div></div>
            <script src="https://www.youtube.com/iframe_api"></script>
            <script>
                let player;
                let activeListId = null;

                function onYouTubeIframeAPIReady() {
                    player = new YT.Player('player', {
                        playerVars: {
                            controls: 0, modestbranding: 1, rel: 0, fs: 0, iv_load_policy: 3
                        },
                        events: {
                            onReady: () => {
                                window.chrome.webview.postMessage(JSON.stringify({ type: 'ready' }));
                                setInterval(pushState, 500);
                            },
                            onStateChange: (e) => {
                                pushState();
                                if (e.data === YT.PlayerState.ENDED && !activeListId) {
                                    window.chrome.webview.postMessage(JSON.stringify({ type: 'ended' }));
                                }
                            },
                            onError: () => {
                                // If YouTube blocks an auto-generated RD Mix in embeds, fall back to its seed video
                                if (activeListId && activeListId.startsWith('RD') && activeListId.length === 13) {
                                    const seedId = activeListId.substring(2);
                                    activeListId = null;
                                    player.loadVideoById(seedId);
                                }
                            }
                        }
                    });
                }

                function pushState() {
                    if (!player || !player.getCurrentTime) return;
                    const data = player.getVideoData ? player.getVideoData() : {};
                    window.chrome.webview.postMessage(JSON.stringify({
                        type: 'state',
                        time: player.getCurrentTime() || 0,
                        duration: player.getDuration() || 0,
                        state: player.getPlayerState(),
                        title: data.title || '',
                        author: data.author || ''
                    }));
                }

                function loadTrack(id, autoplay) {
                    if (!player) return;
                    activeListId = null;
                    if (autoplay) player.loadVideoById(id);
                    else player.cueVideoById(id);
                }

                function loadPlaylist(listId, autoplay) {
                    if (!player) return;
                    activeListId = listId;
                    const opts = { listType: 'playlist', list: listId };
                    if (autoplay) player.loadPlaylist(opts);
                    else player.cuePlaylist(opts);
                }

                function togglePlay() {
                    if (!player) return;
                    if (player.getPlayerState() === YT.PlayerState.PLAYING) player.pauseVideo();
                    else player.playVideo();
                }

                function nextInPlaylist() { if (player && player.nextVideo) player.nextVideo(); }
                function prevInPlaylist() { if (player && player.previousVideo) player.previousVideo(); }
                function setPlaylistShuffle(on) { if (player && player.setShuffle) player.setShuffle(on); }
                function setPlaylistLoop(on) { if (player && player.setLoop) player.setLoop(on); }
                function seekToSec(sec) { if (player && player.seekTo) player.seekTo(sec, true); }
            </script>
        </body>
        </html>
        """;

        File.WriteAllText(htmlPath, html);

        await MusicWebView.EnsureCoreWebView2Async();
        MusicWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "player.local", playerDir, CoreWebView2HostResourceAccessKind.Allow);
        MusicWebView.CoreWebView2.WebMessageReceived += OnMusicWebMessageReceived;
        MusicWebView.Source = new Uri("https://player.local/player.html");
    }

    private void OnMusicWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            string type = doc.RootElement.GetProperty("type").GetString() ?? "";

            if (type == "ready")
            {
                _isPlayerReady = true;
                if (_data.Playlist.Count > 0)
                    LoadCurrentTrack(autoplay: false);
            }
            else if (type == "ended")
            {
                if (_isRepeat) LoadCurrentTrack(autoplay: true);
                else OnNextTrackClick(this, new RoutedEventArgs());
            }
            else if (type == "state")
            {
                double time = doc.RootElement.GetProperty("time").GetDouble();
                double duration = doc.RootElement.GetProperty("duration").GetDouble();
                int state = doc.RootElement.GetProperty("state").GetInt32();
                string title = doc.RootElement.GetProperty("title").GetString() ?? "";
                string author = doc.RootElement.GetProperty("author").GetString() ?? "";

                _isPlaying = (state == 1);
                PlayPauseBtn.Content = _isPlaying ? "\uE769" : "\uE768";

                if (!string.IsNullOrWhiteSpace(title)) TrackTitleText.Text = title;
                if (!string.IsNullOrWhiteSpace(author)) TrackArtistText.Text = author;

                if (duration > 0 && !_isDraggingSlider)
                {
                    MusicSeekSlider.Maximum = duration;
                    MusicSeekSlider.Value = time;
                }

                CurrentTimeText.Text = FormatTime(time);
                TotalTimeText.Text = FormatTime(duration);
            }
        }
        catch { }
    }

    private async void LoadCurrentTrack(bool autoplay)
    {
        if (!_isPlayerReady || _data.Playlist.Count == 0) return;

        var track = _data.Playlist[_currentTrackIndex];
        TrackTitleText.Text = track.Title;
        TrackArtistText.Text = track.Artist;

        string autoFlag = autoplay ? "true" : "false";
        string script = track.IsPlaylist
            ? $"loadPlaylist('{track.VideoId}', {autoFlag});"
            : $"loadTrack('{track.VideoId}', {autoFlag});";

        await MusicWebView.ExecuteScriptAsync(script);
    }

    private void OnToggleAddTrackClick(object sender, RoutedEventArgs e)
    {
        bool showInput = AddTrackPanel.Visibility == Visibility.Collapsed;
        AddTrackPanel.Visibility = showInput ? Visibility.Visible : Visibility.Collapsed;
        TrackInfoPanel.Visibility = showInput ? Visibility.Collapsed : Visibility.Visible;
        if (showInput) YoutubeUrlInput.Focus();
    }

    private void OnYoutubeUrlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddYoutubeTrackClick(sender, e);
    }

    private void OnAddYoutubeTrackClick(object sender, RoutedEventArgs e)
    {
        string raw = YoutubeUrlInput.Text.Trim();
        var parsed = ParseYoutubeInput(raw);
        if (parsed == null) return;

        _data.Playlist.Add(new MusicTrack
        {
            VideoId = parsed.Value.id,
            IsPlaylist = parsed.Value.isPlaylist,
            Title = parsed.Value.isPlaylist ? "Loading Playlist..." : "Loading...",
            Artist = "YouTube"
        });
        _data.Save();

        _currentTrackIndex = _data.Playlist.Count - 1;
        YoutubeUrlInput.Clear();
        AddTrackPanel.Visibility = Visibility.Collapsed;
        TrackInfoPanel.Visibility = Visibility.Visible;

        LoadCurrentTrack(autoplay: true);
    }

    private static (string id, bool isPlaylist)? ParseYoutubeInput(string input)
    {
        var listMatch = Regex.Match(input, @"[?&]list=([a-zA-Z0-9_-]+)");
        if (listMatch.Success)
            return (listMatch.Groups[1].Value, true);

        if (Regex.IsMatch(input, @"^[a-zA-Z0-9_-]{11}$"))
            return (input, false);

        var videoMatch = Regex.Match(input, @"(?:v=|youtu\.be/|shorts/|embed/)([a-zA-Z0-9_-]{11})");
        return videoMatch.Success ? (videoMatch.Groups[1].Value, false) : null;
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (_isPlayerReady) await MusicWebView.ExecuteScriptAsync("togglePlay();");
    }

    private async void OnNextTrackClick(object sender, RoutedEventArgs e)
    {
        if (_data.Playlist.Count == 0) return;

        if (_data.Playlist[_currentTrackIndex].IsPlaylist && _isPlayerReady)
        {
            await MusicWebView.ExecuteScriptAsync("nextInPlaylist();");
            return;
        }

        _currentTrackIndex = _isShuffle && _data.Playlist.Count > 1
            ? _rng.Next(_data.Playlist.Count)
            : (_currentTrackIndex + 1) % _data.Playlist.Count;
        LoadCurrentTrack(autoplay: true);
    }

    private async void OnPrevTrackClick(object sender, RoutedEventArgs e)
    {
        if (_data.Playlist.Count == 0) return;

        if (_data.Playlist[_currentTrackIndex].IsPlaylist && _isPlayerReady)
        {
            await MusicWebView.ExecuteScriptAsync("prevInPlaylist();");
            return;
        }

        _currentTrackIndex = (_currentTrackIndex - 1 + _data.Playlist.Count) % _data.Playlist.Count;
        LoadCurrentTrack(autoplay: true);
    }

    private async void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        _isShuffle = !_isShuffle;
        ShuffleBtn.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(_isShuffle ? "#FAFAFA" : "#71717A")!;

        if (_data.Playlist.Count > 0 && _data.Playlist[_currentTrackIndex].IsPlaylist && _isPlayerReady)
            await MusicWebView.ExecuteScriptAsync($"setPlaylistShuffle({(_isShuffle ? "true" : "false")});");
    }

    private async void OnRepeatClick(object sender, RoutedEventArgs e)
    {
        _isRepeat = !_isRepeat;
        RepeatBtn.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(_isRepeat ? "#FAFAFA" : "#71717A")!;

        if (_data.Playlist.Count > 0 && _data.Playlist[_currentTrackIndex].IsPlaylist && _isPlayerReady)
            await MusicWebView.ExecuteScriptAsync($"setPlaylistLoop({(_isRepeat ? "true" : "false")});");
    }

    private void OnSeekStart(object sender, MouseButtonEventArgs e) => _isDraggingSlider = true;

    private async void OnSeekEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSlider = false;
        if (_isPlayerReady)
            await MusicWebView.ExecuteScriptAsync($"seekToSec({MusicSeekSlider.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "0:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }
    // ================= SLOT 10: UNREAD GMAIL =================

    private async System.Threading.Tasks.Task InitializeGmailAsync()
    {
        string credPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "credentials.json");
        if (!File.Exists(credPath))
        {
            MailStatusText.Text = "Add credentials.json to connect Gmail";
            return;
        }

        try
        {
            UserCredential credential;
            using (var stream = new FileStream(credPath, FileMode.Open, FileAccess.Read))
            {
                string tokenPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GmailToken");
                credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                    GoogleClientSecrets.FromStream(stream).Secrets,
                    new[] { GmailService.Scope.GmailReadonly },
                    "user",
                    CancellationToken.None,
                    new FileDataStore(tokenPath, true));
            }

            _gmailService = new GmailService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "DesktopDashboard"
            });

            await FetchUnreadMailsAsync();

            // Auto-refresh unread emails every 2 minutes
            DispatcherTimer mailTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            mailTimer.Tick += async (s, e) => await FetchUnreadMailsAsync();
            mailTimer.Start();
        }
        catch
        {
            MailStatusText.Text = "Gmail sign-in failed";
            ScheduleGmailRetry();
        }
    }

    private async System.Threading.Tasks.Task FetchUnreadMailsAsync()
    {
        if (_gmailService == null) return;

        try
        {
            var listReq = _gmailService.Users.Messages.List("me");
            listReq.LabelIds = new Google.Apis.Util.Repeatable<string>(new[] { "INBOX", "UNREAD" });
            listReq.Q = "category:primary"; // Remove this line if you also want Promotions/Social/Updates
            listReq.MaxResults = 50;

            var listResp = await listReq.ExecuteAsync();
            _unreadMails.Clear();

            if (listResp.Messages == null || listResp.Messages.Count == 0)
            {
                UnreadCountText.Text = "0";
                MailStatusText.Text = "All caught up!";
                MailStatusText.Visibility = Visibility.Visible;
                return;
            }

            MailStatusText.Visibility = Visibility.Collapsed;
            UnreadCountText.Text = string.IsNullOrEmpty(listResp.NextPageToken)
                ? listResp.Messages.Count.ToString()
                : $"{listResp.Messages.Count}+";

            // Fetch metadata for all unread messages in parallel
            // Fetch metadata for all unread messages in parallel
            var fetchTasks = listResp.Messages.Select(async msg =>
            {
                var getReq = _gmailService.Users.Messages.Get("me", msg.Id);
                getReq.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
                getReq.MetadataHeaders = new[] { "From", "Subject" };

                var fullMsg = await getReq.ExecuteAsync();
                string rawFrom = fullMsg.Payload.Headers.FirstOrDefault(h => h.Name == "From")?.Value ?? "Unknown";
                string subject = fullMsg.Payload.Headers.FirstOrDefault(h => h.Name == "Subject")?.Value ?? "(No Subject)";

                // Split "Sender Name <email@domain.com>" into Name + Email
                string senderName = rawFrom;
                string senderEmail = "";
                int angleStart = rawFrom.IndexOf('<');
                int angleEnd = rawFrom.IndexOf('>');
                if (angleStart >= 0 && angleEnd > angleStart)
                {
                    senderEmail = rawFrom.Substring(angleStart + 1, angleEnd - angleStart - 1).Trim();
                    senderName = rawFrom.Substring(0, angleStart).Trim().Trim('"');
                    if (string.IsNullOrEmpty(senderName)) senderName = senderEmail;
                }

                // Convert Gmail's Unix millisecond timestamp to local time
                string receivedTime = "";
                if (fullMsg.InternalDate.HasValue)
                {
                    var localDt = DateTimeOffset.FromUnixTimeMilliseconds(fullMsg.InternalDate.Value).ToLocalTime();
                    receivedTime = localDt.Date == DateTime.Today
                        ? localDt.ToString("hh:mm tt")
                        : localDt.ToString("dd MMM • hh:mm tt");
                }

                return new UnreadMailItem
                {
                    Id = fullMsg.Id,
                    ThreadId = fullMsg.ThreadId,
                    Sender = senderName,
                    SenderEmail = senderEmail,
                    Subject = subject,
                    ReceivedTime = receivedTime
                };
            });

            var results = await System.Threading.Tasks.Task.WhenAll(fetchTasks);
            foreach (var item in results)
            {
                _unreadMails.Add(item);
            }
        }
        catch
        {
            MailStatusText.Text = "Could not refresh Gmail";
            MailStatusText.Visibility = Visibility.Visible;
        }
    }

    private async void OnRefreshMailClick(object sender, RoutedEventArgs e) => await FetchUnreadMailsAsync();

    private void OnMailItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && !string.IsNullOrEmpty(url))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
    // ================= SLOT 7: WEB SHORTCUTS =================

    private void UpdateShortcutEmptyState()
    {
        bool isEmpty = _webShortcuts.Count == 0 && AddShortcutPanel.Visibility != Visibility.Visible;
        ShortcutEmptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnToggleAddShortcutClick(object sender, RoutedEventArgs e)
    {
        bool showForm = AddShortcutPanel.Visibility == Visibility.Collapsed;
        AddShortcutPanel.Visibility = showForm ? Visibility.Visible : Visibility.Collapsed;
        ShortcutScrollViewer.Visibility = showForm ? Visibility.Collapsed : Visibility.Visible;
        UpdateShortcutEmptyState();

        if (showForm) ShortcutNameInput.Focus();
    }

    private void OnShortcutUrlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddShortcutClick(sender, e);
    }

    private void OnAddShortcutClick(object sender, RoutedEventArgs e)
    {
        string url = ShortcutUrlInput.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        string name = ShortcutNameInput.Text.Trim();
        if (string.IsNullOrEmpty(name) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            name = uri.Host.Replace("www.", "");
        }

        var item = new WebShortcutItem { Name = name, Url = url };
        _data.WebShortcuts.Add(item);
        _webShortcuts.Add(item);
        _data.Save();

        ShortcutNameInput.Clear();
        ShortcutUrlInput.Clear();
        AddShortcutPanel.Visibility = Visibility.Collapsed;
        ShortcutScrollViewer.Visibility = Visibility.Visible;
        UpdateShortcutEmptyState();
    }

    private void OnOpenShortcutClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && !string.IsNullOrEmpty(url))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    private void OnDeleteShortcutClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is WebShortcutItem item)
        {
            _data.WebShortcuts.Remove(item);
            _webShortcuts.Remove(item);
            _data.Save();
            UpdateShortcutEmptyState();
        }
    }

    // ================= SLOT 4: EXPANDABLE FINANCE & INVESTMENT HUB =================

    private void OnExpandFinanceClick(object sender, RoutedEventArgs e)
    {
        // Hide WebView2 HWND so it doesn't float over the WPF overlay (audio keeps playing)
        MusicWebView.Visibility = Visibility.Hidden;

        if (string.IsNullOrWhiteSpace(TxnDateInput.Text))
            TxnDateInput.Text = DateTime.Today.ToString("dd-MM-yyyy");

        RefreshTransactionsList();
        RefreshFinanceVisuals();
        FinanceOverlay.Visibility = Visibility.Visible;
        FinanceOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    private void OnCloseFinanceClick(object sender, RoutedEventArgs e)
    {
        ResetTxnForm();
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
        fadeOut.Completed += (s, args) =>
        {
            FinanceOverlay.Visibility = Visibility.Collapsed;
            MusicWebView.Visibility = Visibility.Visible;
        };
        FinanceOverlay.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnToggleAddCategoryClick(object sender, RoutedEventArgs e)
    {
        bool show = AddCategoryPanel.Visibility == Visibility.Collapsed;
        AddCategoryPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) NewCategoryInput.Focus();
    }

    private void OnNewCategoryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddCategoryClick(sender, e);
    }

    private void OnAddCategoryClick(object sender, RoutedEventArgs e)
    {
        string cat = NewCategoryInput.Text.Trim();
        if (string.IsNullOrEmpty(cat)) return;

        if (!_expenseCategories.Any(c => c.Equals(cat, StringComparison.OrdinalIgnoreCase)))
        {
            _data.ExpenseCategories.Add(cat);
            _expenseCategories.Add(cat);
            _data.Save();
        }

        TxnCategoryBox.SelectedItem = _expenseCategories.First(c => c.Equals(cat, StringComparison.OrdinalIgnoreCase));
        NewCategoryInput.Clear();
        AddCategoryPanel.Visibility = Visibility.Collapsed;
    }

    private void OnDeleteCategoryClick(object sender, RoutedEventArgs e)
    {
        if (TxnCategoryBox.SelectedItem is not string selected || _expenseCategories.Count <= 1) return;

        _data.ExpenseCategories.Remove(selected);
        _expenseCategories.Remove(selected);
        _data.Save();
        TxnCategoryBox.SelectedIndex = 0;
    }

    private void OnSortTxnClick(object sender, RoutedEventArgs e)
    {
        _txnSortMode = (_txnSortMode + 1) % 4;
        TxnSortBtn.Content = _txnSortMode switch
        {
            1 => "Sort: Oldest",
            2 => "Sort: ₹ High",
            3 => "Sort: ₹ Low",
            _ => "Sort: Newest"
        };
        RefreshTransactionsList();
    }

    private void OnTxnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddTxnClick(sender, e);
    }

    private void OnAddTxnClick(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(TxnAmountInput.Text.Trim(), out double amount) || amount <= 0) return;

        bool isIncome = (TxnTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() == "Income";
        string category = TxnCategoryBox.SelectedItem?.ToString() ?? "Other";
        string title = string.IsNullOrWhiteSpace(TxnTitleInput.Text) ? category : TxnTitleInput.Text.Trim();
        var (entryDate, hasTime) = ParseTxnDateTime(TxnDateInput.Text.Trim(), TxnTimeInput.Text.Trim());

        if (_editingTxn != null)
        {
            _editingTxn.Title = title;
            _editingTxn.Category = category;
            _editingTxn.Amount = amount;
            _editingTxn.IsIncome = isIncome;
            _editingTxn.Date = entryDate;
            _editingTxn.HasTime = hasTime;
        }
        else
        {
            _data.Transactions.Add(new FinanceTransaction
            {
                Title = title,
                Category = category,
                Amount = amount,
                IsIncome = isIncome,
                Date = entryDate,
                HasTime = hasTime
            });
        }

        _data.Save();
        ResetTxnForm();
        RefreshTransactionsList();
        RefreshFinanceVisuals();
    }

    private void OnEditTxnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FinanceTransaction txn) return;

        _editingTxn = txn;
        TxnFormHeader.Text = "EDITING ENTRY";
        TxnCancelEditBtn.Visibility = Visibility.Visible;
        TxnSaveBtn.Content = "✓";
        TxnSaveBtn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#10B981")!;

        TxnTypeBox.SelectedIndex = txn.IsIncome ? 1 : 0;
        if (!_expenseCategories.Contains(txn.Category))
            _expenseCategories.Add(txn.Category);
        TxnCategoryBox.SelectedItem = txn.Category;

        TxnDateInput.Text = txn.Date.ToString("dd-MM-yyyy");
        TxnTimeInput.Text = txn.HasTime ? txn.Date.ToString("hh:mm tt") : "";
        TxnTitleInput.Text = txn.Title;
        TxnAmountInput.Text = txn.Amount.ToString("0.##");
        TxnTitleInput.Focus();
    }

    private void OnCancelEditTxnClick(object sender, RoutedEventArgs e) => ResetTxnForm();

    private void ResetTxnForm()
    {
        _editingTxn = null;
        TxnFormHeader.Text = "EXPENSES & INCOME";
        TxnCancelEditBtn.Visibility = Visibility.Collapsed;
        TxnSaveBtn.Content = "+";
        TxnSaveBtn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#F43F5E")!;
        TxnTitleInput.Clear();
        TxnAmountInput.Clear();
        TxnTimeInput.Clear();
        TxnDateInput.Text = DateTime.Today.ToString("dd-MM-yyyy");
    }

    private void RefreshTransactionsList()
    {
        IEnumerable<FinanceTransaction> sorted = _txnSortMode switch
        {
            1 => _data.Transactions.OrderBy(x => x.Date),
            2 => _data.Transactions.OrderByDescending(x => x.Amount),
            3 => _data.Transactions.OrderBy(x => x.Amount),
            _ => _data.Transactions.OrderByDescending(x => x.Date)
        };

        _transactions.Clear();
        foreach (var t in sorted)
            _transactions.Add(t);
    }

    private static (DateTime date, bool hasTime) ParseTxnDateTime(string rawDate, string rawTime)
    {
        string[] dateFormats = { "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd" };
        DateTime baseDate = DateTime.TryParseExact(rawDate, dateFormats, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out DateTime parsedDate)
            ? parsedDate.Date
            : DateTime.Today;

        if (!string.IsNullOrWhiteSpace(rawTime))
        {
            string[] timeFormats = { "h:mm tt", "hh:mm tt", "h:mmtt", "HH:mm", "H:mm" };
            if (DateTime.TryParseExact(rawTime, timeFormats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime parsedTime))
            {
                return (baseDate.Add(parsedTime.TimeOfDay), true);
            }
        }

        // If today and no time typed, stamp current time; if past date with no time, omit time
        if (baseDate == DateTime.Today)
            return (DateTime.Now, true);

        return (baseDate, false);
    }

    private void OnDeleteTxnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is FinanceTransaction txn)
        {
            if (_editingTxn == txn) ResetTxnForm();
            _data.Transactions.Remove(txn);
            _transactions.Remove(txn);
            _data.Save();
            RefreshFinanceVisuals();
        }
    }

    private void OnToggleChartModeClick(object sender, RoutedEventArgs e)
    {
        _chartMonthlyMode = !_chartMonthlyMode;
        ChartModeBtn.Content = _chartMonthlyMode ? "View: Monthly" : "View: Daily";
        DrawMoneyFlowChart();
    }

    private void OnChartCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawMoneyFlowChart();

    private void DrawMoneyFlowChart()
    {
        MoneyFlowChartCanvas.Children.Clear();

        double width = MoneyFlowChartCanvas.ActualWidth;
        double height = MoneyFlowChartCanvas.ActualHeight;
        if (width < 60 || height < 50) return;

        var points = _chartMonthlyMode
            ? _data.Transactions
                .GroupBy(t => new DateTime(t.Date.Year, t.Date.Month, 1))
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    Label = g.Key.ToString("MMM yy"),
                    Income = g.Where(x => x.IsIncome).Sum(x => x.Amount),
                    Expense = g.Where(x => !x.IsIncome).Sum(x => x.Amount)
                })
                .TakeLast(12)
                .ToList()
            : _data.Transactions
                .GroupBy(t => t.Date.Date)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    Label = g.Key.ToString("dd MMM"),
                    Income = g.Where(x => x.IsIncome).Sum(x => x.Amount),
                    Expense = g.Where(x => !x.IsIncome).Sum(x => x.Amount)
                })
                .TakeLast(14)
                .ToList();

        if (points.Count == 0)
        {
            ChartEmptyText.Visibility = Visibility.Visible;
            return;
        }

        ChartEmptyText.Visibility = Visibility.Collapsed;

        double padLeft = 42, padRight = 12, padTop = 14, padBottom = 24;
        double plotW = width - padLeft - padRight;
        double plotH = height - padTop - padBottom;
        double bottomY = padTop + plotH;
        double maxVal = Math.Max(1, points.Max(p => Math.Max(p.Income, p.Expense)));

        var incomeBrush = (SolidColorBrush)new BrushConverter().ConvertFromString("#4ADE80")!;
        var expenseBrush = (SolidColorBrush)new BrushConverter().ConvertFromString("#FB7185")!;
        var labelBrush = (SolidColorBrush)new BrushConverter().ConvertFromString("#71717A")!;

        // Y-axis compact currency labels (₹0, ₹5K, ₹20K)
        for (int i = 0; i <= 3; i++)
        {
            double val = maxVal * (3 - i) / 3.0;
            double y = padTop + (plotH * i / 3.0);
            string yLabel = val >= 100000 ? $"₹{val / 100000:0.#}L"
                          : val >= 1000 ? $"₹{val / 1000:0.#}K"
                          : $"₹{val:0}";

            var txt = new TextBlock { Text = yLabel, Foreground = labelBrush, FontSize = 9.5 };
            Canvas.SetLeft(txt, 0);
            Canvas.SetTop(txt, y - 6);
            MoneyFlowChartCanvas.Children.Add(txt);
        }

        // Gradient Area Fills
        var incomeArea = new System.Windows.Shapes.Polygon
        {
            Fill = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#444ADE80"),
                (Color)ColorConverter.ConvertFromString("#004ADE80"),
                90)
        };
        var expenseArea = new System.Windows.Shapes.Polygon
        {
            Fill = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#33FB7185"),
                (Color)ColorConverter.ConvertFromString("#00FB7185"),
                90)
        };

        var incomeLine = new System.Windows.Shapes.Polyline { Stroke = incomeBrush, StrokeThickness = 2 };
        var expenseLine = new System.Windows.Shapes.Polyline { Stroke = expenseBrush, StrokeThickness = 1.8 };

        if (points.Count > 1)
        {
            incomeArea.Points.Add(new Point(padLeft, bottomY));
            expenseArea.Points.Add(new Point(padLeft, bottomY));
        }

        MoneyFlowChartCanvas.Children.Add(incomeArea);
        MoneyFlowChartCanvas.Children.Add(expenseArea);
        MoneyFlowChartCanvas.Children.Add(incomeLine);
        MoneyFlowChartCanvas.Children.Add(expenseLine);

        // Glowing Vertical Hover Crosshair
        var crosshair = new System.Windows.Shapes.Line
        {
            Y1 = padTop, Y2 = bottomY, StrokeThickness = 1.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Stroke = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#004ADE80"),
                (Color)ColorConverter.ConvertFromString("#AA4ADE80"),
                90)
        };
        Panel.SetZIndex(crosshair, 20);
        MoneyFlowChartCanvas.Children.Add(crosshair);

        // Glowing Hover Halo Ring
        var halo = new System.Windows.Shapes.Ellipse
        {
            Width = 18, Height = 18,
            Fill = (SolidColorBrush)new BrushConverter().ConvertFromString("#334ADE80")!,
            Stroke = incomeBrush, StrokeThickness = 1,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        Panel.SetZIndex(halo, 25);
        MoneyFlowChartCanvas.Children.Add(halo);

        // Dark Floating Hover Tooltip Card
        var tipDate = new TextBlock { Foreground = labelBrush, FontSize = 10 };
        var tipVal = new TextBlock { Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
        var tipStack = new StackPanel();
        tipStack.Children.Add(tipDate);
        tipStack.Children.Add(tipVal);

        var hoverBadge = new Border
        {
            Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#F2111113")!,
            BorderBrush = (SolidColorBrush)new BrushConverter().ConvertFromString("#27272A")!,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 6, 10, 6),
            Child = tipStack,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        Panel.SetZIndex(hoverBadge, 50);

        void AttachNode(double x, double y, SolidColorBrush color, string dateText, string valueText)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = color, IsHitTestVisible = false };
            Canvas.SetLeft(dot, x - 3);
            Canvas.SetTop(dot, y - 3);
            MoneyFlowChartCanvas.Children.Add(dot);

            var hit = new System.Windows.Shapes.Ellipse { Width = 20, Height = 20, Fill = Brushes.Transparent, Cursor = Cursors.Hand };
            Canvas.SetLeft(hit, x - 10);
            Canvas.SetTop(hit, y - 10);
            hit.MouseEnter += (s, e) =>
            {
                crosshair.X1 = crosshair.X2 = x;
                crosshair.Visibility = Visibility.Visible;

                halo.Stroke = color;
                Canvas.SetLeft(halo, x - 9);
                Canvas.SetTop(halo, y - 9);
                halo.Visibility = Visibility.Visible;

                tipDate.Text = dateText;
                tipVal.Text = valueText;
                hoverBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double bx = Math.Clamp(x - hoverBadge.DesiredSize.Width / 2, padLeft, width - hoverBadge.DesiredSize.Width - 4);
                double by = y > 46 ? y - hoverBadge.DesiredSize.Height - 12 : y + 12;
                Canvas.SetLeft(hoverBadge, bx);
                Canvas.SetTop(hoverBadge, by);
                hoverBadge.Visibility = Visibility.Visible;
            };
            hit.MouseLeave += (s, e) =>
            {
                crosshair.Visibility = Visibility.Collapsed;
                halo.Visibility = Visibility.Collapsed;
                hoverBadge.Visibility = Visibility.Collapsed;
            };
            MoneyFlowChartCanvas.Children.Add(hit);
        }

        for (int i = 0; i < points.Count; i++)
        {
            double x = points.Count == 1
                ? padLeft + plotW / 2.0
                : padLeft + (plotW * i / (points.Count - 1));

            double yInc = padTop + plotH - (points[i].Income / maxVal) * plotH;
            double yExp = padTop + plotH - (points[i].Expense / maxVal) * plotH;

            incomeLine.Points.Add(new Point(x, yInc));
            expenseLine.Points.Add(new Point(x, yExp));
            if (points.Count > 1)
            {
                incomeArea.Points.Add(new Point(x, yInc));
                expenseArea.Points.Add(new Point(x, yExp));
            }

            AttachNode(x, yInc, incomeBrush, points[i].Label, $"Earnings: +₹{points[i].Income:N0}");
            AttachNode(x, yExp, expenseBrush, points[i].Label, $"Expenses: -₹{points[i].Expense:N0}");

            int step = Math.Max(1, points.Count / 5);
            if (i == 0 || i == points.Count - 1 || i % step == 0)
            {
                var lbl = new TextBlock { Text = points[i].Label, Foreground = labelBrush, FontSize = 9.5 };
                Canvas.SetLeft(lbl, Math.Clamp(x - 16, padLeft, width - 38));
                Canvas.SetTop(lbl, height - 16);
                MoneyFlowChartCanvas.Children.Add(lbl);
            }
        }

        if (points.Count > 1)
        {
            incomeArea.Points.Add(new Point(width - padRight, bottomY));
            expenseArea.Points.Add(new Point(width - padRight, bottomY));
        }

        MoneyFlowChartCanvas.Children.Add(hoverBadge);
    }

    private void OnInvInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddInvestmentClick(sender, e);
    }

    private void OnAddInvestmentClick(object sender, RoutedEventArgs e)
    {
        string name = InvNameInput.Text.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (!double.TryParse(InvAmountInput.Text.Trim(), out double amount) || amount < 0) amount = 0;
        if (!double.TryParse(InvPlanInput.Text.Trim(), out double plan) || plan < 0) plan = 0;

        string type = (InvTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Other";

        var inv = new InvestmentItem
        {
            Name = name,
            AssetType = type,
            InvestedAmount = amount,
            MonthlyPlan = plan
        };

        _data.Investments.Add(inv);
        _investments.Add(inv);
        _data.Save();

        InvNameInput.Clear();
        InvAmountInput.Clear();
        InvPlanInput.Clear();
        RefreshFinanceVisuals();
    }

    private void OnDeleteInvestmentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is InvestmentItem inv)
        {
            _data.Investments.Remove(inv);
            _investments.Remove(inv);
            _data.Save();
            RefreshFinanceVisuals();
        }
    }

    private void RefreshFinanceVisuals()
    {
        double totalIncome = _data.Transactions.Where(t => t.IsIncome).Sum(t => t.Amount);
        double totalSpent = _data.Transactions.Where(t => !t.IsIncome).Sum(t => t.Amount);
        double totalInvested = _data.Investments.Sum(i => i.InvestedAmount);
        double monthlyPlan = _data.Investments.Sum(i => i.MonthlyPlan);
        double netCash = totalIncome - totalSpent;

        // Compact Card KPIs
        CompactBalanceText.Text = $"₹{netCash:N0}";
        CompactSpentText.Text = $"₹{totalSpent:N0}";
        CompactInvestedText.Text = $"₹{totalInvested:N0}";

        // Compact Money Flow Bar Proportions
        double flowTotal = totalSpent + totalInvested + Math.Max(0, netCash);
        if (flowTotal > 0)
        {
            FlowSpentCol.Width = new GridLength(Math.Max(0.01, totalSpent), GridUnitType.Star);
            FlowInvestedCol.Width = new GridLength(Math.Max(0.01, totalInvested), GridUnitType.Star);
            FlowCashCol.Width = new GridLength(Math.Max(0.01, Math.Max(0, netCash)), GridUnitType.Star);
        }

        // Expanded Overlay KPIs
        FlowIncomeText.Text = $"₹{totalIncome:N0}";
        FlowSpentText.Text = $"₹{totalSpent:N0}";
        FlowInvestedText.Text = $"₹{totalInvested:N0}";
        FlowCashText.Text = $"₹{netCash:N0}";
        MonthlyPlanTotalText.Text = $"Plan: ₹{monthlyPlan:N0}/mo";

        // Spending by Category Bars
        CategoryBreakdownPanel.Children.Clear();
        var expenseGroups = _data.Transactions
            .Where(t => !t.IsIncome)
            .GroupBy(t => t.Category)
            .Select(g => new { Category = g.Key, Total = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.Total);

        foreach (var grp in expenseGroups)
        {
            double pct = totalSpent > 0 ? (grp.Total / totalSpent) * 100.0 : 0;
            CategoryBreakdownPanel.Children.Add(BuildMetricBar(grp.Category, $"₹{grp.Total:N0} ({pct:0}%)", pct, "#F43F5E"));
        }

        // Investment Allocation Bars
        InvestmentAllocationPanel.Children.Clear();
        var invGroups = _data.Investments
            .GroupBy(i => i.AssetType)
            .Select(g => new { Type = g.Key, Total = g.Sum(x => x.InvestedAmount) })
            .OrderByDescending(x => x.Total);

        foreach (var grp in invGroups)
        {
            double pct = totalInvested > 0 ? (grp.Total / totalInvested) * 100.0 : 0;
            InvestmentAllocationPanel.Children.Add(BuildMetricBar(grp.Type, $"₹{grp.Total:N0} ({pct:0}%)", pct, "#10B981"));
        }

        RefreshCompactRecent();
        RefreshOverview();
    }

    private UIElement BuildMetricBar(string label, string valueLabel, double percent, string barHex)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var rightText = new TextBlock
        {
            Text = valueLabel,
            Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString("#D4D4D8")!,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        DockPanel.SetDock(rightText, Dock.Right);
        header.Children.Add(rightText);
        header.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 11.5 });

        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = percent,
            Height = 6,
            Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(barHex)!,
            Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#27272A")!,
            BorderThickness = new Thickness(0)
        };

        panel.Children.Add(header);
        panel.Children.Add(bar);
        return panel;
    }
}