using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RollClip.App;

/// <summary>
/// Standalone animated top-level backdrop window launched in a separate OS process during
/// <c>--motion-demo</c> so <c>XamlTemplates.FX.Wpf</c> can bind its foreign HWND via
/// <c>CaptureSourceWindow</c> and demonstrate live GPU glass refraction under external screen capture.
/// </summary>
internal sealed class MotionBackdropWindow : Window
{
    private readonly int _parentPid;
    private readonly string _hwndFile;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly List<AnimatedOrb> _orbs = [];
    private readonly List<AnimatedBar> _bars = [];
    private readonly List<AnimatedRing> _rings = [];
    private readonly Canvas _stage;
    private bool _hwndPublished;

    private sealed record AnimatedOrb(
        Ellipse Visual,
        double BaseXFraction,
        double BaseYFraction,
        double AmpXFraction,
        double AmpYFraction,
        double FreqX,
        double FreqY,
        double Phase);

    private sealed record AnimatedBar(
        Border Visual,
        RotateTransform Rotation,
        double BaseXFraction,
        double BaseYFraction,
        double DriftX,
        double DriftY,
        double BaseAngle,
        double SwingAngle,
        double Freq,
        double Phase);

    private sealed record AnimatedRing(
        Ellipse Visual,
        double BaseXFraction,
        double BaseYFraction,
        double AmpX,
        double AmpY,
        double Freq,
        double Phase);

    public MotionBackdropWindow(int parentPid, string hwndFile)
    {
        _parentPid = parentPid;
        _hwndFile = hwndFile;

        Title = "RollClip Motion Backdrop";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = CreateBaseGradient();

        _stage = new Canvas { ClipToBounds = true };
        var root = new Grid();
        root.Children.Add(new Border { Background = CreateCalibrationGridBrush(), IsHitTestVisible = false });
        root.Children.Add(_stage);
        Content = root;

        BuildAnimatedElements();

        ContentRendered += OnBackdropRendered;
        SizeChanged += (_, _) => UpdateFrame();
        Closed += OnBackdropClosed;

        _watchdog.Tick += OnWatchdogTick;
        _watchdog.Start();
    }

