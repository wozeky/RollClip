using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RollClip.App;

/// <summary>WPF ShaderEffect implementing Artefact-inspired circular lens bevel refraction,
/// center-to-edge depth curvature, corner-weighted chromatic dispersion, and angular Fresnel specular falloff.
/// Compiles ps_3_0 first (7-tap spectral dispersion) and falls back cleanly to a 3-tap ps_2_0 shader.</summary>
public sealed class LiquidGlassEffect : ShaderEffect
{
    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidGlassEffect), 0);

    public static readonly DependencyProperty PanelSizeProperty =
        DependencyProperty.Register(nameof(PanelSize), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(200, 50), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty InvPanelSizeProperty =
        DependencyProperty.Register(nameof(InvPanelSize), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(1d / 200d, 1d / 50d), PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty InnerHalfProperty =
        DependencyProperty.Register(nameof(InnerHalf), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(75, 0.001), PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty BevelParamsProperty =
        DependencyProperty.Register(nameof(BevelParams), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(25, 1d / 18d), PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty OpticsParamsProperty =
        DependencyProperty.Register(nameof(OpticsParams), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(7.5, 2.0), PixelShaderConstantCallback(4)));

    public static readonly DependencyProperty RimIntensityProperty =
        DependencyProperty.Register(nameof(RimIntensity), typeof(double), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(0.85, PixelShaderConstantCallback(5)));

    public static readonly DependencyProperty DepthEffectProperty =
        DependencyProperty.Register(nameof(DepthEffect), typeof(double), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(0.32, PixelShaderConstantCallback(6)));

    private static readonly Lock ShaderLock = new();
    private static PixelShader? _sharedShader;
    private static volatile bool _compileAttempted;
    private static volatile bool _shaderReady;

    internal static bool IsShaderReady => _shaderReady;
    internal static string? ActiveShaderProfile { get; private set; }
    internal static string? ShaderCompileError { get; private set; }

    // Full ps_3_0 optical lens shader: Artefact circleMap bevel, center-to-edge DepthEffect curvature,
    // vibrancy boost, corner+rim weighted 7-tap spectral chromatic dispersion, and sharp angular Fresnel reflections.
    private const string HlslSource = """
        sampler2D input : register(s0);
        float2 PanelSize    : register(c0);
        float2 InvPanelSize : register(c1);
        float2 InnerHalf    : register(c2);
        float2 BevelParams  : register(c3);
        float2 OpticsParams : register(c4);
        float  RimIntensity : register(c5);
        float  DepthEffect  : register(c6);
        float2 Touch : register(c7);
        float2 Force : register(c8);
        float2 Pull : register(c9);

        float circleMap(float x)
        {
            return 1.0 - sqrt(max(1.0 - x * x, 0.0001));
        }

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 halfSize = max(PanelSize * 0.5, 0.001);
            float2 p = (uv - 0.5) * PanelSize;
            float2 q = abs(p) - InnerHalf;
            float2 qPos = max(q, 0.0);
            float dist = sqrt(dot(qPos, qPos) + 0.0001) + min(max(q.x, q.y), 0.0) - BevelParams.x;

            float edge = saturate(1.0 + dist * BevelParams.y);
            float bevel = circleMap(edge);
            float fresnel = bevel * bevel;
            float sharpFresnel = fresnel * bevel;

            float2 s = (p >= 0.0) ? 1.0 : -1.0;
            float2 straightN = (q.x > q.y) ? float2(1.0, 0.0) : float2(0.0, 1.0);
            float2 rawN = (max(q.x, q.y) > 0.0) ? qPos : straightN;
            float2 nDir = rawN * rsqrt(dot(rawN, rawN) + 0.0001) * s;

            float2 centerDir = p * rsqrt(dot(p, p) + 0.0001);
            float2 rawGrad = nDir + DepthEffect * centerDir;
            float2 grad = rawGrad * rsqrt(dot(rawGrad, rawGrad) + 0.0001);

            float2 dirInv = grad * (bevel * InvPanelSize);
            float2 baseUv = saturate(uv - dirInv * OpticsParams.x - (uv - 0.5) * (0.045 + DepthEffect * 0.055));

            // Compact pressure footprint in DIPs. Content is composited after the lens.
            float2 localPos = (uv - Touch) * PanelSize;
            float radius = clamp(min(PanelSize.x, PanelSize.y) * 1.25, 32, 96);
            float rr = dot(localPos, localPos) / (radius * radius);
            float falloff = saturate(1 - rr);
            float dent = falloff * falloff * Force.y;
            baseUv = saturate(baseUv + (localPos * .31 - Pull) * dent * InvPanelSize);
            float cornerWeight = (p.x * p.y) / max(halfSize.x * halfSize.y, 1.0);
            float dispSign = (cornerWeight >= 0.0) ? 1.0 : -1.0;
            float dispMag = abs(cornerWeight) * 0.72 + fresnel * 0.42;
            float2 dispUv = dirInv * (OpticsParams.y * dispSign * dispMag);

            // Inside the bevel all spectral coordinates coincide. Explicit LOD keeps
            // dependent texture reads legal inside a divergent ps_3_0 branch.
            float4 cG = tex2D(input, baseUv);
            float3 col = cG.rgb;
            float alpha = cG.a;
            [branch] if (bevel * OpticsParams.y > 0.15)
            {
                float4 cR = tex2Dlod(input, float4(saturate(baseUv + dispUv), 0, 0));
                float4 cO = tex2Dlod(input, float4(saturate(baseUv + dispUv * 0.6667), 0, 0));
                float4 cY = tex2Dlod(input, float4(saturate(baseUv + dispUv * 0.3333), 0, 0));
                float4 cC = tex2Dlod(input, float4(saturate(baseUv - dispUv * 0.3333), 0, 0));
                float4 cB = tex2Dlod(input, float4(saturate(baseUv - dispUv * 0.6667), 0, 0));
                float4 cV = tex2Dlod(input, float4(saturate(baseUv - dispUv), 0, 0));
                col.r = (cR.r + cO.r + cY.r) / 3.5 + cV.r / 7.0;
                col.g = cO.g / 7.0 + (cY.g + cG.g + cC.g) / 3.5;
                col.b = (cC.b + cB.b + cV.b) / 3.0;
                alpha = (cR.a + cO.a + cY.a + cG.a + cC.a + cB.a + cV.a) / 7.0;
            }

            // Artefact vibrancy boost: enrich refracted light and chromatic separation inside the lens.
            float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
            col = lerp(float3(luma, luma, luma), col, 1.48);

            float ndl = dot(nDir, float2(-0.56, -0.83));
            float topSpec = saturate(ndl);
            float botSpec = saturate(-ndl);
            float spec = (topSpec * topSpec * topSpec) + (botSpec * botSpec * botSpec) * 0.78;
            float rimLight = (fresnel * 0.34 + spec * sharpFresnel * 1.65) * RimIntensity;
            // A secondary focus band just inside the bevel separates the
            // bright rim from the transparent center on a quiet backdrop.
            float focus = saturate(1 - abs(edge - .64) * 4.0);
            rimLight += focus * focus * spec * .12 * RimIntensity;
            float2 lightDir = -localPos + float2(-8,-14);
            float incidence = dot(nDir, lightDir * rsqrt(.1 + dot(lightDir, lightDir)));
            float sweep = saturate(1 - abs(rr - .35) * 5);
            rimLight += Force.x * falloff * edge * (.22 + .53 * incidence * incidence);
            rimLight += dent * (.26 * sweep * sweep - .055);
            float internalLift = 1.10 + bevel * 0.56;

            col = col * internalLift + float3(0.93, 0.98, 1.0) * rimLight;
            return float4(saturate(col) * alpha, alpha);
        }
        """;

    // Compact 3-tap ps_2_0 fallback guaranteed to fit within the 64-arithmetic instruction limit.
    private const string HlslFallbackPs20 = """
        sampler2D input : register(s0);
        float2 PanelSize    : register(c0);
        float2 InvPanelSize : register(c1);
        float2 InnerHalf    : register(c2);
        float2 BevelParams  : register(c3);
        float2 OpticsParams : register(c4);
        float  RimIntensity : register(c5);
        float  DepthEffect  : register(c6);

        float4 main(float2 uv : TEXCOORD0) : COLOR
        {
            float2 rel = (uv - 0.5) * 2.0;
            float2 p = rel * (PanelSize * 0.5);
            float2 q = abs(p) - InnerHalf;
            float2 qPos = max(q, 0.0);
            float dist = sqrt(dot(qPos, qPos) + 0.0001) + min(max(q.x, q.y), 0.0) - BevelParams.x;

            float edge = saturate(1.0 + dist * BevelParams.y);
            float bevel = 1.0 - sqrt(max(1.0 - edge * edge, 0.0001));
            float fresnel = bevel * bevel;

            float2 s = (p >= 0.0) ? 1.0 : -1.0;
            float2 straightN = (q.x > q.y) ? float2(1.0, 0.0) : float2(0.0, 1.0);
            float2 rawN = (max(q.x, q.y) > 0.0) ? qPos : straightN;
            float2 nDir = normalize(rawN + 0.0001) * s;

            float2 grad = nDir + rel * DepthEffect;
            float2 dirInv = grad * (bevel * InvPanelSize);
            float2 baseUv = saturate(uv - dirInv * OpticsParams.x - rel * 0.045);
            float dispFactor = rel.x * rel.y * 0.75 + fresnel * 0.45;
            float2 dispUv = dirInv * (OpticsParams.y * dispFactor);

            float4 cG = tex2D(input, baseUv);
            float  cR = tex2D(input, saturate(baseUv + dispUv)).r;
            float  cB = tex2D(input, saturate(baseUv - dispUv)).b;
            float3 col = float3(cR, cG.g, cB);

            float ndl = dot(nDir, float2(-0.56, -0.83));
            float topSpec = saturate(ndl);
            float botSpec = saturate(-ndl);
            float spec = topSpec * topSpec * topSpec + botSpec * botSpec * 0.65;
            float rimLight = fresnel * (0.34 + spec * bevel * 1.55) * RimIntensity;

            col = col * (1.26 + bevel * 0.62) + float3(0.93, 0.98, 1.0) * rimLight;
            return float4(saturate(col) * cG.a, cG.a);
        }
        """;

    private static readonly DependencyProperty TouchProperty = Constant("Touch", 7);
    private static readonly DependencyProperty ForceProperty = Constant("Force", 8);
    private static readonly DependencyProperty PullProperty = Constant("Pull", 9);
    private static DependencyProperty Constant(string name, int register) =>
        DependencyProperty.Register(name, typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point(), PixelShaderConstantCallback(register)));

    internal void Contact(Point position, Point force, Point pull)
    {
        if (ActiveShaderProfile != "ps_3_0") return;
        SetValue(TouchProperty, position);
        SetValue(ForceProperty, force);
        SetValue(PullProperty, pull);
    }

    private LiquidGlassEffect(PixelShader shader)
    {
        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(PanelSizeProperty);
        UpdateShaderValue(InvPanelSizeProperty);
        UpdateShaderValue(InnerHalfProperty);
        UpdateShaderValue(BevelParamsProperty);
        UpdateShaderValue(OpticsParamsProperty);
        UpdateShaderValue(RimIntensityProperty);
        UpdateShaderValue(DepthEffectProperty);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Point PanelSize
    {
        get => (Point)GetValue(PanelSizeProperty);
        set => SetValue(PanelSizeProperty, value);
    }

    public Point InvPanelSize
    {
        get => (Point)GetValue(InvPanelSizeProperty);
        set => SetValue(InvPanelSizeProperty, value);
    }

    public Point InnerHalf
    {
        get => (Point)GetValue(InnerHalfProperty);
        set => SetValue(InnerHalfProperty, value);
    }

    public Point BevelParams
    {
        get => (Point)GetValue(BevelParamsProperty);
        set => SetValue(BevelParamsProperty, value);
    }

    public Point OpticsParams
    {
        get => (Point)GetValue(OpticsParamsProperty);
        set => SetValue(OpticsParamsProperty, value);
    }

    public double RimIntensity
    {
        get => (double)GetValue(RimIntensityProperty);
        set => SetValue(RimIntensityProperty, value);
    }

    public double DepthEffect
    {
        get => (double)GetValue(DepthEffectProperty);
        set => SetValue(DepthEffectProperty, value);
    }

    public void UpdateGeometry(double width, double height, double radius, double bevelWidth,
        double refractionPx, double dispersionPx, double rimIntensity, double depthEffect = 0.32)
    {
        var w = Math.Max(width, 4);
        var h = Math.Max(height, 4);
        var r = Math.Clamp(radius, 0, Math.Min(w, h) * 0.5);
        var bw = Math.Clamp(bevelWidth, 1, Math.Min(w, h) * 0.48);

        var nextSize = new Point(w, h);
        if (Math.Abs(PanelSize.X - nextSize.X) > 0.01 || Math.Abs(PanelSize.Y - nextSize.Y) > 0.01)
        {
            PanelSize = nextSize;
            InvPanelSize = new Point(1.0 / w, 1.0 / h);
        }

        var nextInner = new Point(Math.Max(w * 0.5 - r, 0.001), Math.Max(h * 0.5 - r, 0.001));
        if (Math.Abs(InnerHalf.X - nextInner.X) > 0.01 || Math.Abs(InnerHalf.Y - nextInner.Y) > 0.01)
            InnerHalf = nextInner;

        var nextBevel = new Point(r, 1.0 / Math.Max(bw, 1.0));
        if (Math.Abs(BevelParams.X - nextBevel.X) > 0.01 || Math.Abs(BevelParams.Y - nextBevel.Y) > 0.0001)
            BevelParams = nextBevel;

        var nextOptics = new Point(Math.Max(0.0, refractionPx), Math.Max(0.0, dispersionPx));
        if (Math.Abs(OpticsParams.X - nextOptics.X) > 0.01 || Math.Abs(OpticsParams.Y - nextOptics.Y) > 0.01)
            OpticsParams = nextOptics;

        var clampedRim = Math.Max(0.0, rimIntensity);
        if (Math.Abs(RimIntensity - clampedRim) > 0.001)
            RimIntensity = clampedRim;

        var clampedDepth = Math.Clamp(depthEffect, 0.0, 1.5);
        if (Math.Abs(DepthEffect - clampedDepth) > 0.001)
            DepthEffect = clampedDepth;
    }

    internal static LiquidGlassEffect? TryCreate()
    {
        if (!EnsureCompiled() || _sharedShader is null)
            return null;

        try
        {
            return new LiquidGlassEffect(_sharedShader);
        }
        catch (Exception error)
        {
            ShaderCompileError ??= error.Message;
            return null;
        }
    }

    private static bool EnsureCompiled()
    {
        if (IsShaderReady)
            return true;
        if (_compileAttempted)
            return false;

        lock (ShaderLock)
        {
            if (_shaderReady)
                return true;
            if (_compileAttempted)
                return false;

            try
            {
                var canRunPs30 = RenderCapability.IsPixelShaderVersionSupported(3, 0)
                    || RenderCapability.IsPixelShaderVersionSupportedInSoftware(3, 0);
                string? ps30Error = null;
                if (canRunPs30 && TryCompileProfile(HlslSource, "ps_3_0", out var ps30Shader, out ps30Error))
                {
                    _sharedShader = ps30Shader;
                    ActiveShaderProfile = "ps_3_0";
                    ShaderCompileError = null;
                    _shaderReady = true;
                    return true;
                }

                if (TryCompileProfile(HlslFallbackPs20, "ps_2_0", out var ps20Shader, out var ps20Error))
                {
                    _sharedShader = ps20Shader;
                    ActiveShaderProfile = "ps_2_0";
                    ShaderCompileError = null;
                    _shaderReady = true;
                    return true;
                }

                ShaderCompileError = canRunPs30
                    ? $"ps_3_0: {ps30Error}; ps_2_0: {ps20Error}"
                    : $"ps_2_0: {ps20Error}";
                return false;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException)
            {
                ShaderCompileError = error.Message;
                return false;
            }
            finally
            {
                _compileAttempted = true;
            }
        }
    }

    internal static bool TryCompileProfile(string source, string profile, out PixelShader? shader, out string? errorMessage)
    {
        shader = null;
        errorMessage = null;
        ID3DBlob? code = null;
        ID3DBlob? errors = null;
        try
        {
            const uint d3dCompileOptimizationLevel3 = 0x8000u;
            var sourceBytes = Encoding.ASCII.GetBytes(source);
            var hr = D3DCompile(
                sourceBytes,
                (nuint)sourceBytes.Length,
                $"LiquidGlass_{profile}.hlsl",
                0,
                0,
                "main",
                profile,
                d3dCompileOptimizationLevel3,
                0,
                out code,
                out errors);

            if (hr < 0 || code is null)
            {
                errorMessage = ReadBlobText(errors) ?? $"D3DCompile ({profile}) failed: 0x{hr:X8}";
                return false;
            }

            var size = checked((int)code.GetBufferSize());
            var bytecode = new byte[size];
            Marshal.Copy(code.GetBufferPointer(), bytecode, 0, size);

            var compiled = new PixelShader();
            using (var stream = new MemoryStream(bytecode, writable: false))
                compiled.SetStreamSource(stream);
            compiled.Freeze();

            shader = compiled;
            return true;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException)
        {
            errorMessage = error.Message;
            return false;
        }
        finally
        {
            if (errors is not null)
                Marshal.ReleaseComObject(errors);
            if (code is not null)
                Marshal.ReleaseComObject(code);
        }
    }

    private static string? ReadBlobText(ID3DBlob? blob)
    {
        if (blob is null)
            return null;
        var size = (int)Math.Min(blob.GetBufferSize(), 4096);
        return size <= 0 ? null : Marshal.PtrToStringAnsi(blob.GetBufferPointer(), size)?.Trim();
    }

    [ComImport]
    [Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        [PreserveSig]
        nint GetBufferPointer();

        [PreserveSig]
        nuint GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int D3DCompile(
        byte[] pSrcData,
        nuint srcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string? pSourceName,
        nint pDefines,
        nint pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint flags1,
        uint flags2,
        [MarshalAs(UnmanagedType.Interface)] out ID3DBlob? ppCode,
        [MarshalAs(UnmanagedType.Interface)] out ID3DBlob? ppErrorMsgs);
}
