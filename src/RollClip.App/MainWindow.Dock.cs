using System.Windows;
using System.Windows.Input;
using RollClip.Core;
using System.Windows.Controls;
using System.Windows.Media;

namespace RollClip.App;

public partial class MainWindow
{
    private DockGlassEffect? _dockGlass;
    private string? _dockError;
    private readonly VisualBrush _dockScene = new() { ViewboxUnits = BrushMappingMode.Absolute, AutoLayoutContent = false };

    private void DockLayoutChanged(object? sender, EventArgs args)
    {
        if (DockLens.IsVisible && DockLens.ActualWidth > 0)
        {
            var origin = DockLens.TranslatePoint(default, BackdropStage);
            var rect = new Rect(origin, DockLens.RenderSize);
            if (_dockScene.Viewbox != rect) _dockScene.Viewbox = rect;
        }
    }

    private void SyncDock()
    {
        if (DockLens == null || !IsLoaded) return;
        bool enabled = ChromeGlass.LocalOpticsEnabled && DockLens.IsVisible &&
            RenderCapability.IsPixelShaderVersionSupported(3, 0);
        if (enabled && _dockGlass == null && _dockError == null)
            _dockGlass = DockGlassEffect.Create(out _dockError);
        if (enabled && _dockGlass != null)
        {
            _dockGlass.SetDepth(9 * ChromeGlass.ActiveMetrics.RefractionMultiplier);
            if (DockLens.Effect != null) return;
            DockLayoutChanged(this, EventArgs.Empty);
            DockLens.LayoutUpdated += DockLayoutChanged;
            _dockScene.Visual = BackdropStage;
            DockLens.Background = _dockScene;
            DockLens.Effect = _dockGlass;
            DockFallback.Visibility = Visibility.Collapsed;
        }
        else if (DockLens.Effect != null)
        {
            DockLens.LayoutUpdated -= DockLayoutChanged;
            ResetDock();
            DockLens.Effect = null;
            DockLens.Background = null;
            _dockScene.Visual = null;
            DockFallback.Visibility = Visibility.Visible;
        }
    }

    private void DockEntered(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (DockLens.Effect is DockGlassEffect effect && MotionCraft.CanAnimate && !_motionDemo)
        {
            var x = e.GetPosition(DockLens).X;
            effect.Push(x < 86 ? 0 : x > 170 ? 2 : 1);
        }
    }

    private Point? _dockAnchor;
    private Point _dockCursor, _dockDrag;
    private void ResetDock()
    {
        MotionCraft.Springs.Cancel(DockLens, "Return");
        _dockAnchor = null;
        _dockDrag = default;
        _dockGlass?.Move(new Point(-100, -100), default);
    }

    private void DragDock(Point point, bool down)
    {
        if (DockLens.Effect is not DockGlassEffect glass || !MotionCraft.CanAnimate) return;
        _dockCursor = point;
        if (down)
        {
            MotionCraft.Springs.Cancel(DockLens, "Return");
            var anchor = _dockAnchor ??= point;
            _dockDrag = new Point(FluidResponse.Pull(point.X - anchor.X), FluidResponse.Pull(point.Y - anchor.Y));
        }
        else if (_dockAnchor != null)
        {
            _dockAnchor = null;
            var initial = _dockDrag;
            MotionCraft.Springs.Animate(DockLens, "Return", 1, 0, GlassMotion.PressOut, value =>
            {
                _dockDrag = new Point(initial.X * value, initial.Y * value);
                glass.Move(_dockCursor, _dockDrag);
            });
        }
        glass.Move(point, _dockDrag);
    }

    private void DockPointer(object sender, MouseEventArgs e)
    {
        if (!_motionDemo) DragDock(e.GetPosition(DockLens), e.LeftButton == MouseButtonState.Pressed);
    }

    private void DockLeave(object sender, MouseEventArgs e)
    {
        if (!_motionDemo) ResetDock();
    }

    internal void PushDock(Button button)
    {
        if (DockLens.Effect is DockGlassEffect effect && MotionCraft.CanAnimate && !MotionCraft.CaptureActive)
            effect.Push(button == ArmButton ? 0 : button == SaveReplayButton ? 1 : 2);
    }
}
