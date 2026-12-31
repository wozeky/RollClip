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

    internal static readonly Point RestLight = new(-0.56, -0.83);
    public static readonly DependencyProperty LightDirectionProperty =
        DependencyProperty.Register(nameof(LightDirection), typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(RestLight, PixelShaderConstantCallback(7)));

    public Point LightDirection
    {
        get => (Point)GetValue(LightDirectionProperty);
        set => SetValue(LightDirectionProperty, value);
    }

    private static readonly DependencyProperty WaveOriginProperty =
        DependencyProperty.Register("WaveOrigin", typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(default(Point), PixelShaderConstantCallback(8)));
    private static readonly DependencyProperty WaveProperty =
        DependencyProperty.Register("Wave", typeof(Point), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(default(Point), PixelShaderConstantCallback(9)));

    internal void SetWave(Point origin, double radius, double amplitude)
    {
        if (PixelShader != _captureShader)
            return;
        if ((Point)GetValue(WaveOriginProperty) != origin)
            SetValue(WaveOriginProperty, origin);
        SetValue(WaveProperty, new Point(radius, amplitude));
    }

    private static PixelShader? _captureShader;
    internal static bool CaptureShaderReady => _captureShader is not null;
    internal static string? CaptureShaderError { get; private set; }

    // Mirror one half of the 256 x 108 Cradle path. Its joining arc touches both
    // circular lobes, so the edge normal stays continuous across each seam.
    private const string CaptureLensSource = """
        sampler2D backdrop : register(s0);
        float2 Optics : register(c4);
        float Rim : register(c5);
        float2 LightDir : register(c7);
        float2 Origin : register(c8);
        float2 Wave : register(c9);

        float4 main(float2 uv : TEXCOORD0) : COLOR
        {
            const float2 size = float2(256, 108);
            float2 pos = uv * size;
            float2 local = pos - size * 0.5;
            float2 p = abs(local);

            // Intersect the circles of radii 48+22 and 38+22, 84 units apart.
            const float joinX = (70.0 * 70.0 - 60.0 * 60.0 + 84.0 * 84.0) / 168.0;
            const float joinY = sqrt(70.0 * 70.0 - joinX * joinX);
            bool middle = p.x * joinY <= p.y * joinX;
            bool side = (84.0 - p.x) * joinY <= p.y * (84.0 - joinX);
            float2 delta = middle ? p : (side ? p - float2(84, 0) : p - float2(joinX, joinY));
            float orientation = middle || side ? 1.0 : -1.0;
            float len = sqrt(dot(delta, delta) + 0.0001);
            float depth = orientation * ((middle ? 48.0 : (side ? 38.0 : 22.0)) - len);
            float2 normal = delta * (orientation / len) * sign(local);
            float edge = saturate(1.0 - depth / 8.0);
            float curve = edge * edge * (0.5 + 0.5 * edge);
            float2 bend = -normal * (curve * Optics.x);

            // Two adjacent slopes bend the background in opposite directions.
            float2 ray = pos - Origin;
            float r = sqrt(dot(ray, ray) + 0.01);
            float phase = (r - Wave.x) / 13.0;
            float band = saturate(1.0 - phase * phase);
            float crest = band * band * Wave.y;
            bend += ray * (phase * crest * 15.0 / r);

            float2 sampleUv = uv + bend / size;
            float2 prism = normal * (curve * Optics.y) / size;
            float4 center = tex2D(backdrop, saturate(sampleUv));
            float3 rgb = float3(tex2D(backdrop, saturate(sampleUv + prism)).r,
                center.g, tex2D(backdrop, saturate(sampleUv - prism)).b);
            float facing = dot(normal, LightDir);
            float flash = pow(abs(facing), 5.0) * (facing > 0 ? 1.0 : 0.62);
            float shine = Rim * curve * (0.074 + flash * (0.16 + curve * 0.32));
            rgb = rgb * (1.12 + 0.42 * curve) + float3(0.66, 0.85, 1.0) * (shine + crest * 0.18);
            return float4(min(saturate(rgb), center.aaa), center.a);
        }
        """;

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
        float2 LightDir     : register(c7);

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
            float2 baseUv = saturate(uv - dirInv * OpticsParams.x - (uv - 0.5) * (0.010 + DepthEffect * 0.020));

            float cornerWeight = (p.x * p.y) / max(halfSize.x * halfSize.y, 1.0);
            float dispSign = (cornerWeight >= 0.0) ? 1.0 : -1.0;
            float dispMag = abs(cornerWeight) * 0.72 + fresnel * 0.42;
            float2 dispUv = dirInv * (OpticsParams.y * dispSign * dispMag);

            float4 cR = tex2D(input, saturate(baseUv + dispUv));
            float4 cO = tex2D(input, saturate(baseUv + dispUv * 0.6667));
            float4 cY = tex2D(input, saturate(baseUv + dispUv * 0.3333));
            float4 cG = tex2D(input, baseUv);
            float4 cC = tex2D(input, saturate(baseUv - dispUv * 0.3333));
            float4 cB = tex2D(input, saturate(baseUv - dispUv * 0.6667));
            float4 cV = tex2D(input, saturate(baseUv - dispUv));

            float3 col;
            col.r = (cR.r + cO.r + cY.r) / 3.5 + cV.r / 7.0;
            col.g = cO.g / 7.0 + (cY.g + cG.g + cC.g) / 3.5;
            col.b = (cC.b + cB.b + cV.b) / 3.0;
            float alpha = (cR.a + cO.a + cY.a + cG.a + cC.a + cB.a + cV.a) / 7.0;

            // Artefact vibrancy boost: enrich refracted light and chromatic separation inside the lens.
            float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
            col = lerp(float3(luma, luma, luma), col, 1.48);

            float ndl = dot(nDir, LightDir);
            float topSpec = saturate(ndl);
            float botSpec = saturate(-ndl);
            float spec = (topSpec * topSpec * topSpec) + (botSpec * botSpec * botSpec) * 0.78;
            float rimLight = (fresnel * 0.34 + spec * sharpFresnel * 1.65) * RimIntensity;
            float internalLift = 1.24 + bevel * 0.62;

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
        float2 LightDir     : register(c7);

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
            float2 baseUv = saturate(uv - dirInv * OpticsParams.x - rel * 0.015);
            float dispFactor = rel.x * rel.y * 0.75 + fresnel * 0.45;
            float2 dispUv = dirInv * (OpticsParams.y * dispFactor);

            float4 cG = tex2D(input, baseUv);
            float  cR = tex2D(input, saturate(baseUv + dispUv)).r;
            float  cB = tex2D(input, saturate(baseUv - dispUv)).b;
            float3 col = float3(cR, cG.g, cB);

            float ndl = dot(nDir, LightDir);
            float topSpec = saturate(ndl);
            float botSpec = saturate(-ndl);
            float spec = topSpec * topSpec * topSpec + botSpec * botSpec * 0.65;
            float rimLight = fresnel * (0.34 + spec * bevel * 1.55) * RimIntensity;

            col = col * (1.26 + bevel * 0.62) + float3(0.93, 0.98, 1.0) * rimLight;
            return float4(saturate(col) * cG.a, cG.a);
        }
        """;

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
        UpdateShaderValue(LightDirectionProperty);
        if (shader == _captureShader)
        {
            UpdateShaderValue(WaveOriginProperty);
            UpdateShaderValue(WaveProperty);
        }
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
        var bw = Math.Clamp(bevelWidth, 4, Math.Min(w, h) * 0.48);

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

    internal static LiquidGlassEffect? TryCreate(bool captureLens = false)
    {
        if (!EnsureCompiled() || _sharedShader is null)
            return null;

        try
        {
            return new LiquidGlassEffect(captureLens ? _captureShader ?? _sharedShader : _sharedShader);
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
                    if (!TryCompileProfile(CaptureLensSource, "ps_3_0", out _captureShader, out var captureError))
                        CaptureShaderError = captureError;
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

    private static bool TryCompileProfile(string source, string profile, out PixelShader? shader, out string? errorMessage)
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

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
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
