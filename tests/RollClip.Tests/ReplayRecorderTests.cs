using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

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

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rollclip-recorder-").FullName;
        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
