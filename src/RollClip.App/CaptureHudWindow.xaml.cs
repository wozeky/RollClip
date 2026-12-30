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
    private const uint MonitorDefaultToNearest = 2;

    private static readonly SolidColorBrush WarningBrush = CreateFrozenBrush(245, 158, 11);
    private static readonly SolidColorBrush SuccessBrush = CreateFrozenBrush(74, 222, 128);
    private static readonly SolidColorBrush SessionBrush = CreateFrozenBrush(239, 68, 68);
    private static readonly SolidColorBrush ReplayBrush = CreateFrozenBrush(226, 232, 240);

    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(2400) };
    private HudCorner _corner = HudCorner.TopRight;
    private nint _targetWindow;
    private string _liveText = "";
    private bool _isSessionRecording;
    private string? _flashText;
    private bool _flashWarning;
    private bool _affinityVerified;
    private bool _affinityFailed;

    public bool AffinityVerified => _affinityVerified;

    public CaptureHudWindow()
    {
        InitializeComponent();
        _flashTimer.Tick += OnFlashTimerTick;
        SizeChanged += OnHudSizeChanged;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void OnFlashTimerTick(object? sender, EventArgs args)
    {
        _flashTimer.Stop();
        _flashText = null;
        ApplyTextAndPosition();
    }

    private void OnHudSizeChanged(object sender, SizeChangedEventArgs args) => PositionInCorner();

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

    public void Configure(HudCorner corner, nint targetWindow = 0)
    {
        _corner = Enum.IsDefined(corner) ? corner : HudCorner.TopRight;
        _targetWindow = targetWindow;
        PositionInCorner();
    }

    public void ShowStatus(string text, bool isSessionRecording)
    {
        if (_affinityFailed)
            return;
        var changed = _liveText != text || _isSessionRecording != isSessionRecording;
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
            ApplyTextAndPosition();
            return;
        }
        if (changed && string.IsNullOrEmpty(_flashText))
            ApplyTextAndPosition();
    }

    public void FlashEvent(string eventText, bool isWarning = false)
    {
        if (_affinityFailed)
            return;
        _flashText = eventText;
        _flashWarning = isWarning;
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
        var nextText = showingFlash ? _flashText! : _liveText;
        var nextBrush = showingFlash
            ? (_flashWarning ? WarningBrush : SuccessBrush)
            : (_isSessionRecording ? SessionBrush : ReplayBrush);

        var textChanged = StatusText.Text != nextText;
        if (textChanged)
            StatusText.Text = nextText;
        if (!ReferenceEquals(SignalDot.Fill, nextBrush))
            SignalDot.Fill = nextBrush;

        if (textChanged)
            UpdateLayout();
        PositionInCorner();
    }

    private void PositionInCorner()
    {
        var work = ResolveTargetWorkArea();
        var width = ActualWidth > 0 ? ActualWidth : 180;
        var height = ActualHeight > 0 ? ActualHeight : 34;
        var point = HudPlacement.Calculate(work, width, height, _corner);
        Left = point.Left;
        Top = point.Top;
    }

    private HudRect ResolveTargetWorkArea()
    {
        if (_targetWindow != 0)
        {
            var monitor = MonitorFromWindow(_targetWindow, MonitorDefaultToNearest);
            if (monitor != 0)
            {
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfoW(monitor, ref info))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                    var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                    var left = info.rcWork.Left / scaleX;
                    var top = info.rcWork.Top / scaleY;
                    var width = (info.rcWork.Right - info.rcWork.Left) / scaleX;
                    var height = (info.rcWork.Bottom - info.rcWork.Top) / scaleY;
                    if (width > 0 && height > 0)
                        return new HudRect(left, top, width, height);
                }
            }
        }

        var primary = SystemParameters.WorkArea;
        return new HudRect(primary.Left, primary.Top, primary.Width, primary.Height);
    }

    protected override void OnClosed(EventArgs args)
    {
        _flashTimer.Stop();
        _flashTimer.Tick -= OnFlashTimerTick;
        SizeChanged -= OnHudSizeChanged;
        base.OnClosed(args);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public WinRect rcMonitor;
        public WinRect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint dwAffinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);
}
