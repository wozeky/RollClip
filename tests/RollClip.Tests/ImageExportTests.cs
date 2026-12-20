using RollClip.Core;

namespace RollClip.Tests;

public sealed class ImageExportTests
{
    [Theory]
    [InlineData(-1, 1)]
    [InlineData(double.NaN, 2)]
    [InlineData(1, double.PositiveInfinity)]
    [InlineData(1, 1.2)]
    [InlineData(2, 17.01)]
    public async Task GifRequiresFiniteBoundedSelection(double start, double end)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ImageExport.SaveGifAsync("unused", "clip.mp4", "out.gif", start, end, CancellationToken.None));
    }

    [Fact]
    public async Task FrameRejectsNegativeAndNonFinitePositions()
    {
        foreach (var position in new[] { -1.0, double.NaN, double.PositiveInfinity })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                ImageExport.SaveFrameAsync("unused", "clip.mp4", "out.png", position, CancellationToken.None));
    }

    [Fact]
    public async Task ImageExportProtectsExistingFilesAndCleansUpAfterFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var src = Path.Combine(root.FullName, "source.mp4");
            var frame = Path.Combine(root.FullName, "frame.png");
            var gif = Path.Combine(root.FullName, "clip.gif");
            File.WriteAllText(src, "source");
            File.WriteAllText(frame, "original");

            await Assert.ThrowsAsync<ArgumentException>(() =>
                ImageExport.SaveFrameAsync("unused", src, src, 0, CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() =>
                ImageExport.SaveFrameAsync("unused", src, frame, 0, CancellationToken.None));

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ImageExport.SaveGifAsync("unused", src, gif, 1, 1.25, cancelled.Token));
            await Assert.ThrowsAsync<IOException>(() =>
                ImageExport.SaveGifAsync("dotnet", src, gif, 1, 16, CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() =>
                ImageExport.SaveFrameAsync("dotnet", src, Path.Combine(root.FullName, "out.png"), 0, CancellationToken.None));

            Assert.Equal("source", File.ReadAllText(src));
            Assert.Equal("original", File.ReadAllText(frame));
            Assert.Equal(2, root.GetFiles().Length);
        }
        finally { root.Delete(recursive: true); }
    }
}
