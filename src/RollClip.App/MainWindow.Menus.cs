using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private bool _gooeyOpen;
    private double _menuPhase;

    private void GooeyPlus_Click(object sender, RoutedEventArgs args) => SetActionsOpen(!_gooeyOpen);

    private void SetActionsOpen(bool open)
    {
        if (_gooeyOpen == open) return;
        _gooeyOpen = open;
        if (open)
        {
            GooeyLayer.Visibility = Visibility.Visible;
            PositionActions();
            PreviewMouseDown += ActionsOutsideClick;
            PreviewKeyDown += ActionsKeyDown;
            Deactivated += ActionsDeactivated;
            LibraryPanel.IsVisibleChanged += ActionsPageChanged;
        }
        else
        {
            PreviewMouseDown -= ActionsOutsideClick;
            PreviewKeyDown -= ActionsKeyDown;
            Deactivated -= ActionsDeactivated;
            LibraryPanel.IsVisibleChanged -= ActionsPageChanged;
            if (GooeyLayer.IsKeyboardFocusWithin)
                GooeyPlusButton.Focus();
        }

        var label = open ? "Str_Close" : "Str_ImportMp4";
        GooeyPlusButton.SetResourceReference(ToolTipProperty, label);
        GooeyPlusButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, label);
        GooeyLayer.IsEnabled = open;
        ApplyMenuPhase(_menuPhase);
        MotionCraft.Springs.Animate(GooeyPlusRotate, "GooeyAngle", GooeyPlusRotate.Angle, open ? 45 : 0,
            open ? GlassMotion.Pop : GlassMotion.Fold, v => GooeyPlusRotate.Angle = v);
        MotionCraft.Springs.Animate(GooeyActionsTray, "Reveal", _menuPhase, open ? 1 : 0,
            open ? GlassMotion.Morph : GlassMotion.Fold, ApplyMenuPhase, () =>
            {
                if (!_gooeyOpen)
                    GooeyLayer.Visibility = Visibility.Collapsed;
            });
        if (open && GooeyPlusButton.IsKeyboardFocused)
            ImportAction.Focus();
    }

    private void GooeyLayer_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_gooeyOpen) PositionActions();
    }

    private void PositionActions()
    {
        var center = GooeyPlusButton.TranslatePoint(new Point(GooeyPlusButton.ActualWidth / 2,
            GooeyPlusButton.ActualHeight / 2), GooeyLayer);
        Canvas.SetLeft(GooeyActionsTray, center.X - GooeyActionsTray.Width / 2);
        Canvas.SetTop(GooeyActionsTray, center.Y + 25);
    }

    private void ApplyMenuPhase(double value)
    {
        _menuPhase = value;
        MoveAction(ImportCapsule, MenuMotion.Sample(value, false, 44));
        MoveAction(FolderCapsule, MenuMotion.Sample(value, true, 89));
    }

    private static void MoveAction(ChromeGlass surface, MenuMotion frame)
    {
        var transforms = ((TransformGroup)surface.RenderTransform).Children;
        var scale = (ScaleTransform)transforms[0];
        scale.ScaleX = frame.ScaleX;
        scale.ScaleY = frame.ScaleY;
        ((TranslateTransform)transforms[1]).Y = frame.OffsetY;
        surface.Opacity = frame.Opacity;
        surface.IsHitTestVisible = frame.Opacity > 0.85;
        surface.RefreshBackdrop();
    }

    private void ActionsOutsideClick(object sender, MouseButtonEventArgs args)
    {
        if (!GooeyPlusButton.IsMouseOver && !GooeyActionsTray.IsMouseOver)
            SetActionsOpen(false);
    }

    private void ActionsKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape) return;
        SetActionsOpen(false);
        args.Handled = true;
    }

    private void ActionsDeactivated(object? sender, EventArgs args) => SetActionsOpen(false);

    private void ActionsPageChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!LibraryPanel.IsVisible) SetActionsOpen(false);
    }

    private void GooeyImport_Click(object sender, RoutedEventArgs args)
    {
        SetActionsOpen(false);
        Import_Click(sender, args);
    }

    private void GooeyFolder_Click(object sender, RoutedEventArgs args)
    {
        SetActionsOpen(false);
        Folder_Click(sender, args);
    }

    private void ClipMenu_Opened(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu { PlacementTarget: Button card } menu) return;
        StopGalleryPreview();
        GalleryCard_Click(card, args);
        // Mirror the toolbar's availability, including remote-only clips and busy states.
        foreach (var action in menu.Items.OfType<MenuItem>())
            action.IsEnabled = OpenButton.IsEnabled;
    }
}
