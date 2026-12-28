using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace HighguardLauncher;

public sealed partial class MainWindow : Window
{
    readonly Settings _settings = Settings.Load();
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly bool _stay;

    List<FoundHost> _foundHosts = new();
    List<Check> _checks = new();
    List<string>? _pendingDismissItems;
    bool _updatingServers;
    bool _used;
    bool _busy;
    string _lastRosterSignature = "";
    string _lastError = "";

    static readonly IBrush BrushGreen = new SolidColorBrush(Color.Parse("#76D45E"));
    static readonly IBrush BrushAmber = new SolidColorBrush(Color.Parse("#FFCA42"));
    static readonly IBrush BrushRed = new SolidColorBrush(Color.Parse("#E45252"));
    static readonly IBrush BrushMatchBlue = new SolidColorBrush(Color.Parse("#8DB6E2"));
    static readonly IBrush BrushGold = new SolidColorBrush(Color.Parse("#B79B63"));
    static readonly IBrush BrushGoldBright = new SolidColorBrush(Color.Parse("#EED8AD"));
    static readonly IBrush BrushTextBright = new SolidColorBrush(Color.Parse("#F7F3E9"));
    static readonly IBrush BrushTextPrimary = new SolidColorBrush(Color.Parse("#EDE8DA"));
    static readonly IBrush BrushTextSecondary = new SolidColorBrush(Color.Parse("#B2ACA0"));
    static readonly IBrush BrushTextMuted = new SolidColorBrush(Color.Parse("#7D7870"));
    static readonly IBrush BrushMatchBg = new SolidColorBrush(Color.Parse("#CC122026"));
    static readonly IBrush BrushMatchBorder = new SolidColorBrush(Color.Parse("#2B4655"));
    static readonly IBrush BrushReadyBg = new SolidColorBrush(Color.Parse("#D414221C"));
    static readonly IBrush BrushReadyBorder = new SolidColorBrush(Color.Parse("#294235"));
    static readonly IBrush BrushIdleBg = new SolidColorBrush(Color.Parse("#CC17151E"));
    static readonly IBrush BrushIdleBorder = new SolidColorBrush(Color.Parse("#2C2936"));
    static readonly IBrush BrushDimBg = new SolidColorBrush(Color.Parse("#B814131A"));
    static readonly IBrush BrushDimBorder = new SolidColorBrush(Color.Parse("#25222E"));
    static readonly IBrush BrushMutedBar = new SolidColorBrush(Color.Parse("#55505E"));
    static readonly IBrush BrushAlertRowBg = new SolidColorBrush(Color.Parse("#D81D1216"));
    static readonly IBrush BrushAlertRowBorder = new SolidColorBrush(Color.Parse("#592328"));
    static readonly IBrush BrushWarnRowBg = new SolidColorBrush(Color.Parse("#D81F1A10"));
    static readonly IBrush BrushWarnRowBorder = new SolidColorBrush(Color.Parse("#6B5322"));
    static readonly IBrush BrushOkRowBg = new SolidColorBrush(Color.Parse("#9014171A"));
    static readonly IBrush BrushOkRowBorder = new SolidColorBrush(Color.Parse("#252B28"));

    public MainWindow() : this(false) { }

    public MainWindow(bool stay)
    {
        _stay = stay;
        InitializeComponent();

        ServerAddressBox.Text = _settings.HostAddress;
        CustomNameBox.Text = _settings.Name;
        VersionText.Text = VersionLabel();
        UpdateWindowChrome();
        UpdateIdentity();

        _poll.Tick += async (_, _) =>
        {
            if (WindowState != WindowState.Minimized) await ShowOthers();
        };
        _poll.Start();

        Opened += async (_, _) =>
        {
            _ = CheckForUpdate();
            await RefreshAll(find: true);
            if (_checks.Any(c => !c.Ok && !c.Warning) && !_settings.HideJoinGuide3)
                ShowGuideOverlay();
        };
    }

    static string VersionLabel()
    {
        var v = typeof(Updates).Assembly.GetName().Version;
        if (v == null || (v.Major == 0 && v.Minor == 0)) return "";
        return v.Build > 0 ? $"v{v.Major}.{v.Minor}.{v.Build}" : $"v{v.Major}.{v.Minor}";
    }

