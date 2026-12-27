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
        Network.SelectionChanged += (_, _) => _pending = StartAsync();
        Loaded += (_, _) =>
        {
            if (Network.Items.Count > 0) Network.SelectedIndex = 0;
            else Status.Text = T("Yerel IPv4 adresi bulunamadı. Wi-Fi veya Ethernet bağlantını kontrol et.", "No private IPv4 address. Check Wi-Fi or Ethernet.");
        };
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) => { _timer.Stop(); _life.Cancel(); };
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

    private async Task StartAsync()
    {
        if (Network.SelectedItem is not IPAddress address) return;
        Network.IsEnabled = false;
        _timer.Stop();
        Code.Source = null;
        try
        {
            if (_session is { } old) { _session = null; await old.DisposeAsync(); }
            _session = await PhoneTransfer.StartAsync(address, _file, _life.Token);
            _life.Token.ThrowIfCancellationRequested();
            Code.Source = RenderCode(_session.Url);
            _until = DateTimeOffset.UtcNow.AddMinutes(5);
            Tick();
            _timer.Start();
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception)
        {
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
        _life.Cancel();
        await _pending;
        if (_session is not null) await _session.DisposeAsync();
        _life.Dispose();
    }
}
