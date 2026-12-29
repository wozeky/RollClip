using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace RollClip.App;

public partial class PhoneWindow : Window
{
    private readonly bool _english;
    private readonly string _file;
    private readonly double _sizeMb;
    private readonly CancellationTokenSource _life = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private PhoneTransfer? _session;
    private DateTimeOffset _until;
    private Task _pending = Task.CompletedTask;
    private int _startGeneration;
    private bool _stopped;

    private string T(string tr, string en) => EnglishUi.Choose(_english, tr, en);

    internal PhoneWindow(string file, bool english)
    {
        InitializeComponent();
        _file = file;
        _sizeMb = new FileInfo(file).Length / 1e6;
        _english = english;
        Hint.Text = T("Aynı Wi-Fi ağında telefonun kamerasıyla okut. Bağlantıya sahip herkes klibi indirebilir. Şifresiz HTTP kullanır. Yalnızca güvendiğin ağlarda paylaş.",
                      "Scan with your phone on the same Wi-Fi. Anyone with the link can download this clip. HTTP is unencrypted. Only share on trusted networks.");
        CloseAction.Content = T("Paylaşımı durdur", "Stop sharing");
        Network.ItemsSource = PhoneTransfer.Addresses();
        Network.SelectionChanged += (_, _) => QueueStart();
        Loaded += (_, _) =>
        {
            if (Network.Items.Count > 0) Network.SelectedIndex = 0;
            else Status.Text = T("Yerel IPv4 adresi bulunamadı. Wi-Fi veya Ethernet bağlantını kontrol et.", "No private IPv4 address. Check Wi-Fi or Ethernet.");
        };
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) => { _timer.Stop(); _life.Cancel(); };
    }

    private void QueueStart()
    {
        if (_stopped) return;
        var generation = ++_startGeneration;
        var previous = _pending;
        _pending = StartAsync(previous, generation);
    }

    internal static BitmapImage RenderCode(string url)
    {
        using var data = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        using var bytes = new MemoryStream(png.GetGraphic(8));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = bytes;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void Tick()
    {
        var left = (int)Math.Ceiling((_until - DateTimeOffset.UtcNow).TotalSeconds);
        if (left <= 0 || _session?.Expiry.IsCancellationRequested == true) { Close(); return; }
        Status.Text = $"{_sizeMb:F1} MB  ·  {left / 60}:{left % 60:00}";
    }

    private async Task StartAsync(Task previous, int generation)
    {
        await previous;
        if (generation != _startGeneration || _life.IsCancellationRequested) return;
        if (Network.SelectedItem is not IPAddress address) return;
        Network.IsEnabled = false;
        _timer.Stop();
        Code.Source = null;
        PhoneTransfer? created = null;
        try
        {
            if (_session is { } old) { _session = null; await old.DisposeAsync(); }
            created = await PhoneTransfer.StartAsync(address, _file, _life.Token);
            if (generation != _startGeneration || _life.IsCancellationRequested)
            {
                await created.DisposeAsync();
                created = null;
                return;
            }
            _session = created;
            created = null;
            Code.Source = RenderCode(_session.Url);
            _until = DateTimeOffset.UtcNow.AddMinutes(5);
            Tick();
            _timer.Start();
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception)
        {
            if (created is not null)
                await created.DisposeAsync();
            if (_session is { } failed)
            {
                _session = null;
                await failed.DisposeAsync();
            }
            Status.Text = T("Paylaşım başlatılamadı. Ağ bağlantını kontrol et.", "Could not start sharing. Check the network connection.");
        }
        finally { Network.IsEnabled = true; }
    }

    internal async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        _startGeneration++;
        _timer.Stop();
        await _life.CancelAsync();
        await _pending;
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync();
        }
        _life.Dispose();
    }
}
