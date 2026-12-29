using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

[Collection("ReplayRecorder")]
public sealed class ReplayRecorderTests
{
    [Fact]
    public void ConstructorRejectsNonPositiveDuration()
    {
        using var root = new TempDir();
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReplayRecorder("ffmpeg", root.Path, 0, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReplayRecorder("ffmpeg", root.Path, -10, [], []));
    }

    [Fact]
    public void ConstructorCleansDirectoryWhenExecutableCannotStart()
    {
        using var root = new TempDir();
        var missing = Path.Combine(root.Path, "nonexistent-ffmpeg-binary");
        Assert.ThrowsAny<Exception>(() => new ReplayRecorder(missing, root.Path, 30, [], []));
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Fact]
    public void SegmentParseAcceptsValidSegmentLine()
    {
        var segment = ReplayRecorder.Segment.Parse("part00000012.ts,12.000000,13.041667");
        Assert.Equal("part00000012.ts", segment.File);
        Assert.Equal(12.0, segment.Start, 6);
        Assert.Equal(13.041667, segment.End, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("part00000001.ts,0,1,2")]
    [InlineData("clip00000001.ts,0,1")]
    [InlineData("part00000001.mp4,0,1")]
    [InlineData("part0000001.ts,0,1")]
    [InlineData("partABCDEFGH.ts,0,1")]
    [InlineData("part00000001.ts,NaN,1")]
    [InlineData("part00000001.ts,0,Infinity")]
    [InlineData("part00000001.ts,5,5")]
    [InlineData("part00000001.ts,6,5")]
    public void SegmentParseRejectsMalformedLines(string line)
    {
        Assert.Throws<CaptureException>(() => ReplayRecorder.Segment.Parse(line));
    }

    [Fact]
    public void SelectSegmentsReturnsRequestedWindowOrFullBuffer()
    {
        var segments = Enumerable.Range(0, 10)
            .Select(i => new ReplayRecorder.Segment($"part{i:D8}.ts", i, i + 1))
            .ToList();

        Assert.Empty(ReplayRecorder.SelectSegments([], 30, 15));
        Assert.Equal(10, ReplayRecorder.SelectSegments(segments, 10, null).Count());
        Assert.Equal(10, ReplayRecorder.SelectSegments(segments, 10, 15).Count());

        var last3 = ReplayRecorder.SelectSegments(segments, 10, 3).ToList();
        Assert.Equal(["part00000007.ts", "part00000008.ts", "part00000009.ts"], last3.Select(s => s.File));

        var minimum = ReplayRecorder.SelectSegments(segments, 10, 0).ToList();
        Assert.Single(minimum);
        Assert.Equal("part00000009.ts", minimum[0].File);
    }

    [Fact]
    public void ReplayDurationMustMatchSelectedSegmentsEvenBeforeBufferIsFull()
    {
        var segments = Enumerable.Range(10, 3)
            .Select(i => new ReplayRecorder.Segment($"part{i:D8}.ts", i, i + 1))
            .ToArray();

        var available = ReplayRecorder.SelectSegments(segments, 30, null);
        Assert.True(ReplayRecorder.IsComplete(available, TimeSpan.FromSeconds(3.02)));
        Assert.False(ReplayRecorder.IsComplete(available, TimeSpan.FromSeconds(1.02)));
        Assert.False(ReplayRecorder.IsComplete(available, null));

        var shortcut = ReplayRecorder.SelectSegments(segments, 30, 1);
        Assert.True(ReplayRecorder.IsComplete(shortcut, TimeSpan.FromSeconds(1.02)));
        Assert.False(ReplayRecorder.IsComplete(shortcut, TimeSpan.FromSeconds(3.02)));
    }

    [Fact]
    public async Task ReadErrorsCapturesBoundedTailLines()
    {
        var info = new ProcessStartInfo("dotnet", "--invalid-flag-for-stderr-test")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = await ReplayRecorder.ReadErrorsAsync(process);
        await stdout;
        await process.WaitForExitAsync();

        Assert.True(stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length <= 9);
    }

    [Fact]
    public async Task RecorderSurfacesExitErrorHandlesUsageSamplingAndIdempotentDispose()
    {
        using var root = new TempDir();
        await using var recorder = new ReplayRecorder("dotnet", root.Path, 15, [], []);

        await Assert.ThrowsAsync<CaptureException>(() => recorder.WaitUntilReadyAsync(CancellationToken.None));
        await Assert.ThrowsAsync<CaptureException>(() => recorder.Completion);
        Assert.Null(recorder.BufferedDuration);

        var usage = recorder.SampleProcessUsage();
        Assert.Equal(TimeSpan.Zero, usage.CpuTime);
        Assert.Equal(0, usage.WorkingSetBytes);

        await recorder.DisposeAsync();
        await recorder.DisposeAsync(); // Must be idempotent
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            recorder.SaveAsync(Path.Combine(root.Path, "clip.mp4"), CancellationToken.None));
    }

