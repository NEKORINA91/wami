using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wami.Shared;

namespace Wami.App;

/// <summary>The Tools tab: health check, signal check with saved spots, quick fixes, connection details, ping, speed test, report.</summary>
public partial class MainWindow
{
    private bool _toolsReady;
    private bool _toolsReading;
    private int _toolsTicks;
    private bool _showAddresses;            // hidden by default (screenshots / streams)
    private NetSnapshot? _net;
    private HealthReport? _health;
    private PingResult? _lastPing;
    private SpeedResult? _lastSpeed;
    private List<SignalSpot> _spots = new();
    private string _speedSize = "small";
    private CancellationTokenSource? _speedCts;

    // ---------------------------------------------------------------- refresh

    private async Task RefreshToolsAsync()
    {
        if (!_toolsReady)
        {
            _toolsReady = true;
            _spots = SpotStore.Load();
            RenderSpots();
            UpdateSpeedSizeButtons();
        }
        await ReadNetAsync();
    }

    /// <summary>Called every second by the main timer while the Tools tab is open.</summary>
    private void ToolsTick()
    {
        if (++_toolsTicks % 2 == 0) _ = ReadNetAsync(); // live signal every 2 s
    }

    private async Task ReadNetAsync()
    {
        if (_toolsReading) return;
        _toolsReading = true;
        try
        {
            _net = await Task.Run(NetInfo.Read);
            RenderNet();
        }
        catch { /* keep the last reading */ }
        finally { _toolsReading = false; }
    }

    private void RenderNet()
    {
        var n = _net;
        if (n == null) return;

        // Signal card
        if (n.IsWifi && n.SignalPercent is int pct)
        {
            SignalBig.Text = $"{pct}%";
            SignalWord.Text = NetSnapshot.SignalWord(pct);
            var w = Math.Max(0, SignalTrack.ActualWidth - 4);
            SignalFill.Width = w * pct / 100.0;
            SignalFill.SetResourceReference(Border.BackgroundProperty, pct >= 60 ? "A3" : pct >= 35 ? "A4" : "BadFill");
            var parts = new List<string>();
            if (n.Rssi is int d) parts.Add($"{d} dBm");
            if (n.Band != null) parts.Add($"{n.Band} · channel {n.Channel}");
            if (n.RxMbps is double rx && rx > 0) parts.Add($"link {rx:0} Mbps");
            SignalDetails.Text = string.Join("  ·  ", parts);
        }
        else
        {
            SignalBig.Text = "-";
            SignalWord.Text = n.IsWifi ? "" : n.Adapter == "Not connected" ? "Not connected" : $"On {n.Kind} - no Wi-Fi signal to measure";
            SignalFill.Width = 0;
            SignalDetails.Text = "";
        }
        WifiNote.Text = n.WifiNote ?? "";
        WifiNote.Visibility = string.IsNullOrEmpty(n.WifiNote) ? Visibility.Collapsed : Visibility.Visible;

        // Connection card (addresses hidden unless "Show addresses")
        string Ip(string? v) => _showAddresses ? v ?? "-" : NetInfo.MaskIp(v);
        ConnAdapter.Text = $"{n.Adapter} ({n.Kind})";
        ConnSsid.Text = n.Ssid == null ? (n.IsWifi ? "hidden by Windows" : "-") : _showAddresses ? n.Ssid : "•••••• (hidden)";
        ConnIp.Text = Ip(n.Ipv4);
        ConnMask.Text = n.Mask ?? "-";
        ConnGateway.Text = Ip(n.Gateway);
        ConnDns.Text = n.Dns.Length == 0 ? "-" : string.Join(", ", n.Dns.Select(Ip));
        ConnIpv6.Text = n.Ipv6 == null ? "-" : Ip(n.Ipv6);
        ConnMac.Text = _showAddresses ? n.Mac ?? "-" : NetInfo.MaskMac(n.Mac);
        ConnSpeed.Text = n.LinkSpeed ?? "-";
    }

