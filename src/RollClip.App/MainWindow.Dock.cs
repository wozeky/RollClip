using System.Windows;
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

    internal void PushDock(Button button)
    {
        if (DockLens.Effect is DockGlassEffect effect && MotionCraft.CanAnimate && !MotionCraft.CaptureActive)
            effect.Push(button == ArmButton ? 0 : button == SaveReplayButton ? 1 : 2);
    }
}