    [Fact]
    public async Task SaveAsyncDrainsBeforeDisposeDeletesDirectory()
    {
        using var root = new TempDir();
        var captureDir = string.Empty;
        var muxStarted = new TaskCompletionSource<Process>(TaskCreationOptions.RunContinuationsAsynchronously);

        var recorder = new ReplayRecorder("fake-ffmpeg", root.Path, 1, [], [],
            (ffmpeg, workDir, args, captureStdout) =>
            {
                if (captureStdout)
                {
                    captureDir = workDir;
                    var info = OperatingSystem.IsWindows()
                        ? new ProcessStartInfo("cmd.exe",
                            "/v:on /c \"(for /l %i in (0,1,9) do @(set /a n=%i+1 >nul & echo part0000000%i.ts,%i.000000,!n!.000000&ping -n 2 127.0.0.1 >nul)) & findstr \"^\" >nul\"")
                        : new ProcessStartInfo("/bin/sh",
                            "-c \"i=0; while [ $i -lt 10 ]; do n=$((i+1)); printf 'part%08d.ts,%d.000000,%d.000000\\n' $i $i $n; i=$n; sleep 0.5; done; cat >/dev/null\"");
                    info.WorkingDirectory = workDir;
                    info.UseShellExecute = false;
                    info.CreateNoWindow = true;
                    info.RedirectStandardInput = true;
                    info.RedirectStandardOutput = true;
                    info.RedirectStandardError = true;
                    return Process.Start(info)!;
                }

                // Write a valid 1-second MP4 so ReplayRecorder.IsComplete passes after mux exits.
                var output = args.Last();
                File.WriteAllBytes(output, BuildMp4(1.0));
                var muxInfo = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c findstr \"^\" >nul&exit /b 0")
                    : new ProcessStartInfo("/bin/sh", "-c \"cat >/dev/null\"");
                muxInfo.WorkingDirectory = workDir;
                muxInfo.UseShellExecute = false;
                muxInfo.CreateNoWindow = true;
                muxInfo.RedirectStandardInput = true;
                muxInfo.RedirectStandardError = true;
                var mux = Process.Start(muxInfo)!;
                muxStarted.TrySetResult(mux);
                return mux;
            });

        using var readyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await recorder.WaitUntilReadyAsync(readyTimeout.Token);
        Assert.NotNull(recorder.BufferedDuration);
        Assert.NotNull(recorder.LatestSample);

        var destination = Path.Combine(root.Path, "saved.mp4");
        var saveTask = recorder.SaveAsync(destination, CancellationToken.None);
        var muxProcess = await muxStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(Directory.Exists(captureDir));

        var disposeTask = recorder.DisposeAsync().AsTask();
        // Give DisposeAsync a brief window to reach the drain wait; directory must stay alive.
        await Task.Delay(100);
        Assert.False(disposeTask.IsCompleted);
        Assert.True(Directory.Exists(captureDir));

        // Release the simulated mux process so SaveAsync finishes cleanly before directory removal.
        muxProcess.StandardInput.Close();
        var saved = await saveTask.WaitAsync(TimeSpan.FromSeconds(5));
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(destination, saved);
        Assert.True(File.Exists(destination));
        Assert.False(Directory.Exists(captureDir));
    }

    private static byte[] BuildMp4(double seconds)
    {
        var bytes = new byte[45];
        var span = bytes.AsSpan();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span, 36);
        "moov"u8.CopyTo(span[4..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[8..], 28);
        "mvhd"u8.CopyTo(span[12..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[28..], 1000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[32..], (uint)(seconds * 1000));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[36..], 9);
        "mdat"u8.CopyTo(span[40..]);
        bytes[44] = 1;
        return bytes;
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rollclip-recorder-").FullName;
        public void Dispose()
        {
            for (var attempt = 0; attempt < 5 && Directory.Exists(Path); attempt++)
            {
                try
                {
                    Directory.Delete(Path, recursive: true);
                    return;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 4)
                        Thread.Sleep(100);
                }
            }
        }
    }
}
