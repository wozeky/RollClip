using RollClip.Core;

namespace RollClip.Tests;

public sealed class CapturePipelineTests
{
    [Fact]
    public void WgcUsesZeroCopyForNvencAmfAndQsvWithSameQualityFallback()
    {
        var format = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1440, 120, 45), (2560, 1440));
        var attempts = CapturePipeline.BuildAttempts(CaptureMethod.Wgc, "12345", format, (2560, 1440));

        // No silent software downgrade for 1440p120
        Assert.DoesNotContain(attempts, a => a.Encoder == "h264_mf");

        var nvenc = attempts.First(a => a.Encoder == "h264_nvenc");
        Assert.True(nvenc.ZeroCopy);
        Assert.DoesNotContain("-vf", nvenc.VideoArgs);
        // No scaling dimensions needed when source already matches target
        Assert.DoesNotContain("width=", string.Join(" ", nvenc.VideoInputs));

        var qsvAttempts = attempts.Where(a => a.Encoder == "h264_qsv").ToArray();
        Assert.Equal(2, qsvAttempts.Length);
        Assert.True(qsvAttempts[0].ZeroCopy);
        Assert.Contains("hwmap=mode=direct:derive_device=qsv,format=qsv", string.Join(" ", qsvAttempts[0].VideoArgs));
        Assert.False(qsvAttempts[1].ZeroCopy);
        Assert.Contains("hwdownload,format=bgra,format=nv12", string.Join(" ", qsvAttempts[1].VideoArgs));

        // 1-second keyframe interval matches 120 FPS
        var args = string.Join(" ", nvenc.VideoArgs);
        Assert.Contains("-g 120", args);
        Assert.Contains("-b:v 45M", args);
        Assert.Contains("-force_key_frames expr:gte(t,n_forced)", args);
    }

    [Fact]
    public void WgcIncludesExactEvenDimensionsWhenDownscalingUltrawide()
    {
        var format = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1080, 60), (3440, 1440));
        var attempts = CapturePipeline.BuildAttempts(CaptureMethod.Wgc, "99", format, (3440, 1440));
        var input = string.Join(" ", attempts[0].VideoInputs);
        Assert.Contains("width=2580:height=1080:resize_mode=scale_aspect", input);
    }

    [Fact]
    public void DxgiPrefersZeroCopyUnscaledAndGpuScalingWhenDownscaling()
    {
        var unscaled = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P2160, 60), (3840, 2160));
        var unscaledAttempts = CapturePipeline.BuildAttempts(CaptureMethod.Dxgi, "0", unscaled, (3840, 2160));
        Assert.DoesNotContain(unscaledAttempts, a => a.Encoder == "h264_mf");

        var nvencDirect = unscaledAttempts.Where(a => a.Encoder == "h264_nvenc").ToArray();
        Assert.Equal(2, nvencDirect.Length);
        Assert.True(nvencDirect[0].ZeroCopy);
        Assert.DoesNotContain("-vf", nvencDirect[0].VideoArgs);
        Assert.False(nvencDirect[1].ZeroCopy);
        Assert.Contains("hwdownload,format=bgra,format=nv12", string.Join(" ", nvencDirect[1].VideoArgs));

        var scaled = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1080, 60), (3840, 2160));
        var scaledAttempts = CapturePipeline.BuildAttempts(CaptureMethod.Dxgi, "0", scaled, (3840, 2160));
        var nvencScaled = scaledAttempts.Where(a => a.Encoder == "h264_nvenc").ToArray();
        Assert.True(nvencScaled[0].ZeroCopy);
        Assert.Contains("scale_d3d11=width=1920:height=1080", string.Join(" ", nvencScaled[0].VideoArgs));
        Assert.False(nvencScaled[1].ZeroCopy);
        Assert.Contains("scale=1920:1080:flags=bilinear", string.Join(" ", nvencScaled[1].VideoArgs));
        Assert.DoesNotContain("pad=", string.Join(" ", nvencScaled[1].VideoArgs));

        var qsvScaled = scaledAttempts.Where(a => a.Encoder == "h264_qsv").ToArray();
        Assert.True(qsvScaled[0].ZeroCopy);
        Assert.Contains("hwmap=mode=direct:derive_device=qsv,scale_qsv=w=1920:h=1080:format=nv12", string.Join(" ", qsvScaled[0].VideoArgs));
    }

    [Fact]
    public void AutoModeWithWgcUnavailablePreservesLegacyPresetsAndBlocksHighResSoftwareFallback()
    {
        var light = RecordingFormat.Resolve(RecordingQuality.Light, sourceSize: (1280, 720));
        var autoLight = CapturePipeline.BuildAttempts(CaptureMethod.Auto, "42", light, (1280, 720), wgcUnavailable: true);
        Assert.Single(autoLight);
        Assert.Equal(CaptureMethod.Gdi, autoLight[0].Source);
        Assert.Equal("h264_mf", autoLight[0].Encoder);

        // Existing High (1080p60) users can still start on software Media Foundation without silent downgrade to 720p30
        var high = RecordingFormat.Resolve(RecordingQuality.High, sourceSize: (1920, 1080));
        var autoHigh = CapturePipeline.BuildAttempts(CaptureMethod.Auto, "42", high, (1920, 1080), wgcUnavailable: true);
        Assert.Single(autoHigh);
        Assert.Equal("h264_mf", autoHigh[0].Encoder);
        Assert.Contains("-r 60", string.Join(" ", autoHigh[0].VideoArgs));
        Assert.Contains("-b:v 12M", string.Join(" ", autoHigh[0].VideoArgs));

        // 1440p/4K/120+ FPS never fall back to CPU software encoding
        var qhd = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1440, 60), (2560, 1440));
        var autoQhd = CapturePipeline.BuildAttempts(CaptureMethod.Auto, "42", qhd, (2560, 1440), wgcUnavailable: true);
        Assert.Empty(autoQhd);

        // Explicit GDI tries hardware encoders first even without WGC
        var explicitGdi = CapturePipeline.BuildAttempts(CaptureMethod.Gdi, "42", qhd, (2560, 1440), wgcUnavailable: true);
        Assert.Equal(["h264_nvenc", "h264_amf", "h264_qsv"], explicitGdi.Select(a => a.Encoder).ToArray());
    }

    [Fact]
    public void ClassifiesMissingDeviceAndUnavailableEncodersWithoutSkippingFilterFallbacks()
    {
        Assert.True(CapturePipeline.IsDeviceUnavailable("Failed to create D3D11VA device."));
        Assert.False(CapturePipeline.IsDeviceUnavailable("scale_d3d11 filter failed"));

        Assert.True(CapturePipeline.IsEncoderUnavailable("h264_nvenc", "Cannot load nvcuda.dll"));
        Assert.True(CapturePipeline.IsEncoderUnavailable("h264_amf", "DLL amfrt64.dll failed to open"));
        Assert.True(CapturePipeline.IsEncoderUnavailable("h264_qsv", "Error creating a MFX session: -9"));

        // Filter/surface errors must NOT mark the encoder unavailable so cpu-transfer fallback still runs
        Assert.False(CapturePipeline.IsEncoderUnavailable("h264_amf", "SubmitInput error 18"));
        Assert.False(CapturePipeline.IsEncoderUnavailable("h264_qsv", "Impossible to convert between the formats"));
        Assert.False(CapturePipeline.IsEncoderUnavailable("h264_nvenc", "scale_d3d11 HRESULT 0x887A0004"));
    }
}
