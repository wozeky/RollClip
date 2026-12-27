using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private CancellationTokenSource? _killSession;
    private Task _killWorker = Task.CompletedTask;
    private KillStreak _killStreak = new();
    private long _lastSignal;
    private bool _killLinked;
    private int _sessionKills;
    private string _killGame = "";
    private string KillTokenPath => Path.Combine(_root, "cs2-gsi.token");

    private void InstallCs_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            string? folder = null;
            if (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam") is { } key)
            {
                using (key)
                    if (key.GetValue("SteamPath") is string steam)
                        folder = Path.Combine(steam, @"steamapps\common\Counter-Strike Global Offensive\game\csgo\cfg");
            }
            var picker = new OpenFolderDialog
            {
                Title = T("CS2 • game\\csgo\\cfg klasörünü seç", "CS2 • Choose the game\\csgo\\cfg folder"),
                InitialDirectory = Directory.Exists(folder) ? folder : ""
            };
            if (picker.ShowDialog(this) != true) return;
            var directory = new DirectoryInfo(picker.FolderName);
            if (!directory.Name.Equals("cfg", StringComparison.OrdinalIgnoreCase) ||
                directory.Parent?.Name.Equals("csgo", StringComparison.OrdinalIgnoreCase) != true ||
                directory.Parent.Parent?.Name.Equals("game", StringComparison.OrdinalIgnoreCase) != true)
            {
                KillStatus.Text = T("CS2 içindeki game\\csgo\\cfg klasörünü seç.", "Select the game\\csgo\\cfg folder inside CS2.");
                return;
            }
            var path = Path.Combine(directory.FullName, KillSources.FileName);
            if (File.Exists(path) && !File.ReadAllText(path).StartsWith("\"RollClip\"", StringComparison.Ordinal))
            {
                KillStatus.Text = T("Mevcut yapılandırma korunuyor.", "Existing configuration kept.");
                return;
            }
            Directory.CreateDirectory(_root);
            var token = ReadKillToken() ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            File.WriteAllText(KillTokenPath, token);
            File.WriteAllText(path, KillSources.Config(token), new UTF8Encoding(false));
            if (_armed && WindowsCapture.ProcessName(_activeCaptureWindow)?.Equals("cs2", StringComparison.OrdinalIgnoreCase) == true)
                RestartKillMonitor();
            KillStatus.Text = T("CS2 hazır. Ayarları kaydet ve oyunu yeniden başlat.", "CS2 configured. Save settings and restart the game.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            KillStatus.Text = T("CS2 yapılandırması yazılamadı.", "Could not write the CS2 configuration.");
        }
    }

    private string? ReadKillToken()
    {
        if (!File.Exists(KillTokenPath)) return null;
        string value = File.ReadAllText(KillTokenPath).Trim();
        return value.Length == 48 && value.All(char.IsAsciiHexDigit) ? value : null;
    }

    private void RestartKillMonitor()
    {
        _killSession?.Cancel();
        _killSession = null;
        _killStreak = new();
        _killGame = "";
        _killLinked = false;
        _sessionKills = 0;
        KillStatus.Text = "";
        if (!_settings.AutoKills || !_armed || _shutdown.IsCancellationRequested) return;
        var hwnd = _activeCaptureWindow;
        var pid = _activeCapturePid;
        _killGame = WindowsCapture.ProcessName(hwnd)?.ToLowerInvariant() switch
        {
            "cs2" => "CS2",
            "league of legends" => "LoL",
            "valorant-win64-shipping" => "VALORANT",
            _ => ""
        };
        if (_killGame == "")
        {
            KillStatus.Text = T("Bu pencere desteklenmiyor. F kısayolun çalışmaya devam eder.", "Unsupported window. Your manual shortcut still works.");
            return;
        }
        var game = _killGame;
        var alias = (_settings.KillAlias ?? "").Split('#', 2)[0].Trim();
        if (game == "VALORANT" && alias.Count(char.IsLetterOrDigit) < 3)
        {
            KillStatus.Text = T("Valorant için oyun içi adını gir ve kaydet.", "Enter and save the name shown in the Valorant feed.");
            return;
        }
        var source = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _killSession = source;
        var previous = _killWorker;
        var token = source.Token;
        KillStatus.Text = game + T(" · Oyun verisi bekleniyor", " · Waiting for game data");
        void Signal(KillPulse pulse)
        {
            if (token.IsCancellationRequested) return;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (source != _killSession || token.IsCancellationRequested) return;
                var now = Environment.TickCount64;
                if (now - pulse.SampledAt > 6000) return;
                _lastSignal = pulse.SampledAt;
                _killLinked = pulse.Connected;
                if (pulse.Count > 0 && _capture?.BufferedDuration is not null &&
                    WindowsCapture.ProcessId(hwnd) == pid && WindowsCapture.ForegroundWindow == hwnd)
                {
                    _killStreak.Add(pulse);
                    _sessionKills += pulse.Count;
                }
            });
        }
        _killWorker = Task.Run(async () =>
        {
            try
            {
                await previous;
                token.ThrowIfCancellationRequested();
                if (game == "LoL") await KillSources.LeagueAsync(Signal, token);
                else if (game == "VALORANT") await ValorantFeed.WatchAsync(hwnd, pid, alias, Signal, token);
                else if (ReadKillToken() is { } secret) await KillSources.CounterStrikeAsync(secret, Signal, token);
                else throw new FileNotFoundException();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (source != _killSession || token.IsCancellationRequested) return;
                    _killSession = null;
                    KillStatus.Text = ex switch
                    {
                        FileNotFoundException when game == "CS2" => T("Önce CS2 bağlantısını kur.", "Set up CS2 first."),
                        NotSupportedException => T("Windows OCR dili bulunamadı.", "Install a Windows OCR language."),
                        _ => game + T(" · Bağlantı kurulamadı. Kaydı yeniden başlat.", " · Connection failed. Restart capture.")
                    };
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
            KillStatus.Text = _killGame + T(" · Oyun arka planda", " · Game in background");
            return;
        }
        var now = Environment.TickCount64;
        var linked = _killLinked && now - _lastSignal < 6000;
        var batch = _killStreak.Take(now, _settings.KillMinimum,
            !_captureBusy && _pendingReplays.Count == 0 && _capture?.BufferedDuration is not null &&
            WindowsCapture.ProcessId(_activeCaptureWindow) == _activeCapturePid,
            (int)Math.Ceiling(_capture?.BufferedDuration?.TotalSeconds ?? 0), _settings.KillGapSeconds,
            (long)(_capture?.LatestSegmentAge?.TotalMilliseconds ?? 0));
        var label = _killStreak.Count > 0 ? $"{_killStreak.Count}K · " + T("Klip hazırlanıyor", "Collecting highlight")
            : linked ? T("Algılama açık", "Listening") : T("Oyun verisi bekleniyor", "Waiting for game data");
        KillStatus.Text = _killGame + " · " + label + T($" · Bu kayıtta {_sessionKills} kill", $" · {_sessionKills} kills this session");
        if (batch is not null)
            _ = SaveReplayAsync(requestedSeconds: Math.Min(_activeDefaultDuration, _settings.KillLong ? 30 : 15), highlight: batch);
    }
}
