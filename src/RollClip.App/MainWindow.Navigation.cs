using System.Windows;
using System.Windows.Media;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private readonly VisualBrush _navInk = new() { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute };
    private readonly RectangleGeometry _navBounds = new();
    private readonly RectangleGeometry _navCutout = new();
    private readonly RectangleGeometry _navClip = new();
    private DrawingBrush? _navMask;
    private LiquidGlassEffect? _navRefraction;

    private void NavLens_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_navThumbInitialized)
            ApplyNavThumbScale(_navSwellScale);
    }

    private void UpdateNavInk(NavigationLens lens)
    {
        var width = NavLens.ActualWidth;
        var height = NavLens.ActualHeight;
        // Ignore the tiny second rebound so the shader cannot flash back on at rest.
        if (lens.Zoom <= 1.005 || !ChromeGlass.LocalOpticsEnabled || !CanAnimateInterface ||
            !MotionCraft.CanAnimate || width < 10 || height < 10 || TopNavButtons.ActualWidth <= 0)
        {
            if (_navInk.Visual is null)
                return;

            NavInkLayer.OpacityMask = null;
            NavLens.Background = null;
            NavLens.Effect = null;
            _navInk.Visual = null;
            return;
        }

        // Mask the parent only. The brush reads the unmasked child, so there is one label
        // at each point and pointer capture, tab order and focus stay on the real buttons.
        if (_navMask is null)
        {
            var outside = new GeometryGroup
            {
                FillRule = FillRule.EvenOdd,
                Children = { _navBounds, _navCutout }
            };
            _navMask = new DrawingBrush(new GeometryDrawing(Brushes.White, null, outside))
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                ViewportUnits = BrushMappingMode.Absolute
            };
            NavLens.Clip = _navClip;
            _navRefraction = LiquidGlassEffect.TryCreate();
        }

        var track = new Rect(TopNavTrack.RenderSize);
        if (_navMask.Viewbox != track)
        {
            _navBounds.Rect = track;
            _navMask.Viewport = _navMask.Viewbox = track;
        }

        var centerX = ActiveNavThumbTranslate.X + ActiveNavThumb.ActualWidth * 0.5;
        var centerY = track.Height * 0.5;
        var spanX = width * lens.ScaleX;
        var spanY = height * lens.ScaleY;
        _navCutout.Rect = new Rect(centerX - spanX / 2, centerY - spanY / 2, spanX, spanY);
        _navCutout.RadiusX = 14 * lens.ScaleX;
        _navCutout.RadiusY = 14 * lens.ScaleY;
        _navClip.Rect = new Rect(0, 0, width, height);
        _navClip.RadiusX = _navClip.RadiusY = 14;

        var sampleWidth = spanX / lens.Zoom;
        var sampleHeight = spanY / lens.Zoom;
        _navInk.Viewbox = new Rect(centerX - sampleWidth / 2, (TopNavButtons.ActualHeight - sampleHeight) / 2,
            sampleWidth, sampleHeight);
        _navRefraction?.UpdateGeometry(width, height, 14, 8, lens.Refraction, lens.Dispersion,
            rimIntensity: 0.2, depthEffect: ChromeGlass.ActiveMetrics.DepthEffect);

        if (_navInk.Visual is null)
        {
            _navInk.Visual = TopNavButtons;
            NavLens.Background = _navInk;
            NavLens.Effect = _navRefraction;
            NavInkLayer.OpacityMask = _navMask;
        }
    }
}
