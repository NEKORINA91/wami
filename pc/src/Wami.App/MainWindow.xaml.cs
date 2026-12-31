using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Wami.Shared;

namespace Wami.App;

public partial class MainWindow : Window
{
    private const int GraphSeconds = 120;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Queue<(long Down, long Up)> _graph = new();
    private readonly ObservableCollection<LiveRow> _liveRows = new();
    private bool _creatingPin;
    private bool _busy;
    private bool _menuOpen;
    private LiveRow? _menuTarget;
    private string _view = "Live";
    private string _period = "today";
    private int _hoursRange = 7;
    private int _lastDrops = -1;
    private LinkState _lastState = LinkState.Unknown;
    private DateTime _lastHistoryRefresh = DateTime.MinValue;
    private DateTime _lastSlowRefresh = DateTime.MinValue;
    private HashSet<string> _paused = new(StringComparer.OrdinalIgnoreCase);
    private LiveSnapshot? _lastLive;
    private WamiSettings? _settings;
    private string? _switching;          // profile id being switched to (spinner)
    private string _profileButtonsKey = "";

    // Header "Who ate my internet? <answer>" - the answer retypes itself when it changes.
    private readonly DispatcherTimer _typeTimer = new() { Interval = TimeSpan.FromMilliseconds(55) };
    private string _headTarget = "";
    private string _headPending = "";
    private int _headPendingTicks;
    private int _headShown;
    private string? _selectedProfile;    // Profiles page selection