    // ------------------------------------------------------------------ window chrome & nav

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
            UpdateWindowChrome();
    }

    void UpdateWindowChrome()
    {
        if (WindowFrameBorder == null) return;
        var max = WindowState == WindowState.Maximized;
        WindowFrameBorder.Padding = max ? OffScreenMargin : default;
        WindowFrameBorder.BorderThickness = max ? default : new Thickness(1);
        MaxIcon.IsVisible = !max;
        RestoreIcon.IsVisible = max;
        ToolTip.SetTip(MaximizeBtn, max ? "Restore" : "Maximize");
    }

    void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not (Border or Grid)) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(e);
    }

    void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
    void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    void SetActiveTab(bool setup)
    {
        LobbyView.IsVisible = !setup;
        SetupView.IsVisible = setup;
        NavLobby.Classes.Set("active", !setup);
        NavSetup.Classes.Set("active", setup);
    }

    void OnNavLobbyClick(object? sender, RoutedEventArgs e) => SetActiveTab(setup: false);
    void OnNavSetupClick(object? sender, RoutedEventArgs e) => SetActiveTab(setup: true);

    void ShowGuideOverlay()
    {
        GuideDontShowCheck.IsChecked = _settings.HideJoinGuide3;
        GuideOverlay.IsVisible = true;
    }

    void OnShowGuideClick(object? sender, RoutedEventArgs e) => ShowGuideOverlay();

    void OnGuideOkClick(object? sender, RoutedEventArgs e)
    {
        GuideOverlay.IsVisible = false;
        _settings.HideJoinGuide3 = GuideDontShowCheck.IsChecked == true;
        _settings.Save();
    }

    void ShowDismissOverlay(List<string> items)
    {
        _pendingDismissItems = items.ToList();
        DismissFilesListText.Text = string.Join("\n", items.Take(12)) + (items.Count > 12 ? $"\n(+{items.Count - 12} more)" : "");
        DismissOverlay.IsVisible = true;
    }

    void OnAlertDismissClick(object? sender, RoutedEventArgs e)
    {
        var items = _checks.Where(c => !c.Ok && c.Warning && c.DismissItems is { Count: > 0 })
                           .SelectMany(c => c.DismissItems!)
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .ToList();
        if (items.Count > 0) ShowDismissOverlay(items);
    }

    void OnDismissCancelClick(object? sender, RoutedEventArgs e)
    {
        DismissOverlay.IsVisible = false;
        _pendingDismissItems = null;
    }

    async void OnDismissConfirmClick(object? sender, RoutedEventArgs e)
    {
        DismissOverlay.IsVisible = false;
        if (_pendingDismissItems is { Count: > 0 } items)
        {
            var merged = new HashSet<string>(_settings.DismissedExtraFiles ?? new(), StringComparer.OrdinalIgnoreCase);
            foreach (var item in items) merged.Add(item);
            _settings.DismissedExtraFiles = merged.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            _settings.Save();
            _pendingDismissItems = null;
            await RefreshAll(find: false);
        }
    }

    // ------------------------------------------------------------------ auto-updater

    async Task CheckForUpdate()
    {
        if (await Updates.Newer() is not { } release) return;
        UpdatePanel.IsVisible = true;
        UpdateDownloadBtn.IsVisible = false;
        UpdateStatusText.Text = $"Updating to v{release.Version}...";
        if (!_stay && await Updates.Get(release, percent =>
            Dispatcher.UIThread.Post(() => UpdateStatusText.Text = $"Updating to v{release.Version}... {percent}%")))
        {
            if (!_used && Updates.HandOver()) { Close(); return; }
            UpdateStatusText.Text = $"v{release.Version} opens next time";
            return;
        }
        UpdateStatusText.Text = $"v{release.Version} available";
        UpdateDownloadBtn.IsVisible = true;
    }

    void OnUpdateDownloadClick(object? sender, RoutedEventArgs e) => Updates.Download();

    // ------------------------------------------------------------------ server & identity

    string? CurrentAddress()
    {
        var text = ServerAddressBox.Text ?? "";
        var match = Regex.Match(text, @"\d{1,3}(\.\d{1,3}){3}");
        return match.Success && IPAddress.TryParse(match.Value, out _) ? match.Value : null;
    }

    void UpdateIdentity()
    {
        var steam = Steam.Account();
        CustomNameRow.IsVisible = steam == null;
        var voiceNote = Game.WantsVoice() ? "Voice on" : "Voice off";
        if (steam != null)
        {
            PlayerNameText.Text = steam.Value.Name;
            PlayerMetaText.Text = $"Steam · {voiceNote}";
        }
        else if ((CustomNameBox.Text ?? "").Trim() is { Length: > 0 } typed)
        {
            PlayerNameText.Text = typed;
            PlayerMetaText.Text = $"Custom name · {voiceNote}";
        }
        else
        {
            PlayerNameText.Text = "No Steam account";
            PlayerMetaText.Text = "Set name in Setup";
        }

        var steamFolder = Game.SteamFolder();
        var chosen = Game.ChosenFolder();
        GameFolderText.Text = steamFolder != null ? $"Steam ({steamFolder})"
                            : chosen != null ? chosen
                            : "Not found";
        ToolTip.SetTip(GameFolderText, GameFolderText.Text);
    }

    void UpdateServerPill()
    {
        var addr = CurrentAddress();
        if (addr == null)
        {
            ServerPillText.Text = "No server selected";
            return;
        }
        var found = _foundHosts.FirstOrDefault(h => h.Address == addr);
        if (found == null) { ServerPillText.Text = "Custom server"; return; }
        var regions = found.Regions is { Count: > 1 } r ? $" · {string.Join(" / ", r)} (auto)" : "";
        ServerPillText.Text = $"{found.Host}'s server{regions}";
    }

    async Task FindHosts()
    {
        SetStatus("Looking for servers...", BrushAmber);
        _foundHosts = await HostFinder.Find(_settings.HostAddress);
        var typed = CurrentAddress();

        _updatingServers = true;
        try
        {
            var labels = _foundHosts.Select(h => $"{h.Host}'s server ({h.Address})").ToList();
            ServerPicker.ItemsSource = labels;
            if (_foundHosts.Count > 0 && (typed == null || _foundHosts.All(h => h.Address != typed)))
            {
                ServerPicker.SelectedIndex = 0;
                ServerAddressBox.Text = _foundHosts[0].Address;
            }
            else if (typed != null)
            {
                var idx = _foundHosts.FindIndex(h => h.Address == typed);
                if (idx >= 0) ServerPicker.SelectedIndex = idx;
                ServerAddressBox.Text = typed;
            }
        }
        finally { _updatingServers = false; }
        UpdateServerPill();
    }

    async Task RefreshAll(bool find = true)
    {
        if (find) await FindHosts();
        UpdateIdentity();
        UpdateServerPill();

        _checks = await Checklist.ForJoining(CurrentAddress(), CustomNameBox.Text ?? "");
        RenderChecklist();

        var blocking = _checks.Where(c => !c.Ok && !c.Warning).ToList();
        var warnings = _checks.Where(c => !c.Ok && c.Warning).ToList();
        var fixable = blocking.Any(c => c.Fix != null);
        SetupButton.IsVisible = fixable;
        SetupBadgeDot.IsVisible = blocking.Count > 0 || warnings.Count > 0;
        SetupBadgeDot.Fill = blocking.Count > 0 ? (fixable ? BrushAmber : BrushRed) : BrushAmber;

        var gameMissing = !Game.Installed();
        QuickFolderBtn.IsVisible = gameMissing;
        AlertFolderBtn.IsVisible = gameMissing;
        var primaryWarn = warnings.FirstOrDefault();
        AlertVerifyBtn.IsVisible = blocking.Count == 0 && primaryWarn?.Fix != null;
        if (primaryWarn?.Fix != null) AlertVerifyBtn.Content = primaryWarn.FixLabel ?? "Verify in Steam";
        AlertDismissBtn.IsVisible = blocking.Count == 0 && warnings.Count > 0 && warnings.All(w => w.DismissItems is { Count: > 0 });

        if (blocking.Count > 0)
        {
            AlertBanner.IsVisible = true;
            AlertBanner.Background = BrushAlertRowBg;
            AlertBanner.BorderBrush = BrushAlertRowBorder;
            AlertAccentBar.Background = BrushRed;
            AlertIconText.Text = "✕";
            AlertIconText.Foreground = BrushRed;
            var summary = Regex.Replace(blocking[0].Text, @"\s*\(\d{1,3}(\.\d{1,3}){3}\)", "");
            var extra = blocking.Count - 1 + warnings.Count;
            AlertSummaryText.Text = extra == 0 ? summary : $"{summary}  (+{extra} more in Setup)";
            ToolTip.SetTip(AlertSummaryText, blocking[0].Text);
        }
        else if (warnings.Count > 0)
        {
            AlertBanner.IsVisible = true;
            AlertBanner.Background = BrushWarnRowBg;
            AlertBanner.BorderBrush = BrushWarnRowBorder;
            AlertAccentBar.Background = BrushAmber;
            AlertIconText.Text = "⚠";
            AlertIconText.Foreground = BrushAmber;
            AlertSummaryText.Text = warnings.Count == 1 ? warnings[0].Text : $"{warnings[0].Text}  (+{warnings.Count - 1} more in Setup)";
            ToolTip.SetTip(AlertSummaryText, string.Join("\n", warnings.Select(w => w.Text)));
        }
        else AlertBanner.IsVisible = false;

        if (blocking.Count == 0 && warnings.Count == 0) SetStatus("Ready to play.", BrushGreen);
        else if (blocking.Count == 0) SetStatus("Ready to play (game file warning, see above).", BrushAmber);
        else if (fixable) SetStatus("Press Set up to configure this PC.", BrushAmber);
        else SetStatus("Finish the steps in Setup, then press Refresh.", BrushRed);

        await ShowOthers();
    }

    void RenderChecklist()
    {
        ChecklistStack.Children.Clear();
        // Missing blockers first, then warnings, then passing checks.
        foreach (var check in _checks.OrderBy(c => c.Ok ? 2 : c.Warning ? 1 : 0))
        {
            var row = new Border
            {
                Background = check.Ok ? BrushOkRowBg : check.Warning ? BrushWarnRowBg : BrushAlertRowBg,
                BorderBrush = check.Ok ? BrushOkRowBorder : check.Warning ? BrushWarnRowBorder : BrushAlertRowBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(10, 4),
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("18,*,Auto") };
            var mark = new TextBlock
            {
                Text = check.Ok ? "✓" : check.Warning ? "⚠" : "✕",
                FontSize = 11.5,
                FontWeight = FontWeight.Bold,
                Foreground = check.Ok ? BrushGreen : check.Warning ? BrushAmber : BrushRed,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var text = new TextBlock
            {
                Text = check.Text,
                FontSize = 12,
                Foreground = check.Ok ? BrushTextSecondary : BrushTextPrimary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0),
            };
            Grid.SetColumn(mark, 0);
            Grid.SetColumn(text, 1);
            grid.Children.Add(mark);
            grid.Children.Add(text);

            if (!check.Ok)
            {
                if (check.Warning && check.Fix != null)
                {
                    var actions = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var verifyBtn = new Button
                    {
                        Content = check.FixLabel ?? "Verify in Steam",
                        Padding = new Thickness(8, 2),
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    verifyBtn.Classes.Add("hg-secondary");
                    verifyBtn.Click += async (_, _) => await RunAction(verifyBtn, check.Fix);
                    actions.Children.Add(verifyBtn);
                    if (check.DismissItems is { Count: > 0 } dismissItems)
                    {
                        var dismissBtn = new Button
                        {
                            Width = 24,
                            Height = 24,
                            Content = new Avalonia.Controls.Shapes.Path
                            {
                                Data = Geometry.Parse("M 0,0 L 8,8 M 8,0 L 0,8"),
                                Stroke = BrushTextSecondary,
                                StrokeThickness = 1.3,
                            },
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        dismissBtn.Classes.Add("win-btn");
                        ToolTip.SetTip(dismissBtn, "Dismiss warning");
                        dismissBtn.Click += (_, _) => ShowDismissOverlay(dismissItems);
                        actions.Children.Add(dismissBtn);
                    }
                    Grid.SetColumn(actions, 2);
                    grid.Children.Add(actions);
                }
                else
                {
                    var tag = new TextBlock
                    {
                        Text = check.Warning ? "WARNING" : check.Fix != null ? "SET UP FIXES" : "MANUAL",
                        FontSize = 10,
                        FontWeight = FontWeight.Bold,
                        LetterSpacing = 1,
                        Foreground = check.Warning ? BrushAmber : check.Fix != null ? BrushGold : BrushTextMuted,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(tag, 2);
                    grid.Children.Add(tag);
                }
            }
            row.Child = grid;
            ChecklistStack.Children.Add(row);
        }
    }

    void SetStatus(string text, IBrush dot)
    {
        StatusDot.Fill = dot;
        StatusMessageText.Text = text;
        StatusMessageText.Foreground = dot == BrushRed ? new SolidColorBrush(Color.Parse("#F5B8B8"))
                                     : dot == BrushGreen ? BrushTextPrimary
                                     : BrushTextSecondary;
        ToolTip.SetTip(StatusMessageText, text);
    }

    // ------------------------------------------------------------------ live roster (wide, zero-scroll)

    async Task ShowOthers()
    {
        var addr = CurrentAddress();
        var status = addr != null ? await Lobby.Status(addr) : null;
        if (status == null)
        {
            _lastRosterSignature = "offline";
            LobbyHeadlineText.Text = "SERVER OFFLINE";
            LobbyHeadlineText.Foreground = BrushTextSecondary;
            LobbySubHeadlineText.Text = "";
            NoticeBanner.IsVisible = false;
            StatReadyPanel.IsVisible = StatMatchPanel.IsVisible = StatIdlePanel.IsVisible = false;
            MatchesSection.IsVisible = QueueSection.IsVisible = false;
            EmptyStateCard.IsVisible = true;
            EmptyTitleText.Text = addr == null ? "No server selected" : "Couldn't reach the server";
            EmptyBodyText.Text = "Press Refresh, or check the server address in Setup.";
            return;
        }

        static IEnumerable<JsonNode> Each(JsonNode of, string key) => (of[key] as JsonArray ?? new()).OfType<JsonNode>();
        static string Str(JsonNode of, string key) => of[key]?.ToString() ?? "";

        var headline = Str(status, "headline");
        var detail = Str(status, "detail");
        var notice = Str(status, "notice");
        NoticeBanner.IsVisible = notice.Length > 0;
        if (notice.Length > 0) NoticeBannerText.Text = notice;

        var matches = Each(status, "matches").Select(m => new MatchEntry(
            Str(m, "title"),
            Str(m, "stage"),
            Each(m, "players").OrderBy(p => Str(p, "team"))
                .Select(p => new MatchPlayer(Str(p, "name"), Str(p, "connection") == "left"))
                .ToList())).ToList();

        var people = Each(status, "people")
            .Select(p => new LobbyPerson(Str(p, "name"), Str(p, "kind"), Str(p, "doing"), (int?)p["minutes"] ?? -1))
            .OrderBy(p => p.Kind == "ready" ? 0 : p.Doing == "In the lobby" ? 1 : 2)
            .ToList();

        int readyCount = people.Count(p => p.Kind == "ready");
        int idleCount = people.Count(p => p.Kind != "ready" && p.Doing == "In the lobby");
        int inMatchCount = matches.Sum(m => m.Players.Count(p => !p.Left));

        var hasCountdown = headline.Contains("Next match", StringComparison.OrdinalIgnoreCase);
        LobbyHeadlineText.Text = (headline.Length > 0 ? headline : inMatchCount + people.Count > 0 ? "LOBBY ACTIVE" : "LOBBY OPEN").ToUpperInvariant();
        LobbyHeadlineText.Foreground = hasCountdown ? BrushGoldBright : BrushTextBright;
        // Strip redundant ready/idle/playing counts from sub-headline since the right-side badges display them cleanly.
        var countdownMatch = Regex.Match(detail, @"Next match in \d+\s*s(?:\s*\([^)]+\))?", RegexOptions.IgnoreCase);
        if (countdownMatch.Success && !hasCountdown)
        {
            LobbySubHeadlineText.Text = $"·  {countdownMatch.Value}";
            LobbySubHeadlineText.Foreground = BrushAmber;
        }
        else
        {
            var cleaned = Regex.Replace(detail, @"\b\d+\s+(ready|idle|playing|practicing)\b[,.\s]*", "", RegexOptions.IgnoreCase).Trim(' ', '.', ',');
            LobbySubHeadlineText.Text = cleaned.Length > 0 && !cleaned.Equals(headline, StringComparison.OrdinalIgnoreCase) ? $"·  {cleaned}" : "";
            LobbySubHeadlineText.Foreground = BrushTextSecondary;
        }

        StatReadyPanel.IsVisible = readyCount > 0;
        StatReadyText.Text = $"{readyCount} Ready";
        StatMatchPanel.IsVisible = inMatchCount > 0;
        StatMatchText.Text = $"{inMatchCount} In Match";
        StatIdlePanel.IsVisible = idleCount > 0;
        StatIdleText.Text = $"{idleCount} Idle";

        var sig = $"{matches.Count}|{string.Join(";", matches.Select(m => $"{m.Title}:{m.Stage}:{string.Join(",", m.Players.Select(p => p.Name + p.Left))}"))}|{string.Join(";", people.Select(p => $"{p.Name}:{p.Kind}:{p.Doing}:{p.Minutes}"))}";
        if (sig == _lastRosterSignature) return;
        _lastRosterSignature = sig;

        // Render active matches side-by-side (horizontal cards, 2-3 columns of players inside each card).
        MatchesGrid.Children.Clear();
        MatchesSection.IsVisible = matches.Count > 0;
        if (matches.Count > 0)
        {
            MatchesGrid.Rows = matches.Count <= 3 ? 1 : 0;
            MatchesGrid.Columns = matches.Count <= 3 ? matches.Count : 3;
            for (int i = 0; i < matches.Count; ++i)
            {
                var card = BuildMatchCard(matches[i], matches.Count == 1 ? 3 : 2);
                card.Margin = new Thickness(i == 0 ? 0 : 10, 0, 0, matches.Count > 3 ? 10 : 0);
                MatchesGrid.Children.Add(card);
            }
        }

        // Render lobby players in a 3-column horizontal card grid (no scrolling needed).
        QueueGrid.Children.Clear();
        QueueSection.IsVisible = people.Count > 0;
        if (people.Count > 0)
        {
            int cols = 3;
            QueueGrid.Columns = cols;
            for (int i = 0; i < people.Count; ++i)
            {
                var card = BuildPersonCard(people[i]);
                card.Margin = new Thickness(i % cols == 0 ? 0 : 8, 0, 0, 8);
                QueueGrid.Children.Add(card);
            }
        }

        EmptyStateCard.IsVisible = matches.Count == 0 && people.Count == 0;
        if (EmptyStateCard.IsVisible)
        {
            EmptyTitleText.Text = "Nobody in the lobby yet";
            EmptyBodyText.Text = "Press Play to launch Highguard and start a queue.";
        }
    }

    static Border BuildMatchCard(MatchEntry match, int playerColumns)
    {
        // Split "Map, Mode" into map title and mode label when comma-separated.
        var parts = match.Title.Split(',', 2, StringSplitOptions.TrimEntries);
        var mapTitle = (parts[0].Length > 0 ? parts[0] : "Match").ToUpperInvariant();
        var modeText = parts.Length > 1 ? parts[1] : "";

        var playerGrid = new UniformGrid { Columns = playerColumns, Margin = new Thickness(12, 8, 12, 10) };
        foreach (var p in match.Players)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(0, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = p.Left ? BrushTextMuted : BrushMatchBlue,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = p.Left ? $"{p.Name} (left)" : p.Name,
                FontSize = 12.5,
                FontWeight = p.Left ? FontWeight.Regular : FontWeight.SemiBold,
                Foreground = p.Left ? BrushTextMuted : BrushTextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            playerGrid.Children.Add(row);
        }

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(12, 9, 12, 8) };
        var titleBlock = new TextBlock { Text = mapTitle, FontSize = 12.5, FontWeight = FontWeight.Bold, LetterSpacing = 1.2, Foreground = BrushTextBright, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(titleBlock, 0);
        header.Children.Add(titleBlock);

        if (modeText.Length > 0)
        {
            var modeBlock = new TextBlock { Text = modeText, FontSize = 11.5, FontWeight = FontWeight.Medium, Foreground = BrushTextSecondary, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(modeBlock, 1);
            header.Children.Add(modeBlock);
        }

        var stageBlock = new TextBlock { Text = match.Stage, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = BrushMatchBlue, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(stageBlock, 3);
        header.Children.Add(stageBlock);

        var body = new StackPanel();
        body.Children.Add(new Border { Height = 2, Background = BrushMatchBlue });
        body.Children.Add(header);
        body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#223845")), Margin = new Thickness(12, 0) });
        if (match.Players.Count > 0)
            body.Children.Add(playerGrid);
        else
            body.Children.Add(new TextBlock
            {
                Text = "Players connecting...",
                FontSize = 12,
                Foreground = BrushTextMuted,
                Margin = new Thickness(12, 10, 12, 12),
            });

        return new Border
        {
            Background = BrushMatchBg,
            BorderBrush = BrushMatchBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = body,
        };
    }

    static Border BuildPersonCard(LobbyPerson person)
    {
        bool ready = person.Kind == "ready";
        bool idle = !ready && person.Doing == "In the lobby";
        var statusLabel = idle ? "Idle"
                        : ready && person.Minutes >= 1 ? $"{person.Doing} · {person.Minutes}m"
                        : person.Doing;

        var bg = ready ? BrushReadyBg : idle ? BrushIdleBg : BrushDimBg;
        var border = ready ? BrushReadyBorder : idle ? BrushIdleBorder : BrushDimBorder;
        var accent = ready ? BrushGreen : idle ? BrushGold : BrushMutedBar;
        var statusFg = ready ? BrushGreen : idle ? BrushAmber : BrushTextMuted;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3,*") };
        var bar = new Border { Background = accent };
        Grid.SetColumn(bar, 0);
        grid.Children.Add(bar);

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(11, 9, 12, 9) };
        var nameBlock = new TextBlock
        {
            Text = person.Name,
            FontSize = 13,
            FontWeight = ready ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = ready || idle ? BrushTextBright : BrushTextSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var statusBlock = new TextBlock
        {
            Text = statusLabel,
            FontSize = 11.5,
            FontWeight = ready ? FontWeight.SemiBold : FontWeight.Regular,
            Foreground = statusFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 170,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(statusBlock, statusLabel);
        Grid.SetColumn(nameBlock, 0);
        Grid.SetColumn(statusBlock, 1);
        content.Children.Add(nameBlock);
        content.Children.Add(statusBlock);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        return new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = grid,
        };
    }

    sealed record MatchPlayer(string Name, bool Left);
    sealed record MatchEntry(string Title, string Stage, List<MatchPlayer> Players);
    sealed record LobbyPerson(string Name, string Kind, string Doing, int Minutes);

    // ------------------------------------------------------------------ actions

    void Remember()
    {
        _settings.HostAddress = CurrentAddress() ?? _settings.HostAddress;
        _settings.Name = (CustomNameBox.Text ?? "").Trim();
        _settings.Key = Settings.PlayerKey();
        _settings.Save();
    }

    async Task RunAction(Control button, Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        _used = true;
        button.IsEnabled = false;
        PlayButton.IsEnabled = false;
        SetupButton.IsEnabled = false;
        try { await work(); }
        catch (UserError e) { _lastError = e.Message; SetStatus(e.Message, BrushRed); }
        catch (Exception e) { _lastError = $"{e.GetType().Name}: {e.Message}"; SetStatus("Something went wrong: " + e.Message, BrushRed); }
        finally
        {
            _busy = false;
            button.IsEnabled = true;
            PlayButton.IsEnabled = true;
            SetupButton.IsEnabled = true;
        }
    }

    async Task FixAll()
    {
        Remember();
        foreach (var check in _checks.Where(c => !c.Ok && !c.Warning && c.Fix != null))
        {
            SetStatus("Setting up: " + check.Text, BrushAmber);
            await check.Fix!();
        }
        await RefreshAll(find: false);
    }

    async void OnServerPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingServers) return;
        if (ServerPicker.SelectedIndex >= 0 && ServerPicker.SelectedIndex < _foundHosts.Count)
        {
            ServerAddressBox.Text = _foundHosts[ServerPicker.SelectedIndex].Address;
            Remember();
            await RefreshAll(find: false);
        }
    }

    async void OnAddressBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_updatingServers) return;
        Remember();
        await RefreshAll(find: false);
    }

    async void OnCustomNameLostFocus(object? sender, RoutedEventArgs e)
    {
        Remember();
        UpdateIdentity();
        await RefreshAll(find: false);
    }

    async void OnRefreshClick(object? sender, RoutedEventArgs e) => await RunAction(RefreshTopBtn, () => RefreshAll(find: true));
    async void OnSetupClick(object? sender, RoutedEventArgs e) => await RunAction(SetupButton, FixAll);
    async void OnVerifySteamClick(object? sender, RoutedEventArgs e) => await RunAction(AlertVerifyBtn, async () =>
    {
        var fix = _checks.FirstOrDefault(c => !c.Ok && c.Warning && c.Fix != null)?.Fix;
        if (fix != null) await fix();
        else Game.VerifyInSteam();
    });

    async void OnPlayClick(object? sender, RoutedEventArgs e) => await RunAction(PlayButton, async () =>
    {
        Remember();
        var address = CurrentAddress() ?? throw new UserError("Pick a server, or type its address in Setup.");
        await RefreshAll(find: false);
        if (_checks.Any(c => !c.Ok && !c.Warning)) await FixAll();
        if (_checks.Any(c => !c.Ok && !c.Warning))
        {
            SetActiveTab(setup: true);
            throw new UserError("Not ready yet: finish the remaining items in Setup.");
        }
        var (id, name) = Steam.Account() is { } steam ? (steam.Id, steam.Name) : ("", (CustomNameBox.Text ?? "").Trim());
        var answer = await Lobby.Tell(address, id, name);
        if (answer == 409)
        {
            SetActiveTab(setup: true);
            throw new UserError($"Someone else already has the name {name}. Type another one in Setup.");
        }
        if (answer != 200) throw new UserError(Lobby.LastTellError.Length > 0 ? $"The server didn't answer ({Lobby.LastTellError})." : "The server didn't answer.");
        string voice = "";
        if (Game.WantsVoice() && (await Lobby.Info(address))?["voice"]?.GetValue<bool>() == true)
        {
            var vc = VoiceAddress.KeepCode();
            voice = vc switch
            {
                0 => " Voice chat is on.",
                -1 => " Voice chat is off (Windows permission prompt declined).",
                Program.ExitHostsDenied => " Voice chat is off (hosts file blocked by antivirus or Read-only).",
                _ => " Voice chat is off (setup failed).",
            };
        }
        var how = Game.HowItStarts();
        Game.Start();
        _lastError = "";
        SetStatus($"Starting Highguard {how} as {name}.{voice} In game you can invite others or press Play.", BrushGreen);
    });

    async void OnCopyDebugClick(object? sender, RoutedEventArgs e)
    {
        static string Scrub(string text)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(home) ? text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase) : text;
        }
        var addr = CurrentAddress() ?? "(none)";
        var ours = Hosts.Ours();
        var hostsState = ours == null ? "none" : ours == addr ? "matches server" : "points to another address";
        var gameKind = Game.SteamFolder() != null ? "Steam" : Game.ChosenFolder() != null ? "Custom folder" : "Not found";
        var lines = new List<string>
        {
            $"HighguardConnect {(VersionLabel() is { Length: > 0 } v ? v : "dev")} | {Environment.OSVersion}",
            $"Voice: {(Game.WantsVoice() ? "on" : "off")} | Steam: {(Steam.Account() != null ? "detected" : "not detected")} | Game: {gameKind} | Hosts: {hostsState}",
        };
        if (Listed.LastFailed) lines.Add($"GitHub check: failed ({Listed.LastError})");
        if (Lobby.LastReachError.Length > 0) lines.Add($"HTTPS check: {Lobby.LastReachError}");
        if (_lastError.Length > 0) lines.Add($"Last error: {Scrub(_lastError)}");
        lines.Add("Checks:");
        foreach (var c in _checks)
        {
            var tag = c.Ok ? "OK" : c.Warning ? "WARN" : "FAIL";
            var text = c.Text.StartsWith("Signed in to Steam as ", StringComparison.Ordinal) ? "Signed in to Steam" : Scrub(c.Text);
            lines.Add($"- [{tag}] {text}");
        }
        var report = string.Join("\n", lines);
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip != null)
        {
            await clip.SetTextAsync(report);
            SetStatus("Debug info copied to clipboard. Paste it in Discord if you need help.", BrushGreen);
            CopyDebugBtn.Content = "Copied!";
            await Task.Delay(2000);
            CopyDebugBtn.Content = "Copy debug info";
        }
    }

    async void OnGameFolderClick(object? sender, RoutedEventArgs e) => await RunAction(GameFolderBtn, async () =>
    {
        var initial = Game.Folder() ?? (_settings.GameFolder.Length > 0 ? _settings.GameFolder : null);
        var startLocation = initial != null && Directory.Exists(initial)
            ? await StorageProvider.TryGetFolderFromPathAsync(initial)
            : null;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the folder Highguard is in",
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
        });
        if (picked.Count == 0) return;
        var selectedPath = picked[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selectedPath)) return;
        var folder = Game.Usable(selectedPath)
                     ?? throw new UserError($"No Highguard in {selectedPath}. It needs start_protected_game.exe or HighguardClient-Win64-Shipping.exe (in Highguard\\Binaries\\Win64), and Highguard\\Content\\Paks.");
        _settings.GameFolder = folder;
        _settings.Save();
        await RefreshAll(find: false);
        SetStatus(Game.SteamFolder() != null
            ? $"Remembered {folder}. Steam's install is found too, so Play starts through Steam."
            : $"Using Highguard in {folder}. Play starts it {Game.HowItStarts()} (Steam still has to run).", BrushGreen);
    });

    async void OnRemoveSetupClick(object? sender, RoutedEventArgs e) => await RunAction(RemoveSetupBtn, async () =>
    {
        SetStatus("Windows will ask for permission once.", BrushAmber);
        var code = await Task.Run(() => Program.AsAdminCode("undo"));
        await RefreshAll(find: false);
        if (code == 0)
        {
            _lastError = "";
            SetStatus("Setup removed. Highguard on this PC is back to normal.", BrushGold);
        }
        else
        {
            var msg = code == -1 ? "Nothing was removed (Windows permission was declined)." : Program.ExplainAdminError(code);
            _lastError = msg;
            SetStatus(msg, BrushRed);
        }
    });
}
