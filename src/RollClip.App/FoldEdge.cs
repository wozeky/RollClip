using System.Windows;
using System.Windows.Media;
using RollClip.Core;

namespace RollClip.App;

/// <summary>Non-interactive material layer for template faces without a ChromeGlass host.</summary>
public sealed class FoldEdge : FrameworkElement
{
    private static readonly HashSet<FoldEdge> LoadedEdges = [];
    private static readonly Brush Seed = MakeSeed();
    private AppleLiquidGlassSession? _session;
    private Rect _box = Rect.Empty;
    private bool _tracking;
    private bool _active;

    public double Radius { get; set; } = 16;
    public double Strength { get; set; } = 0.74;

    private static Brush MakeSeed()
    {
        // A software screenshot that skips ps_3_0 must not cover the control.
        var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    public FoldEdge()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Loaded += (_, _) => { LoadedEdges.Add(this); Sync(); };
        Unloaded += (_, _) => { LoadedEdges.Remove(this); Stop(); };
        IsVisibleChanged += (_, _) => Sync();
    }

    internal static void RefreshAll()
    {
        foreach (var edge in LoadedEdges.ToArray()) edge.Sync();
    }

    internal static void RefreshSession(AppleLiquidGlassSession session)
    {
        foreach (var edge in LoadedEdges)
            if (edge._session == session) edge.UpdateTracking();
    }

    internal static int CountActive(Window window) =>
        LoadedEdges.Count(edge => edge._active && Window.GetWindow(edge) == window);

    private void Sync()
    {
        if (!IsLoaded || !IsVisible || ChromeGlass.ActiveStyleProfile != GlassStyleProfile.AppleLiquidGlass ||
            ChromeGlass.ReduceTransparency || SystemParameters.HighContrast)
        {
            Stop();
            return;
        }

        var window = Window.GetWindow(this);
        var backdrop = window?.FindName(window switch
        {
            ClipEditor => "EditorBackdrop",
            DiscordShareDialog => "DiscordBackdrop",
            _ => "BackdropStage"
        }) as FrameworkElement;
        if (backdrop is null) { Stop(); return; }
        _session = AppleLiquidGlassSession.GetOrCreate(backdrop);
        UpdateTracking();
    }

    private void UpdateTracking()
    {
        var active = _session?.RenderMode == AppleGlassRenderMode.Interactive;
        if (active != _tracking)
        {
            _tracking = active;
            if (active) LayoutUpdated += OnLayout;
            else LayoutUpdated -= OnLayout;
        }
        if (active) UpdateEdge();
        else ClearEdge();
    }

    private void OnLayout(object? sender, EventArgs e) => UpdateEdge();

    private void Stop()
    {
        if (_tracking) LayoutUpdated -= OnLayout;
        _tracking = false;
        _session = null;
        ClearEdge();
    }

    private void ClearEdge()
    {
        if (!_active) return;
        _active = false;
        _box = Rect.Empty;
        Effect = null;
        InvalidateVisual();
    }

    private void UpdateEdge()
    {
        var session = _session;
        if (session is null || session.RenderMode != AppleGlassRenderMode.Interactive ||
            MotionCraft.CaptureActive || ActualWidth < 4 || ActualHeight < 4 ||
            !IsVisible || SystemParameters.HighContrast)
        {
            ClearEdge();
            return;
        }
        if (!IsArrangeValid) return;
        var stage = session.Backdrop;
        if (PresentationSource.FromVisual(stage) is not { } source ||
            PresentationSource.FromVisual(this) != source)
        {
            ClearEdge();
            return;
        }

        var origin = TranslatePoint(default, stage);
        var box = new Rect(origin, RenderSize);
        if (!box.IntersectsWith(new Rect(stage.RenderSize))) { ClearEdge(); return; }

        // Reuse one snapshot per window. Never initiate a capture from layout.
        var frame = session.RawFrame();
        if (frame is null) { ClearEdge(); return; }
        var shader = Effect as LiquidGlassEffect;
        if (box == _box && shader?.Raw is ImageBrush current && current.ImageSource == frame) return;
        shader ??= LiquidGlassEffect.TryCreateShell();
        if (shader is null) return;
        var sampler = new ImageBrush(frame)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = box, Stretch = Stretch.Fill
        };
        sampler.Freeze();
        var radius = Math.Min(Radius, Math.Min(box.Width, box.Height) * 0.5);
        shader.SetShellBounds(box.Width, box.Height, 0, radius);
        shader.OpticsParams = new Point(-0.56, -0.83);
        shader.RimIntensity = -Math.Clamp(Strength, 0, 1);
        shader.Raw = sampler;
        shader.DepthEffect = 1;
        _box = box;
        if (!_active)
        {
            Effect = shader;
            _active = true;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_active) dc.DrawRectangle(Seed, null, new Rect(RenderSize));
    }
}