    public MainWindow()
    {
        InitializeComponent();
        LiveList.ItemsSource = _liveRows;
        _timer.Tick += async (_, _) => await TickAsync();
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Loaded += async (_, _) => await CheckEngineAsync();
        Closed += (_, _) => { _timer.Stop(); _typeTimer.Stop(); Theme.Changed -= UpdateThemeIcon; };
        _typeTimer.Tick += (_, _) => TypeStep();
        ShowHeadline("checking...");
        Theme.Changed += UpdateThemeIcon;
        LiveList.ContextMenu.Closed += (_, _) => _menuOpen = false;
        UpdateThemeIcon();
        AboutVersion.Text = "Who Ate My Internet · version " +
            (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.3.0") +
            " · pre-beta: still being built, things may change or break";
    }

    private static bool Animations => SystemParameters.ClientAreaAnimation;

    /// <summary>Moon/sun slider + the little planet: night shows the snowy side, day turns it to sakura.</summary>
    private void UpdateThemeIcon()
    {
        var dark = Theme.IsDark;
        MoonIcon.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        SunIcon.Visibility = dark ? Visibility.Collapsed : Visibility.Visible;
        Stars.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        ThemeButton.ToolTip = dark ? "Switch to day (sakura)" : "Switch to night (snow)";

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        var knob = new DoubleAnimation(dark ? 0 : 38, Animations ? TimeSpan.FromMilliseconds(450) : TimeSpan.Zero) { EasingFunction = ease };
        var spin = new DoubleAnimation(dark ? 0 : 180, Animations ? TimeSpan.FromMilliseconds(1300) : TimeSpan.Zero) { EasingFunction = ease };
        KnobMove.BeginAnimation(TranslateTransform.XProperty, knob);
        PlanetSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
    }

    /// <summary>Asks the header for a new answer. It only retypes once the same answer
    /// has shown for 3 ticks in a row, so it doesn't flicker between two busy apps.</summary>
    private void SetHeadline(string text)
    {
        if (text == _headTarget) { _headPending = ""; return; }
        if (text != _headPending) { _headPending = text; _headPendingTicks = 1; return; }
        if (++_headPendingTicks >= 3) ShowHeadline(text);
    }

    /// <summary>Shows an answer right away (typed out letter by letter if Windows animations are on).</summary>
    private void ShowHeadline(string text)
    {
        _headPending = "";
        _headTarget = text;
        if (!Animations)
        {
            _typeTimer.Stop();
            _headShown = text.Length;
            TypedRun.Text = text;
            return;
        }
        _headShown = 0;
        TypedRun.Text = "";
        _typeTimer.Start();
    }

    private void TypeStep()
    {
        if (_headShown >= _headTarget.Length) { _typeTimer.Stop(); return; }
        _headShown++;
        TypedRun.Text = _headTarget.Substring(0, _headShown);
    }

    /// <summary>The header's answer: the active profile, or the app using the most right now.</summary>
    private static string HeadlineFor(LiveSnapshot live)
    {
        if (live.Profile != null) return $"{live.ProfileName} mode is on";
        var top = live.Apps.OrderByDescending(a => a.DownBps + a.UpBps).FirstOrDefault();
        return top != null && top.DownBps + top.UpBps >= 50 * 1024 ? top.App : "nobody, all calm";
    }

    private void Theme_Click(object sender, RoutedEventArgs e) => Theme.Toggle();

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is string url && url.StartsWith("https://", StringComparison.Ordinal)) OpenUrl(url);
    }

    // ================= lock screen =================

    private async Task CheckEngineAsync()
    {
        SetLockMessage("", false);
        RetryButton.Visibility = Visibility.Collapsed;
        StartEngineButton.Visibility = Visibility.Collapsed;

        var r = await App.Engine.SendAsync(Cmd.Hello);
        if (!r.Ok && r.Error == EngineClient.ImpostorError)
        {
            ShowImpostorWarning();
            return;
        }
        if (!r.Ok)
        {
            // Engine not running (e.g. after "Quit WAMI completely"): start it ourselves, no admin needed.
            UnlockButton.IsEnabled = false;
            SetLockMessage("Starting WAMI...", false);
            var started = await Task.Run(() => EngineService.TryStart());
            if (started is EngineService.Result.Running or EngineService.Result.Started)
                r = await WaitForEngineAsync();

            if (!r.Ok)
            {
                if (r.Error == EngineClient.ImpostorError) ShowImpostorWarning();
                else ShowEngineProblem(started);
                return;
            }
        }

        SetLockMessage("", false);
        UnlockButton.IsEnabled = true;
        var hello = r.As<HelloInfo>()!;
        _creatingPin = !hello.HasPin;
        LockTitle.Text = _creatingPin ? "Create your owner PIN" : "Enter your owner PIN";
        LockHint.Text = _creatingPin
            ? "First time here. This PIN makes you the owner: only you can see the dashboard and change anything. 6+ characters, nothing too easy like 123456."
            : "Only the owner can see the dashboard or change anything.";
        PinConfirmBox.Visibility = PinConfirmLabel.Visibility = _creatingPin ? Visibility.Visible : Visibility.Collapsed;
        UnlockButton.Content = _creatingPin ? "Create PIN" : "Unlock";

        if (App.Engine.Unlocked) ShowDash();
        else PinBox.Focus();
    }

    /// <summary>Waits up to ~20 s for a freshly started engine to answer.</summary>
    private static async Task<Response> WaitForEngineAsync()
    {
        Response r = Response.Fail("not started");
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            r = await App.Engine.SendAsync(Cmd.Hello);
            if (r.Ok) break;
        }
        return r;
    }

    /// <summary>Audit H-1: something else is answering on WAMI's pipe. Nothing was sent.</summary>
    private void ShowImpostorWarning()
    {
        UnlockButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Visible;
        StartEngineButton.Visibility = Visibility.Collapsed;
        SetLockMessage(EngineClient.ImpostorError, true);
    }

    private void ShowEngineProblem(EngineService.Result result)
    {
        RetryButton.Visibility = Visibility.Visible;
        switch (result)
        {
            case EngineService.Result.Disabled:
                SetLockMessage("WAMI was switched off with Emergency stop. Turn it back on when you're ready (Windows asks for admin).", true);
                StartEngineButton.Content = "Turn WAMI back on";
                StartEngineButton.Visibility = Visibility.Visible;
                break;
            case EngineService.Result.NeedsAdmin:
                SetLockMessage("WAMI needs your OK to start this once (Windows asks for admin). Reinstalling WAMI removes this step.", true);
                StartEngineButton.Content = "Start WAMI";
                StartEngineButton.Visibility = Visibility.Visible;
                break;
            case EngineService.Result.NotInstalled:
                SetLockMessage("WAMI's engine isn't installed on this PC. Run the WAMI installer.", true);
                break;
            default:
                SetLockMessage("WAMI's engine didn't start. Try again, or start it with admin.", true);
                StartEngineButton.Content = "Start WAMI";
                StartEngineButton.Visibility = Visibility.Visible;
                break;
        }
    }

    private void SetLockMessage(string text, bool problem)
    {
        LockError.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Bad" : "Muted");
        LockError.Text = text;
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await CheckEngineAsync();

    private async void StartEngine_Click(object sender, RoutedEventArgs e)
    {
        StartEngineButton.IsEnabled = false;
        SetLockMessage("Starting WAMI...", false);
        var started = await Task.Run(() => App.StartEngine());
        StartEngineButton.IsEnabled = true;
        if (!started) { SetLockMessage("Not started (the admin prompt was cancelled).", true); return; }
        await Task.Delay(1500);
        await CheckEngineAsync();
    }

    private void PinBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) UnlockButton_Click(sender, e);
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        SetLockMessage("", false);
        var pin = PinBox.Password;
        if (_creatingPin && pin != PinConfirmBox.Password)
        {
            SetLockMessage("The two PINs don't match.", true);
            return;
        }

        UnlockButton.IsEnabled = false;
        var r = await App.Engine.SendAsync(_creatingPin ? Cmd.SetPin : Cmd.Unlock, "pin", pin);
        UnlockButton.IsEnabled = true;
        PinBox.Clear();
        PinConfirmBox.Clear();

        if (!r.Ok) { SetLockMessage(r.Error ?? "Wrong PIN.", true); return; }
        var unlocked = r.As<UnlockResult>()!;
        App.Engine.Token = unlocked.Token;
        _creatingPin = false;
        ShowDash();
        if (unlocked.WeakPin && Application.Current is App app)
            app.Notify("Please choose a longer PIN", "Your PIN is shorter than 6 characters. Change it in Settings -> Change owner PIN.");
    }

    public void ShowLock()
    {
        _timer.Stop();
        DashPanel.Visibility = Visibility.Collapsed;
        LockPanel.Visibility = Visibility.Visible;
        _ = CheckEngineAsync();
    }

    private void ShowDash()
    {
        LockPanel.Visibility = Visibility.Collapsed;
        DashPanel.Visibility = Visibility.Visible;
        ShowView(_view);
        _timer.Start();
        _ = LoadSettingsAsync();
        _ = TickAsync();
    }

    private async void Lock_Click(object sender, RoutedEventArgs e)
    {
        await App.Engine.SendAsync(Cmd.Lock);
        App.Engine.Token = null;
        ShowLock();
    }

    private void Quit_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app) app.QuitCompletely();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // Don't refresh while minimized, and give memory back: saves RAM/CPU while you game.
        if (WindowState == WindowState.Minimized)
        {
            _timer.Stop();
            App.TrimMemory();
        }
        else if (App.Engine.Unlocked && DashPanel.Visibility == Visibility.Visible) _timer.Start();
    }

    // ================= live refresh =================

    private async Task TickAsync()
    {
        if (_busy || !IsVisible) return;
        _busy = true;
        try
        {
            var r = await App.Engine.SendAsync(Cmd.Live);
            if (!r.Ok)
            {
                if (!App.Engine.Unlocked) { ShowLock(); return; }
                StatusText.Text = "Can't reach the engine";
                SubStatus.Text = "";
                StatusDot.SetResourceReference(Shape.FillProperty, "Bad");
                return;
            }

            var live = r.As<LiveSnapshot>()!;
            _lastLive = live;
            App.ActiveProfile = live.Profile;
            UpdateHeader(live);
            UpdateGraph(live);
            UpdateProfileButtons();
            if (_view == "Live" && !_menuOpen) UpdateLiveLists(live);
            if (_view == "Tools") ToolsTick();

            if (DateTime.UtcNow - _lastSlowRefresh > TimeSpan.FromSeconds(30))
            {
                _lastSlowRefresh = DateTime.UtcNow;
                await RefreshTodayAsync();
                if (_view != "Profiles") await LoadSettingsAsync(); // keeps profile names fresh for buttons + tray
            }

            if ((_view == "History" || _view == "Hours" || _view == "Drops")
                && DateTime.UtcNow - _lastHistoryRefresh > TimeSpan.FromSeconds(30))
                await RefreshViewAsync();
        }
        finally { _busy = false; }
    }

    private void UpdateHeader(LiveSnapshot live)
    {
        StatusText.Text = Format.State(live.Probe);
        StatusDot.SetResourceReference(Shape.FillProperty, live.Probe.State switch
        {
            LinkState.Online => "Good",
            LinkState.Unknown => "Muted",
            _ => "Bad",
        });

        var sub = new List<string>();
        if (live.Probe.HotspotLatencyMs is int hs) sub.Add($"phone {hs} ms");
        sub.Add($"{live.Probe.DropsToday} drops today");
        if (!live.PerAppAvailable) sub.Add("per-app tracking OFF");
        SubStatus.Text = "· " + string.Join(" · ", sub);

        if (_switching == null) SetHeadline(HeadlineFor(live));

        DownText.Text = Format.Speed(live.DownBps);
        UpText.Text = Format.Speed(live.UpBps);

        if (_switching == null && !live.PerAppAvailable)
        {
            ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            ProfileStatus.Text = "Per-app tracking is off, so profiles can't block apps right now. Quit WAMI and open it again, or restart the PC.";
        }
        else if (_switching == null)
        {
            ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, live.Profile == null ? "Muted" : "Good");
            ProfileStatus.Text = live.Profile == null
                ? "Normal - every app can use the internet."
                : $"{live.ProfileName} is on" + (live.WindowsSlowed ? " · Windows Update slowed" : "");
        }

        // Tray message when the connection breaks / comes back.
        if (Application.Current is App app)
        {
            if (_lastDrops >= 0 && live.Probe.DropsToday > _lastDrops)
                app.Notify("Internet dropped", Format.State(live.Probe));
            if (_lastState is LinkState.CarrierProblem or LinkState.HotspotProblem && live.Probe.State == LinkState.Online)
                app.Notify("Back online", Format.State(live.Probe));
        }
        _lastDrops = live.Probe.DropsToday;
        _lastState = live.Probe.State;
    }

    private async Task RefreshTodayAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.Usage, new Dictionary<string, string>
        {
            ["from"] = new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds().ToString(),
            ["to"] = DateTimeOffset.Now.ToUnixTimeSeconds().ToString(),
        });
        if (r.Ok) TodayText.Text = Format.Bytes((r.As<List<UsageRow>>() ?? new()).Sum(x => x.Down + x.Up));
    }

    private void UpdateGraph(LiveSnapshot live)
    {
        _graph.Enqueue((live.DownBps, live.UpBps));
        while (_graph.Count > GraphSeconds) _graph.Dequeue();
        DrawGraph();
    }

    private void GraphCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawGraph();

    private void DrawGraph()
    {
        var w = GraphCanvas.ActualWidth;
        var h = GraphCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var max = Math.Max(_graph.Count == 0 ? 0 : _graph.Max(p => Math.Max(p.Down, p.Up)), 64 * 1024);
        GraphMax.Text = "max " + Format.Speed(max);

        var down = new PointCollection();
        var up = new PointCollection();
        var step = w / (GraphSeconds - 1);
        var x = w - (_graph.Count - 1) * step;
        foreach (var (d, u) in _graph)
        {
            down.Add(new Point(x, h - h * d / max));
            up.Add(new Point(x, h - h * u / max));
            x += step;
        }
        DownLine.Points = down;
        UpLine.Points = up;
    }

    private void UpdateLiveLists(LiveSnapshot live)
    {
        _paused = new HashSet<string>(live.Paused, StringComparer.OrdinalIgnoreCase);
        var blocked = new HashSet<string>(live.BlockedNow, StringComparer.OrdinalIgnoreCase);

        var rows = live.Apps.Select(a => new LiveRow
        {
            App = a.App,
            Path = a.Path,
            Down = Format.Speed(a.DownBps),
            Up = Format.Speed(a.UpBps),
            Status = a.Path != null && _paused.Contains(a.Path) ? "Paused by you"
                   : a.Path != null && blocked.Contains(a.Path) ? "Blocked by profile"
                   : live.Profile != null ? "Allowed" : "",
            ActionText = a.Path != null && _paused.Contains(a.Path) ? "Unpause" : "Pause",
            CanAct = a.Path != null,
        }).ToList();

        // Update in place so the list doesn't jump around every second.
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < _liveRows.Count) _liveRows[i] = rows[i];
            else _liveRows.Add(rows[i]);
        }
        while (_liveRows.Count > rows.Count) _liveRows.RemoveAt(_liveRows.Count - 1);

        BlockedStrip.Visibility = live.Profile != null && live.BlockedNow.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BlockedTitle.Text = "Blocked right now - something not working?";
        BlockedList.ItemsSource = live.BlockedNow
            .Select(p => new LiveRow { App = AppCatalog.FriendlyName(p), Path = p })
            .ToList();

        PausedList.ItemsSource = live.Paused.Select(p => new LiveRow { App = AppCatalog.FriendlyName(p), Path = p }).ToList();
        PausedTitle.Visibility = live.Paused.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================= profile switching (with spinner) =================

    private void UpdateProfileButtons()
    {
        var profiles = _settings?.Profiles ?? App.KnownProfiles;
        var active = _lastLive?.Profile;
        var items = new List<ProfileButtonVm> { new("off", "Normal", active == null && _switching == null, _switching == "off", _switching == null) };
        items.AddRange(profiles.Select(p => new ProfileButtonVm(p.Id, p.Name, active == p.Id && _switching == null, _switching == p.Id, _switching == null)));

        // Only rebuild when something changed, so hover states and the spinner don't restart every second.
        var key = string.Join("|", items.Select(i => $"{i.Id}:{i.Name}:{i.IsActive}:{i.IsBusy}:{i.Enabled}"));
        if (key == _profileButtonsKey) return;
        _profileButtonsKey = key;
        ProfileButtons.ItemsSource = items;
    }

    private async void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string id || _switching != null) return;
        if ((id == "off" && _lastLive?.Profile == null) || id == _lastLive?.Profile) return;
        await SwitchProfileAsync(id);
    }

    private async Task SwitchProfileAsync(string id)
    {
        var name = id == "off" ? "Normal" : (_settings?.Find(id)?.Name ?? "profile");
        _switching = id;
        ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        ProfileStatus.Text = id == "off" ? "Going back to Normal... lifting blocks" : $"Turning on {name}... setting up blocks";
        ShowHeadline("hold on...");
        UpdateProfileButtons();

        var r = await App.Engine.SendAsync(Cmd.SetMode, "profile", id);

        _switching = null;
        if (!r.Ok)
        {
            ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            ProfileStatus.Text = r.Error ?? "Couldn't switch.";
        }
        await TickAsync();
        if (r.Ok)
        {
            ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, "Good");
            ProfileStatus.Text = id == "off" ? "✓ Back to normal - everything allowed." : $"✓ {name} is on";
        }
        UpdateProfileButtons();
    }

    // ================= live actions =================

    private async void PauseToggle_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string path) return;
        var pausing = !_paused.Contains(path);
        var r = await App.Engine.SendAsync(pausing ? Cmd.Pause : Cmd.Unpause, "path", path);
        if (!r.Ok) MessageBox.Show(this, r.Error, "WAMI");
        await TickAsync();
    }

    private async void Unpause_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string path) return;
        await App.Engine.SendAsync(Cmd.Unpause, "path", path);
        await TickAsync();
    }

    /// <summary>"Allow" on an app the active profile blocked: adds it to that profile, which unblocks it now.</summary>
    private async void AllowBlocked_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string path || _lastLive?.Profile is not string id) return;
        await AddEntriesAsync(id, new[] { AllowRules.EntryForExe(path) });
        await TickAsync();
    }

    private void LiveList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuTarget = LiveList.SelectedItem as LiveRow;
        if (_menuTarget?.Path == null) { e.Handled = true; return; }
        AllowActiveMenu.IsEnabled = _lastLive?.Profile != null;
        AllowActiveMenu.Header = _lastLive?.ProfileName is string n ? $"Allow in {n} (active)" : "Allow in the active profile";
        _menuOpen = true;
    }

    private async void AllowActive_Click(object sender, RoutedEventArgs e) => await AllowMenuTargetAsync(_lastLive?.Profile);
    private async void AllowStream_Click(object sender, RoutedEventArgs e) => await AllowMenuTargetAsync("stream");
    private async void AllowCall_Click(object sender, RoutedEventArgs e) => await AllowMenuTargetAsync("call");

    private async Task AllowMenuTargetAsync(string? profileId)
    {
        var target = _menuTarget;
        _menuOpen = false;
        if (target?.Path == null || profileId == null) return;
        await AddEntriesAsync(profileId, new[] { AllowRules.EntryForExe(target.Path) });
        await TickAsync();
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        _menuOpen = false;
        if (_menuTarget?.Path is string p) Clipboard.SetText(p);
    }

    // ================= views =================

    private async void Nav_Click(object sender, RoutedEventArgs e)
    {
        ShowView((string)((Button)sender).Tag);
        await RefreshViewAsync();
    }

    private void ShowView(string view)
    {
        _view = view;
        LiveView.Visibility = view == "Live" ? Visibility.Visible : Visibility.Collapsed;
        HistoryView.Visibility = view == "History" ? Visibility.Visible : Visibility.Collapsed;
        HoursView.Visibility = view == "Hours" ? Visibility.Visible : Visibility.Collapsed;
        DropsView.Visibility = view == "Drops" ? Visibility.Visible : Visibility.Collapsed;
        ProfilesView.Visibility = view == "Profiles" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = view == "About" ? Visibility.Visible : Visibility.Collapsed;
        ToolsView.Visibility = view == "Tools" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var b in new[] { NavLive, NavHistory, NavHours, NavDrops, NavTools, NavProfiles, NavSettings, NavAbout })
        {
            var on = (string)b.Tag == view;
            b.SetResourceReference(BackgroundProperty, on ? "Accent" : "Panel");
            b.SetResourceReference(ForegroundProperty, on ? "AccentText" : "Text");
        }
    }

    private async Task RefreshViewAsync()
    {
        _lastHistoryRefresh = DateTime.UtcNow;
        switch (_view)
        {
            case "History": await LoadUsageAsync(); await LoadDaysAsync(); break;
            case "Hours": await LoadHoursAsync(); break;
            case "Drops": await LoadDropsAsync(); break;
            case "Profiles": await LoadSettingsAsync(); break;
            case "Settings": await LoadSettingsAsync(); break;
            case "Tools": await RefreshToolsAsync(); break;
        }
    }

    private async void Period_Click(object sender, RoutedEventArgs e)
    {
        _period = (string)((Button)sender).Tag;
        await LoadUsageAsync();
    }

    private async Task LoadUsageAsync()
    {
        var now = DateTimeOffset.Now;
        var today = new DateTimeOffset(DateTime.Today);
        var (from, to, label) = _period switch
        {
            "yesterday" => (today.AddDays(-1), today, "Yesterday"),
            "7" => (now.AddDays(-7), now, "Last 7 days"),
            "30" => (now.AddDays(-30), now, "Last 30 days"),
            _ => (today, now, "Today"),
        };

        var r = await App.Engine.SendAsync(Cmd.Usage, new Dictionary<string, string>
        {
            ["from"] = from.ToUnixTimeSeconds().ToString(),
            ["to"] = to.ToUnixTimeSeconds().ToString(),
        });
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }

        var rows = r.As<List<UsageRow>>() ?? new();
        var total = rows.Sum(x => x.Down + x.Up);
        var top = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(x => x.Down + x.Up));
        UsageTotal.Text = $"{label}: {Format.Bytes(total)} in total";
        UsageList.ItemsSource = rows.Select(x => new UsageVm
        {
            App = x.App,
            Down = Format.Bytes(x.Down),
            Up = Format.Bytes(x.Up),
            Total = Format.Bytes(x.Down + x.Up),
            Bar = 150.0 * (x.Down + x.Up) / top,
            Percent = total > 0 ? $"{100.0 * (x.Down + x.Up) / total:0.#}%" : "",
        }).ToList();
    }

    private async Task LoadDaysAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.Daily, "days", "30");
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }
        DaysList.ItemsSource = (r.As<List<DayRow>>() ?? new()).Select(d => new DayVm
        {
            Day = DateTime.TryParseExact(d.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var dt)
                ? dt.ToString("ddd dd MMM") : d.Date,
            Down = Format.Bytes(d.Down),
            Up = Format.Bytes(d.Up),
            Total = Format.Bytes(d.Down + d.Up),
            Drops = d.Drops.ToString(),
            Ping = d.AvgLatencyMs is double p ? $"{p:0} ms" : "-",
        }).ToList();
    }

    private async void HoursRange_Click(object sender, RoutedEventArgs e)
    {
        _hoursRange = int.Parse((string)((Button)sender).Tag);
        await LoadHoursAsync();
    }

    private async Task LoadHoursAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.Hourly, "days", _hoursRange.ToString());
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }
        var rows = r.As<List<HourRow>>() ?? new();
        if (rows.Count == 0) return;
        var maxPing = Math.Max(1, rows.Max(h => h.AvgLatencyMs ?? 0));
        var good = (Brush)FindResource("Good");
        var warn = (Brush)FindResource("Warn");
        var bad = (Brush)FindResource("Bad");

        HoursList.ItemsSource = rows.Select(h => new HourVm
        {
            Hour = $"{h.Hour:00}:00 - {(h.Hour + 1) % 24:00}:00",
            Ping = h.AvgLatencyMs is double p ? $"{p:0} ms" : "no data",
            Bar = 160.0 * (h.AvgLatencyMs ?? 0) / maxPing,
            BarColor = h.AvgLatencyMs is double v ? (v / maxPing > 0.75 ? bad : v / maxPing > 0.5 ? warn : good) : good,
            Loss = $"{h.LossPercent:0.#}%",
            Drops = h.Drops.ToString(),
            Data = Format.Bytes(h.Down + h.Up),
        }).ToList();

        var withData = rows.Where(h => h.AvgLatencyMs != null).ToList();
        if (withData.Count < 3)
        {
            HoursSummary.Text = "Not enough history yet - leave WAMI running for a day or two.";
            return;
        }
        double Score(HourRow h) => (h.AvgLatencyMs ?? 0) + h.LossPercent * 20 + h.Drops * 50;
        var worst = withData.OrderByDescending(Score).First();
        var best = withData.OrderBy(Score).First();
        HoursSummary.Text = $"Busiest / worst time: {worst.Hour:00}:00-{(worst.Hour + 1) % 24:00}:00.  " +
                            $"Best time: {best.Hour:00}:00-{(best.Hour + 1) % 24:00}:00 (good for big downloads).";
    }

    private async Task LoadDropsAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.Drops, "days", "30");
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        DropsList.ItemsSource = (r.As<List<DropRow>>() ?? new()).Select(d => new DropVm
        {
            Started = Format.Local(d.StartUtc),
            Lasted = d.EndUtc is long end
                ? Format.Duration(TimeSpan.FromSeconds(end - d.StartUtc))
                : "still down (" + Format.Duration(TimeSpan.FromSeconds(now - d.StartUtc)) + ")",
            Where = Format.Where(d.Kind),
        }).ToList();
    }

    // ================= settings + profiles =================

    private async Task LoadSettingsAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.GetSettings);
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }
        ApplySettings(r.As<WamiSettings>()!);
    }

    private void ApplySettings(WamiSettings s)
    {
        _settings = s;
        App.KnownProfiles = s.Profiles;
        WuCapBox.Text = s.WindowsUpdateCapKBps.ToString();
        ProbeBox.Text = s.ProbeIntervalSeconds.ToString();
        KeepDaysBox.Text = s.KeepDays.ToString();
        UpdateProfileButtons();
        ShowProfilesPage();
    }

    private void ShowProfilesPage()
    {
        if (_settings == null) return;
        if (_selectedProfile == null || _settings.Find(_selectedProfile) == null)
            _selectedProfile = _settings.Profiles.FirstOrDefault()?.Id;

        ProfileCards.ItemsSource = _settings.Profiles.Select(p => new ProfileCardVm
        {
            Id = p.Id,
            Name = p.Name + (p.Id == _lastLive?.Profile ? "  · on" : ""),
            Sub = (p.BuiltIn ? "Default" : "Custom") + $" · {p.Allow.Count} app{(p.Allow.Count == 1 ? "" : "s")}",
            IsSelected = p.Id == _selectedProfile,
        }).ToList();

        var sel = _settings.Find(_selectedProfile);
        if (sel == null) return;
        if (!ProfileNameBox.IsKeyboardFocusWithin) ProfileNameBox.Text = sel.Name;
        ProfileKind.Text = sel.BuiltIn ? "Default - you can rename it" : "Custom profile";
        ProfileAppsTitle.Text = $"Allowed apps ({sel.Allow.Count})";
        ProfileApps.ItemsSource = sel.Allow.Select(e => new EntryVm(e)).ToList();
        ProfileEmpty.Visibility = sel.Allow.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteProfileButton.Visibility = sel.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
        SwitchToProfileButton.Content = sel.Id == _lastLive?.Profile ? "On now - back to Normal" : "Switch to this profile";
    }

    private void ProfileCard_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string id) return;
        _selectedProfile = id;
        ProfilesMsg.Text = "";
        ProfileNameBox.Text = _settings?.Find(id)?.Name ?? "";
        ShowProfilesPage();
    }

    private async void NewProfile_Click(object sender, RoutedEventArgs e) => await CreateProfileAsync();

    private async void NewProfileFromLive_Click(object sender, RoutedEventArgs e)
    {
        ShowView("Profiles");
        await CreateProfileAsync();
    }

    private async Task CreateProfileAsync()
    {
        var r = await App.Engine.SendAsync(Cmd.GetSettings);
        if (!r.Ok) { ShowProfilesMsg(r.Error, false); return; }
        var s = r.As<WamiSettings>()!;
        if (s.Profiles.Count >= WamiSettings.MaxProfiles)
        {
            ShowProfilesMsg($"You can have up to {WamiSettings.MaxProfiles} profiles.", false);
            return;
        }
        var name = "My profile";
        for (var i = 2; s.Profiles.Any(p => p.Name == name); i++) name = $"My profile {i}";
        var id = "p" + Guid.NewGuid().ToString("N")[..10];
        s.Profiles.Add(new Profile { Id = id, Name = name });
        _selectedProfile = id;
        if (await SaveAsync(s, $"Created \"{name}\" - give it a name and add apps."))
        {
            ProfileNameBox.Text = name;
            ProfileNameBox.Focus();
            ProfileNameBox.SelectAll();
        }
    }

    private async void ProfileName_LostFocus(object sender, RoutedEventArgs e) => await RenameSelectedAsync();

    private async void ProfileName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await RenameSelectedAsync();
    }

    private async Task RenameSelectedAsync()
    {
        var name = ProfileNameBox.Text.Trim();
        var sel = _settings?.Find(_selectedProfile);
        if (_settings == null || sel == null || name.Length == 0 || name == sel.Name) return;
        sel.Name = name;
        await SaveAsync(_settings, $"Renamed to \"{name}\".");
    }

    private async void AddApps_Click(object sender, RoutedEventArgs e)
    {
        var sel = _settings?.Find(_selectedProfile);
        if (sel == null) return;
        var picker = new AppPicker($"Add apps & games to {sel.Name}", _lastLive?.BlockedNow ?? new List<string>()) { Owner = this };
        if (picker.ShowDialog() == true) await AddEntriesAsync(sel.Id, picker.Picked);
    }

    private async void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        var sel = _settings?.Find(_selectedProfile);
        if (_settings == null || sel == null || ((Button)sender).Tag is not string entry) return;
        sel.Allow.RemoveAll(x => string.Equals(x, entry, StringComparison.OrdinalIgnoreCase));
        await SaveAsync(_settings, $"Removed {AllowRules.Title(entry)}.");
    }

    private async void SwitchToProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProfile == null) return;
        await SwitchProfileAsync(_selectedProfile == _lastLive?.Profile ? "off" : _selectedProfile);
        ShowProfilesPage();
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        var sel = _settings?.Find(_selectedProfile);
        if (_settings == null || sel == null || sel.BuiltIn) return;
        if (MessageBox.Show(this, $"Delete the profile \"{sel.Name}\"?" +
                (sel.Id == _lastLive?.Profile ? "\n\nIt's on right now - WAMI goes back to Normal." : ""),
                "WAMI", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _settings.Profiles.Remove(sel);
        _selectedProfile = null;
        await SaveAsync(_settings, $"Deleted \"{sel.Name}\".");
        await TickAsync();
    }

    /// <summary>Adds allow-list entries to a profile and saves right away (the engine unblocks them immediately).</summary>
    private async Task AddEntriesAsync(string profileId, IEnumerable<string> entries)
    {
        var r = await App.Engine.SendAsync(Cmd.GetSettings);
        if (!r.Ok) { ShowProfilesMsg(r.Error, false); return; }
        var s = r.As<WamiSettings>()!;
        var p = s.Find(profileId);
        if (p == null) return;
        var added = new List<string>();
        foreach (var entry in entries)
        {
            if (!p.Allow.Contains(entry, StringComparer.OrdinalIgnoreCase)) { p.Allow.Add(entry); added.Add(entry); }
        }
        if (added.Count == 0) { ShowProfilesMsg("Already allowed.", true); return; }
        await SaveAsync(s, $"Allowed in {p.Name}: {string.Join(", ", added.Select(AllowRules.Title))}");
    }

    private async Task<bool> SaveAsync(WamiSettings s, string okMessage)
    {
        var r = await App.Engine.SendAsync(Cmd.SaveSettings, "settings", JsonSerializer.Serialize(s, Pipe.Json));
        if (!r.Ok) { ShowProfilesMsg(r.Error, false); return false; }
        ApplySettings(r.As<WamiSettings>() ?? s);
        ShowProfilesMsg(okMessage, true);
        return true;
    }

    private void ShowProfilesMsg(string? text, bool ok)
    {
        ProfilesMsg.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Good" : "Bad");
        ProfilesMsg.Text = text ?? "";
        if (_view == "Live")
        {
            ProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Good" : "Bad");
            ProfileStatus.Text = text ?? "";
        }
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_settings == null) return;
        if (!int.TryParse(WuCapBox.Text, out var cap) || cap < 0 ||
            !int.TryParse(ProbeBox.Text, out var probe) || probe < 2 ||
            !int.TryParse(KeepDaysBox.Text, out var keep) || keep < 7)
        {
            SettingsMsg.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            SettingsMsg.Text = "Numbers only: cap ≥ 0, check ≥ 2 s, history ≥ 7 days.";
            return;
        }

        _settings.WindowsUpdateCapKBps = cap;
        _settings.ProbeIntervalSeconds = probe;
        _settings.KeepDays = keep;
        var r = await App.Engine.SendAsync(Cmd.SaveSettings, "settings", JsonSerializer.Serialize(_settings, Pipe.Json));
        SettingsMsg.SetResourceReference(TextBlock.ForegroundProperty, r.Ok ? "Good" : "Bad");
        SettingsMsg.Text = r.Ok ? "Saved." : r.Error;
        if (r.Ok && r.As<WamiSettings>() is { } saved) ApplySettings(saved);
    }

    private async void ChangePin_Click(object sender, RoutedEventArgs e)
    {
        if (NewPin1.Password != NewPin2.Password)
        {
            PinMsg.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            PinMsg.Text = "The two PINs don't match.";
            return;
        }
        var r = await App.Engine.SendAsync(Cmd.ChangePin, new Dictionary<string, string>
        {
            ["oldPin"] = OldPin.Password,
            ["pin"] = NewPin1.Password,
        });
        OldPin.Clear(); NewPin1.Clear(); NewPin2.Clear();
        if (r.Ok) App.Engine.Token = r.As<UnlockResult>()!.Token;
        PinMsg.SetResourceReference(TextBlock.ForegroundProperty, r.Ok ? "Good" : "Bad");
        PinMsg.Text = r.Ok ? "PIN changed. Other unlocked sessions were logged out." : r.Error;
    }
}

