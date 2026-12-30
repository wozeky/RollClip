using System.Globalization;

namespace RollClip.Core;

public sealed record CaptureAttempt(
    CaptureMethod Source,
    string Encoder,
    bool ZeroCopy,
    IReadOnlyList<string> VideoInputs,
    IReadOnlyList<string> VideoArgs);

public static class CapturePipeline
{
    public static readonly IReadOnlyList<string> HardwareEncoders =
        Array.AsReadOnly(["h264_nvenc", "h264_amf", "h264_qsv"]);

    public static IReadOnlyList<CaptureAttempt> BuildAttempts(
        CaptureMethod method,
        string windowHandle,
        RecordingFormat format,
        (int Width, int Height)? sourceSize,
        bool wgcUnavailable = false,
        int dxgiOutputIndex = 0)
    {
        var methods = method == CaptureMethod.Auto
            ? new[] { CaptureMethod.Wgc, CaptureMethod.Gdi }
            : [method];
        var attempts = new List<CaptureAttempt>();

        foreach (var source in methods)
        {
            switch (source)
            {
                case CaptureMethod.Wgc:
                    if (!wgcUnavailable)
                        AddWgcAttempts(attempts, windowHandle, format, sourceSize);
                    break;
                case CaptureMethod.Dxgi:
                    AddDxgiAttempts(attempts, format, sourceSize, dxgiOutputIndex);
                    break;
                case CaptureMethod.Gdi:
                    var skipHardware = method == CaptureMethod.Auto && wgcUnavailable;
                    AddGdiAttempts(attempts, windowHandle, format, sourceSize, skipHardware);
                    break;
            }
        }

        return attempts;
    }

    public static bool IsDeviceUnavailable(string details) =>
        details.Contains("Failed to create D3D11VA device", StringComparison.OrdinalIgnoreCase);

