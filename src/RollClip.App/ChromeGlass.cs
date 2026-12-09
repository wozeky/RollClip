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
/// Combines a clipped optical BackdropTarget blur layer (sharp text/icons on top),
/// smoked neutral body coatings, diagonal specular borders, and a 1px inner top highlight.</summary>
public sealed class ChromeGlass : ContentControl
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(24d, Rebuild));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(GlassVariant), typeof(ChromeGlass), new PropertyMetadata(GlassVariant.Surface, Rebuild));

    public static readonly DependencyProperty BackdropTargetProperty = DependencyProperty.Register(
        nameof(BackdropTarget), typeof(Visual), typeof(ChromeGlass), new PropertyMetadata(null, Rebuild));

    public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.Register(
        nameof(BlurRadius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(22d, Rebuild));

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

    private Grid? _material;
    private VisualBrush? _backdropBrush;
    private Rect _lastBackdropRect = Rect.Empty;

    public ChromeGlass()
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        var material = new FrameworkElementFactory(typeof(Grid), "Material");
        root.AppendChild(material);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(ChromeGlass)) { VisualTree = root };

        Loaded += (_, _) => UpdateBackdropViewbox();
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateBackdropViewbox();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                UpdateBackdropViewbox();
        };
        LayoutUpdated += (_, _) => UpdateBackdropViewbox();
        IsHitTestVisible = true;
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

    private void UpdateMaterial()
    {
        if (_material is null)
            return;
        _material.Children.Clear();
        _material.IsHitTestVisible = false;
        _backdropBrush = null;
        _lastBackdropRect = Rect.Empty;
        UpdateClip();

        var corner = new CornerRadius(Radius);
        var innerCorner = new CornerRadius(Math.Max(0, Radius - 1.5));

        // 0. True optical refraction: clipped backdrop blur behind glass surface (never affects ContentPresenter)
        if (BackdropTarget is { } target && BlurRadius > 0.5)
        {
            _backdropBrush = new VisualBrush(target)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            var blur = new BlurEffect
            {
                Radius = Math.Clamp(BlurRadius, 4, 36),
                RenderingBias = RenderingBias.Performance
            };
            blur.Freeze();

            _material.Children.Add(new Border
            {
                Margin = new Thickness(-28),
                Background = _backdropBrush,
                Effect = blur,
                Opacity = Variant == GlassVariant.Recessed ? 0.65 : 0.92
            });
            UpdateBackdropViewbox();
        }

        // 1. Smoked pure monochrome obsidian body
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = BuildBodyBrush(Variant)
        });

        // 2. Top-edge cool silver-white caustic sheen
        if (Variant != GlassVariant.Recessed)
        {
            var gloss = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1)
            };
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(Variant == GlassVariant.Elevated ? (byte)34 : (byte)22, 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(9, 255, 255, 255), 0.22));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.52));
            gloss.Freeze();

            _material.Children.Add(new Border
            {
                CornerRadius = corner,
                Background = gloss
            });
        }

        // 3. Multi-stop diagonal specular refraction rim (#99FFFFFF -> #22FFFFFF -> #08FFFFFF -> #4DFFFFFF)
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderBrush = BuildRimBrush(Variant),
            BorderThickness = new Thickness(1.1),
            Margin = new Thickness(0.5)
        });

        // 4. Inner 1px top light highlight
        var highlight = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var peak = Variant == GlassVariant.Recessed ? (byte)28 : Variant == GlassVariant.Elevated ? (byte)88 : (byte)64;
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(peak, 255, 255, 255), 0.5));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        highlight.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = highlight,
            BorderThickness = new Thickness(0, 1, 0, 0),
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
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(172, 22, 24, 30), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(196, 11, 12, 16), 0.55));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(178, 17, 19, 25), 1));
                break;
            case GlassVariant.Recessed:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(186, 7, 8, 11), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(204, 10, 11, 15), 1));
                break;
            case GlassVariant.Rail:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(174, 15, 16, 21), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(190, 9, 10, 14), 1));
                break;
            case GlassVariant.Accent:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(178, 26, 28, 36), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(194, 14, 16, 21), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(182, 22, 24, 32), 1));
                break;
            default:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(156, 18, 20, 26), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(180, 9, 10, 14), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(164, 14, 16, 21), 1));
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
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 255, 255, 255), 0.34));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x06, 255, 255, 255), 0.66));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x2E, 255, 255, 255), 1));
        }
        else
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x99, 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x22, 255, 255, 255), 0.34));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 255, 255, 255), 0.66));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x4D, 255, 255, 255), 1));
        }

        rim.Freeze();
        return rim;
    }
}
