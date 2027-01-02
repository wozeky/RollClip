using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RollClip.Core;

namespace RollClip.App;

public static partial class MotionCraft
{
    // Keep direct button feedback (especially F8), skip continuous pointer effects during capture.
    internal static bool CaptureActive { get; set; }

    private static void ClearGlint(FrameworkElement element)
    {
        if (element is Button button && button.Template?.FindName("PointerGlint", button) is Border border)
            border.Background = null;
    }

    private static void MoveGlint(Button button, Point pointer)
    {
        if (button.Template?.FindName("PointerGlint", button) is not Border border)
            return;

        if (ChromeGlass.ReduceTransparency || ChromeGlass.ActiveStyleProfile == GlassStyleProfile.Lite)
        {
            border.Background = null;
            return;
        }
        if (border.Background is not RadialGradientBrush light)
        {
            light = new RadialGradientBrush(Color.FromArgb(72, 255, 255, 255), Colors.Transparent)
            {
                MappingMode = BrushMappingMode.Absolute,
                RadiusX = 48,
                RadiusY = 34
            };
            border.Background = light;
        }
        light.Center = light.GradientOrigin = pointer;
    }

    // Exercise the visual gesture without invoking the button's capture or sharing command.
    internal static async Task DemoPressAsync(Button button)
    {
        var center = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
        BeginLiquidPress(button, center);
        await Task.Delay(180);
        ScheduleLiquidRelease(button, GetOrCreateState(button));
        await Task.Delay(210);
    }

    public static readonly DependencyProperty DropletScaleProperty =
        DependencyProperty.RegisterAttached("DropletScale", typeof(double), typeof(MotionCraft),
            new PropertyMetadata(1d, (d, e) => ScaleDroplet((FrameworkElement)d, (double)e.NewValue)));

    public static double GetDropletScale(DependencyObject element) => (double)element.GetValue(DropletScaleProperty);
    public static void SetDropletScale(DependencyObject element, double value) => element.SetValue(DropletScaleProperty, value);

    public static readonly DependencyProperty ThumbBodyOpacityProperty =
        DependencyProperty.RegisterAttached("ThumbBodyOpacity", typeof(double), typeof(MotionCraft),
            new PropertyMetadata(1d));

    public static double GetThumbBodyOpacity(DependencyObject element) => (double)element.GetValue(ThumbBodyOpacityProperty);
    public static void SetThumbBodyOpacity(DependencyObject element, double value) => element.SetValue(ThumbBodyOpacityProperty, value);

    private static void ScaleDroplet(FrameworkElement body, double target)
    {
        var scale = (ScaleTransform)EnsureTransformGroup(body).Children[0];
        Springs.Animate(body, "Droplet", scale.ScaleX, target,
            target > 1 ? GlassMotion.PressIn : GlassMotion.PressOut, value =>
            {
                scale.ScaleX = value;
                scale.ScaleY = ChromeGlass.ActiveStyleProfile == RollClip.Core.GlassStyleProfile.AppleLiquidGlass
                    ? 1.0 : 1 + (value - 1) * 0.72;
            }, minClamp: 0.95, maxClamp: 1.30);
    }

    internal static FrameworkElement SetDemoSliderDrag(Slider slider, bool dragging)
    {
        slider.ApplyTemplate();
        if (slider.Template.FindName("SliderThumb", slider) is not Thumb thumb)
            throw new InvalidOperationException("Missing demo slider thumb.");
        thumb.ApplyTemplate();
        if (thumb.Template.FindName("Droplet", thumb) is not FrameworkElement body)
            throw new InvalidOperationException("Missing demo droplet.");
        ScaleDroplet(body, dragging ? 1.24 : GetDropletScale(body));
        LiquidGlassSliderDecorator.NotifyDemoDrag(slider, dragging);
        return body;
    }

    public static readonly DependencyProperty SwitchOnProperty =
        DependencyProperty.RegisterAttached("SwitchOn", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, SwitchChanged));

    public static bool GetSwitchOn(DependencyObject element) => (bool)element.GetValue(SwitchOnProperty);
    public static void SetSwitchOn(DependencyObject element, bool value) => element.SetValue(SwitchOnProperty, value);

    private static void SwitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var knob = (FrameworkElement)d;
        if (!knob.IsVisible || !CanAnimate || VisualTreeHelper.GetParent(knob) is not Border track)
        {
            Springs.CancelOwner(knob);
            knob.RenderTransform = Transform.Identity;
            return;
        }

        // Layout snaps to the new side. Offset it until the spring reaches that side.
        var travel = track.ActualWidth - track.BorderThickness.Left - track.BorderThickness.Right
            - knob.Margin.Left - knob.Margin.Right - knob.ActualWidth;
        if (travel <= 0)
            return;
        var group = EnsureTransformGroup(knob);
        var scale = (ScaleTransform)group.Children[0];
        var offset = (TranslateTransform)group.Children[3];
        var target = (bool)e.NewValue ? 1d : 0d;
        void Draw(double progress)
        {
            var stretch = 4 * progress * (1 - progress);
            offset.X = (progress - target) * travel;
            scale.ScaleX = 1 + stretch * 0.32;
            scale.ScaleY = 1 - stretch * 0.10;
        }

        var current = (1 - target) + offset.X / travel;
        Draw(current);
        Springs.Animate(knob, "Switch", current, target, GlassMotion.ThumbSlide, Draw,
            minClamp: 0, maxClamp: 1);
    }
}