    public static bool IsEncoderUnavailable(string encoder, string details)
    {
        if (string.IsNullOrWhiteSpace(details))
            return false;
        return encoder switch
        {
            "h264_nvenc" => details.Contains("nvencodeapi64.dll", StringComparison.OrdinalIgnoreCase)
                || details.Contains("nvcuda.dll", StringComparison.OrdinalIgnoreCase)
                || details.Contains("No capable devices found", StringComparison.OrdinalIgnoreCase)
                || details.Contains("minimum required Nvidia driver", StringComparison.OrdinalIgnoreCase)
                || details.Contains("Cannot load nvcuda", StringComparison.OrdinalIgnoreCase),
            "h264_amf" => details.Contains("amfrt64.dll", StringComparison.OrdinalIgnoreCase)
                || details.Contains("AMF failed to initialise", StringComparison.OrdinalIgnoreCase)
                || details.Contains("DLL amfrt64.dll failed to open", StringComparison.OrdinalIgnoreCase)
                || details.Contains("CreateComponent(AMFVideoEncoderVCE_AVC) failed", StringComparison.OrdinalIgnoreCase),
            "h264_qsv" => details.Contains("Error creating a MFX session", StringComparison.OrdinalIgnoreCase)
                || details.Contains("Error initializing an MFX session", StringComparison.OrdinalIgnoreCase)
                || details.Contains("MFX_ERR_UNSUPPORTED", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static void AddWgcAttempts(List<CaptureAttempt> attempts, string windowHandle,
        RecordingFormat format, (int Width, int Height)? sourceSize)
    {
        var needsScale = format.NeedsScaling(sourceSize);
        var filter = needsScale
            ? FormattableString.Invariant(
                $"gfxcapture=hwnd={windowHandle}:max_framerate={format.Fps}:width={format.Width}:height={format.Height}:resize_mode=scale_aspect:display_border=1")
            : FormattableString.Invariant(
                $"gfxcapture=hwnd={windowHandle}:max_framerate={format.Fps}:display_border=1");
        string[] inputs = ["-f", "lavfi", "-i", filter];
        var common = CommonEncodingArgs(format);

        foreach (var encoder in HardwareEncoders)
        {
            if (encoder == "h264_qsv")
            {
                // Prefer D3D11 -> QSV direct hardware mapping before falling back to sysmem transfer at the same quality.
                attempts.Add(new(CaptureMethod.Wgc, encoder, ZeroCopy: true, inputs,
                    ["-vf", "hwmap=mode=direct:derive_device=qsv,format=qsv", .. EncoderArgs(encoder), .. common]));
                attempts.Add(new(CaptureMethod.Wgc, encoder, ZeroCopy: false, inputs,
                    ["-vf", "hwdownload,format=bgra,format=nv12", .. EncoderArgs(encoder), .. common]));
            }
            else
            {
                attempts.Add(new(CaptureMethod.Wgc, encoder, ZeroCopy: true, inputs,
                    [.. EncoderArgs(encoder), .. common]));
            }
        }

        if (format.SupportsSoftwareFallback)
        {
            attempts.Add(new(CaptureMethod.Wgc, "h264_mf", ZeroCopy: false, inputs,
                ["-vf", "hwdownload,format=bgra,format=nv12", .. EncoderArgs("h264_mf"), .. common]));
        }
    }

    private static void AddDxgiAttempts(List<CaptureAttempt> attempts,
        RecordingFormat format, (int Width, int Height)? sourceSize, int dxgiOutputIndex = 0)
    {
        var fpsArg = format.Fps.ToString(CultureInfo.InvariantCulture);
        var outputIdx = Math.Clamp(dxgiOutputIndex, 0, DisplayTopology.MaxSupportedOutputIndex);
        string[] inputs = ["-f", "lavfi", "-i", FormattableString.Invariant($"ddagrab=output_idx={outputIdx}:framerate={fpsArg}:draw_mouse=0")];
        var needsScale = format.NeedsScaling(sourceSize);
        var hasKnownEvenSource = sourceSize is { Width: >= 2, Height: >= 2 } s && (s.Width & 1) == 0 && (s.Height & 1) == 0;
        var hasExactTarget = format.Width > 0 && format.Height > 0;
        var cpuScale = CpuScaleFilter(format, sourceSize, needsScale, hasKnownEvenSource);
        var cpuVf = string.IsNullOrEmpty(cpuScale)
            ? "hwdownload,format=bgra,format=nv12"
            : $"hwdownload,format=bgra,{cpuScale},format=nv12";
        var common = CommonEncodingArgs(format);

        foreach (var encoder in HardwareEncoders)
        {
            if (!needsScale && hasKnownEvenSource)
            {
                if (encoder == "h264_qsv")
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        ["-vf", "hwmap=mode=direct:derive_device=qsv,format=qsv", .. EncoderArgs(encoder), .. common]));
                }
                else
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        [.. EncoderArgs(encoder), .. common]));
                }
            }
            else if (needsScale && hasExactTarget)
            {
                if (encoder == "h264_qsv")
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        ["-vf", FormattableString.Invariant(
                            $"hwmap=mode=direct:derive_device=qsv,scale_qsv=w={format.Width}:h={format.Height}:format=nv12"),
                        .. EncoderArgs(encoder), .. common]));
                }
                else
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        ["-vf", FormattableString.Invariant($"scale_d3d11=width={format.Width}:height={format.Height}"),
                        .. EncoderArgs(encoder), .. common]));
                }
            }
            else if (!needsScale)
            {
                if (encoder == "h264_qsv")
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        ["-vf", "hwmap=mode=direct:derive_device=qsv,format=qsv", .. EncoderArgs(encoder), .. common]));
                }
                else
                {
                    attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: true, inputs,
                        [.. EncoderArgs(encoder), .. common]));
                }
            }

            // Same-quality CPU transfer fallback if the driver rejects D3D11/QSV direct mapping or scaling.
            attempts.Add(new(CaptureMethod.Dxgi, encoder, ZeroCopy: false, inputs,
                ["-vf", cpuVf, .. EncoderArgs(encoder), .. common]));
        }

        if (format.SupportsSoftwareFallback)
        {
            attempts.Add(new(CaptureMethod.Dxgi, "h264_mf", ZeroCopy: false, inputs,
                ["-vf", cpuVf, .. EncoderArgs("h264_mf"), .. common]));
        }
    }

    private static void AddGdiAttempts(List<CaptureAttempt> attempts, string windowHandle,
        RecordingFormat format, (int Width, int Height)? sourceSize, bool skipHardware)
    {
        var fpsArg = format.Fps.ToString(CultureInfo.InvariantCulture);
        string[] inputs = ["-f", "gdigrab", "-framerate", fpsArg, "-draw_mouse", "0", "-i", $"hwnd={windowHandle}"];
        var needsScale = format.NeedsScaling(sourceSize);
        var hasKnownEvenSource = sourceSize is { Width: >= 2, Height: >= 2 } s && (s.Width & 1) == 0 && (s.Height & 1) == 0;
        var cpuScale = CpuScaleFilter(format, sourceSize, needsScale, hasKnownEvenSource);
        var vf = string.IsNullOrEmpty(cpuScale) ? "format=nv12" : $"{cpuScale},format=nv12";
        var common = CommonEncodingArgs(format);

        if (!skipHardware)
        {
            foreach (var encoder in HardwareEncoders)
            {
                attempts.Add(new(CaptureMethod.Gdi, encoder, ZeroCopy: false, inputs,
                    ["-vf", vf, .. EncoderArgs(encoder), .. common]));
            }
        }

        if (format.SupportsSoftwareFallback)
        {
            attempts.Add(new(CaptureMethod.Gdi, "h264_mf", ZeroCopy: false, inputs,
                ["-vf", vf, .. EncoderArgs("h264_mf"), .. common]));
        }
    }

    private static string CpuScaleFilter(RecordingFormat format, (int Width, int Height)? sourceSize,
        bool needsScale, bool hasKnownEvenSource)
    {
        if (!needsScale)
            return hasKnownEvenSource ? "" : "scale=trunc(iw/2)*2:trunc(ih/2)*2";

        if (format.Width > 0 && format.Height > 0 && sourceSize is { Width: >= 2, Height: >= 2 })
            return FormattableString.Invariant($"scale={format.Width}:{format.Height}:flags=bilinear");

        if (format.Height > 0)
            return FormattableString.Invariant($"scale=-2:'min(trunc(ih/2)*2,{format.Height})':flags=bilinear");

        return "scale=trunc(iw/2)*2:trunc(ih/2)*2";
    }

    private static string[] EncoderArgs(string encoder) => encoder switch
    {
        "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p4", "-tune", "ll", "-rc", "cbr"],
        "h264_amf" => ["-c:v", "h264_amf", "-usage", "lowlatency", "-quality", "speed", "-rc", "cbr"],
        "h264_qsv" => ["-c:v", "h264_qsv", "-preset", "medium"],
        "h264_mf" => ["-c:v", "h264_mf", "-hw_encoding", "0"],
        _ => ["-c:v", encoder]
    };

    private static string[] CommonEncodingArgs(RecordingFormat format)
    {
        var fpsArg = format.Fps.ToString(CultureInfo.InvariantCulture);
        var bitrate = FormattableString.Invariant($"{format.Mbps}M");
        var maxRate = FormattableString.Invariant($"{format.MaxMbps}M");
        return
        [
            "-r", fpsArg, "-fps_mode", "cfr", "-b:v", bitrate, "-maxrate", maxRate, "-bufsize", maxRate,
            "-g", fpsArg, "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)"
        ];
    }
}
