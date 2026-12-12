using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RollClip.App;

/// <summary>WPF ps_2_0 ShaderEffect implementing rounded-capsule SDF bevel refraction,
/// chromatic edge dispersion, internal light boost, and dual-sided Fresnel specular highlights.</summary>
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

    private static readonly Lock ShaderLock = new();
    private static PixelShader? _sharedShader;
    private static volatile bool _compileAttempted;
    private static volatile bool _shaderReady;

    internal static bool IsShaderReady => _shaderReady;
    internal static string? ShaderCompileError { get; private set; }

    private const string HlslSource = """
        sampler2D input : register(s0);
        float2 PanelSize    : register(c0);
        float2 InvPanelSize : register(c1);
        float2 InnerHalf    : register(c2);
        float2 BevelParams  : register(c3);
        float2 OpticsParams : register(c4);
        float  RimIntensity : register(c5);

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 p = (uv - 0.5) * PanelSize;
            float2 q = abs(p) - InnerHalf;
            float2 qPos = max(q, 0.0);
            float dist = sqrt(dot(qPos, qPos) + 0.0001) + min(max(q.x, q.y), 0.0) - BevelParams.x;

            float edge = saturate(1.0 + dist * BevelParams.y);
            float bevel = edge * edge;
            float fresnel = bevel * bevel;

            float2 s = (p >= 0.0) ? 1.0 : -1.0;
            float2 straightN = (q.x > q.y) ? float2(1.0, 0.0) : float2(0.0, 1.0);
            float2 rawN = (max(q.x, q.y) > 0.0) ? qPos : straightN;
            float2 nDir = normalize(rawN + 0.0001) * s;

            float2 dirInv = nDir * (bevel * InvPanelSize);
            float2 baseUv = saturate(uv - dirInv * OpticsParams.x - (uv - 0.5) * 0.048);
            float2 dispUv = dirInv * OpticsParams.y;

            float4 cG = tex2D(input, baseUv);
            float  cR = tex2D(input, saturate(baseUv + dispUv)).r;
            float  cB = tex2D(input, saturate(baseUv - dispUv)).b;
            float3 col = float3(cR, cG.g, cB);

            float ndl = dot(nDir, float2(-0.56, -0.83));
            float topSpec = saturate(ndl);
            float botSpec = saturate(-ndl);
            float rimLight = (fresnel * 0.28 + (topSpec * topSpec + botSpec * botSpec * 0.72) * fresnel * 1.05) * RimIntensity;

            col = col * (1.18 + bevel * 0.44) + float3(0.92, 0.97, 1.0) * rimLight;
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

    public void UpdateGeometry(double width, double height, double radius, double bevelWidth,
        double refractionPx, double dispersionPx, double rimIntensity)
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

        var nextOptics = new Point(refractionPx, dispersionPx);
        if (Math.Abs(OpticsParams.X - nextOptics.X) > 0.01 || Math.Abs(OpticsParams.Y - nextOptics.Y) > 0.01)
            OpticsParams = nextOptics;

        if (Math.Abs(RimIntensity - rimIntensity) > 0.001)
            RimIntensity = rimIntensity;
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

            ID3DBlob? code = null;
            ID3DBlob? errors = null;
            try
            {
                const uint d3dCompileOptimizationLevel3 = 0x8000u;
                var sourceBytes = Encoding.ASCII.GetBytes(HlslSource);
                var hr = D3DCompile(
                    sourceBytes,
                    (nuint)sourceBytes.Length,
                    "LiquidGlass.hlsl",
                    0,
                    0,
                    "main",
                    "ps_2_0",
                    d3dCompileOptimizationLevel3,
                    0,
                    out code,
                    out errors);

                if (hr < 0 || code is null)
                {
                    ShaderCompileError = ReadBlobText(errors) ?? $"D3DCompile failed: 0x{hr:X8}";
                    return false;
                }

                var size = checked((int)code.GetBufferSize());
                var bytecode = new byte[size];
                Marshal.Copy(code.GetBufferPointer(), bytecode, 0, size);

                var shader = new PixelShader();
                using (var stream = new MemoryStream(bytecode, writable: false))
                    shader.SetStreamSource(stream);
                shader.Freeze();

                _sharedShader = shader;
                _shaderReady = true;
                return true;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException)
            {
                ShaderCompileError = error.Message;
                return false;
            }
            finally
            {
                _compileAttempted = true;
                if (errors is not null)
                    Marshal.ReleaseComObject(errors);
                if (code is not null)
                    Marshal.ReleaseComObject(code);
            }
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
