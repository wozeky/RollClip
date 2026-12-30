using System.IO;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private CancellationTokenSource? _killSession;
    private Task _killWorker = Task.CompletedTask;
    private KillStreak _killStreak = new();
    private AceTracker _ace = new();
    private long _lastSignal;
    private string _killGame = "";

    private void KillModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (KillGap is null || RoundLength is null) return;
        bool round = KillThreshold.SelectedIndex >= 3;
        KillGap.IsEnabled = !round;
        RoundLength.Visibility = round ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (round && KillLength.SelectedIndex != 2) KillLength.SelectedIndex = 2;
        else if (!round && KillLength.SelectedIndex == 2) KillLength.SelectedIndex = 0;
        UpdateReplayBufferSummary();
    }

    private void RestartKillMonitor()
    {
        _killSession?.Cancel();
        _capture?.SetRoundBuffer(false);
        _killSession = null;
        _killStreak = new();
        _ace = new();
        _killGame = "";
        _lastSignal = 0;
        KillStatus.Text = "";
        if (_settings.EditorOnly || !_settings.AutoKills || !_armed || _shutdown.IsCancellationRequested || _capture is not { } capture) return;
        var hwnd = _activeCaptureWindow;
        var pid = _activeCapturePid;
        _killGame = WindowsCapture.ProcessName(hwnd)?.ToLowerInvariant() switch
        {
            "cs2" => "CS2",
            "league of legends" => "LoL",
            "valorant-win64-shipping" => "VALORANT",
            _ => ""
        };
        if (_killGame == "" || capture.Source != "Windows Graphics Capture")
        {
            KillStatus.Text = T("Desteklenen oyunun penceresini WGC ile kaydet. Manuel klip açık.",
                "Record a supported game window with WGC. Manual clips remain available.");
            return;
        }
        var game = _killGame;
        bool clutch = _settings.ClutchOnly;
        bool aceOnly = _settings.AceOnly || clutch;
        if (aceOnly && game != "VALORANT")
        {
            KillStatus.Text = T("Bela ve Clutch yalnızca VALORANT için geçerli.", "Ace and Clutch require VALORANT.");
            return;
        }
        var alias = (_settings.KillAlias ?? "").Split('#', 2)[0].Trim();
        if (!RecordedHud.CanScan(game, alias) || (aceOnly && alias.Length == 0))
        {
            KillStatus.Text = T("Kill akışındaki adını gir ve kaydet (en az 3 harf veya rakam).",
                "Save your feed name (at least 3 letters or digits).");
            return;
        }
        capture.SetRoundBuffer(aceOnly && _settings.DynamicRound);
        var source = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _killSession = source;
        var previous = _killWorker;
        var token = source.Token;
        var start = Environment.TickCount64;
        KillStatus.Text = T("Video bekleniyor", "Waiting for video");
        bool Active() => WindowsCapture.ForegroundWindow == hwnd && WindowsCapture.ProcessId(hwnd) == pid;
        _killWorker = Task.Run(async () =>
        {
            try
            {
                await previous;
                await using var reader = new KillSources.SegmentReader(aceOnly);
                RecordedFeed? scanner = null;
                string? last = null;
                int failures = 0;
                while (true)
                {
                    await Task.Delay(200, token);
                    if (!Active())
                    {
                        start = Environment.TickCount64;
                        scanner = null;
                        continue;
                    }
                    var frame = capture.LatestSample;
                    if (frame is null || frame.Path == last || frame.StartMs < start) continue;
                    last = frame.Path;
                    scanner ??= new(game, alias);
                    int count = 0;
                    bool personalAce = false;
                    try
                    {
                        byte[] pixels;
                        if (frame.RamSequence is not null)
                        {
                            using var pin = capture.TryPinSample(frame);
                            if (pin is null || pin.Segments.Count == 0)
                                continue;
                            pixels = await reader.ReadRamAsync(pin.Segments[0], token);
                        }
                        else
                        {
                            pixels = await reader.ReadAsync(frame.Path, token);
                        }
                        if (aceOnly) (count, personalAce) = await scanner.ObserveAceAsync(pixels, frame.StartMs, clutch);
                        else count = await scanner.ObserveAsync(pixels, frame.StartMs);
                        failures = 0;
                    }
                    catch (Exception e) when (!token.IsCancellationRequested &&
                        (e is IOException or InvalidDataException or OperationCanceledException) && ++failures < 3)
                    {
                        scanner = null;
                        continue;
                    }
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (source != _killSession || token.IsCancellationRequested || !Active() ||
                            Environment.TickCount64 - frame.StartMs > 4000) return;
                        _lastSignal = Environment.TickCount64;
                        // Two matching samples confirm a change. Mark its first appearance.
                        if (aceOnly)
                        {
                            if (scanner.BuyPhase) _ace.BuyPhase(frame.StartMs);
                            else _ace.Observe(frame.StartMs, count, scanner.EventTime, personalAce, clutch, scanner.Headshots);
                        }
                        else if (count > 0 && capture.BufferedDuration is not null)
                            _killStreak.Add(new KillPulse(scanner.EventTime, true, count, scanner.Headshots));
                    }, System.Windows.Threading.DispatcherPriority.Normal, token);
                }
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (source != _killSession || token.IsCancellationRequested) return;
                    _killSession = null;
                    capture.SetRoundBuffer(false);
                    KillStatus.Text = ex is NotSupportedException
                        ? T("Windows OCR dili bulunamadı.", "Install a Windows OCR language.")
                        : T("Video analizi durdu. Manuel klip açık.", "Video analysis stopped. Manual clips remain available.");
                });
            }
        });
        _ = ReleaseKillSourceAsync(source, _killWorker);
    }

    private async Task ReleaseKillSourceAsync(CancellationTokenSource source, Task worker)
    {
        await worker;
        if (_killSession == source) _killSession = null;
        source.Dispose();
    }

    private void TickKills()
    {
        if (_killSession is null || !_armed) return;
        if (WindowsCapture.ForegroundWindow != _activeCaptureWindow)
        {
            if (_killStreak.Count != 0) _killStreak = new();
            _ace = new();
            KillStatus.Text = T("Analiz duraklatıldı", "Analysis paused");
            return;
        }
        var now = Environment.TickCount64;
        KillStatus.Text = _killGame + (_lastSignal > 0 && now - _lastSignal < 5000
            ? T(" · Yerel video analizi", " · Local video analysis") : T(" · Video bekleniyor", " · Waiting for video"));
        int length = Math.Min(_activeDefaultDuration, _settings.KillLong ? 30 : 15);
        bool ready =
            !_captureBusy && _pendingReplays.Count == 0 && _capture?.BufferedDuration is not null &&
            WindowsCapture.ProcessId(_activeCaptureWindow) == _activeCapturePid;
        int buffered = (int)Math.Ceiling(_capture?.BufferedDuration?.TotalSeconds ?? 0);
        long age = (long)(_capture?.LatestSegmentAge?.TotalMilliseconds ?? 0);
        bool round = _settings.AceOnly || _settings.ClutchOnly;
        if (round && _settings.DynamicRound) length = _ace.Window(now - age, buffered);
        var batch = round
            ? _ace.Take(now - age, Math.Min(buffered, length), ready, _settings.DynamicRound)
            : _killStreak.Take(now, _settings.KillMinimum, ready, buffered, _settings.KillGapSeconds, age);
        if (batch is not null)
            _ = SaveReplayAsync(requestedSeconds: length, highlight: batch);
    }
}
