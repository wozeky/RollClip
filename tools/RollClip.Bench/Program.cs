using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using RollClip.Core;

if (args is ["perf", var perfFfmpeg, var perfDirectory])
    return await PerformanceProbe.RunAsync(perfFfmpeg, perfDirectory);

if (args is ["buffer-bench", var benchFfmpeg, var benchDirectory])
    return await BufferBenchmark.RunAsync(benchFfmpeg, benchDirectory);

if (args is ["ram-replay-smoke", var ramFfmpeg, var ramDirectory])
    return await BufferBenchmark.RunSmokeAsync(ramFfmpeg, ramDirectory);

if (args is ["replay-smoke", var executable, var outputDirectory])
{
    Directory.CreateDirectory(outputDirectory);
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var recorder = new ReplayRecorder(executable, outputDirectory, 3,
        ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440",
            "-f", "lavfi", "-i", "sine=frequency=880"],
        ["-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0", "-c:v", OperatingSystem.IsWindows() ? "mpeg2video" : "libx264", "-c:a", "aac", "-g", "30",
        "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)"]);
    await recorder.WaitUntilReadyAsync(stop.Token);
    await Task.Delay(4500, stop.Token);
    if (recorder.BufferedDuration is not { TotalSeconds: >= 2.9 and < 3.25 })
        throw new InvalidDataException("Replay buffer did not report a fresh three-second window.");
    for (var i = 0; i < 2; i++)
    {
        var clip = await recorder.SaveAsync(Path.Combine(outputDirectory, $"replay-{i}.mp4"), stop.Token);
        if (Mp4.ReadDuration(clip) is not { TotalSeconds: >= 2.9 and < 3.25 } duration)
            throw new InvalidDataException("Replay duration is outside the rolling-buffer interval.");
        Console.WriteLine($"{clip} · {duration.TotalSeconds:F2}s");
        await Task.Delay(1200, stop.Token);
    }
    var shortClip = await recorder.SaveAsync(Path.Combine(outputDirectory, "replay-short.mp4"), stop.Token, requestedSeconds: 1);
    if (Mp4.ReadDuration(shortClip) is not { TotalSeconds: >= 0.9 and < 1.25 })
        throw new InvalidDataException("The shorter shortcut did not use the final replay segment.");
    return 0;
}

