using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RollClip.App;

public static partial class MotionCraft
{
    // #1 3D tilt: subtle pointer-reactive 2.5D perspective tilt + lift on glass cards & capsules.
    public static readonly DependencyProperty EnableTiltProperty =
        DependencyProperty.RegisterAttached("EnableTilt", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnEnableTiltChanged));

    public static bool GetEnableTilt(DependencyObject element) => (bool)element.GetValue(EnableTiltProperty);
    public static void SetEnableTilt(DependencyObject element, bool value) => element.SetValue(EnableTiltProperty, value);

    // #11 Input clear with dissolve: attached behavior on TextBox clear button.
    public static readonly DependencyProperty ClearTargetProperty =
        DependencyProperty.RegisterAttached("ClearTarget", typeof(TextBox), typeof(MotionCraft),
            new PropertyMetadata(null, OnClearTargetChanged));

    public static TextBox? GetClearTarget(DependencyObject element) => (TextBox?)element.GetValue(ClearTargetProperty);
    public static void SetClearTarget(DependencyObject element, TextBox? value) => element.SetValue(ClearTargetProperty, value);

    // #15 Organic shimmer: diagonal optical light sweep on skeletons and elevated glass accents.
    public static readonly DependencyProperty OrganicShimmerProperty =
        DependencyProperty.RegisterAttached("OrganicShimmer", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnOrganicShimmerChanged));

    public static bool GetOrganicShimmer(DependencyObject element) => (bool)element.GetValue(OrganicShimmerProperty);
    public static void SetOrganicShimmer(DependencyObject element, bool value) => element.SetValue(OrganicShimmerProperty, value);

    // #16 Dropdown menu morph: smooth spring scale + slide expansion when ComboBox popup opens.
    public static readonly DependencyProperty MorphDropDownProperty =
        DependencyProperty.RegisterAttached("MorphDropDown", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnMorphDropDownChanged));

    public static bool GetMorphDropDown(DependencyObject element) => (bool)element.GetValue(MorphDropDownProperty);
    public static void SetMorphDropDown(DependencyObject element, bool value) => element.SetValue(MorphDropDownProperty, value);

    // #14 Shimmer text: subtle metallic sweep across hero/eyebrow labels.
    public static readonly DependencyProperty ShimmerTextProperty =
        DependencyProperty.RegisterAttached("ShimmerText", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnShimmerTextChanged));

    public static bool GetShimmerText(DependencyObject element) => (bool)element.GetValue(ShimmerTextProperty);
    public static void SetShimmerText(DependencyObject element, bool value) => element.SetValue(ShimmerTextProperty, value);

    private static void OnEnableTiltChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        element.MouseMove -= Tilt_MouseMove;
        element.MouseLeave -= Tilt_MouseLeave;
        element.Unloaded -= Tilt_Unloaded;
        if ((bool)e.NewValue)
        {
            element.MouseMove += Tilt_MouseMove;
            element.MouseLeave += Tilt_MouseLeave;
            element.Unloaded += Tilt_Unloaded;
        }
    }

    private static void Tilt_MouseMove(object sender, MouseEventArgs e)
    {
        if (!CanAnimate || sender is not FrameworkElement element || element.ActualWidth <= 4 || element.ActualHeight <= 4)
            return;

        var pos = e.GetPosition(element);
        var nx = Math.Clamp((pos.X / element.ActualWidth) * 2.0 - 1.0, -1.0, 1.0);
        var ny = Math.Clamp((pos.Y / element.ActualHeight) * 2.0 - 1.0, -1.0, 1.0);

        var group = EnsureTransformGroup(element);
        var scale = (ScaleTransform)group.Children[0];
        var skew = (SkewTransform)group.Children[1];
        var translate = (TranslateTransform)group.Children[3];

        var duration = TimeSpan.FromMilliseconds(110);
        skew.BeginAnimation(SkewTransform.AngleXProperty, new DoubleAnimation(ny * -1.4, duration));
        skew.BeginAnimation(SkewTransform.AngleYProperty, new DoubleAnimation(nx * 1.4, duration));
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(nx * 2.2, duration));
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(ny * 1.8 - 1.5, duration));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.008, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.008, duration));
    }

    private static void Tilt_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element)
            ResetTilt(element, animate: CanAnimate);
    }

    private static void Tilt_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
            ResetTilt(element, animate: false);
    }

    private static void ResetTilt(FrameworkElement element, bool animate)
    {
        if (element.RenderTransform is not TransformGroup group || group.Children.Count < 4)
            return;

        var scale = (ScaleTransform)group.Children[0];
        var skew = (SkewTransform)group.Children[1];
        var translate = (TranslateTransform)group.Children[3];
        if (!animate)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            skew.BeginAnimation(SkewTransform.AngleXProperty, null);
            skew.BeginAnimation(SkewTransform.AngleYProperty, null);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        skew.BeginAnimation(SkewTransform.AngleXProperty, new DoubleAnimation(0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        skew.BeginAnimation(SkewTransform.AngleYProperty, new DoubleAnimation(0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private static void OnClearTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Button button)
            return;

        button.Click -= ClearButton_Click;
        if (e.NewValue is TextBox)
            button.Click += ClearButton_Click;
    }

    private static void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || GetClearTarget(button) is not { } box)
            return;

        if (string.IsNullOrEmpty(box.Text))
            return;

        if (!CanAnimate || box.Template?.FindName("PART_ContentHost", box) is not FrameworkElement host)
        {
            box.Clear();
            box.Focus();
            return;
        }

        var group = EnsureTransformGroup(host);
        var translate = (TranslateTransform)group.Children[3];
        var duration = TimeSpan.FromMilliseconds(140);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        var dissolve = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        dissolve.Completed += (_, _) =>
        {
            box.Clear();
            host.BeginAnimation(UIElement.OpacityProperty, null);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            host.Opacity = 1;
            translate.X = 0;
            box.Focus();
        };
        host.BeginAnimation(UIElement.OpacityProperty, dissolve);
        translate.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, 12, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private static void OnOrganicShimmerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        element.Loaded -= Shimmer_Sync;
        element.Unloaded -= Shimmer_Stop;
        element.IsVisibleChanged -= Shimmer_VisibilityChanged;
        if ((bool)e.NewValue)
        {
            element.Loaded += Shimmer_Sync;
            element.Unloaded += Shimmer_Stop;
            element.IsVisibleChanged += Shimmer_VisibilityChanged;
            SyncOrganicShimmer(element);
        }
        else
        {
            StopOrganicShimmer(element);
        }
    }

    private static void Shimmer_Sync(object sender, RoutedEventArgs e) => SyncOrganicShimmer((FrameworkElement)sender);
    private static void Shimmer_Stop(object sender, RoutedEventArgs e) => StopOrganicShimmer((FrameworkElement)sender);
    private static void Shimmer_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        => SyncOrganicShimmer((FrameworkElement)sender);

    private static void SyncOrganicShimmer(FrameworkElement element)
    {
        if (!CanAnimate || !element.IsLoaded || !element.IsVisible)
        {
            StopOrganicShimmer(element);
            return;
        }

        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform(-220, 0);
        element.RenderTransform = transform;
        var sweep = new DoubleAnimation(-240, 520, TimeSpan.FromMilliseconds(1650))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        transform.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private static void StopOrganicShimmer(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform transform)
            transform.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private static void OnMorphDropDownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Popup popup)
            return;

        popup.Opened -= Popup_Opened;
        if ((bool)e.NewValue)
            popup.Opened += Popup_Opened;
    }

    private static void Popup_Opened(object? sender, EventArgs e)
    {
        if (!CanAnimate || sender is not Popup { Child: FrameworkElement child })
            return;

        var group = EnsureTransformGroup(child);
        child.RenderTransformOrigin = new Point(0.5, 0.0);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];
        var duration = TimeSpan.FromMilliseconds(190);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.90, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-6, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        child.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private static void OnShimmerTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
            return;

        text.Loaded -= ShimmerText_Sync;
        text.Unloaded -= ShimmerText_Stop;
        text.IsVisibleChanged -= ShimmerText_VisibilityChanged;
        if ((bool)e.NewValue)
        {
            text.Loaded += ShimmerText_Sync;
            text.Unloaded += ShimmerText_Stop;
            text.IsVisibleChanged += ShimmerText_VisibilityChanged;
            SyncShimmerText(text);
        }
        else
        {
            StopShimmerText(text);
        }
    }

    private static void ShimmerText_Sync(object sender, RoutedEventArgs e) => SyncShimmerText((TextBlock)sender);
    private static void ShimmerText_Stop(object sender, RoutedEventArgs e) => StopShimmerText((TextBlock)sender);
    private static void ShimmerText_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        => SyncShimmerText((TextBlock)sender);

    private static void SyncShimmerText(TextBlock text)
    {
        if (!CanAnimate || !text.IsLoaded || !text.IsVisible)
        {
            StopShimmerText(text);
            return;
        }

        var transform = new TranslateTransform(-0.6, 0);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            RelativeTransform = transform,
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x88, 0x8C, 0x99), 0.0),
                new GradientStop(Color.FromRgb(0x9E, 0xA3, 0xB2), 0.36),
                new GradientStop(Color.FromRgb(0xFF, 0xFF, 0xFF), 0.50),
                new GradientStop(Color.FromRgb(0x9E, 0xA3, 0xB2), 0.64),
                new GradientStop(Color.FromRgb(0x88, 0x8C, 0x99), 1.0)
            }
        };
        text.Foreground = brush;
        var sweep = new DoubleAnimation(-0.85, 0.85, TimeSpan.FromMilliseconds(2800))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = false,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        transform.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private static void StopShimmerText(TextBlock text)
    {
        if (text.Foreground is LinearGradientBrush { RelativeTransform: TranslateTransform transform })
            transform.BeginAnimation(TranslateTransform.XProperty, null);
    }
}
