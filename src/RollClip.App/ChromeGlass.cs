using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RollClip.App;

public enum GlassVariant
{
    Surface,
    Elevated,
    Recessed,
    Rail,
    Accent
}

/// <summary>Multi-layer optical Liquid Glass panel surface. Uses frozen gradient coatings,
/// top refractive caustic sheen and asymmetric specular rims with zero runtime BlurEffect chains.</summary>
public sealed class ChromeGlass : ContentControl
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(24d, Rebuild));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(GlassVariant), typeof(ChromeGlass), new PropertyMetadata(GlassVariant.Surface, Rebuild));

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

    private Grid? _material;

    public ChromeGlass()
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        var material = new FrameworkElementFactory(typeof(Grid), "Material");
        root.AppendChild(material);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(ChromeGlass)) { VisualTree = root };
        SizeChanged += (_, _) => UpdateClip();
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
        var clip = new RectangleGeometry(new Rect(RenderSize), Radius, Radius);
        clip.Freeze();
        _material.Clip = clip;
    }

    private void UpdateMaterial()
    {
        if (_material is null)
            return;
        _material.Children.Clear();
        _material.IsHitTestVisible = false;
        UpdateClip();

        var corner = new CornerRadius(Radius);
        var innerCorner = new CornerRadius(Math.Max(0, Radius - 1.5));

        // 1. Smoked optical glass body
        var body = BuildBodyBrush(Variant);
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = body
        });

        // 2. Top-edge refractive caustic gloss
        if (Variant != GlassVariant.Recessed)
        {
            var gloss = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1)
            };
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(Variant == GlassVariant.Elevated ? (byte)32 : (byte)22, 255, 250, 240), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(8, 255, 250, 240), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 250, 240), 0.48));
            gloss.Freeze();

            _material.Children.Add(new Border
            {
                CornerRadius = corner,
                Background = gloss
            });
        }

        // 3. Asymmetric directional specular refraction rim
        var rim = BuildRimBrush(Variant);
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderBrush = rim,
            BorderThickness = new Thickness(1.1),
            Margin = new Thickness(0.5)
        });

        // 4. Inner top hairline micro-bevel
        var hairline = new SolidColorBrush(Variant == GlassVariant.Accent
            ? Color.FromArgb(58, 226, 184, 120)
            : Variant == GlassVariant.Recessed
                ? Color.FromArgb(16, 255, 255, 255)
                : Color.FromArgb(40, 248, 245, 238));
        hairline.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = hairline,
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
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(206, 28, 30, 36), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(228, 16, 18, 22), 0.55));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(212, 22, 24, 30), 1));
                break;
            case GlassVariant.Recessed:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(214, 8, 9, 12), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(224, 12, 14, 18), 1));
                break;
            case GlassVariant.Rail:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(222, 15, 17, 22), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(234, 10, 11, 15), 1));
                break;
            case GlassVariant.Accent:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(208, 32, 27, 20), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(228, 17, 15, 13), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(214, 24, 21, 16), 1));
                break;
            default:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(196, 22, 24, 29), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(220, 12, 14, 18), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(204, 18, 20, 25), 1));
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
            EndPoint = new Point(0.88, 1)
        };

        if (variant == GlassVariant.Accent)
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(172, 226, 184, 120), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(46, 226, 184, 120), 0.35));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(22, 180, 148, 96), 0.65));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(88, 226, 184, 120), 1));
        }
        else if (variant == GlassVariant.Recessed)
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(48, 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(18, 160, 168, 180), 0.5));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(64, 216, 185, 138), 1));
        }
        else
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(124, 245, 239, 230), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(32, 140, 146, 156), 0.32));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(16, 96, 101, 110), 0.64));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(74, 216, 185, 138), 1));
        }

        rim.Freeze();
        return rim;
    }
}
