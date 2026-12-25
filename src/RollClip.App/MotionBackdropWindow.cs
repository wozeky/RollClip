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
/// <c>CaptureSourceWindow</c> and showcase vivid color pass-through and edge refraction under Clear Liquid Glass.
/// </summary>
internal sealed class MotionBackdropWindow : Window
{
    private readonly int _parentPid;
    private readonly string _hwndFile;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly List<AnimatedOrb> _orbs = [];
    private readonly List<AnimatedRibbon> _ribbons = [];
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

    private sealed record AnimatedRibbon(
        System.Windows.Shapes.Path Visual,
        TranslateTransform Translate,
        RotateTransform Rotation,
        double AmpX,
        double AmpY,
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
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = Math.Max(1024, SystemParameters.PrimaryScreenWidth);
        Height = Math.Max(768, SystemParameters.PrimaryScreenHeight);
        WindowState = WindowState.Normal;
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
        // Vivid warm + cool ambient studio light orbs (coral/amber, electric cyan, magenta/violet, emerald)
        AddOrb(560, Color.FromArgb(0xF0, 0x38, 0xBD, 0xF8), Color.FromArgb(0x64, 0x02, 0x84, 0xC7), 0.24, 0.26, 0.20, 0.14, 0.62, 0.44, 0.0);
        AddOrb(540, Color.FromArgb(0xEC, 0xF4, 0x3F, 0x5E), Color.FromArgb(0x60, 0xE1, 0x1D, 0x48), 0.76, 0.28, 0.18, 0.16, 0.50, 0.66, 1.3);
        AddOrb(520, Color.FromArgb(0xEC, 0xFB, 0x92, 0x3C), Color.FromArgb(0x5C, 0xEA, 0x58, 0x0C), 0.70, 0.74, 0.22, 0.14, 0.56, 0.48, 2.5);
        AddOrb(500, Color.FromArgb(0xE8, 0xA8, 0x55, 0xF7), Color.FromArgb(0x58, 0x7E, 0x22, 0xCE), 0.26, 0.74, 0.20, 0.16, 0.46, 0.58, 3.8);
        AddOrb(420, Color.FromArgb(0xE2, 0x10, 0xB9, 0x81), Color.FromArgb(0x4E, 0x05, 0x96, 0x69), 0.50, 0.50, 0.24, 0.18, 0.42, 0.52, 5.0);

        // Sweeping colored curved ribbons so Clear Liquid Glass visibly bends, magnifies, and splits colors at bevels
        AddRibbon(
            "M -140,180 C 160,20 460,340 760,120 C 980,-40 1160,190 1360,90",
            44, Color.FromArgb(0xE0, 0x38, 0xBD, 0xF8), Color.FromArgb(0xE0, 0xC0, 0x84, 0xFC), Color.FromArgb(0xE0, 0xFB, 0x71, 0x85),
            64, 34, 4.5, 0.58, 0.0);
        AddRibbon(
            "M -120,440 C 180,260 520,580 840,360 C 1060,210 1200,460 1380,340",
            36, Color.FromArgb(0xDC, 0xFB, 0x92, 0x3C), Color.FromArgb(0xDC, 0xF4, 0x72, 0xB6), Color.FromArgb(0xDC, 0x60, 0xA5, 0xFA),
            72, 42, -5.0, 0.48, 1.7);
        AddRibbon(
            "M -140,660 C 180,500 500,760 820,580 C 1040,460 1200,680 1380,560",
            40, Color.FromArgb(0xD8, 0x34, 0xD3, 0x99), Color.FromArgb(0xD8, 0x38, 0xBD, 0xF8), Color.FromArgb(0xD8, 0xFB, 0xBF, 0x24),
            68, 36, 4.0, 0.52, 3.2);
        // Crisp bright white/ice caustic filament ribbons for sharp optical refraction cues
        AddRibbon(
            "M -140,180 C 160,20 460,340 760,120 C 980,-40 1160,190 1360,90",
            7, Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xEE, 0xE0, 0xF2, 0xFE), Color.FromArgb(0xEE, 0xFF, 0xF1, 0xF2),
            64, 34, 4.5, 0.58, 0.0);
        AddRibbon(
            "M -120,440 C 180,260 520,580 840,360 C 1060,210 1200,460 1380,340",
            6, Color.FromArgb(0xE8, 0xFF, 0xF7, 0xED), Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xE8, 0xE0, 0xF2, 0xFE),
            72, 42, -5.0, 0.48, 1.7);

        // Crisp architectural rings for curved refraction readouts
        AddRing(280, Color.FromArgb(0xCC, 0xE0, 0xF2, 0xFE), 3.0, 0.30, 0.46, 110, 64, 0.52, 0.5);
        AddRing(340, Color.FromArgb(0xC0, 0xFD, 0xBA, 0x74), 2.5, 0.70, 0.54, 120, 72, 0.44, 2.2);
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

    private void AddRibbon(string geometryData, double thickness, Color c0, Color c1, Color c2,
        double ampX, double ampY, double swingAngle, double freq, double phase)
    {
        var stroke = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(c0, 0.0),
                new GradientStop(c1, 0.5),
                new GradientStop(c2, 1.0)
            }
        };
        stroke.Freeze();

        var translate = new TranslateTransform();
        var rotate = new RotateTransform();
        var group = new TransformGroup();
        group.Children.Add(rotate);
        group.Children.Add(translate);

        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(geometryData),
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = group,
            IsHitTestVisible = false
        };
        _stage.Children.Add(path);
        _ribbons.Add(new AnimatedRibbon(path, translate, rotate, ampX, ampY, swingAngle, freq, phase));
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

        foreach (var ribbon in _ribbons)
        {
            ribbon.Translate.X = ribbon.AmpX * Math.Sin(t * ribbon.Freq + ribbon.Phase);
            ribbon.Translate.Y = ribbon.AmpY * Math.Cos(t * ribbon.Freq * 0.85 + ribbon.Phase);
            ribbon.Rotation.Angle = ribbon.SwingAngle * Math.Sin(t * ribbon.Freq * 0.6 + ribbon.Phase);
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
                new GradientStop(Color.FromRgb(0x0E, 0x17, 0x2E), 0.0),
                new GradientStop(Color.FromRgb(0x1B, 0x16, 0x38), 0.48),
                new GradientStop(Color.FromRgb(0x13, 0x22, 0x38), 1.0)
            }
        };
        brush.Freeze();
        return brush;
    }

    private static DrawingBrush CreateCalibrationGridBrush()
    {
        var group = new DrawingGroup();

        var minorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0xBF, 0xDB, 0xFE)), 1.0);
        minorPen.Freeze();
        for (var i = 1; i < 4; i++)
        {
            var pos = i * 56.0;
            group.Children.Add(new GeometryDrawing(null, minorPen, new LineGeometry(new Point(pos, 0), new Point(pos, 224))));
            group.Children.Add(new GeometryDrawing(null, minorPen, new LineGeometry(new Point(0, pos), new Point(224, pos))));
        }

        var majorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x6E, 0xF0, 0xF9, 0xFF)), 1.4);
        majorPen.Freeze();
        group.Children.Add(new GeometryDrawing(null, majorPen, new LineGeometry(new Point(0, 0), new Point(0, 224))));
        group.Children.Add(new GeometryDrawing(null, majorPen, new LineGeometry(new Point(0, 0), new Point(224, 0))));

        var dotBrush = new SolidColorBrush(Color.FromArgb(0x96, 0xFF, 0xFF, 0xFF));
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
