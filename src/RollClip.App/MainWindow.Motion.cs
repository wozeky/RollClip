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

    private bool _gooeyOpen;
    private DispatcherTimer? _toastTimer;
    private string? _lastToastKind;

    private void SyncMotionCraft()
        => MotionCraft.SmoothTransitionsEnabled = _settings.SmoothTransitions && (_smokeMarker is null || _motionDemo);

    // #17 Toast open/close + #7 Success check + #10 Error state shake
    private void ToastHost_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (ToastHost.Visibility != Visibility.Visible)
        {
            _toastTimer?.Stop();
            return;
        }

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
        ToastCheckHost.Visibility = Visibility.Collapsed;
        StatusMessage.Text = "";
    }

    private void ShowSuccessFeedback(string message, FrameworkElement? confettiAnchor = null)
    {
        _lastToastKind = "success";
        ToastCheckHost.Visibility = Visibility.Visible;
        StatusMessage.Text = message;
        MotionCraft.AnimateSuccessCheck(ToastCheckPath);
        if (confettiAnchor is not null)
            MotionCraft.LaunchConfetti(confettiAnchor, FxOverlayCanvas);
    }

    private void ShowErrorFeedback(string message, FrameworkElement? shakeTarget = null)
    {
        _lastToastKind = "error";
        ToastCheckHost.Visibility = Visibility.Collapsed;
        StatusMessage.Text = message;
        MotionCraft.ShakeError(shakeTarget ?? ToastHost);
    }

    // #5 Gooey plus reveal: smoothly fans out Import MP4 & Clip Folder from the "+" capsule.
    private void GooeyPlus_Click(object sender, RoutedEventArgs args)
    {
        _gooeyOpen = !_gooeyOpen;
        var targetWidth = _gooeyOpen ? 236.0 : 0.0;
        var targetOpacity = _gooeyOpen ? 1.0 : 0.0;
        var targetAngle = _gooeyOpen ? 45.0 : 0.0;

        if (!MotionCraft.CanAnimate)
        {
            GooeyActionsTray.MaxWidth = targetWidth;
            GooeyActionsTray.Opacity = targetOpacity;
            GooeyPlusRotate.Angle = targetAngle;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(_gooeyOpen ? 240 : 180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        GooeyActionsTray.BeginAnimation(FrameworkElement.MaxWidthProperty,
            new DoubleAnimation(GooeyActionsTray.ActualWidth, targetWidth, duration) { EasingFunction = ease });
        GooeyActionsTray.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(GooeyActionsTray.Opacity, targetOpacity, duration) { EasingFunction = ease });
        GooeyPlusRotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(GooeyPlusRotate.Angle, targetAngle, duration) { EasingFunction = ease });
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
