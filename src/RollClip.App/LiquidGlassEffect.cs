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

            float ndl = dot(nDir, float2(-0.56, -0.83));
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

    // Apple-only pass over the padded Skia image. Keep the original alpha
    // silhouette (including its shadow) and never sample text or icons.
    // Adapted from the measured fold in shayann07/liquidglass
    // ports/skia/shaders/material.sksl @ 4a713948 (Shayan, Apache-2.0).
    // Skia already provides the resting lens. Sample s1 for the moving fold
    // so the resting lens, ink and highlights are never refracted again.
    public static readonly DependencyProperty RawProperty =
        RegisterPixelShaderSamplerProperty(nameof(Raw), typeof(LiquidGlassEffect), 1);
    public Brush? Raw
    {
        get => (Brush?)GetValue(RawProperty);
        set => SetValue(RawProperty, value);
    }

    // Each brush only references the glass-free sibling, never the window
    // or the control itself. WPF rasterizes the requested region into s1.
    internal bool MatchesStage(AppleLiquidGlassSession session) =>
        session.BackdropMoving
            ? Raw is VisualBrush live && live.Visual == session.Backdrop
            : Raw is ImageBrush cached && cached.ImageSource == session.RawFrame();

    internal void MapStage(Rect box, AppleLiquidGlassSession session)
    {
        var stage = session.Backdrop;
        if (!session.BackdropMoving)
        {
            var frame = session.RawFrame();
            if (frame is null) { Raw = null; return; }
            if (Raw is ImageBrush still && still.ImageSource == frame && still.Viewbox == box) return;
            var snapshot = new ImageBrush(frame)
            {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = box, Stretch = Stretch.Fill
            };
            snapshot.Freeze();
            Raw = snapshot;
            return;
        }

        // VisualBrush already includes the source root's RenderTransform.
        // Undo its inverse in TransformToVisual or parallax is applied twice.
        box = stage.RenderTransform.TransformBounds(box);
        if (Raw is VisualBrush sampler && sampler.Visual == stage)
        {
            if (sampler.Viewbox != box) sampler.Viewbox = box;
            return;
        }
        Raw = new VisualBrush
        {
            AutoLayoutContent = false, Visual = stage,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = box,
            Stretch = Stretch.Fill
        };
    }

    private const string ShellSource = """
        sampler2D src : register(s0);
        sampler2D rawFrame : register(s1);
        float formation : register(c6);
        float2 sizePx : register(c0);
        float2 invSize : register(c1);
        float2 core : register(c2);
        float2 radiusInvWidth : register(c3);
        float2 light : register(c4);
        float strength : register(c5);

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float4 original = tex2D(src, uv);
            float2 p = (uv - 0.5) * sizePx;
            float2 q = abs(p) - core;
            float2 a = max(q, 0);
            float d = length(a) + min(max(q.x, q.y), 0) - radiusInvWidth.x;
            float2 axis = q.x > q.y ? float2(1,0) : float2(0,1);
            float2 n = sign(p) * (dot(a,a) > 0.0001 ? a * rsqrt(max(dot(a,a),0.0001)) : axis);
            float depth = max(-d, 0);
            float W = max(0.6 * radiusInvWidth.x, 0.001);
            float u = saturate(depth / W);
            float sourceDepth = u < 0.28 ? 0.71 + (0.28 - u) * 1.2857 :
                (u < 0.52 ? 0.70 : (u < 0.90 ? 0.71 + (u - 0.52) * 0.5 : u));
            float2 inward = -n * invSize * W;
            float2 center = uv + inward * max(0, sourceDepth - u);
            float2 split = inward * (0.035 * (1 - smoothstep(0.24, 0.32, u)));
            float3 folded = float3(tex2D(rawFrame, saturate(center + split)).r,
                                   tex2D(rawFrame, saturate(center)).g,
                                   tex2D(rawFrame, saturate(center - split)).b);
            // RollClip uses light ink. Retain detail on dark folds and
            // compress highlights locally without relighting the whole face.
            float luma = dot(folded, float3(0.2126,0.7152,0.0722));
            float adapt = smoothstep(0.12, 0.85, luma);
            float3 tone = saturate(lerp(luma.xxx, folded, 1.12 - 0.12 * adapt)
                * (1 - 0.45 * adapt) + lerp(0.135, 0.025, adapt));
            float zone = formation * (1 - smoothstep(0.82, 0.90, u)) * smoothstep(0, 1.5, depth);
            // Template faces only need the outer band. Leave their text,
            // icons and state colours untouched in the centre.
            if (strength < 0)
            {
                float edgeMask = saturate(0.5 - d) * (1 - smoothstep(0.68, 0.90, u));
                float glimmer = pow(saturate(abs(dot(n, light))), 5) * exp2(-depth * 0.72);
                float alpha = edgeMask * formation * (-strength);
                float3 glass = saturate(tone + glimmer * 0.36);
                return float4(glass * alpha, alpha);
            }
            float3 resting = original.rgb / max(original.a, 0.001);
            // Carry low-amplitude live colour through the body while
            // preserving Skia's wide blur, bevel, shadows and press response.
            float3 body = lerp(resting, tone, 0.18 * formation * smoothstep(0, 2, depth));
            float3 rgb = lerp(body, tone, zone * 0.78);
            float facing = dot(n, light);
            float glint = pow(saturate(abs(facing)), 5) * (facing > 0 ? 1 : 0.64);
            // Smooth, directional return along the SDF normal, no second outline.
            float falloff = exp2(-depth * 0.72);
            rgb += float3(0.84,0.94,1) * glint * strength * falloff * saturate(0.5 - d);
            return float4(saturate(rgb) * original.a, original.a);
        }
        """;

    private static PixelShader? _shellShader;
    private static bool _shellAttempted;
    internal static string ShellStatus { get; private set; } = "not requested";

    internal static LiquidGlassEffect? TryCreateShell()
    {
        if (!RenderCapability.IsPixelShaderVersionSupported(3, 0))
        {
            ShellStatus = "Skia fallback (ps_3_0 unavailable)";
            return null;
        }
        lock (ShaderLock)
        {
            if (!_shellAttempted)
            {
                _shellAttempted = true;
                ShellStatus = TryCompileProfile(ShellSource, "ps_3_0", out _shellShader, out var error)
                    ? "ps_3_0 compiled" : "Skia fallback: " + error;
            }
            if (_shellShader is null) return null;
            var shell = new LiquidGlassEffect(_shellShader) { DepthEffect = 0 };
            shell.UpdateShaderValue(RawProperty);
            return shell;
        }
    }

    internal void SetShellBounds(double w, double h, double pad, double radius)
    {
        PanelSize = new Point(w + 2 * pad, h + 2 * pad);
        InvPanelSize = new Point(1 / PanelSize.X, 1 / PanelSize.Y);
        InnerHalf = new Point(w * 0.5 - radius, h * 0.5 - radius);
        BevelParams = new Point(radius, 1 / Math.Clamp(Math.Min(w,h) * 0.28, 2, 14));
        RimIntensity = 0.37;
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