// ---------- small row models for the lists ----------

public sealed record ProfileButtonVm(string Id, string Name, bool IsActive, bool IsBusy, bool Enabled);

public sealed class ProfileCardVm
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public bool IsSelected { get; set; }
}

public sealed class LiveRow
{
    public string App { get; set; } = "";
    public string? Path { get; set; }
    public string Down { get; set; } = "";
    public string Up { get; set; } = "";
    public string Status { get; set; } = "";
    public string ActionText { get; set; } = "Pause";
    public bool CanAct { get; set; }
}

public sealed class EntryVm
{
    public EntryVm(string entry) { Entry = entry; }
    public string Entry { get; }
    public string Title => AllowRules.Title(Entry);
    public string Detail => AllowRules.Detail(Entry);
    public string Initial => Title.Length > 0 ? Title.Substring(0, 1).ToUpperInvariant() : "?";
}

public sealed class UsageVm
{
    public string App { get; set; } = "";
    public string Down { get; set; } = "";
    public string Up { get; set; } = "";
    public string Total { get; set; } = "";
    public double Bar { get; set; }
    public string Percent { get; set; } = "";
}

public sealed class DayVm
{
    public string Day { get; set; } = "";
    public string Down { get; set; } = "";
    public string Up { get; set; } = "";
    public string Total { get; set; } = "";
    public string Drops { get; set; } = "";
    public string Ping { get; set; } = "";
}

public sealed class DropVm
{
    public string Started { get; set; } = "";
    public string Lasted { get; set; } = "";
    public string Where { get; set; } = "";
}

public sealed class HourVm
{
    public string Hour { get; set; } = "";
    public string Ping { get; set; } = "";
    public double Bar { get; set; }
    public Brush? BarColor { get; set; }
    public string Loss { get; set; } = "";
    public string Drops { get; set; } = "";
    public string Data { get; set; } = "";
}