    private void OnBackdropRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnBackdropRendered;
        UpdateFrame();
        CompositionTarget.Rendering += OnRenderFrame;
        PublishHwnd();
    }

    private void OnRenderFrame(object? sender, EventArgs args) => UpdateFrame();

    private void OnBackdropClosed(object? sender, EventArgs args)
    {
        CompositionTarget.Rendering -= OnRenderFrame;
        _watchdog.Stop();
    }

    private void OnWatchdogTick(object? sender, EventArgs args)
    {
        if (_clock.Elapsed > TimeSpan.FromMinutes(5))
        {
            Close();
            return;
        }

        try
        {
            using var parent = Process.GetProcessById(_parentPid);
            if (parent.HasExited)
                Close();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            Close();
        }
    }

    private void PublishHwnd()
    {
        if (_hwndPublished)
            return;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
            return;

        _hwndPublished = true;
        try
        {
            var directory = System.IO.Path.GetDirectoryName(_hwndFile);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var temp = _hwndFile + ".tmp";
            File.WriteAllText(temp, handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            File.Move(temp, _hwndFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("Motion backdrop HWND publish failed: " + error.Message);
        }
    }

    private void BuildAnimatedElements()
    {
        // High-contrast glowing studio light orbs (cool cyan, violet, warm coral, emerald)
        AddOrb(540, Color.FromArgb(0xEE, 0x38, 0xBD, 0xF8), Color.FromArgb(0x58, 0x0E, 0xA5, 0xE9), 0.30, 0.28, 0.24, 0.16, 0.62, 0.44, 0.0);
        AddOrb(500, Color.FromArgb(0xE8, 0x8B, 0x5C, 0xF6), Color.FromArgb(0x52, 0x6D, 0x28, 0xD9), 0.72, 0.36, 0.22, 0.18, 0.50, 0.68, 1.4);
        AddOrb(460, Color.FromArgb(0xE6, 0xFB, 0x92, 0x3C), Color.FromArgb(0x50, 0xEA, 0x58, 0x0C), 0.62, 0.74, 0.26, 0.14, 0.56, 0.48, 2.7);
        AddOrb(440, Color.FromArgb(0xDC, 0x10, 0xB9, 0x81), Color.FromArgb(0x46, 0x05, 0x96, 0x69), 0.24, 0.72, 0.20, 0.18, 0.46, 0.58, 4.1);

        // Crisp luminous diagonal light bars whose straight edges visibly bend and split at glass bevels
        AddBar(620, 14, Color.FromArgb(0xE8, 0xE0, 0xF2, 0xFE), Color.FromArgb(0xA0, 0x38, 0xBD, 0xF8), 0.36, 0.26, 150, 70, -18, 8, 0.55, 0.2);
        AddBar(580, 12, Color.FromArgb(0xE2, 0xFD, 0xBA, 0x74), Color.FromArgb(0x96, 0xF9, 0x73, 0x16), 0.64, 0.70, 160, 80, 16, 9, 0.48, 1.9);
        AddBar(520, 10, Color.FromArgb(0xDC, 0xDD, 0xD6, 0xFE), Color.FromArgb(0x90, 0x8B, 0x5C, 0xF6), 0.50, 0.50, 180, 95, -28, 11, 0.42, 3.3);

        // Crisp architectural rings for curved refraction readouts
        AddRing(280, Color.FromArgb(0xB8, 0x7D, 0xD3, 0xFC), 3.0, 0.32, 0.48, 120, 70, 0.52, 0.5);
        AddRing(340, Color.FromArgb(0xA6, 0xC4, 0xB5, 0xFD), 2.5, 0.68, 0.52, 130, 80, 0.44, 2.2);
    }

    private void AddOrb(double size, Color core, Color mid, double bx, double by, double ax, double ay, double fx, double fy, double phase)
    {
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(core, 0.0),
                new GradientStop(mid, 0.46),
                new GradientStop(Color.FromArgb(0x00, mid.R, mid.G, mid.B), 1.0)
            }
        };
        brush.Freeze();
        var orb = new Ellipse { Width = size, Height = size, Fill = brush, IsHitTestVisible = false };
        _stage.Children.Add(orb);
        _orbs.Add(new AnimatedOrb(orb, bx, by, ax, ay, fx, fy, phase));
    }

    private void AddBar(double width, double height, Color start, Color end, double bx, double by, double dx, double dy,
        double baseAngle, double swing, double freq, double phase)
    {
        var brush = new LinearGradientBrush(start, end, 0);
        brush.Freeze();
        var rotation = new RotateTransform(baseAngle);
        var bar = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(height / 2.0),
            Background = brush,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = rotation,
            IsHitTestVisible = false
        };
        _stage.Children.Add(bar);
        _bars.Add(new AnimatedBar(bar, rotation, bx, by, dx, dy, baseAngle, swing, freq, phase));
    }

    private void AddRing(double size, Color stroke, double thickness, double bx, double by, double ax, double ay, double freq, double phase)
    {
        var brush = new SolidColorBrush(stroke);
        brush.Freeze();
        var ring = new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = brush,
            StrokeThickness = thickness,
            IsHitTestVisible = false
        };
        _stage.Children.Add(ring);
        _rings.Add(new AnimatedRing(ring, bx, by, ax, ay, freq, phase));
    }

    private void UpdateFrame()
    {
        var width = _stage.ActualWidth;
        var height = _stage.ActualHeight;
        if (width < 10 || height < 10)
            return;

        var t = _clock.Elapsed.TotalSeconds;

        foreach (var orb in _orbs)
        {
            var cx = width * (orb.BaseXFraction + orb.AmpXFraction * Math.Sin(t * orb.FreqX + orb.Phase));
            var cy = height * (orb.BaseYFraction + orb.AmpYFraction * Math.Cos(t * orb.FreqY + orb.Phase));
            Canvas.SetLeft(orb.Visual, cx - orb.Visual.Width * 0.5);
            Canvas.SetTop(orb.Visual, cy - orb.Visual.Height * 0.5);
        }

        foreach (var bar in _bars)
        {
            var cx = width * bar.BaseXFraction + bar.DriftX * Math.Sin(t * bar.Freq + bar.Phase);
            var cy = height * bar.BaseYFraction + bar.DriftY * Math.Cos(t * bar.Freq * 0.8 + bar.Phase);
            Canvas.SetLeft(bar.Visual, cx - bar.Visual.Width * 0.5);
            Canvas.SetTop(bar.Visual, cy - bar.Visual.Height * 0.5);
            bar.Rotation.Angle = bar.BaseAngle + bar.SwingAngle * Math.Sin(t * bar.Freq * 0.7 + bar.Phase);
        }

        foreach (var ring in _rings)
        {
            var cx = width * ring.BaseXFraction + ring.AmpX * Math.Cos(t * ring.Freq + ring.Phase);
            var cy = height * ring.BaseYFraction + ring.AmpY * Math.Sin(t * ring.Freq * 1.1 + ring.Phase);
            Canvas.SetLeft(ring.Visual, cx - ring.Visual.Width * 0.5);
            Canvas.SetTop(ring.Visual, cy - ring.Visual.Height * 0.5);
        }
    }

    private static LinearGradientBrush CreateBaseGradient()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x0B, 0x11, 0x22), 0.0),
                new GradientStop(Color.FromRgb(0x14, 0x1E, 0x38), 0.5),
                new GradientStop(Color.FromRgb(0x0D, 0x13, 0x26), 1.0)
            }
        };
        brush.Freeze();
        return brush;
    }

    private static DrawingBrush CreateCalibrationGridBrush()
    {
        var group = new DrawingGroup();

        var minorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0x93, 0xC5, 0xFD)), 1.0);
        minorPen.Freeze();
        for (var i = 1; i < 4; i++)
        {
            var pos = i * 56.0;
            group.Children.Add(new GeometryDrawing(null, minorPen, new LineGeometry(new Point(pos, 0), new Point(pos, 224))));
            group.Children.Add(new GeometryDrawing(null, minorPen, new LineGeometry(new Point(0, pos), new Point(224, pos))));
        }

        var majorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x68, 0xE0, 0xF2, 0xFE)), 1.5);
        majorPen.Freeze();
        group.Children.Add(new GeometryDrawing(null, majorPen, new LineGeometry(new Point(0, 0), new Point(0, 224))));
        group.Children.Add(new GeometryDrawing(null, majorPen, new LineGeometry(new Point(0, 0), new Point(224, 0))));

        var dotBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
        dotBrush.Freeze();
        group.Children.Add(new GeometryDrawing(dotBrush, null, new EllipseGeometry(new Point(0, 0), 2.5, 2.5)));

        group.Freeze();
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 224, 224),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }
}
