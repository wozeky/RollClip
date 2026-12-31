namespace RollClip.Core;

public enum RecordingQuality
{
    High,
    Balanced,
    Light,
    Custom
}

public enum RecordingResolution
{
    P720,
    P1080,
    P1440,
    P2160,
    Native
}

public sealed record CustomRecordingSettings(
    RecordingResolution Resolution = RecordingResolution.P1080,
    int Fps = 60,
    int? BitrateMbps = null)
{
    public static readonly IReadOnlyList<int> FpsOptions = Array.AsReadOnly([30, 60, 120, 144]);
    public const int MinManualMbps = 2;
    public const int MaxManualMbps = 150;

    public static CustomRecordingSettings Default => new();

    public CustomRecordingSettings Normalize()
    {
        var resolution = Enum.IsDefined(Resolution) ? Resolution : RecordingResolution.P1080;
        var fps = FpsOptions.Contains(Fps) ? Fps : 60;
        int? bitrate = BitrateMbps is > 0 and var value
            ? Math.Clamp(value, MinManualMbps, MaxManualMbps)
            : null;
        return new(resolution, fps, bitrate);
    }
}

public readonly record struct RecordingFormat(int Width, int Height, int Fps, int Mbps, int MaxMbps)
{
    public const int HardwareH264MaxSide = 4096;

    // Allow software Media Foundation when it can deliver the requested preset/quality up to 1080p60
    // without silently downgrading resolution or frame rate.
    public bool SupportsSoftwareFallback => Height is > 0 and <= 1080 && Fps <= 60;

    public bool NeedsScaling((int Width, int Height)? sourceSize) =>
        Width > 0 && Height > 0 &&
        (sourceSize is not { Width: >= 2, Height: >= 2 } src || src.Width != Width || src.Height != Height);

    public static RecordingFormat Select(RecordingQuality quality, CustomRecordingSettings? custom = null,
        (int Width, int Height)? sourceSize = null) => Resolve(quality, custom, sourceSize);

    public static RecordingFormat Resolve(RecordingQuality quality, CustomRecordingSettings? custom = null,
        (int Width, int Height)? sourceSize = null)
    {
        var normalizedQuality = Enum.IsDefined(quality) ? quality : RecordingQuality.High;
        var normalizedCustom = (custom ?? CustomRecordingSettings.Default).Normalize();
        if (BloodEngine.IsActive)
        {
            Span<int> outBuf = stackalloc int[5];
            var hasSrc = sourceSize.HasValue;
            var srcVal = sourceSize.GetValueOrDefault();
            if (BloodNative.rcb_format_resolve(
                    (int)normalizedQuality,
                    (int)normalizedCustom.Resolution,
                    normalizedCustom.Fps,
                    normalizedCustom.BitrateMbps.HasValue,
                    normalizedCustom.BitrateMbps ?? 0,
                    hasSrc,
                    srcVal.Width,
                    srcVal.Height,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(outBuf),
                    5) == 1)
            {
                return new(outBuf[0], outBuf[1], outBuf[2], outBuf[3], outBuf[4]);
            }
        }

        // C# fallback
        int? heightCap;
        int fps;
        switch (normalizedQuality)
        {
            case RecordingQuality.Light:
                heightCap = 720;
                fps = 30;
                break;
            case RecordingQuality.Balanced:
                heightCap = 1080;
                fps = 30;
                break;
            case RecordingQuality.Custom:
                heightCap = normalizedCustom.Resolution switch
                {
                    RecordingResolution.P720 => 720,
                    RecordingResolution.P1080 => 1080,
                    RecordingResolution.P1440 => 1440,
                    RecordingResolution.P2160 => 2160,
                    RecordingResolution.Native => null,
                    _ => 1080
                };
                fps = normalizedCustom.Fps;
                break;
            default:
                heightCap = 1080;
                fps = 60;
                break;
        }

        var (width, height) = ResolveDimensions(heightCap, sourceSize);

        if (normalizedQuality == RecordingQuality.Light)
            return new(width, height, fps, 4, 6);
        if (normalizedQuality == RecordingQuality.Balanced)
            return new(width, height, fps, 8, 10);
        if (normalizedQuality == RecordingQuality.High)
            return new(width, height, fps, 12, 14);

        var bitrateWidth = width > 0 ? width : 1920;
        var bitrateHeight = height > 0 ? height : 1080;
        var mbps = normalizedCustom.BitrateMbps ?? AutoBitrateMbps(bitrateWidth, bitrateHeight, fps);
        var maxMbps = Math.Max(mbps + 2, (int)Math.Round(mbps * 1.2, MidpointRounding.AwayFromZero));
        return new(width, height, fps, mbps, maxMbps);
    }

    public static int AutoBitrateMbps(int width, int height, int fps)
    {
        if (BloodEngine.IsActive)
            return BloodNative.rcb_format_auto_bitrate(width, height, fps);
        var w = Math.Max(2, width);
        var h = Math.Max(2, height);
        var f = Math.Max(1, fps);
        var pixelRatio = (double)w * h / (1920.0 * 1080.0);
        var raw = 12.0 * Math.Pow(pixelRatio, 0.90) * Math.Pow(f / 60.0, 0.65);
        return Math.Clamp((int)Math.Round(raw, MidpointRounding.AwayFromZero), 4, CustomRecordingSettings.MaxManualMbps);
    }

    public static string ResolutionLabel(RecordingResolution resolution, bool english) => resolution switch
    {
        RecordingResolution.P720 => "720p",
        RecordingResolution.P1080 => "1080p",
        RecordingResolution.P1440 => "1440p",
        RecordingResolution.P2160 => "4K",
        RecordingResolution.Native => english ? "Native" : "Doğal",
        _ => "1080p"
    };

    public static string FormatSummary(RecordingQuality quality, CustomRecordingSettings? custom, bool english)
    {
        var normalizedQuality = Enum.IsDefined(quality) ? quality : RecordingQuality.High;
        if (normalizedQuality != RecordingQuality.Custom)
        {
            return normalizedQuality switch
            {
                RecordingQuality.Balanced => english ? "Balanced · 1080p30" : "Dengeli · 1080p30",
                RecordingQuality.Light => english ? "Light · 720p30" : "Hafif · 720p30",
                _ => english ? "High · 1080p60" : "Yüksek · 1080p60"
            };
        }

        var normalized = (custom ?? CustomRecordingSettings.Default).Normalize();
        var res = ResolutionLabel(normalized.Resolution, english);
        var resolved = Resolve(RecordingQuality.Custom, normalized);
        var bitrate = normalized.BitrateMbps is { } manual
            ? $"{manual} Mbps"
            : normalized.Resolution == RecordingResolution.Native
                ? (english ? "Auto" : "Oto")
                : $"{resolved.Mbps} Mbps";
        return $"{res}{normalized.Fps} · {bitrate}";
    }

    public static string DescribeUnsupported(RecordingQuality quality, CustomRecordingSettings? custom,
        RecordingFormat resolved, CaptureMethod method, bool english)
    {
        var spec = resolved.Width > 0 && resolved.Height > 0
            ? FormattableString.Invariant($"{resolved.Width}x{resolved.Height}@{resolved.Fps} ({resolved.Mbps} Mbps)")
            : FormattableString.Invariant($"{ResolutionLabel((custom ?? CustomRecordingSettings.Default).Resolution, english)}@{resolved.Fps} ({resolved.Mbps} Mbps)");

        var exceedsHardwareLimit = resolved.Width > HardwareH264MaxSide || resolved.Height > HardwareH264MaxSide;
        var suggestions = new List<string>();
        if (exceedsHardwareLimit)
        {
            suggestions.Add(english
                ? "choose 1440p or 4K cap (hardware H.264 supports up to 4096 px per side)"
                : "1440p veya 4K sınırı seçin (donanım H.264 kenar başına en fazla 4096 px destekler)");
        }
        if (resolved.Fps > 60)
            suggestions.Add(english ? "lower FPS to 60" : "FPS değerini 60’a düşürün");
        if (resolved.Height > 1440 || resolved.Width == 0)
            suggestions.Add(english ? "lower resolution to 1440p or 1080p" : "çözünürlüğü 1440p veya 1080p’ye düşürün");
        else if (resolved.Height > 1080)
            suggestions.Add(english ? "try 1080p or High preset" : "1080p veya Yüksek profili deneyin");
        else if (quality != RecordingQuality.Light)
            suggestions.Add(english ? "switch to Light (720p30) for software fallback" : "yazılımsal yedek için Hafif (720p30) seçin");
        if (method != CaptureMethod.Wgc)
            suggestions.Add(english ? "try WGC capture method" : "WGC yakalama yöntemini deneyin");

        var hint = suggestions.Count > 0
            ? string.Join(english ? ", " : ", ", suggestions)
            : english ? "try High (1080p60) or Light (720p30)" : "Yüksek (1080p60) veya Hafif (720p30) profilini deneyin";

        return english
            ? $"Selected quality {spec} could not be started without downgrading. Alternatives: {hint}."
            : $"Seçilen {spec} kalitesi düşürülmeden başlatılamadı. Alternatifler: {hint}.";
    }

    private static (int Width, int Height) ResolveDimensions(int? heightCap, (int Width, int Height)? sourceSize)
    {
        if (sourceSize is { Width: >= 2, Height: >= 2 } src)
        {
            if (heightCap is null || src.Height <= heightCap.Value)
                return (src.Width & ~1, src.Height & ~1);

            var targetHeight = heightCap.Value & ~1;
            var scaledWidth = (int)Math.Round(src.Width * (double)targetHeight / src.Height / 2.0,
                MidpointRounding.AwayFromZero) * 2;
            return (Math.Max(2, scaledWidth), targetHeight);
        }

        return heightCap switch
        {
            720 => (1280, 720),
            1080 => (1920, 1080),
            1440 => (2560, 1440),
            2160 => (3840, 2160),
            null => (0, 0),
            _ => (1920, 1080)
        };
    }
}
