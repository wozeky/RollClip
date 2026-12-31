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
        windowHandle ??= "";
        if (BloodEngine.IsActive)
        {
            var hwndBytes = System.Text.Encoding.UTF8.GetBytes(windowHandle);
            var buf = new byte[8192];
            var hasSrc = sourceSize.HasValue;
            var srcVal = sourceSize.GetValueOrDefault();
            var dummy = new byte[1];
            ref var hwndRef = ref (hwndBytes.Length > 0 ? ref hwndBytes[0] : ref dummy[0]);
            var len = BloodNative.rcb_capture_build_attempts(
                (int)method, ref hwndRef, (nuint)hwndBytes.Length,
                format.Width, format.Height, format.Fps, format.Mbps, format.MaxMbps,
                hasSrc, srcVal.Width, srcVal.Height, wgcUnavailable, dxgiOutputIndex,
                ref buf[0], (nuint)buf.Length);
            if (len > buf.Length)
            {
                buf = new byte[len];
                len = BloodNative.rcb_capture_build_attempts(
                    (int)method, ref hwndRef, (nuint)hwndBytes.Length,
                    format.Width, format.Height, format.Fps, format.Mbps, format.MaxMbps,
                    hasSrc, srcVal.Width, srcVal.Height, wgcUnavailable, dxgiOutputIndex,
                    ref buf[0], (nuint)buf.Length);
            }
            if (len > 0 && len <= buf.Length)
            {
                var doc = System.Text.Json.JsonDocument.Parse(buf.AsMemory(0, (int)len));
                using (doc)
                {
                    var result = new List<CaptureAttempt>(doc.RootElement.GetArrayLength());
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var src = (CaptureMethod)el.GetProperty("source").GetInt32();
                        var enc = el.GetProperty("encoder").GetString() ?? "";
                        var zc = el.GetProperty("zeroCopy").GetBoolean();
                        var inputsEl = el.GetProperty("inputs");
                        var inputs = new string[inputsEl.GetArrayLength()];
                        var idx = 0;
                        foreach (var a in inputsEl.EnumerateArray()) inputs[idx++] = a.GetString() ?? "";
                        var argsEl = el.GetProperty("args");
                        var args = new string[argsEl.GetArrayLength()];
                        idx = 0;
                        foreach (var a in argsEl.EnumerateArray()) args[idx++] = a.GetString() ?? "";
                        result.Add(new CaptureAttempt(src, enc, zc, inputs, args));
                    }
                    return result;
                }
            }
        }

        // C# fallback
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

    public static bool IsDeviceUnavailable(string details)
    {
        if (BloodEngine.IsActive)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(details ?? "");
            var dummy = new byte[1];
            ref var ptr = ref (bytes.Length > 0 ? ref bytes[0] : ref dummy[0]);
            return BloodNative.rcb_capture_is_device_unavailable(ref ptr, (nuint)bytes.Length) == 1;
        }
        return details.Contains("Failed to create D3D11VA device", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEncoderUnavailable(string encoder, string details)
    {
        if (string.IsNullOrWhiteSpace(details))
            return false;
        if (BloodEngine.IsActive)
        {
            var encBytes = System.Text.Encoding.UTF8.GetBytes(encoder ?? "");
            var detBytes = System.Text.Encoding.UTF8.GetBytes(details);
            var dummy = new byte[1];
            ref var eRef = ref (encBytes.Length > 0 ? ref encBytes[0] : ref dummy[0]);
            return BloodNative.rcb_capture_is_encoder_unavailable(
                ref eRef, (nuint)encBytes.Length, ref detBytes[0], (nuint)detBytes.Length) == 1;
        }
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
