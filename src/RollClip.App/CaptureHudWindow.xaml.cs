using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

/// <summary>
/// Optional mini status & event pill HUD that stays invisible to screen/window capture
/// via WDA_EXCLUDEFROMCAPTURE. If Windows rejects capture exclusion, the HUD refuses to show.
/// </summary>
public partial class CaptureHudWindow : Window
{
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;

    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(2400) };
    private HudCorner _corner = HudCorner.TopRight;
    private string _liveText = "";
    private bool _isSessionRecording;
    private string? _flashText;
    private bool _affinityVerified;
    private bool _affinityFailed;

    public bool AffinityVerified => _affinityVerified;

    public CaptureHudWindow()
    {
        InitializeComponent();
        _flashTimer.Tick += (_, _) =>
        {
            _flashTimer.Stop();
            _flashText = null;
            ApplyTextAndPosition();
        };
        SizeChanged += (_, _) => PositionInCorner();
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            _affinityFailed = true;
            Hide();
            return;
        }

        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        SetWindowLongPtr(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);

        // Hard invariant: never display HUD if Windows cannot exclude it from capture.
        if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
        {
            _affinityFailed = true;
            _affinityVerified = false;
            Hide();
            return;
        }

        _affinityVerified = true;
        PositionInCorner();
    }

    public void Configure(HudCorner corner)
    {
        _corner = Enum.IsDefined(corner) ? corner : HudCorner.TopRight;
        PositionInCorner();
    }

    public void ShowStatus(string text, bool isSessionRecording)
    {
        if (_affinityFailed)
            return;
        _liveText = text;
        _isSessionRecording = isSessionRecording;
        if (!IsVisible)
        {
            Show();
            if (_affinityFailed)
            {
                Hide();
                return;
            }
        }
        ApplyTextAndPosition();
    }

    public void FlashEvent(string eventText, bool isWarning = false)
    {
        if (_affinityFailed)
            return;
        _flashText = eventText;
        SignalDot.Fill = isWarning
            ? new SolidColorBrush(Color.FromRgb(245, 158, 11))
            : new SolidColorBrush(Color.FromRgb(74, 222, 128));
        _flashTimer.Stop();
        _flashTimer.Start();
        if (!IsVisible)
        {
            Show();
            if (_affinityFailed)
            {
                Hide();
                return;
            }
        }
        ApplyTextAndPosition();
    }

    public void HideHud()
    {
        _flashTimer.Stop();
        _flashText = null;
        if (IsVisible)
            Hide();
    }

    private void ApplyTextAndPosition()
    {
        var showingFlash = !string.IsNullOrEmpty(_flashText);
        StatusText.Text = showingFlash ? _flashText : _liveText;
        if (!showingFlash)
        {
            SignalDot.Fill = _isSessionRecording
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(226, 232, 240));
        }
        UpdateLayout();
        PositionInCorner();
    }

    private void PositionInCorner()
    {
        var work = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : 180;
        var height = ActualHeight > 0 ? ActualHeight : 34;
        var point = HudPlacement.Calculate(new HudRect(work.Left, work.Top, work.Width, work.Height), width, height, _corner);
        Left = point.Left;
        Top = point.Top;
    }

    protected override void OnClosed(EventArgs args)
    {
        _flashTimer.Stop();
        base.OnClosed(args);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint dwAffinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
