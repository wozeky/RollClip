using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using RollClip.Core;

namespace RollClip.App;

/// <summary>One small optical surface under the three independent hit targets.</summary>
internal sealed class DockGlassEffect : ShaderEffect
{
    private const string Source = """
        sampler2D backdrop : register(s0);
        float2 sides : register(c0);
        float2 core : register(c1);

        // xy carries the analytic gradient, z the signed distance. No neighbouring
        // field evaluations needed, including at the two liquid necks.
        float3 drop(float2 p, float radius, float pressure)
        {
            float2 axis = float2(1 - pressure * .07, 1 + pressure * .19);
            float2 v = p / axis;
            float len = sqrt(.0001 + dot(v,v));
            return float3(v / (len * axis), len - radius);
        }
        float3 joinDrops(float3 a, float3 b, float reach)
        {
            float delta = a.z - b.z;
            float t = saturate(.5 + delta / (2 * reach));
            float blend = max(0, reach - abs(delta));
            return float3(lerp(a.xy, b.xy, t), min(a.z, b.z) - .25 * blend * blend / reach);
        }
        float4 main(float2 uv : TEXCOORD0) : COLOR
        {
            float2 dims = float2(256,108);
            float2 p = (uv - .5) * dims;
            float3 d = drop(p, 46.5, core.x * .73);
            d = joinDrops(d, drop(p + float2(84,0), 37, sides.x), 22 + 17 * (sides.x + core.x));
            d = joinDrops(d, drop(p - float2(84,0), 37, sides.y), 22 + 17 * (sides.y + core.x));
            float mask = saturate(.5 - d.z);
            float2 n = d.xy * rsqrt(.0001 + dot(d.xy,d.xy));
            float edge = saturate(1 + d.z / 13);
            float slope = edge * edge;
            float2 ray = n * slope * core.y / dims;
            float2 sampleUV = saturate(uv - ray);
            float3 scene = tex2D(backdrop, sampleUV).rgb;
            scene.r = tex2D(backdrop, saturate(sampleUV + ray * .075)).r;
            scene.b = tex2D(backdrop, saturate(sampleUV - ray * .075)).b;
            float facing = dot(n, float2(-.61,-.79));
            float stripe = facing * facing;
            float glint = stripe * stripe * stripe;
            float lip = saturate(1 + d.z / 1.7);
            float light = .055 + slope * (.08 + .36 * glint) + lip * (.14 + .55 * stripe);
            light += saturate(-n.y) * edge * .08;
            float3 rgb = scene * (1.07 + .52 * slope) + light * float3(.94,.97,1);
            return float4(saturate(rgb) * mask, mask);
        }
        """;

    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(DockGlassEffect), 0);
    private static readonly DependencyProperty SideProperty = DependencyProperty.Register(
        "Sides", typeof(Point), typeof(DockGlassEffect), new UIPropertyMetadata(new Point(), PixelShaderConstantCallback(0)));
    private static readonly DependencyProperty CoreProperty = DependencyProperty.Register(
        "Core", typeof(Point), typeof(DockGlassEffect), new UIPropertyMetadata(new Point(0, 13), PixelShaderConstantCallback(1)));
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(DockGlassEffect), new PropertyMetadata(0d, (d, e) =>
            ((DockGlassEffect)d).ApplyWave((double)e.NewValue)));
    private int _origin;
    private double _depth;
    internal int Pulses { get; private set; }
    internal double Peak { get; private set; }

    internal DockGlassEffect(PixelShader shader)
    {
        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(SideProperty);
        UpdateShaderValue(CoreProperty);
    }

    internal void SetDepth(double depth)
    {
        if (_depth == depth) return;
        _depth = depth;
        ApplyWave((double)GetValue(PhaseProperty));
    }

    internal void Push(int origin)
    {
        _origin = origin;
        Pulses++;
        BeginAnimation(PhaseProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(810))
            { FillBehavior = FillBehavior.Stop });
    }

    private void ApplyWave(double phase)
    {
        var wave = DockWave.At(_origin, phase);
        Peak = Math.Max(Peak, Math.Max(wave.Middle, Math.Max(wave.Left, wave.Right)));
        SetValue(SideProperty, new Point(wave.Left, wave.Right));
        SetValue(CoreProperty, new Point(wave.Middle, _depth));
    }

    internal static DockGlassEffect? Create(out string? error) =>
        LiquidGlassEffect.TryCompileProfile(Source, "ps_3_0", out var shader, out error) && shader != null
            ? new DockGlassEffect(shader) : null;
}
