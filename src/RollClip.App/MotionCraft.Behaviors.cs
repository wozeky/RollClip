using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public static partial class MotionCraft
{
    private const double PressKickVelocity = 1.8;
    private const double ReleaseWobbleKickVelocity = 7.8;

    private sealed class InteractiveSurfaceState
    {
        public double TiltSkewX;
        public double TiltSkewY;
        public double TiltOffsetX;
        public double TiltOffsetY;
        public double TiltScale;

        public double PressProgress;
        public double DragOffsetX;
        public double DragOffsetY;
        public double Wobble;

        public bool IsPressed;
        public long DownTimestamp;
        public Point PressStart;
        public DispatcherTimer? ReleaseTimer;
    }

    private static readonly DependencyProperty SurfaceStateProperty =
        DependencyProperty.RegisterAttached("SurfaceState", typeof(InteractiveSurfaceState), typeof(MotionCraft),
            new PropertyMetadata(null));

    private static InteractiveSurfaceState GetOrCreateState(FrameworkElement element)
    {
        if (element.GetValue(SurfaceStateProperty) is InteractiveSurfaceState existing)
            return existing;

        var created = new InteractiveSurfaceState();
        element.SetValue(SurfaceStateProperty, created);
        return created;
    }

    private static void ApplyCompositeTransform(FrameworkElement element, InteractiveSurfaceState state)
    {
        var group = EnsureTransformGroup(element);
        var scale = (ScaleTransform)group.Children[0];
        var skew = (SkewTransform)group.Children[1];
        var translate = (TranslateTransform)group.Children[3];

        var result = SpringPhysics.ComputeLiquidTransform(
            element.ActualWidth,
            element.ActualHeight,
            state.PressProgress,
            state.DragOffsetX,
            state.DragOffsetY,
            state.Wobble,
            state.TiltSkewX,
            state.TiltSkewY,
            state.TiltOffsetX,
            state.TiltOffsetY,
            state.TiltScale);

        scale.ScaleX = result.ScaleX;
        scale.ScaleY = result.ScaleY;
        skew.AngleX = result.SkewX;
        skew.AngleY = result.SkewY;
        translate.X = result.TranslateX;
        translate.Y = result.TranslateY;
    }

    private static void ResetSurfaceImmediate(FrameworkElement element)
    {
        Springs.CancelOwner(element);
        ClearGlint(element);
        if (element.GetValue(SurfaceStateProperty) is InteractiveSurfaceState state)
        {
            state.ReleaseTimer?.Stop();
            state.IsPressed = false;
            state.TiltSkewX = 0;
            state.TiltSkewY = 0;
            state.TiltOffsetX = 0;
            state.TiltOffsetY = 0;
            state.TiltScale = 0;
            state.PressProgress = 0;
            state.DragOffsetX = 0;
            state.DragOffsetY = 0;
            state.Wobble = 0;
        }

        if (element.RenderTransform is TransformGroup group && group.Children.Count >= 4)
        {
            var scale = (ScaleTransform)group.Children[0];
            var skew = (SkewTransform)group.Children[1];
            var translate = (TranslateTransform)group.Children[3];
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            skew.AngleX = 0;
            skew.AngleY = 0;
            translate.X = 0;
            translate.Y = 0;
        }
    }

    // #1 3D tilt: spring-driven pointer-reactive 2.5D perspective tilt + lift on glass cards, pills & buttons.
    public static readonly DependencyProperty EnableTiltProperty =
        DependencyProperty.RegisterAttached("EnableTilt", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnEnableTiltChanged));

    public static bool GetEnableTilt(DependencyObject element) => (bool)element.GetValue(EnableTiltProperty);
    public static void SetEnableTilt(DependencyObject element, bool value) => element.SetValue(EnableTiltProperty, value);

    // Tactile LiquidPress: soft swell on press, >= 90ms visible hold, tanh-damped drag stretch, opposite-phase release wobble.
    public static readonly DependencyProperty LiquidPressProperty =
        DependencyProperty.RegisterAttached("LiquidPress", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, OnLiquidPressChanged));

    public static bool GetLiquidPress(DependencyObject element) => (bool)element.GetValue(LiquidPressProperty);
    public static void SetLiquidPress(DependencyObject element, bool value) => element.SetValue(LiquidPressProperty, value);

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

    // #16 Dropdown menu morph: spring GlassMotion.Morph scale + slide expansion when ComboBox popup opens.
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
        element.Unloaded -= Surface_Unloaded;
        element.IsEnabledChanged -= Surface_IsEnabledChanged;

        if ((bool)e.NewValue)
        {
            element.MouseMove += Tilt_MouseMove;
            element.MouseLeave += Tilt_MouseLeave;
            element.Unloaded += Surface_Unloaded;
            element.IsEnabledChanged += Surface_IsEnabledChanged;
        }
        else if (!GetLiquidPress(element))
        {
            ResetSurfaceImmediate(element);
        }
    }

    private static void OnLiquidPressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        element.PreviewMouseLeftButtonDown -= LiquidPress_MouseDown;
        element.PreviewMouseMove -= LiquidPress_MouseMove;
        element.PreviewMouseLeftButtonUp -= LiquidPress_MouseUp;
        element.MouseLeave -= LiquidPress_MouseLeave;
        element.LostMouseCapture -= LiquidPress_LostCapture;
        element.Unloaded -= Surface_Unloaded;
        element.IsEnabledChanged -= Surface_IsEnabledChanged;

        if ((bool)e.NewValue)
        {
            element.PreviewMouseLeftButtonDown += LiquidPress_MouseDown;
            element.PreviewMouseMove += LiquidPress_MouseMove;
            element.PreviewMouseLeftButtonUp += LiquidPress_MouseUp;
            element.MouseLeave += LiquidPress_MouseLeave;
            element.LostMouseCapture += LiquidPress_LostCapture;
            element.Unloaded += Surface_Unloaded;
            element.IsEnabledChanged += Surface_IsEnabledChanged;
        }
        else if (!GetEnableTilt(element))
        {
            ResetSurfaceImmediate(element);
        }
    }

    private static void Tilt_MouseMove(object sender, MouseEventArgs e)
    {
        if (!CanAnimate || CaptureActive || sender is not FrameworkElement element || !element.IsEnabled ||
            element.ActualWidth <= 4 || element.ActualHeight <= 4)
            return;

        var pos = e.GetPosition(element);
        if (element is Button button)
            MoveGlint(button, pos);
        var nx = Math.Clamp((pos.X / element.ActualWidth) * 2.0 - 1.0, -1.0, 1.0);
        var ny = Math.Clamp((pos.Y / element.ActualHeight) * 2.0 - 1.0, -1.0, 1.0);
        var compactFactor = Math.Clamp(Math.Min(element.ActualWidth, element.ActualHeight) / 48.0, 0.55, 1.0);

        var state = GetOrCreateState(element);
        Springs.Animate(element, "TiltSkewX", state.TiltSkewX, ny * -1.35 * compactFactor, GlassMotion.TiltFollow,
            v => { state.TiltSkewX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltSkewY", state.TiltSkewY, nx * 1.35 * compactFactor, GlassMotion.TiltFollow,
            v => { state.TiltSkewY = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltX", state.TiltOffsetX, nx * 2.0 * compactFactor, GlassMotion.TiltFollow,
            v => { state.TiltOffsetX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltY", state.TiltOffsetY, (ny * 1.6 - 1.3) * compactFactor, GlassMotion.TiltFollow,
            v => { state.TiltOffsetY = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltScale", state.TiltScale, element is Button ? 0.03 : 0.008, GlassMotion.TiltFollow,
            v => { state.TiltScale = v; ApplyCompositeTransform(element, state); });
    }

    private static void Tilt_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement element)
            return;

        ClearGlint(element);
        if (!CanAnimate)
        {
            ResetSurfaceImmediate(element);
            return;
        }

        if (element.GetValue(SurfaceStateProperty) is not InteractiveSurfaceState state)
            return;

        Springs.Animate(element, "TiltSkewX", state.TiltSkewX, 0.0, GlassMotion.TiltReturn,
            v => { state.TiltSkewX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltSkewY", state.TiltSkewY, 0.0, GlassMotion.TiltReturn,
            v => { state.TiltSkewY = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltX", state.TiltOffsetX, 0.0, GlassMotion.TiltReturn,
            v => { state.TiltOffsetX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltY", state.TiltOffsetY, 0.0, GlassMotion.TiltReturn,
            v => { state.TiltOffsetY = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "TiltScale", state.TiltScale, 0.0, GlassMotion.TiltReturn,
            v => { state.TiltScale = v; ApplyCompositeTransform(element, state); });
    }

    private static void LiquidPress_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanAnimate || sender is not FrameworkElement element || !element.IsEnabled ||
            element.ActualWidth <= 4 || element.ActualHeight <= 4)
            return;

        BeginLiquidPress(element, e.GetPosition(element));
    }

    private static void BeginLiquidPress(FrameworkElement element, Point position)
    {
        var state = GetOrCreateState(element);
        state.ReleaseTimer?.Stop();
        state.IsPressed = true;
        state.DownTimestamp = Stopwatch.GetTimestamp();
        state.PressStart = position;

        Springs.Animate(element, "PressProgress", state.PressProgress, 1.0, GlassMotion.PressIn,
            v => { state.PressProgress = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "PressWobble", state.Wobble, 0.0, GlassMotion.Wobble,
            v => { state.Wobble = v; ApplyCompositeTransform(element, state); },
            velocityKick: -PressKickVelocity);
        Springs.Animate(element, "DragX", state.DragOffsetX, 0.0, GlassMotion.PressIn,
            v => { state.DragOffsetX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "DragY", state.DragOffsetY, 0.0, GlassMotion.PressIn,
            v => { state.DragOffsetY = v; ApplyCompositeTransform(element, state); });
    }

    private static void LiquidPress_MouseMove(object sender, MouseEventArgs e)
    {
        if (!CanAnimate || sender is not FrameworkElement element ||
            element.GetValue(SurfaceStateProperty) is not InteractiveSurfaceState { IsPressed: true } state)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ScheduleLiquidRelease(element, state);
            return;
        }

        var pos = e.GetPosition(element);
        var dx = pos.X - state.PressStart.X;
        var dy = pos.Y - state.PressStart.Y;

        Springs.Animate(element, "DragX", state.DragOffsetX, dx, GlassMotion.PressIn,
            v => { state.DragOffsetX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "DragY", state.DragOffsetY, dy, GlassMotion.PressIn,
            v => { state.DragOffsetY = v; ApplyCompositeTransform(element, state); });
    }

    private static void LiquidPress_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.GetValue(SurfaceStateProperty) is InteractiveSurfaceState { IsPressed: true } state)
            ScheduleLiquidRelease(element, state);
    }

    private static void LiquidPress_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.GetValue(SurfaceStateProperty) is InteractiveSurfaceState { IsPressed: true } state &&
            !element.IsMouseCaptured)
            ScheduleLiquidRelease(element, state);
    }

    private static void LiquidPress_LostCapture(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.GetValue(SurfaceStateProperty) is InteractiveSurfaceState { IsPressed: true } state)
            ScheduleLiquidRelease(element, state);
    }

    private static void ScheduleLiquidRelease(FrameworkElement element, InteractiveSurfaceState state)
    {
        if (!state.IsPressed)
            return;
        state.IsPressed = false;

        if (!CanAnimate)
        {
            ResetSurfaceImmediate(element);
            return;
        }

        var heldMs = Stopwatch.GetElapsedTime(state.DownTimestamp).TotalMilliseconds;
        var remainingMs = GlassMotion.MinPressMillis - heldMs;
        if (remainingMs > 4.0)
        {
            state.ReleaseTimer = new DispatcherTimer(DispatcherPriority.Render);
            state.ReleaseTimer.Interval = TimeSpan.FromMilliseconds(remainingMs);
            EventHandler? onTick = null;
            onTick = (_, _) =>
            {
                state.ReleaseTimer.Tick -= onTick;
                state.ReleaseTimer.Stop();
                if (!state.IsPressed)
                    ExecuteLiquidRelease(element, state);
            };
            state.ReleaseTimer.Tick += onTick;
            state.ReleaseTimer.Start();
            return;
        }

        ExecuteLiquidRelease(element, state);
    }

    private static void ExecuteLiquidRelease(FrameworkElement element, InteractiveSurfaceState state)
    {
        if (!CanAnimate)
        {
            ResetSurfaceImmediate(element);
            return;
        }

        var kickStrength = ReleaseWobbleKickVelocity * Math.Clamp(state.PressProgress, 0.35, 1.15);
        Springs.Animate(element, "PressWobble", state.Wobble, 0.0, GlassMotion.Wobble,
            v => { state.Wobble = v; ApplyCompositeTransform(element, state); },
            velocityKick: kickStrength);
        Springs.Animate(element, "PressProgress", state.PressProgress, 0.0, GlassMotion.PressOut,
            v => { state.PressProgress = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "DragX", state.DragOffsetX, 0.0, GlassMotion.PressOut,
            v => { state.DragOffsetX = v; ApplyCompositeTransform(element, state); });
        Springs.Animate(element, "DragY", state.DragOffsetY, 0.0, GlassMotion.PressOut,
            v => { state.DragOffsetY = v; ApplyCompositeTransform(element, state); });
    }

    private static void Surface_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
            ResetSurfaceImmediate(element);
    }

    private static void Surface_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsEnabled: false } element)
            ResetSurfaceImmediate(element);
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
        Springs.Animate(host, "ClearX", 0.0, 12.0, GlassMotion.Fold, v => translate.X = v);
        Springs.AnimateOpacity(host, "ClearOpacity", 1.0, 0.0, GlassMotion.Dismiss,
            v => host.Opacity = v,
            onSettled: () =>
            {
                box.Clear();
                host.Opacity = 1;
                translate.X = 0;
                box.Focus();
            });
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
            // A missing thumbnail must not keep the compositor awake.
            RepeatBehavior = new RepeatBehavior(1),
            FillBehavior = FillBehavior.Stop,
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
        if (d is ContextMenu menu)
        {
            menu.Opened -= MenuOpened;
            menu.Closed -= MenuClosed;
            if ((bool)e.NewValue)
            {
                menu.Opened += MenuOpened;
                menu.Closed += MenuClosed;
            }
            return;
        }
        if (d is not Popup popup)
            return;

        popup.Opened -= Popup_Opened;
        popup.Closed -= Popup_Closed;
        if ((bool)e.NewValue)
        {
            popup.Opened += Popup_Opened;
            popup.Closed += Popup_Closed;
        }
    }

    private static void Popup_Opened(object? sender, EventArgs e)
    {
        if (sender is not Popup { Child: FrameworkElement child })
            return;

        OpenMenuSurface(child, new Point(0.5, 0));
    }

    private static void MenuOpened(object sender, RoutedEventArgs args)
    {
        var menu = (ContextMenu)sender;
        if (menu.Template?.FindName("MenuSurface", menu) is not FrameworkElement surface)
            return;
        var pointer = Mouse.GetPosition(surface);
        OpenMenuSurface(surface, new Point(
            Math.Clamp(pointer.X / Math.Max(surface.ActualWidth, 1), 0, 1),
            Math.Clamp(pointer.Y / Math.Max(surface.ActualHeight, 1), 0, 1)));
    }

    private static void MenuClosed(object sender, RoutedEventArgs args)
    {
        var menu = (ContextMenu)sender;
        if (menu.Template?.FindName("MenuSurface", menu) is FrameworkElement surface)
            ResetMenuSurface(surface);
    }

    private static void OpenMenuSurface(FrameworkElement child, Point origin)
    {
        var group = EnsureTransformGroup(child);
        child.RenderTransformOrigin = origin;
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];

        if (!CanAnimate)
        {
            Springs.CancelOwner(child);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.Y = 0.0;
            child.Opacity = 1.0;
            return;
        }

        scale.ScaleX = 0.96;
        scale.ScaleY = 0.90;
        translate.Y = -6;
        child.Opacity = 0;
        Springs.Animate(child, "DropScaleX", scale.ScaleX, 1.0, GlassMotion.Morph,
            v => scale.ScaleX = v, minClamp: 0.90, maxClamp: 1.04);
        Springs.Animate(child, "DropScaleY", scale.ScaleY, 1.0, GlassMotion.Morph,
            v => scale.ScaleY = v, minClamp: 0.85, maxClamp: 1.05);
        Springs.Animate(child, "DropY", translate.Y, 0.0, GlassMotion.Morph,
            v => translate.Y = v);
        Springs.AnimateOpacity(child, "DropOpacity", child.Opacity, 1.0, GlassMotion.SettleOpacity,
            v => child.Opacity = v);
    }

    private static void Popup_Closed(object? sender, EventArgs e)
    {
        if (sender is not Popup { Child: FrameworkElement child })
            return;

        ResetMenuSurface(child);
    }

    private static void ResetMenuSurface(FrameworkElement child)
    {
        Springs.CancelOwner(child);
        if (child.RenderTransform is TransformGroup group && group.Children.Count >= 4)
        {
            var scale = (ScaleTransform)group.Children[0];
            var translate = (TranslateTransform)group.Children[3];
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.Y = 0.0;
        }
        child.Opacity = 1.0;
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

    // Opt-in marker for controls rendered by the native D3D11 stage glass pass ("Pill", "Inline", "Recessed").
    public static readonly DependencyProperty StageChromeProperty =
        DependencyProperty.RegisterAttached("StageChrome", typeof(string), typeof(MotionCraft),
            new PropertyMetadata(null));

    public static string? GetStageChrome(DependencyObject element) => (string?)element.GetValue(StageChromeProperty);
    public static void SetStageChrome(DependencyObject element, string? value) => element.SetValue(StageChromeProperty, value);

    // Lightweight hardware vector clip rounding only the top corners (keeps card media flush with bottom metadata row).
    public static readonly DependencyProperty CornerClipTopRadiusProperty =
        DependencyProperty.RegisterAttached("CornerClipTopRadius", typeof(double), typeof(MotionCraft),
            new PropertyMetadata(0.0, OnCornerClipTopRadiusChanged));

    public static double GetCornerClipTopRadius(DependencyObject element) => (double)element.GetValue(CornerClipTopRadiusProperty);
    public static void SetCornerClipTopRadius(DependencyObject element, double value) => element.SetValue(CornerClipTopRadiusProperty, value);

    private static void OnCornerClipTopRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;
        element.SizeChanged -= OnCornerClipSizeChanged;
        element.Loaded -= OnCornerClipLoaded;
        if (e.NewValue is double r && r > 0.0)
        {
            element.SizeChanged += OnCornerClipSizeChanged;
            element.Loaded += OnCornerClipLoaded;
            UpdateTopRoundedClip(element, r);
        }
        else
        {
            element.Clip = null;
        }
    }

    private static void OnCornerClipLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
            UpdateTopRoundedClip(element, GetCornerClipTopRadius(element));
    }

    private static void OnCornerClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement element)
            UpdateTopRoundedClip(element, GetCornerClipTopRadius(element));
    }

    private static void UpdateTopRoundedClip(FrameworkElement element, double radius)
    {
        var w = element.ActualWidth;
        var h = element.ActualHeight;
        if (w <= 1.0 || h <= 1.0 || !double.IsFinite(radius) || radius <= 0.0)
            return;

        var r = Math.Min(radius, Math.Min(w * 0.5, h));
        var geometry = new PathGeometry();
        var figure = new PathFigure { StartPoint = new Point(0, r), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(w - r, 0), true));
        figure.Segments.Add(new ArcSegment(new Point(w, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(w, h), true));
        figure.Segments.Add(new LineSegment(new Point(0, h), true));
        geometry.Figures.Add(figure);
        geometry.Freeze();
        element.Clip = geometry;
    }
}