if (args is ["export-smoke", var ffmpeg, var source, var output])
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var progress = new ExportProbe();
    await ClipExport.CreateAsync(ffmpeg, source, output, 0.25, 1.75, discord: true,
        mixMicrophone: true, mute: false, stop.Token, OperatingSystem.IsWindows() ? "h264_mf" : "libx264", progress: progress);
    if (!progress.SawEncoding || progress.Last != 1)
        throw new InvalidDataException("FFmpeg progress did not reach completion after publishing the MP4.");
    if (Mp4.ReadDuration(source) is not { } originalDuration)
        throw new InvalidDataException("Source MP4 duration could not be read.");
    var remux = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "full-muted.mp4");
    await ClipExport.CreateAsync(ffmpeg, source, remux, 0, originalDuration.TotalSeconds, discord: false,
        mixMicrophone: false, mute: true, stop.Token, encoder: "unused-for-stream-copy", copyWholeClip: true);
    if (!File.Exists(remux) || Mp4.ReadDuration(remux) is null)
        throw new InvalidDataException("Muted full-clip stream copy was not created cleanly.");
    if (new FileInfo(output).Length > ClipExport.DiscordBytes ||
        Mp4.ReadDuration(output) is not { TotalSeconds: >= 1.4 and <= 1.65 })
        throw new InvalidDataException("Share export did not meet the size or trim target.");
    Console.WriteLine($"Share MP4 validated: {new FileInfo(output).Length} bytes.");

    foreach (var layout in new[] { VideoLayout.PortraitCrop, VideoLayout.PortraitFit })
    {
        var portrait = Path.ChangeExtension(output, layout + ".mp4");
        await ClipExport.CreateAsync(ffmpeg, source, portrait, 0.25, 1.75, true, true, false, stop.Token,
            OperatingSystem.IsWindows() ? "h264_mf" : "libx264", maxBytes: 450000, mix: new ExportMix(layout, 80, 40));
        if (new FileInfo(portrait).Length > 450000)
            throw new InvalidDataException("Portrait video exceeded the sharing budget.");
    }
    var frame = Path.ChangeExtension(output, ".png");
    var animation = Path.ChangeExtension(output, ".gif");
    var gifProgress = new ExportProbe();
    var timing = Mp4FrameTiming.Read(source) ?? throw new InvalidDataException("Missing video timing.");
    await ImageExport.SaveFrameAsync(ffmpeg, source, frame, timing.FrameStart(originalDuration.TotalSeconds), stop.Token);
    await ImageExport.SaveGifAsync(ffmpeg, source, animation, 0.25, 1.75, stop.Token, gifProgress);
    byte[] pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    var gif = File.ReadAllBytes(animation);
    if (!File.ReadAllBytes(frame).AsSpan().StartsWith(pngSignature) ||
        !gif.AsSpan().StartsWith("GIF89a"u8) || gif.AsSpan().IndexOf("NETSCAPE2.0"u8) < 0 ||
        !gifProgress.SawEncoding || gifProgress.Last != 1)
        throw new InvalidDataException("Frame or looping GIF export failed.");
    Console.WriteLine("PNG frame and looping GIF validated.");

    // Synthetic 4K (3840x2160) export check: verifies keyframe-aligned stream copy,
    // hardware->software encoder fallback chain, 4K resolution preservation, and A/V duration alignment.
    var dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
    var source4k = Path.Combine(dir, "source-4k.mp4");
    var copy4k = Path.ChangeExtension(output, ".4k-copy.mp4");
    var exact4k = Path.ChangeExtension(output, ".4k-exact.mp4");
    using (var gen = Process.Start(new ProcessStartInfo(ffmpeg)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        ArgumentList =
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=15:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=880:duration=2",
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
            "-c:v", OperatingSystem.IsWindows() ? "h264_mf" : "libx264",
            "-b:v", "16M", "-g", "15", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-movflags", "+faststart", source4k
        }
    }) ?? throw new InvalidDataException("Could not start FFmpeg to synthesize 4K clip."))
    {
        var genErr = await gen.StandardError.ReadToEndAsync(stop.Token);
        await gen.WaitForExitAsync(stop.Token);
        if (gen.ExitCode != 0)
            throw new InvalidDataException("Synthetic 4K clip generation failed: " + genErr);
    }
    var info4k = Mp4.ReadVideoInfo(source4k) ?? throw new InvalidDataException("Could not read synthetic 4K video info.");
    if (info4k.Width != 3840 || info4k.Height != 2160 || !info4k.IsKeyframeAligned(1.0))
        throw new InvalidDataException($"Unexpected synthetic 4K metadata: {info4k.Width}x{info4k.Height}, hasEditList={info4k.HasEditList}, keyframes=[{string.Join(",", info4k.KeyframeSeconds ?? [])}].");

    await ClipExport.CreateAsync(ffmpeg, source4k, copy4k, 1.0, 2.0, discord: false,
        mixMicrophone: false, mute: false, stop.Token, encoder: "unused-for-stream-copy", copyWholeClip: true);
    var copyInfo = Mp4.ReadVideoInfo(copy4k) ?? throw new InvalidDataException("4K stream-copy clip unreadable.");
    if (copyInfo.Width != 3840 || copyInfo.Height != 2160 || Math.Abs(copyInfo.Duration.TotalSeconds - 1.0) > 0.15)
        throw new InvalidDataException($"4K stream-copy mismatch: {copyInfo.Width}x{copyInfo.Height} {copyInfo.Duration.TotalSeconds:F2}s.");

    using var exactStop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var fallbackChain = OperatingSystem.IsWindows()
        ? ClipExport.HardwareFallbackEncoders
        : Array.AsReadOnly(["nonexistent_gpu_encoder", "libx264"]);
    await ClipExport.CreateAsync(ffmpeg, source4k, exact4k, 0.35, 1.65, discord: false,
        mixMicrophone: true, mute: false, exactStop.Token, copyWholeClip: true, encoders: fallbackChain);
    var exactInfo = Mp4.ReadVideoInfo(exact4k) ?? throw new InvalidDataException("4K exact export unreadable.");
    if (exactInfo.Width != 3840 || exactInfo.Height != 2160 || Math.Abs(exactInfo.Duration.TotalSeconds - 1.30) > 0.20)
        throw new InvalidDataException($"4K exact export mismatch: {exactInfo.Width}x{exactInfo.Height} {exactInfo.Duration.TotalSeconds:F2}s.");
    Console.WriteLine($"4K stream-copy ({copyInfo.Duration.TotalSeconds:F2}s) and fallback re-encode ({exactInfo.Width}x{exactInfo.Height}, {exactInfo.Duration.TotalSeconds:F2}s) validated.");
    return 0;
}

