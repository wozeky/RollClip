using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public sealed partial class ChromeGlass
{
    private static bool _suspended, _recording;
    internal static bool LocalOpticsEnabled => !_suspended && !_recording &&
        ActiveMetrics.EnableOpticalPipeline && RenderCapability.Tier != 0;
    public SolidColorBrush AdaptiveInk { get; } = new(Colors.White);
    private SolidColorBrush? _wash;
    private BlurEffect? _adaptiveBlur;
    private bool _pending, _dark;
    private long _lastProbe;
    internal static int ProbeCount { get; private set; }
    internal static int VisibleLenses => LiveInstances.Count(w => w.TryGetTarget(out var surface)
        && surface.IsVisible && surface._glassEffect != null && surface._backdropBrush != null);

    internal void RefreshBackdrop() => UpdateBackdropViewbox(force: true);

    // Sample a crop only after layout, a popup opening or pointer entry. No frame
    // callback, timer or desktop capture. Skip moving micro-lenses such as thumbs.
    private void QueueProbe()
    {
        if (_pending || _wash == null || !IsVisible || ActualHeight < 24 ||
            (_lastProbe != 0 && Stopwatch.GetElapsedTime(_lastProbe).TotalMilliseconds < 700))
            return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(Probe));
    }

    private void Probe()
    {
        _pending = false;
        if (!LocalOpticsEnabled || !IsLoaded || !IsVisible || _wash == null ||
            _backdropBrush?.Visual is not Visual source || _lastBackdropRect.IsEmpty) return;
        _lastProbe = Stopwatch.GetTimestamp();
        try
        {
            const int w = 12, h = 6;
            var crop = _lastBackdropRect;
            crop.Inflate(-28, -28);
            if (crop.IsEmpty) return;
            var visual = new DrawingVisual();
            var brush = new VisualBrush(source) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = crop };
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
            var pixels = new byte[w * h * 4];
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.CopyPixels(pixels, w * 4, 0);
            brush.Visual = null;
            Span<byte> luma = stackalloc byte[w * h];
            int count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < 128) continue;
                luma[count++] = (byte)((54 * pixels[i+2] + 183 * pixels[i+1] + 19 * pixels[i]) >> 8);
            }
            if (count < w * h / 2) return;
            ProbeCount++;
            var stats = AdaptiveSurface.Measure(luma[..count], _dark);
            // Only surfaces whose labels opt in can switch to black. Other
            // surfaces keep their explicit white labels and a local dark wash.
            _dark = stats.DarkInk && AllowDarkInk;
            var strength = _dark ? .38 : stats.DarkInk ? .46 : stats.Wash;
            var wash = Color.FromArgb((byte)(strength * 255), 0, 0, 0);
            if (_dark) wash.R = wash.G = wash.B = 255;
            var duration = TimeSpan.FromMilliseconds(MotionCraft.CanAnimate ? 180 : 0);
            Fade(_wash, wash, duration);
            Fade(AdaptiveInk, _dark ? Colors.Black : Colors.White, duration);
            if (_adaptiveBlur is { } blur)
            {
                var radius = Math.Clamp(BlurRadius * ActiveMetrics.BlurMultiplier + (AllowDarkInk ? 3 : 0) + stats.Blur, 1.5, 32);
                blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(radius, duration));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Trace.WriteLine("Local luma probe skipped: " + e.Message);
        }
    }

    public bool AllowDarkInk { get; set; }
    private static void Fade(SolidColorBrush brush, Color color, TimeSpan duration)
    {
        var from = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = color;
        if (from != color && duration > TimeSpan.Zero)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(from, color, duration) { FillBehavior = FillBehavior.Stop });
    }
}
