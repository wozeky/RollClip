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

    // TabBarMetrics response in seconds -> unit mass stiffness.
    private static SpringSpec TabSpring(double response, double damping)
        => new(damping, Math.Pow(2 * Math.PI / response, 2));

    private const double NavPressSwell = 1.07;
    private const double NavDragThreshold = 5.0;

    private bool _gooeyOpen;
    private DispatcherTimer? _toastTimer;
    private string? _lastToastKind;
    private int _toastGeneration;
    private bool _navThumbInitialized;
    private bool _navPointerDown;
    private bool _navDragging;
    private Point _navPressStart;
    private double _navDragStartCenter;
    private double _navThumbCurrentX;
    private double _navThumbCurrentWidth;
    private double _navSwellScale = 1.0;

    private void SyncMotionCraft()
        => MotionCraft.SmoothTransitionsEnabled = _settings.SmoothTransitions && (_smokeMarker is null || _motionDemo || _glassBench);

    private Button ActiveNavButtonControl =>
        SettingsPanel.Visibility == Visibility.Visible ? SettingsNav
        : LibraryPanel.Visibility == Visibility.Visible ? LibraryNav
        : HomeNav;

    private Button[] TopNavTabs => [HomeNav, LibraryNav, SettingsNav];

    private void TopNavTrack_SizeChanged(object sender, SizeChangedEventArgs e)
        => SyncActiveNavThumb(animate: false);

    private void ApplyNavThumbScale(double swellScale)
    {
        _navSwellScale = swellScale;
        MotionCraft.Springs.TryGetVelocity(ActiveNavThumb, "NavThumbX", out var velocity);
        var stretch = 0.09 * Math.Tanh(Math.Abs(velocity) / 430.0);
        NavInnerShade.Opacity = Math.Clamp((swellScale - 1) * 9 + stretch * 3, 0, 1);
        ActiveNavThumbScale.ScaleX = Math.Clamp(swellScale + stretch, 0.96, 1.12);
        ActiveNavThumbScale.ScaleY = Math.Clamp(1.0 + (swellScale - 1.0) * 0.72 - stretch * 0.85, 0.92, 1.08);
        QueueHome();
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
        var shouldAnimate = animate && _navThumbInitialized && MotionCraft.CanAnimate && CanAnimateInterface;
        _navThumbInitialized = true;

        if (!shouldAnimate)
        {
            MotionCraft.Springs.CancelOwner(ActiveNavThumb);
            _navThumbCurrentX = targetX;
            _navThumbCurrentWidth = targetWidth;
            ActiveNavThumbTranslate.X = targetX;
            ActiveNavThumb.Width = targetWidth;
            ApplyNavThumbScale(1.0);
            QueueHome();
            return;
        }

        AnimateNavSwell(NavPressSwell);
        MoveNavThumb(targetX, targetWidth, HomeOptics ? TabSpring(.355, .9) : GlassMotion.ThumbSlide, settle: true);
    }

    private void AnimateNavSwell(double target)
    {
        MotionCraft.Springs.Animate(ActiveNavThumb, "NavSwell", _navSwellScale, target,
            HomeOptics ? (target > 1 ? TabSpring(.381, .752) : TabSpring(.27, .55)) :
            target > 1 ? GlassMotion.PressIn : GlassMotion.PressOut, ApplyNavThumbScale,
            minClamp: 0.96, maxClamp: 1.12);
    }

    private void MoveNavThumb(double x, double width, SpringSpec spec, bool settle)
    {
        var trackWidth = Math.Max(36, TopNavTrack.ActualWidth);
        MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbWidth", _navThumbCurrentWidth, width, spec,
            v =>
            {
                _navThumbCurrentWidth = v;
                ActiveNavThumb.Width = v;
                QueueHome();
            }, minClamp: 36, maxClamp: trackWidth);

        MotionCraft.Springs.Animate(ActiveNavThumb, "NavThumbX", _navThumbCurrentX, x, spec,
            v =>
            {
                _navThumbCurrentX = v;
                ActiveNavThumbTranslate.X = v;
                ApplyNavThumbScale(_navSwellScale);
                QueueHome();
            },
            onSettled: () =>
            {
                if (settle && !_navPointerDown)
                    AnimateNavSwell(1);
            },
            minClamp: 0, maxClamp: trackWidth - 36);
    }

    private void BeginNavPress(Point position)
    {
        _navPointerDown = true;
        _navDragging = false;
        _navPressStart = position;
        _navDragStartCenter = _navThumbCurrentX + _navThumbCurrentWidth * 0.5;
        if (MotionCraft.CanAnimate && CanAnimateInterface)
            AnimateNavSwell(NavPressSwell);
    }

    private void TopNavTrack_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_appleNavController?.IsActive == true)
            return;
        if (TopNavTrack.ActualWidth > 4 && ActiveNavThumb.ActualWidth > 4)
            BeginNavPress(e.GetPosition(TopNavTrack));
    }

    private void TopNavTrack_MouseMove(object sender, MouseEventArgs e)
    {
        if (_appleNavController?.IsActive == true || !_navPointerDown || _motionDemo)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelNavDrag();
            return;
        }

        var position = e.GetPosition(TopNavTrack);
        if (!_navDragging)
        {
            if (Math.Abs(position.X - _navPressStart.X) < NavDragThreshold)
                return;
            // The button's LostMouseCapture bubbles through the track during this handoff.
            if (!TopNavTrack.CaptureMouse())
            {
                CancelNavDrag();
                return;
            }
            _navDragging = true;
        }
        DragNavTo(position.X);
    }

    private double DragCenter(double pointerX) => _navDragStartCenter + pointerX - _navPressStart.X;

    private void DragNavTo(double pointerX)
    {
        var center = DragCenter(pointerX);
        var width = InterpolateNavThumbWidth(center);
        var x = Math.Clamp(center - width * 0.5, 0, Math.Max(0, TopNavTrack.ActualWidth - width));
        if (MotionCraft.CanAnimate && CanAnimateInterface)
        {
            MoveNavThumb(x, width, HomeOptics ? TabSpring(.25, 1) : GlassMotion.ThumbSlide, settle: false);
        }
        else
        {
            MotionCraft.Springs.CancelOwner(ActiveNavThumb);
            _navThumbCurrentX = ActiveNavThumbTranslate.X = x;
            _navThumbCurrentWidth = ActiveNavThumb.Width = width;
            ApplyNavThumbScale(1);
        }
    }

    private void TopNavTrack_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_navPointerDown)
            return;
        _navPointerDown = false;
        if (_navDragging)
        {
            // A fast flick can end before the first spring frame. Use the release target.
            var center = DragCenter(e.GetPosition(TopNavTrack).X);
            _navDragging = false;
            TopNavTrack.ReleaseMouseCapture();
            e.Handled = true;
            CommitDraggedNavTab(center);
        }
        else if (_navSwellScale != 1 || MotionCraft.Springs.TryGetVelocity(ActiveNavThumb, "NavSwell", out _))
        {
            AnimateNavSwell(1);
        }
    }

    private void TopNavTrack_LostCapture(object sender, MouseEventArgs e)
    {
        if (_navPointerDown && !TopNavTrack.IsMouseCaptured &&
            (ReferenceEquals(e.OriginalSource, TopNavTrack) || e.LeftButton != MouseButtonState.Pressed))
            CancelNavDrag();
    }

    private void CancelNavDrag()
    {
        _navPointerDown = _navDragging = false;
        if (TopNavTrack.IsMouseCaptured)
            TopNavTrack.ReleaseMouseCapture();
        SyncActiveNavThumb(animate: false);
    }

    internal async Task DemoNavDragAsync()
    {
        if (_appleNavController?.IsActive == true)
        {
            await _appleNavController.DemoDragToAsync(1);
            if (LibraryPanel.Visibility != Visibility.Visible)
                ShowPanel("library");
            return;
        }
        var start = _navThumbCurrentX + _navThumbCurrentWidth * 0.5;
        var end = LibraryNav.TranslatePoint(new Point(LibraryNav.ActualWidth * 0.5, 0), TopNavTrack).X;
        BeginNavPress(new Point(start, 0));
        _navDragging = true;
        for (var i = 1; i <= 18; i++)
        {
            DragNavTo(start + (end - start) * i / 18);
            await Task.Delay(24);
        }
        _navPointerDown = _navDragging = false;
        CommitDraggedNavTab(end);
    }

    private double InterpolateNavThumbWidth(double center)
    {
        var tabs = TopNavTabs;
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

    private void CommitDraggedNavTab(double center)
    {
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
        if (!animate || !MotionCraft.CanAnimate || !CanAnimateInterface)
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
            v =>
            {
                DurationNeedleScale.ScaleY = v;
                DurationNeedleScale.ScaleX = 1 + (v - 1) * 2;
            },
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

        if (_smokeMarker is not null || UploadProgress.Visibility == Visibility.Visible || SessionProgress.Visibility == Visibility.Visible)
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
        if (UploadProgress.Visibility != Visibility.Visible && SessionProgress.Visibility != Visibility.Visible)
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
            QueueHome();
            return;
        }

        var widthSpec = _gooeyOpen ? GlassMotion.Unfold : GlassMotion.Fold;
        var angleSpec = _gooeyOpen ? GlassMotion.Pop : GlassMotion.Fold;
        var opacitySpec = _gooeyOpen ? GlassMotion.SettleOpacity : GlassMotion.Dismiss;
        var currentWidth = double.IsFinite(GooeyActionsTray.MaxWidth)
            ? GooeyActionsTray.MaxWidth
            : GooeyActionsTray.ActualWidth;

        MotionCraft.Springs.Animate(GooeyActionsTray, "GooeyWidth", currentWidth, targetWidth, widthSpec,
            v =>
            {
                GooeyActionsTray.MaxWidth = v;
                QueueHome();
            }, minClamp: 0.0, maxClamp: 260.0);
        MotionCraft.Springs.AnimateOpacity(GooeyActionsTray, "GooeyOpacity", GooeyActionsTray.Opacity, targetOpacity, opacitySpec,
            v => GooeyActionsTray.Opacity = v);
        MotionCraft.Springs.Animate(GooeyPlusRotate, "GooeyAngle", GooeyPlusRotate.Angle, targetAngle, angleSpec,
            v => GooeyPlusRotate.Angle = v);
        _gooeyMergeHost?.NotifyGooeyTrayAnimating();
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