if (args is not [var path, var choice] || !File.Exists(path) || Mp4.ReadDuration(path) is null
    || !Enum.TryParse<Provider>(choice, true, out var provider) || !Enum.IsDefined(provider))
{
    Console.Error.WriteLine("Usage: RollClip.Bench <public-test.mp4> <litterbox|gofile|catbox>");
    Console.Error.WriteLine("       RollClip.Bench <perf|replay-smoke> <ffmpeg-path> <output-dir>");
    Console.Error.WriteLine("       RollClip.Bench export-smoke <ffmpeg-path> <source.mp4> <output.mp4>");
    return 2;
}

using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromMinutes(15),
    MaxResponseContentBufferSize = 128 * 1024
};
var dataDirectory = Directory.CreateTempSubdirectory("rollclip-bench-");
var watch = Stopwatch.StartNew();
try
{
    using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(15));
    var databasePath = Path.Combine(dataDirectory.FullName, "library.json");
    var store = new ClipStore(databasePath);
    var clip = new Clip(Guid.NewGuid(), Path.GetFullPath(path), "Synthetic test", DateTimeOffset.UtcNow,
        new FileInfo(path).Length, Mp4.ReadDuration(path));
    store.Add(clip);
    using var queue = new UploadQueue(store, [new FreeUploadProvider(client, provider)], () => 0);
    var completion = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
    queue.Changed += updated =>
    {
        if (updated.State is UploadState.Uploaded or UploadState.Failed)
            completion.TrySetResult(updated);
    };
    queue.Enqueue(clip.Id, provider);
    var worker = queue.RunAsync(stop.Token);
    try { await completion.Task.WaitAsync(stop.Token); }
    finally
    {
        await stop.CancelAsync();
        try { await worker; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    var saved = new ClipStore(databasePath).Find(clip.Id);
    if (saved is not { State: UploadState.Uploaded, ShareUrl: { } shareUrl, Timing: { } timing })
        throw new UploadException(saved?.Error ?? "Could not read share link from library.");
    var result = new UploadResult(new Uri(shareUrl), timing);
    double? playbackReadyMs = null;
    bool? matches = null;
    if (provider is Provider.Litterbox or Provider.Catbox)
    {
        using var probeStop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var probe = new HttpRequestMessage(HttpMethod.Get, result.ShareUrl);
        probe.Headers.Range = new RangeHeaderValue(0, 1023);
        using var response = await client.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, probeStop.Token);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "video/mp4")
        {
            await using var range = await response.Content.ReadAsStreamAsync(probeStop.Token);
            var buffer = new byte[1024];
            if (await range.ReadAsync(buffer, probeStop.Token) > 0)
                playbackReadyMs = watch.Elapsed.TotalMilliseconds;
        }
        if (playbackReadyMs.HasValue)
        {
            await using var original = File.OpenRead(path);
            await using var downloaded = await client.GetStreamAsync(result.ShareUrl, probeStop.Token);
            var originalHash = await SHA256.HashDataAsync(original, probeStop.Token);
            var downloadedHash = await SHA256.HashDataAsync(downloaded, probeStop.Token);
            matches = originalHash.AsSpan().SequenceEqual(downloadedHash);
        }
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        provider = provider.ToString(),
        bytes = new FileInfo(path).Length,
        bodyWrittenMs = result.Timing.BodyWritten.TotalMilliseconds,
        responseWaitMs = result.Timing.ResponseWait.TotalMilliseconds,
        linkReadyMs = result.Timing.LinkReady.TotalMilliseconds,
        firstVideoBytesMs = playbackReadyMs,
        downloadMatches = matches,
        archivePersisted = true,
        shareUrl = result.ShareUrl
    }));
    return matches == false ? 1 : 0;
}
catch (Exception error) when (error is HttpRequestException or UploadException or OperationCanceledException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    try { dataDirectory.Delete(recursive: true); }
    catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
}

sealed class ExportProbe : IProgress<double>
{
    public double Last { get; private set; }
    public bool SawEncoding { get; private set; }

    public void Report(double value)
    {
        SawEncoding |= value < 1;
        Last = value;
    }
}
