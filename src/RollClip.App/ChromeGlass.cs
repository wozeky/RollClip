using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RollClip.App;

public enum GlassVariant
{
    Surface,
    Elevated,
    Recessed,
    Rail,
    Accent
}

/// <summary>Multi-layer monochrome obsidian Liquid Glass panel surface.
/// Combines a clipped optical BackdropTarget blur + ps_2_0 lens refraction shader (sharp text/icons on top),
/// translucent smoked body coatings, dual-sided Fresnel specular borders, and top/bottom inner caustic highlights.</summary>
public sealed class ChromeGlass : ContentControl
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(24d, Rebuild));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(GlassVariant), typeof(ChromeGlass), new PropertyMetadata(GlassVariant.Surface, Rebuild));

    public static readonly DependencyProperty BackdropTargetProperty = DependencyProperty.Register(
        nameof(BackdropTarget), typeof(Visual), typeof(ChromeGlass), new PropertyMetadata(null, Rebuild));

    public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.Register(
        nameof(BlurRadius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(12d, Rebuild));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public GlassVariant Variant
    {
        get => (GlassVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public Visual? BackdropTarget
    {
        get => (Visual?)GetValue(BackdropTargetProperty);
        set => SetValue(BackdropTargetProperty, value);
    }

    public double BlurRadius
    {
        get => (double)GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    private static readonly SolidColorBrush BackdropFallbackBrush = CreateBackdropFallbackBrush();

    private Grid? _material;
    private VisualBrush? _backdropBrush;
    private LiquidGlassEffect? _glassEffect;
    private Rect _lastBackdropRect = Rect.Empty;
    private bool _layoutSubscribed;

    public ChromeGlass()
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        var material = new FrameworkElementFactory(typeof(Grid), "Material");
        root.AppendChild(material);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(ChromeGlass)) { VisualTree = root };

        Loaded += (_, _) =>
        {
            if (!_layoutSubscribed)
            {
                LayoutUpdated += OnLayoutUpdated;
                _layoutSubscribed = true;
            }
            UpdateBackdropViewbox();
            UpdateLensOptics();
        };
        Unloaded += (_, _) =>
        {
            if (_layoutSubscribed)
            {
                LayoutUpdated -= OnLayoutUpdated;
                _layoutSubscribed = false;
            }
        };
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateBackdropViewbox();
            UpdateLensOptics();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                UpdateBackdropViewbox();
                UpdateLensOptics();
            }
        };
        IsHitTestVisible = true;
    }

    private void OnLayoutUpdated(object? sender, EventArgs args) => UpdateBackdropViewbox();

    private static SolidColorBrush CreateBackdropFallbackBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(5, 5, 7));
        brush.Freeze();
        return brush;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _material = (Grid)GetTemplateChild("Material");
        UpdateMaterial();
    }

    private static void Rebuild(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ChromeGlass)d).UpdateMaterial();

    private void UpdateClip()
    {
        if (_material is null)
            return;
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (width <= 0 || height <= 0)
            return;
        var radius = Math.Min(Radius, Math.Min(width, height) / 2.0);
        var clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
        clip.Freeze();
        _material.Clip = clip;
    }

    private void UpdateBackdropViewbox()
    {
        if (_backdropBrush is null || !IsVisible || ActualWidth < 1 || ActualHeight < 1)
            return;
        var target = BackdropTarget;
        if (target is null ||
            PresentationSource.FromVisual(this) is null ||
            PresentationSource.FromVisual(target) is null ||
            FindCommonVisualAncestor(target) is null)
            return;

        Point origin;
        try
        {
            origin = TransformToVisual(target).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        const double bleed = 28;
        var rect = new Rect(origin.X - bleed, origin.Y - bleed, ActualWidth + bleed * 2, ActualHeight + bleed * 2);
        if (!_lastBackdropRect.IsEmpty &&
            Math.Abs(rect.X - _lastBackdropRect.X) < 0.5 &&
            Math.Abs(rect.Y - _lastBackdropRect.Y) < 0.5 &&
            Math.Abs(rect.Width - _lastBackdropRect.Width) < 0.5 &&
            Math.Abs(rect.Height - _lastBackdropRect.Height) < 0.5)
            return;

        _lastBackdropRect = rect;
        _backdropBrush.Viewbox = rect;
    }

    private void UpdateLensOptics()
    {
        if (_glassEffect is null)
            return;
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        if (w < 4 || h < 4)
            return;

        var bevelWidth = Variant == GlassVariant.Surface
            ? Math.Clamp(Math.Min(w, h) * 0.14, 18, 34)
            : Math.Clamp(Math.Min(w, h) * 0.42, 12, 28);
        var refractionFactor = Variant == GlassVariant.Elevated ? 0.72 : Variant == GlassVariant.Recessed ? 0.42 : 0.56;
        var dispersionPx = Variant == GlassVariant.Elevated ? 4.4 : Variant == GlassVariant.Recessed ? 2.0 : 3.2;
        var rimIntensity = Variant == GlassVariant.Elevated ? 1.22 : Variant == GlassVariant.Recessed ? 0.62 : 0.96;

        _glassEffect.UpdateGeometry(w, h, Radius, bevelWidth, bevelWidth * refractionFactor, dispersionPx, rimIntensity);
    }

    private void UpdateMaterial()
    {
        if (_material is null)
            return;
        _material.Children.Clear();
        _material.IsHitTestVisible = false;
        _backdropBrush = null;
        _glassEffect = null;
        _lastBackdropRect = Rect.Empty;
        UpdateClip();

        var corner = new CornerRadius(Radius);
        var innerCorner = new CornerRadius(Math.Max(0, Radius - 1.5));

        // 0. True optical refraction: clipped backdrop blur + ps_2_0 lens shader (never affects ContentPresenter)
        if (BackdropTarget is { } target)
        {
            _backdropBrush = new VisualBrush(target)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };

            var backdropBorder = new Border
            {
                Margin = new Thickness(-28),
                Background = _backdropBrush
            };
            if (BlurRadius > 0.5)
            {
                var blur = new BlurEffect
                {
                    Radius = Math.Clamp(BlurRadius, 4, 28),
                    RenderingBias = RenderingBias.Performance
                };
                blur.Freeze();
                backdropBorder.Effect = blur;
            }

            _glassEffect = LiquidGlassEffect.TryCreate();
            var lensHost = new Grid
            {
                ClipToBounds = true,
                Background = BackdropFallbackBrush,
                Opacity = Variant == GlassVariant.Recessed ? 0.88 : 0.98,
                Effect = _glassEffect
            };
            lensHost.Children.Add(backdropBorder);
            _material.Children.Add(lensHost);

            UpdateBackdropViewbox();
            UpdateLensOptics();
        }

        // 1. Crystal-tinted smoked monochrome obsidian body
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = BuildBodyBrush(Variant)
        });

        // 2. Convex liquid dome gloss + bottom caustic internal reflection sheen
        var gloss = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1)
        };
        if (Variant == GlassVariant.Elevated)
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x3A, 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 228, 242, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.50));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 216, 238, 255), 1));
        }
        else if (Variant == GlassVariant.Recessed)
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.45));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 216, 238, 255), 1));
        }
        else
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x24, 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x0A, 228, 242, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.48));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x0A, 216, 238, 255), 1));
        }
        gloss.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = gloss
        });

        // 3. Multi-stop diagonal specular Fresnel refraction rim
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderBrush = BuildRimBrush(Variant),
            BorderThickness = new Thickness(1.25),
            Margin = new Thickness(0.5)
        });

        // 4a. Inner 1px top specular light lip
        var highlight = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var topPeak = Variant == GlassVariant.Recessed ? (byte)0x40 : Variant == GlassVariant.Elevated ? (byte)0xB0 : (byte)0x80;
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(topPeak, 255, 255, 255), 0.5));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        highlight.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = highlight,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(1.5)
        });

        // 4b. Inner 1px bottom internal caustic reflection lip
        var bottomCaustic = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var botPeak = Variant == GlassVariant.Recessed ? (byte)0x20 : Variant == GlassVariant.Elevated ? (byte)0x58 : (byte)0x38;
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 216, 238, 255), 0));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(botPeak, 220, 238, 255), 0.5));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 216, 238, 255), 1));
        bottomCaustic.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = bottomCaustic,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(1.5)
        });
    }

    private static LinearGradientBrush BuildBodyBrush(GlassVariant variant)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.85, 1)
        };

        switch (variant)
        {
            case GlassVariant.Elevated:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x54, 22, 26, 40), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x6C, 9, 11, 18), 0.55));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x58, 19, 25, 38), 1));
                break;
            case GlassVariant.Recessed:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x7A, 8, 10, 14), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x8E, 12, 14, 20), 1));
                break;
            case GlassVariant.Rail:
            case GlassVariant.Accent:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x60, 22, 26, 40), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x76, 11, 13, 20), 1));
                break;
            default:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x76, 18, 22, 32), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x8E, 8, 10, 16), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x7A, 16, 20, 30), 1));
                break;
        }

        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush BuildRimBrush(GlassVariant variant)
    {
        var rim = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };

        if (variant == GlassVariant.Recessed)
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x74, 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x20, 255, 255, 255), 0.34));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x0C, 255, 255, 255), 0.66));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x48, 216, 238, 255), 1));
        }
        else
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0xD6, 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x36, 255, 255, 255), 0.30));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 255, 255, 255), 0.64));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x84, 226, 242, 255), 1));
        }

        rim.Freeze();
        return rim;
    }
}
