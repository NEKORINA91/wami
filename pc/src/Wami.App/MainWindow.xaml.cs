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
    private HashSet<string> _paused = new(StringComparer.OrdinalIgnoreCase);
    private LiveSnapshot? _lastLive;
    private WamiSettings? _settings;

    public MainWindow()
    {
        InitializeComponent();
        LiveList.ItemsSource = _liveRows;
        _timer.Tick += async (_, _) => await TickAsync();
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Loaded += async (_, _) => await CheckEngineAsync();
        Closed += (_, _) => _timer.Stop();
        LiveList.ContextMenu.Closed += (_, _) => _menuOpen = false;
    }

    // ================= lock screen =================

    private async Task CheckEngineAsync()
    {
        LockError.Text = "";
        RetryButton.Visibility = Visibility.Collapsed;
        var r = await App.Engine.SendAsync(Cmd.Hello);
        if (!r.Ok)
        {
            LockError.Text = r.Error + "\n\nIs WAMI installed? Use the WAMI installer, or run pc\\scripts\\install.ps1 (see README).";
            RetryButton.Visibility = Visibility.Visible;
            UnlockButton.IsEnabled = false;
            return;
        }

        UnlockButton.IsEnabled = true;
        var hello = r.As<HelloInfo>()!;
        _creatingPin = !hello.HasPin;
        LockTitle.Text = _creatingPin ? "Create your owner PIN" : "Enter your owner PIN";
        LockHint.Text = _creatingPin
            ? "First time here. This PIN makes you the owner: only you can see the dashboard and change anything. 4+ characters."
            : "Only the owner can see the dashboard or change anything.";
        PinConfirmBox.Visibility = PinConfirmLabel.Visibility = _creatingPin ? Visibility.Visible : Visibility.Collapsed;
        UnlockButton.Content = _creatingPin ? "Create PIN" : "Unlock";

        if (App.Engine.Unlocked) ShowDash();
        else PinBox.Focus();
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await CheckEngineAsync();

    private void PinBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) UnlockButton_Click(sender, e);
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        LockError.Text = "";
        var pin = PinBox.Password;
        if (_creatingPin && pin != PinConfirmBox.Password)
        {
            LockError.Text = "The two PINs don't match.";
            return;
        }

        UnlockButton.IsEnabled = false;
        var r = await App.Engine.SendAsync(_creatingPin ? Cmd.SetPin : Cmd.Unlock, "pin", pin);
        UnlockButton.IsEnabled = true;
        PinBox.Clear();
        PinConfirmBox.Clear();

        if (!r.Ok) { LockError.Text = r.Error; return; }
        App.Engine.Token = r.As<UnlockResult>()!.Token;
        _creatingPin = false;
        ShowDash();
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
        _ = TickAsync();
    }

    private async void Lock_Click(object sender, RoutedEventArgs e)
    {
        await App.Engine.SendAsync(Cmd.Lock);
        App.Engine.Token = null;
        ShowLock();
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
                StatusText.Text = r.Error;
                StatusDot.SetResourceReference(Shape.FillProperty, "Bad");
                return;
            }

            var live = r.As<LiveSnapshot>()!;
            _lastLive = live;
            UpdateHeader(live);
            UpdateGraph(live);
            if (_view == "Live" && !_menuOpen) UpdateLiveLists(live);

            if (_view != "Live" && _view != "Settings" && DateTime.UtcNow - _lastHistoryRefresh > TimeSpan.FromSeconds(30))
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

        var sub = $"Drops today: {live.Probe.DropsToday}";
        if (live.Probe.HotspotLatencyMs is int hs) sub += $"  ·  phone hotspot {hs} ms";
        if (live.Probe.LastDropUtc is long ld) sub += $"  ·  last drop {Format.Local(ld)}";
        if (!live.PerAppAvailable) sub += "  ·  per-app tracking OFF (the engine must run as the WAMI service)";
        SubStatus.Text = sub;

        DownText.Text = "↓ " + Format.Speed(live.DownBps);
        UpText.Text = "↑ " + Format.Speed(live.UpBps);

        Highlight(ModeOffButton, live.Mode == Mode.Off);
        Highlight(ModeStreamButton, live.Mode == Mode.Stream);
        Highlight(ModeCallButton, live.Mode == Mode.Call);

        ModeNotice.Text = live.Mode == Mode.Off
            ? ""
            : $"{(live.Mode == Mode.Stream ? "Stream" : "Call")} mode is on"
              + (live.WindowsSlowed ? " · Windows Update slowed" : "")
              + (live.BlockedNow.Count > 0 ? $" · blocked right now ({live.BlockedNow.Count}) - something not working? Click Allow:" : " · nothing blocked yet");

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

    private static void Highlight(Button b, bool on)
    {
        b.SetResourceReference(BackgroundProperty, on ? "Accent" : "PanelHi");
        b.SetResourceReference(ForegroundProperty, on ? "AccentText" : "Text");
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
                   : a.Path != null && blocked.Contains(a.Path) ? "Blocked by mode"
                   : "",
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

        BlockedList.ItemsSource = live.BlockedNow
            .Select(p => new LiveRow { App = AppCatalog.FriendlyName(p), Path = p })
            .ToList();

        PausedList.ItemsSource = live.Paused.Select(p => new LiveRow { App = System.IO.Path.GetFileName(p), Path = p }).ToList();
        PausedTitle.Visibility = live.Paused.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================= actions =================

    private async void Mode_Click(object sender, RoutedEventArgs e)
    {
        var mode = (string)((Button)sender).Tag;
        var r = await App.Engine.SendAsync(Cmd.SetMode, "mode", mode);
        if (!r.Ok) MessageBox.Show(this, r.Error, "WAMI");
        await TickAsync();
    }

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

    /// <summary>"Allow" on an app the current mode blocked: adds it to that mode's list, which unblocks it now.</summary>
    private async void AllowBlocked_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not string path || _lastLive == null || _lastLive.Mode == Mode.Off) return;
        await AddEntriesAsync(_lastLive.Mode == Mode.Stream, new[] { AllowRules.EntryForExe(path) });
        await TickAsync();
    }

    private void LiveList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuTarget = LiveList.SelectedItem as LiveRow;
        if (_menuTarget?.Path == null) { e.Handled = true; return; }
        _menuOpen = true;
    }

    private async void AllowStream_Click(object sender, RoutedEventArgs e) => await AllowMenuTargetAsync(stream: true);
    private async void AllowCall_Click(object sender, RoutedEventArgs e) => await AllowMenuTargetAsync(stream: false);

    private async Task AllowMenuTargetAsync(bool stream)
    {
        var target = _menuTarget;
        _menuOpen = false;
        if (target?.Path == null) return;
        await AddEntriesAsync(stream, new[] { AllowRules.EntryForExe(target.Path) });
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
        UsageView.Visibility = view == "Usage" ? Visibility.Visible : Visibility.Collapsed;
        DaysView.Visibility = view == "Days" ? Visibility.Visible : Visibility.Collapsed;
        HoursView.Visibility = view == "Hours" ? Visibility.Visible : Visibility.Collapsed;
        DropsView.Visibility = view == "Drops" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var b in new[] { NavLive, NavUsage, NavDays, NavHours, NavDrops, NavSettings })
        {
            var on = (string)b.Tag == view;
            b.SetResourceReference(BackgroundProperty, on ? "Selected" : "PanelHi");
            b.SetResourceReference(BorderBrushProperty, on ? "Accent" : "Line");
        }
    }

    private async Task RefreshViewAsync()
    {
        _lastHistoryRefresh = DateTime.UtcNow;
        switch (_view)
        {
            case "Usage": await LoadUsageAsync(); break;
            case "Days": await LoadDaysAsync(); break;
            case "Hours": await LoadHoursAsync(); break;
            case "Drops": await LoadDropsAsync(); break;
            case "Settings": await LoadSettingsAsync(); break;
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

    // ================= allowed apps & settings =================

    private async Task LoadSettingsAsync()
    {
        SettingsMsg.Text = "";
        var r = await App.Engine.SendAsync(Cmd.GetSettings);
        if (!r.Ok) { if (!App.Engine.Unlocked) ShowLock(); return; }
        _settings = r.As<WamiSettings>()!;
        ShowSettings();
    }

    private void ShowSettings()
    {
        if (_settings == null) return;
        StreamAllowList.ItemsSource = _settings.StreamAllow.Select(e => new EntryVm(e)).ToList();
        CallAllowList.ItemsSource = _settings.CallAllow.Select(e => new EntryVm(e)).ToList();
        WuCapBox.Text = _settings.WindowsUpdateCapKBps.ToString();
        ProbeBox.Text = _settings.ProbeIntervalSeconds.ToString();
        KeepDaysBox.Text = _settings.KeepDays.ToString();
    }

    private async void AddApps_Click(object sender, RoutedEventArgs e)
    {
        var stream = (string)((Button)sender).Tag == "stream";
        var picker = new AppPicker(stream ? "Add apps & games to Stream mode" : "Add apps to Call mode",
            _lastLive?.BlockedNow ?? new List<string>())
        { Owner = this };
        if (picker.ShowDialog() == true) await AddEntriesAsync(stream, picker.Picked);
    }

    private async void RemoveStream_Click(object sender, RoutedEventArgs e) => await RemoveEntryAsync(true, ((Button)sender).Tag as string);
    private async void RemoveCall_Click(object sender, RoutedEventArgs e) => await RemoveEntryAsync(false, ((Button)sender).Tag as string);

    /// <summary>Adds allow-list entries and saves right away (the engine unblocks them immediately).</summary>
    private async Task AddEntriesAsync(bool stream, IEnumerable<string> entries)
    {
        var r = await App.Engine.SendAsync(Cmd.GetSettings);
        if (!r.Ok) { ShowListsMsg(r.Error, ok: false); return; }
        var s = r.As<WamiSettings>()!;
        var list = stream ? s.StreamAllow : s.CallAllow;
        var added = new List<string>();
        foreach (var entry in entries)
        {
            if (!list.Contains(entry, StringComparer.OrdinalIgnoreCase)) { list.Add(entry); added.Add(entry); }
        }
        if (added.Count == 0) { ShowListsMsg("Already allowed.", ok: true); return; }
        await SaveAsync(s, $"Allowed in {(stream ? "Stream" : "Call")} mode: {string.Join(", ", added.Select(AllowRules.Title))}");
    }

    private async Task RemoveEntryAsync(bool stream, string? entry)
    {
        if (entry == null || _settings == null) return;
        var list = stream ? _settings.StreamAllow : _settings.CallAllow;
        list.RemoveAll(x => string.Equals(x, entry, StringComparison.OrdinalIgnoreCase));
        await SaveAsync(_settings, $"Removed {AllowRules.Title(entry)}.");
    }

    private async Task SaveAsync(WamiSettings s, string okMessage)
    {
        var r = await App.Engine.SendAsync(Cmd.SaveSettings, "settings", JsonSerializer.Serialize(s, Pipe.Json));
        if (!r.Ok) { ShowListsMsg(r.Error, ok: false); return; }
        _settings = r.As<WamiSettings>() ?? s;
        ShowSettings();
        ShowListsMsg(okMessage, ok: true);
    }

    private void ShowListsMsg(string? text, bool ok)
    {
        ListsMsg.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Good" : "Bad");
        ListsMsg.Text = text ?? "";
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
    }

    private async void ChangePin_Click(object sender, RoutedEventArgs e)
    {
        if (NewPin1.Password != NewPin2.Password)
        {
            PinMsg.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            PinMsg.Text = "The two PINs don't match.";
            return;
        }
        var r = await App.Engine.SendAsync(Cmd.ChangePin, "pin", NewPin1.Password);
        NewPin1.Clear(); NewPin2.Clear();
        if (r.Ok) App.Engine.Token = r.As<UnlockResult>()!.Token;
        PinMsg.SetResourceReference(TextBlock.ForegroundProperty, r.Ok ? "Good" : "Bad");
        PinMsg.Text = r.Ok ? "PIN changed. Other unlocked sessions were logged out." : r.Error;
    }
}

// ---------- small row models for the lists ----------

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
