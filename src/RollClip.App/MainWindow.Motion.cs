using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private static readonly Color[] AvatarTints =
    [
        Color.FromArgb(0xCC, 0x1E, 0x26, 0x3A),
        Color.FromArgb(0xCC, 0x2A, 0x1E, 0x36),
        Color.FromArgb(0xCC, 0x18, 0x2B, 0x30),
        Color.FromArgb(0xCC, 0x32, 0x22, 0x26)
    ];

    private const double NavPressSwell = 1.055;
    private const double NavDragThreshold = 5.0;

    private bool _gooeyOpen;
    private DispatcherTimer? _toastTimer;
    private string? _lastToastKind;
    private int _toastGeneration;
    private bool _navThumbInitialized;
    private bool _navPointerDown;
    private bool _navDragging;
    private Point _navPressStart;
    private double _navThumbDragStartX;
    private double _navThumbCurrentX;
    private double _navThumbCurrentWidth;
    private double _navSwellScale = 1.0;

    private void SyncMotionCraft()
        => MotionCraft.SmoothTransitionsEnabled = _settings.SmoothTransitions && (_smokeMarker is null || _motionDemo);

    private Button ActiveNavButtonControl =>
        SettingsPanel.Visibility == Visibility.Visible ? SettingsNav
        : LibraryPanel.Visibility == Visibility.Visible ? LibraryNav
        : HomeNav;

    private Button[] TopNavTabs => [HomeNav, LibraryNav, SettingsNav];

    private void TopNavTrack_SizeChanged(object sender, SizeChangedEventArgs e)
        => SyncActiveNavThumb(animate: false);

    private void ApplyNavThumbScale(double swellScale, double velocity = 0.0)
    {
        _navSwellScale = swellScale;
        var stretch = Math.Clamp(Math.Abs(velocity) / 4200.0, 0.0, 0.07);
        ActiveNavThumbScale.ScaleX = Math.Clamp(swellScale + stretch, 0.96, 1.12);
        ActiveNavThumbScale.ScaleY = Math.Clamp(1.0 + (swellScale - 1.0) * 0.72 - stretch * 0.35, 0.92, 1.08);
    }

    private void SyncActiveNavThumb(bool animate)
    {
        var active = ActiveNavButtonControl;
        if (!TopNavTrack.IsLoaded || TopNavTrack.ActualWidth <= 4 || active.ActualWidth <= 4)
            return;

        Point origin;
        try
        {
            origin = active.TranslatePoint(new Point(0, 0), TopNavTrack);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var targetX = Math.Clamp(origin.X, 0.0, Math.Max(0.0, TopNavTrack.ActualWidth - active.ActualWidth));
        var targetWidth = active.ActualWidth;
        var shouldAnimate = animate && _navThumbInitialized && MotionCraft.CanAnimate;
        _navThumbInitialized = true;

        if (!shouldAnimate)
        {
            MotionCraft.Springs.CancelOwner(ActiveNavThumb);
            _navThumbCurrentX = targetX;
            _navThumbCurrentWidth = targetWidth;
            ActiveNavThumbTranslate.X = targetX;
            ActiveNavThumb.Width = targetWidth;
            ApplyNavThumbScale(1.0);
            return;
        }

        // Subtle PressSwell while the frosted glass thumb slides into the new tab.
        MotionCraft.Springs.Animate(ActiveNavThumb, "NavSwell", _navSwellScale, NavPressSwell, GlassMotion.PressIn,
            v =>
            {
                MotionCraft.Springs.TryGetVelocity(ActiveNavThumb, "NavThumbX", out var velocity);
                ApplyNavThumbScale(v, velocity);
            },
            minClamp: 0.96, maxClamp: 1.12);

        MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbWidth",
            double.IsNaN(ActiveNavThumb.Width) || ActiveNavThumb.Width <= 0 ? targetWidth : ActiveNavThumb.Width,
            targetWidth, GlassMotion.ThumbSlide,
            v =>
            {
                _navThumbCurrentWidth = v;
                ActiveNavThumb.Width = v;
            },
            minClamp: 36.0, maxClamp: Math.Max(36.0, TopNavTrack.ActualWidth));

        MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbX", _navThumbCurrentX, targetX, GlassMotion.ThumbSlide,
            v =>
            {
                _navThumbCurrentX = v;
                ActiveNavThumbTranslate.X = v;
                MotionCraft.Springs.TryGetVelocity(ActiveNavThumb, "NavThumbX", out var velocity);
                ApplyNavThumbScale(_navSwellScale, velocity);
            },
            onSettled: () =>
            {
                if (_navDragging)
                    return;
                MotionCraft.Springs.Animate(ActiveNavThumb, "NavSwell", _navSwellScale, 1.0, GlassMotion.PressOut,
                    v => ApplyNavThumbScale(v),
                    minClamp: 0.96, maxClamp: 1.12);
            },
            minClamp: 0.0, maxClamp: Math.Max(0.0, TopNavTrack.ActualWidth - 36.0));
    }

    private void TopNavTrack_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TopNavTrack.ActualWidth <= 4 || ActiveNavThumb.ActualWidth <= 4)
            return;

        _navPointerDown = true;
        _navDragging = false;
        _navPressStart = e.GetPosition(TopNavTrack);
        _navThumbDragStartX = _navThumbCurrentX;

        if (MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.Animate(ActiveNavThumb, "NavSwell", _navSwellScale, NavPressSwell, GlassMotion.PressIn,
                v => ApplyNavThumbScale(v),
                minClamp: 0.96, maxClamp: 1.12);
        }
    }

    private void TopNavTrack_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_navPointerDown || e.LeftButton != MouseButtonState.Pressed)
            return;

        var pos = e.GetPosition(TopNavTrack);
        var dx = pos.X - _navPressStart.X;
        if (!_navDragging && Math.Abs(dx) >= NavDragThreshold)
        {
            _navDragging = true;
            TopNavTrack.CaptureMouse();
        }

        if (!_navDragging)
            return;

        var maxThumbX = Math.Max(0.0, TopNavTrack.ActualWidth - Math.Max(ActiveNavThumb.ActualWidth, 36.0));
        var desiredX = Math.Clamp(_navThumbDragStartX + dx, 0.0, maxThumbX);
        var interpolatedWidth = InterpolateNavThumbWidth(desiredX);

        if (MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbX", _navThumbCurrentX, desiredX, GlassMotion.PressIn,
                v =>
                {
                    _navThumbCurrentX = v;
                    ActiveNavThumbTranslate.X = v;
                },
                minClamp: 0.0, maxClamp: maxThumbX);
            MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbWidth", _navThumbCurrentWidth, interpolatedWidth, GlassMotion.PressIn,
                v =>
                {
                    _navThumbCurrentWidth = v;
                    ActiveNavThumb.Width = v;
                },
                minClamp: 36.0, maxClamp: Math.Max(36.0, TopNavTrack.ActualWidth));
        }
        else
        {
            _navThumbCurrentX = desiredX;
            _navThumbCurrentWidth = interpolatedWidth;
            ActiveNavThumbTranslate.X = desiredX;
            ActiveNavThumb.Width = interpolatedWidth;
        }
    }

    private void TopNavTrack_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_navPointerDown)
            return;

        var wasDragging = _navDragging;
        _navPointerDown = false;
        _navDragging = false;
        if (TopNavTrack.IsMouseCaptured)
            TopNavTrack.ReleaseMouseCapture();

        if (wasDragging)
        {
            e.Handled = true;
            CommitDraggedNavTab();
        }
        else if (MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.Animate(ActiveNavThumb, "NavSwell", _navSwellScale, 1.0, GlassMotion.PressOut,
                v => ApplyNavThumbScale(v),
                minClamp: 0.96, maxClamp: 1.12);
        }
    }

    private void TopNavTrack_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_navDragging)
            return;
        _navPointerDown = false;
        _navDragging = false;
        CommitDraggedNavTab();
    }

    private double InterpolateNavThumbWidth(double thumbLeftX)
    {
        var tabs = TopNavTabs;
        var center = thumbLeftX + _navThumbCurrentWidth * 0.5;
        Button? leftTab = null;
        Button? rightTab = null;
        double leftCenter = double.NegativeInfinity;
        double rightCenter = double.PositiveInfinity;

        foreach (var tab in tabs)
        {
            if (tab.ActualWidth <= 4)
                continue;
            double tabOrigin;
            try { tabOrigin = tab.TranslatePoint(new Point(0, 0), TopNavTrack).X; }
            catch (InvalidOperationException) { continue; }
            var tabCenter = tabOrigin + tab.ActualWidth * 0.5;
            if (tabCenter <= center && tabCenter >= leftCenter)
            {
                leftCenter = tabCenter;
                leftTab = tab;
            }
            if (tabCenter >= center && tabCenter <= rightCenter)
            {
                rightCenter = tabCenter;
                rightTab = tab;
            }
        }

        if (leftTab is not null && rightTab is not null && !ReferenceEquals(leftTab, rightTab) && rightCenter > leftCenter)
        {
            var t = Math.Clamp((center - leftCenter) / (rightCenter - leftCenter), 0.0, 1.0);
            return leftTab.ActualWidth + (rightTab.ActualWidth - leftTab.ActualWidth) * t;
        }

        return (leftTab ?? rightTab ?? ActiveNavButtonControl).ActualWidth;
    }

    private void CommitDraggedNavTab()
    {
        var center = _navThumbCurrentX + _navThumbCurrentWidth * 0.5;
        Button closest = ActiveNavButtonControl;
        var bestDistance = double.PositiveInfinity;

        foreach (var tab in TopNavTabs)
        {
            if (tab.ActualWidth <= 4)
                continue;
            double tabOrigin;
            try { tabOrigin = tab.TranslatePoint(new Point(0, 0), TopNavTrack).X; }
            catch (InvalidOperationException) { continue; }
            var tabCenter = tabOrigin + tab.ActualWidth * 0.5;
            var distance = Math.Abs(tabCenter - center);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                closest = tab;
            }
        }

        var panel = ReferenceEquals(closest, SettingsNav) ? "settings"
            : ReferenceEquals(closest, LibraryNav) ? "library"
            : "home";
        var alreadyActive = ReferenceEquals(closest, ActiveNavButtonControl);
        if (alreadyActive)
        {
            SyncActiveNavThumb(animate: true);
            return;
        }

        if (panel == "settings")
        {
            ShowPanel("settings");
            if (MicrophoneDevice.Items.Count == 0)
                _ = LoadAudioControlsAsync(_settings.Audio);
        }
        else
        {
            ShowPanel(panel);
        }
    }

    private void AnimateDurationFillPill(double targetWidth, double maxWidth, bool animate)
    {
        if (!animate || !MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.CancelOwner(DurationFillPill);
            MotionCraft.Springs.CancelOwner(DurationNeedle);
            DurationFillPill.Width = targetWidth;
            DurationNeedleScale.ScaleX = 1.0;
            DurationNeedleScale.ScaleY = 1.0;
            return;
        }

        var currentWidth = double.IsNaN(DurationFillPill.Width) || DurationFillPill.Width <= 0
            ? DurationFillPill.ActualWidth
            : DurationFillPill.Width;
        // Asymmetric spring: bouncy Morph when expanding duration, fast critically damped Fold when shrinking.
        var spec = targetWidth >= currentWidth ? GlassMotion.Morph : GlassMotion.Fold;
        MotionCraft.Springs.Animate(DurationFillPill, "DurationWidth", currentWidth, targetWidth, spec,
            v => DurationFillPill.Width = v,
            minClamp: 48.0, maxClamp: maxWidth);
        MotionCraft.Springs.Animate(DurationNeedle, "NeedlePulse", 1.24, 1.0, GlassMotion.Pop,
            v => DurationNeedleScale.ScaleY = v,
            minClamp: 0.85, maxClamp: 1.35);
    }

    // #17 Toast open/close + #7 Success check + #10 Error state shake
    private void ToastHost_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (ToastHost.Visibility != Visibility.Visible)
        {
            _toastTimer?.Stop();
            return;
        }

        _toastGeneration++;
        MotionCraft.AnimateToastOpen(ToastHost);
        if (_lastToastKind == "success")
        {
            ToastCheckHost.Visibility = Visibility.Visible;
            MotionCraft.AnimateSuccessCheck(ToastCheckPath);
        }
        else
        {
            ToastCheckHost.Visibility = Visibility.Collapsed;
            if (_lastToastKind == "error")
                MotionCraft.ShakeError(ToastHost);
        }

        if (_smokeMarker is not null || UploadProgress.Visibility == Visibility.Visible)
            return;

        _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _toastTimer.Tick -= ToastTimer_Tick;
        _toastTimer.Tick += ToastTimer_Tick;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ToastTimer_Tick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        if (UploadProgress.Visibility != Visibility.Visible)
            DismissToast();
    }

    private void DismissToast_Click(object sender, RoutedEventArgs args) => DismissToast();

    private void DismissToast()
    {
        _toastTimer?.Stop();
        _lastToastKind = null;
        var generation = ++_toastGeneration;

        if (!MotionCraft.CanAnimate || ToastHost.Visibility != Visibility.Visible)
        {
            ToastCheckHost.Visibility = Visibility.Collapsed;
            StatusMessage.Text = "";
            return;
        }

        MotionCraft.AnimateToastClose(ToastHost, () =>
        {
            if (_toastGeneration != generation)
                return;
            ToastCheckHost.Visibility = Visibility.Collapsed;
            StatusMessage.Text = "";
        });
    }

    private void ShowSuccessFeedback(string message, FrameworkElement? confettiAnchor = null)
    {
        _toastGeneration++;
        _lastToastKind = "success";
        ToastCheckHost.Visibility = Visibility.Visible;
        StatusMessage.Text = message;
        MotionCraft.AnimateToastOpen(ToastHost);
        MotionCraft.AnimateSuccessCheck(ToastCheckPath);
        if (confettiAnchor is not null)
            MotionCraft.LaunchConfetti(confettiAnchor, FxOverlayCanvas);
    }

    private void ShowErrorFeedback(string message, FrameworkElement? shakeTarget = null)
    {
        _toastGeneration++;
        _lastToastKind = "error";
        ToastCheckHost.Visibility = Visibility.Collapsed;
        StatusMessage.Text = message;
        MotionCraft.AnimateToastOpen(ToastHost);
        MotionCraft.ShakeError(shakeTarget ?? ToastHost);
    }

    // #5 Gooey plus reveal: asymmetric SpringSolver (bouncy Unfold/Pop open, fast critically damped Fold close).
    private void GooeyPlus_Click(object sender, RoutedEventArgs args)
    {
        _gooeyOpen = !_gooeyOpen;
        var targetWidth = _gooeyOpen ? 236.0 : 0.0;
        var targetOpacity = _gooeyOpen ? 1.0 : 0.0;
        var targetAngle = _gooeyOpen ? 45.0 : 0.0;

        if (!MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.CancelOwner(GooeyActionsTray);
            MotionCraft.Springs.CancelOwner(GooeyPlusRotate);
            GooeyActionsTray.MaxWidth = targetWidth;
            GooeyActionsTray.Opacity = targetOpacity;
            GooeyPlusRotate.Angle = targetAngle;
            return;
        }

        var widthSpec = _gooeyOpen ? GlassMotion.Unfold : GlassMotion.Fold;
        var angleSpec = _gooeyOpen ? GlassMotion.Pop : GlassMotion.Fold;
        var opacitySpec = _gooeyOpen ? GlassMotion.SettleOpacity : GlassMotion.Dismiss;
        var currentWidth = double.IsFinite(GooeyActionsTray.MaxWidth)
            ? GooeyActionsTray.MaxWidth
            : GooeyActionsTray.ActualWidth;

        MotionCraft.Springs.Animate(GooeyActionsTray, "GooeyWidth", currentWidth, targetWidth, widthSpec,
            v => GooeyActionsTray.MaxWidth = v, minClamp: 0.0, maxClamp: 260.0);
        MotionCraft.Springs.AnimateOpacity(GooeyActionsTray, "GooeyOpacity", GooeyActionsTray.Opacity, targetOpacity, opacitySpec,
            v => GooeyActionsTray.Opacity = v);
        MotionCraft.Springs.Animate(GooeyPlusRotate, "GooeyAngle", GooeyPlusRotate.Angle, targetAngle, angleSpec,
            v => GooeyPlusRotate.Angle = v);
    }

    // #8 Avatar group hover: overlapping circular game badges that fan out on hover and filter on click.
    private void UpdateGameAvatars(IReadOnlyList<Clip> clips)
    {
        var games = clips
            .Select(clip => clip.Game)
            .OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(4)
            .ToArray();

        GameAvatarGroup.Children.Clear();
        GameAvatarGroup.Visibility = games.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < games.Length; i++)
        {
            var game = games[i];
            var badge = new Button
            {
                Style = (Style)FindResource("AvatarBadgeButton"),
                Content = FormatGameMonogram(game),
                ToolTip = game,
                Tag = game,
                Background = new SolidColorBrush(AvatarTints[i % AvatarTints.Length]),
                Margin = new Thickness(i == 0 ? 0 : -10, 0, 0, 0)
            };
            badge.Click += GameAvatar_Click;
            GameAvatarGroup.Children.Add(badge);
        }
    }

    private void GameAvatarGroup_MouseEnter(object sender, MouseEventArgs e) => AnimateAvatarSpread(expanded: true);
    private void GameAvatarGroup_MouseLeave(object sender, MouseEventArgs e) => AnimateAvatarSpread(expanded: false);

    private void AnimateAvatarSpread(bool expanded)
    {
        for (var i = 1; i < GameAvatarGroup.Children.Count; i++)
        {
            if (GameAvatarGroup.Children[i] is not FrameworkElement badge)
                continue;

            var target = new Thickness(expanded ? 4 : -10, 0, 0, 0);
            if (!MotionCraft.CanAnimate)
            {
                badge.Margin = target;
                continue;
            }

            badge.BeginAnimation(FrameworkElement.MarginProperty,
                new ThicknessAnimation(badge.Margin, target, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private void GameAvatar_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: string game } || GalleryGame.ItemsSource is not string[] items)
            return;

        var index = Array.FindIndex(items, item => string.Equals(item, game, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0)
            GalleryGame.SelectedIndex = GalleryGame.SelectedIndex == index ? 0 : index;
    }

    private static string FormatGameMonogram(string game)
    {
        var words = game.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";

        var clean = game.Trim();
        return clean.Length >= 2
            ? clean[..2].ToUpperInvariant()
            : clean.ToUpperInvariant();
    }

    // #18 Like button + #6 Icon swap on Library filter toggles
    private void GalleryFavorites_Click(object sender, RoutedEventArgs args)
    {
        MotionCraft.AnimateIconSwap(FavoriteFilterIcon);
        if (GalleryFavorites.IsChecked == true)
            MotionCraft.PlayLikeBurst(GalleryFavorites, FxOverlayCanvas);
        GalleryFilter_Changed(sender, args);
    }

    private void GalleryGrid_Click(object sender, RoutedEventArgs args)
    {
        MotionCraft.AnimateIconSwap(GalleryViewIcon);
        GalleryFilter_Changed(sender, args);
    }
}