    private void MaskToggle_Click(object sender, RoutedEventArgs e)
    {
        _showAddresses = !_showAddresses;
        MaskButton.Content = _showAddresses ? "Hide addresses" : "Show addresses";
        RenderNet();
    }

    private void CopyConn_Click(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine, new[]
        {
            "Adapter: " + ConnAdapter.Text, "Network name: " + ConnSsid.Text, "IPv4: " + ConnIp.Text,
            "Subnet mask: " + ConnMask.Text, "Gateway: " + ConnGateway.Text, "DNS: " + ConnDns.Text,
            "IPv6: " + ConnIpv6.Text, "MAC: " + ConnMac.Text, "Link speed: " + ConnSpeed.Text,
        });
        try { System.Windows.Clipboard.SetText(text); } catch { }
    }

    // ---------------------------------------------------------------- health

    private async void CheckHealth_Click(object sender, RoutedEventArgs e)
    {
        HealthButton.IsEnabled = false;
        HealthHeadline.Text = "Checking...";
        HealthAdvice.Text = "About 3 seconds - pinging your phone and the internet, and timing a website lookup.";
        try
        {
            _health = await NetChecks.CheckHealthAsync(_lastLive?.Probe.DropsToday ?? 0);
            HealthHeadline.Text = _health.Headline;
            HealthAdvice.Text = _health.Advice;
            HealthLines.ItemsSource = _health.Lines.Select(l => new HealthLineVm
            {
                Name = l.Name,
                Value = l.Value,
                Word = l.Verdict == Verdict.Good ? "good" : l.Verdict == Verdict.Warn ? "so-so" : "bad",
                Chip = (Brush)FindResource(l.Verdict == Verdict.Good ? "A3" : l.Verdict == Verdict.Warn ? "A4" : "BadFill"),
            }).ToList();
            HealthTime.Text = $"checked {_health.At:HH:mm}";
        }
        catch (Exception ex)
        {
            HealthHeadline.Text = "Couldn't check";
            HealthAdvice.Text = ex.Message;
        }
        finally { HealthButton.IsEnabled = true; }
    }

    // ---------------------------------------------------------------- signal spots

    private void SpotName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SaveSpot_Click(sender, e);
    }

    private async void SaveSpot_Click(object sender, RoutedEventArgs e)
    {
        var name = SpotNameBox.Text.Trim();
        if (name.Length == 0) name = $"Spot {_spots.Count + 1}";
        await ReadNetAsync();
        if (_net is not { IsWifi: true })
        {
            SignalDetails.Text = "Connect to the phone's Wi-Fi hotspot first - there's no Wi-Fi signal to save.";
            return;
        }

        long? phonePing = null;
        if (_net.Gateway != null)
        {
            var p = await NetChecks.PingSeriesAsync(_net.Gateway, 5, 150);
            phonePing = p.Avg;
        }

        _spots.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        _spots.Insert(0, new SignalSpot
        {
            Name = name, SignalPercent = _net.SignalPercent, Rssi = _net.Rssi, PhonePingMs = phonePing, RxMbps = _net.RxMbps,
        });
        if (_spots.Count > SpotStore.MaxSpots) _spots.RemoveRange(SpotStore.MaxSpots, _spots.Count - SpotStore.MaxSpots);
        SpotStore.Save(_spots);
        SpotNameBox.Text = "";
        RenderSpots();
    }

    private void RemoveSpot_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is int i && i >= 0 && i < _spots.Count)
        {
            _spots.RemoveAt(i);
            SpotStore.Save(_spots);
            RenderSpots();
        }
    }

    private void RenderSpots()
    {
        var best = _spots.Count > 1 ? _spots.Max(s => s.SignalPercent ?? -1) : int.MaxValue;
        SpotsList.ItemsSource = _spots.Select((s, i) => new SpotVm
        {
            Index = i,
            Name = s.Name,
            Signal = s.SignalPercent is int p ? $"{p}%" : "-",
            Detail = string.Join(" · ", new[]
            {
                s.SignalPercent is int q ? NetSnapshot.SignalWord(q) : null,
                s.Rssi is int r ? $"{r} dBm" : null,
                s.PhonePingMs is long pp ? $"phone ping {pp} ms" : null,
                s.At.ToString("dd MMM, HH:mm"),
            }.Where(x => x != null)),
            BestVis = (s.SignalPercent ?? -1) == best ? Visibility.Visible : Visibility.Collapsed,
        }).ToList();
    }

    // ---------------------------------------------------------------- quick fixes

    private async void Fix_Click(object sender, RoutedEventArgs e)
    {
        var kind = (string)((Button)sender).Tag;
        if (kind is NetFix.RenewIp or NetFix.RestartAdapter)
        {
            var what = kind == NetFix.RenewIp
                ? "Renew IP asks the hotspot for a fresh address. You'll be offline for a few seconds."
                : "Restart Wi-Fi switches the Wi-Fi adapter off and on. You'll be offline for about 10 seconds - calls and streams will drop.";
            if (MessageBox.Show(this, what + "\n\nGo ahead?", "WAMI", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                != MessageBoxResult.OK) return;
        }

        SetFixButtons(false);
        FixMsg.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        FixMsg.Text = "Working on it...";
        try
        {
            var r = await App.Engine.SendAsync(Cmd.NetFix, "kind", kind);
            if (!r.Ok) { ShowFix(false, r.Error ?? "That didn't work."); if (!App.Engine.Unlocked) ShowLock(); return; }

            // The engine works in the background; ask how it's going until it's done (max ~2 minutes).
            for (var i = 0; i < 120; i++)
            {
                await Task.Delay(1000);
                var s = await App.Engine.SendAsync(Cmd.NetFixStatus);
                if (!s.Ok) continue; // e.g. the adapter is restarting - just ask again
                var st = s.As<NetFixStatus>();
                if (st is { Done: true } && st.Kind == kind) { ShowFix(st.Ok, st.Message); break; }
            }
            await ReadNetAsync();
        }
        finally { SetFixButtons(true); }
    }

    private void ShowFix(bool ok, string message)
    {
        FixMsg.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Good" : "Bad");
        FixMsg.Text = message;
    }

    private void SetFixButtons(bool on) => FixDnsButton.IsEnabled = FixIpButton.IsEnabled = FixWifiButton.IsEnabled = on;

    // ---------------------------------------------------------------- ping

    private void PingHost_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Ping_Click(sender, e);
    }

    private void PingPreset_Click(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        PingHostBox.Text = tag == "gateway" ? NetInfo.Gateway()?.ToString() ?? "1.1.1.1" : tag;
        Ping_Click(sender, e);
    }

    private async void Ping_Click(object sender, RoutedEventArgs e)
    {
        var host = PingHostBox.Text.Trim();
        if (!NetChecks.ValidHost(host)) { PingResultText.Text = "That doesn't look like an address. Try 1.1.1.1 or google.com."; return; }
        PingButton.IsEnabled = false;
        PingResultText.Text = "";
        try
        {
            var progress = new Progress<string>(line => PingLive.Text = line);
            _lastPing = await NetChecks.PingSeriesAsync(host, 10, 300, default, progress);
            PingResultText.Text = _lastPing.Received == 0
                ? $"No answer from {host}. It may be offline, blocking pings, or the internet is down."
                : $"Average {_lastPing.Avg} ms  ·  best {_lastPing.Min}  ·  worst {_lastPing.Max}  ·  jitter {_lastPing.Jitter} ms  ·  lost {_lastPing.LossPercent:0}%";
            PingLive.Text = $"{_lastPing.Received}/{_lastPing.Sent} replies";
        }
        finally { PingButton.IsEnabled = true; }
    }

    // ---------------------------------------------------------------- speed test

    private void SpeedSize_Click(object sender, RoutedEventArgs e)
    {
        _speedSize = (string)((Button)sender).Tag;
        UpdateSpeedSizeButtons();
    }

    private void UpdateSpeedSizeButtons()
    {
        foreach (var b in new[] { SpeedSmallButton, SpeedNormalButton })
        {
            var on = (string)b.Tag == _speedSize;
            b.SetResourceReference(BackgroundProperty, on ? "Accent" : "Panel");
            b.SetResourceReference(ForegroundProperty, on ? "AccentText" : "Text");
        }
    }

    private async void Speed_Click(object sender, RoutedEventArgs e)
    {
        if (_speedCts != null) { _speedCts.Cancel(); return; } // "Stop"

        var (down, up) = _speedSize == "normal" ? (40_000_000L, 10_000_000L) : (8_000_000L, 2_000_000L);
        _speedCts = new CancellationTokenSource();
        SpeedButton.Content = "Stop";
        SpeedSmallButton.IsEnabled = SpeedNormalButton.IsEnabled = false;
        SpeedDown.Text = "-";
        SpeedUp.Text = "-";
        SpeedStatus.Text = "Testing download...";
        var track = 0.0;
        try
        {
            var progress = new Progress<(string Phase, double Fraction, double? Mbps)>(p =>
            {
                track = Math.Max(0, ((FrameworkElement)SpeedFill.Parent).ActualWidth - 4);
                var overall = p.Phase == "Download" ? p.Fraction * 0.8 : 0.8 + p.Fraction * 0.2;
                SpeedFill.Width = track * Math.Clamp(overall, 0, 1);
                if (p.Phase == "Download" && p.Mbps is double d) SpeedDown.Text = $"{d:0.0} Mbps";
                if (p.Phase == "Upload") SpeedStatus.Text = p.Fraction >= 1 ? "" : "Testing upload...";
            });
            _lastSpeed = await NetChecks.SpeedTestAsync(down, up, progress, _speedCts.Token);
            if (_lastSpeed.DownMbps is double dm) SpeedDown.Text = $"{dm:0.0} Mbps";
            if (_lastSpeed.UpMbps is double um) SpeedUp.Text = $"{um:0.0} Mbps";
            SpeedStatus.Text = _lastSpeed.Error ?? $"Done · used {Format.Bytes(_lastSpeed.BytesUsed)} of data";
        }
        finally
        {
            _speedCts.Dispose();
            _speedCts = null;
            SpeedButton.Content = "Start";
            SpeedSmallButton.IsEnabled = SpeedNormalButton.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- report

    private async void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save WAMI network report",
            FileName = $"WAMI-report-{DateTime.Now:yyyy-MM-dd-HHmm}.txt",
            Filter = "Text file (*.txt)|*.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;

        ReportMsg.Text = "Making the report...";
        try
        {
            var net = await Task.Run(NetInfo.Read);
            var days = (await App.Engine.SendAsync(Cmd.Daily, "days", "7")).As<List<DayRow>>() ?? new();
            var drops = (await App.Engine.SendAsync(Cmd.Drops, "days", "7")).As<List<DropRow>>() ?? new();
            var apps = (await App.Engine.SendAsync(Cmd.Usage, new Dictionary<string, string>
            {
                ["from"] = new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds().ToString(),
                ["to"] = DateTimeOffset.Now.ToUnixTimeSeconds().ToString(),
            })).As<List<UsageRow>>() ?? new();
            var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";

            var text = ReportBuilder.Build(net, ReportHide.IsChecked == true, _health, _lastPing, _lastSpeed,
                                           _spots, days, drops, apps, version);
            await File.WriteAllTextAsync(dlg.FileName, text);
            ReportMsg.Text = "Saved: " + Path.GetFileName(dlg.FileName);
        }
        catch (Exception ex) { ReportMsg.Text = "Couldn't save the report: " + ex.Message; }
    }
}

public sealed class HealthLineVm
{
    public string Word { get; set; } = "";
    public Brush? Chip { get; set; }
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class SpotVm
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Signal { get; set; } = "";
    public string Detail { get; set; } = "";
    public Visibility BestVis { get; set; } = Visibility.Collapsed;
}
