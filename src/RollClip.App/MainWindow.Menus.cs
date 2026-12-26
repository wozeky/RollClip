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
    private double _bridgePeak;
    // Reuse the two mirrored glass contours. Only their control points move.
    private readonly PathFigure _neck = new()
    {
        StartPoint = new Point(12, 13),
        Segments =
        {
            new BezierSegment(), new BezierSegment(), new LineSegment { IsStroked = false },
            new BezierSegment(), new BezierSegment()
        }
    };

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
            open ? GlassMotion.Morph : MenuMotion.Close, v => GooeyPlusRotate.Angle = v);
        MotionCraft.Springs.Animate(GooeyActionsTray, "Reveal", _menuPhase, open ? 1 : 0,
            open ? MenuMotion.Open : MenuMotion.Close, ApplyMenuPhase, () =>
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
        Canvas.SetTop(GooeyActionsTray, center.Y + MenuMotion.NearCenter - ImportCapsule.Height / 2);
        if (GooeyBridge.Data is not PathGeometry)
            GooeyBridge.Data = new PathGeometry { Figures = { _neck } };
        Canvas.SetLeft(GooeyBridge, center.X - GooeyBridge.Width / 2);
        Canvas.SetTop(GooeyBridge, center.Y);
    }

    private void ApplyMenuPhase(double value)
    {
        _menuPhase = value;
        var far = MenuMotion.Sample(value, false, MenuMotion.FarCenter);
        var near = MenuMotion.Sample(value, true, MenuMotion.NearCenter);
        MoveAction(FolderCapsule, far);
        MoveAction(ImportCapsule, near);
        UpdateBridge(MotionCraft.CanAnimate && !MotionCraft.CaptureActive &&
            ChromeGlass.ActiveMetrics.EnableOpticalPipeline ? MenuMotion.Neck(value, far, near) : default);
    }

    private void UpdateBridge(MenuNeck frame)
    {
        if (_motionDemo) _bridgePeak = Math.Max(_bridgePeak, frame.Opacity);
        GooeyBridge.Opacity = frame.Opacity;
        if (frame.Opacity <= 0) return;

        const double top = 13;
        var end = frame.End;
        var mid = (end + top) / 2;
        var bend = (end - top) * 0.21;
        var left = 24 - frame.Waist;
        var right = 24 + frame.Waist;
        SetCurve(0, new Point(16, top + bend), new Point(left, mid - bend), new Point(left, mid));
        SetCurve(1, new Point(left, mid + bend), new Point(12, end - bend), new Point(5, end));
        ((LineSegment)_neck.Segments[2]).Point = new Point(43, end);
        SetCurve(3, new Point(36, end - bend), new Point(right, mid + bend), new Point(right, mid));
        SetCurve(4, new Point(right, mid - bend), new Point(32, top + bend), new Point(36, top));
    }

    private void SetCurve(int index, Point first, Point second, Point end)
    {
        var curve = (BezierSegment)_neck.Segments[index];
        curve.Point1 = first;
        curve.Point2 = second;
        curve.Point3 = end;
    }

    private static void MoveAction(ChromeGlass surface, MenuMotion frame)
    {
        var transforms = ((TransformGroup)surface.RenderTransform).Children;
        var scale = (ScaleTransform)transforms[0];
        scale.ScaleX = frame.ScaleX;
        scale.ScaleY = frame.ScaleY;
        ((TranslateTransform)transforms[1]).Y = frame.OffsetY;
        surface.Opacity = frame.Opacity;
        // Let glass form before revealing lettering, avoiding squeezed miniature text.
        var label = (Button)surface.Content;
        label.Opacity = Math.Clamp((frame.ScaleX - 0.55) / 0.38, 0, 1);
        surface.IsHitTestVisible = label.Opacity > 0.85;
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
