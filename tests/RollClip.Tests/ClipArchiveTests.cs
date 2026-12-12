using RollClip.Core;

namespace RollClip.Tests;

public sealed class ClipArchiveTests
{
    [Fact]
    public async Task CopiesIntoDatedFolderWithoutChangingOriginalOrDuplicatingBackup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var archive = root.CreateSubdirectory("archive").FullName;
            var original = Path.Combine(root.FullName, "clip.mp4");
            byte[] bytes = [1, 2, 3, 4];
            File.WriteAllBytes(original, bytes);
            var clip = new Clip(Guid.NewGuid(), original, "Game / Match", new DateTimeOffset(2026, 11, 9, 15, 30, 0, TimeSpan.Zero),
                bytes.Length, null);

            Assert.True(await ClipArchive.CopyAsync(archive, clip, CancellationToken.None));
            Assert.False(await ClipArchive.CopyAsync(archive, clip, CancellationToken.None));

            var copy = Assert.Single(Directory.GetFiles(archive, "*", SearchOption.AllDirectories));
            Assert.Equal(Path.Combine(archive, "2026", "11"), Path.GetDirectoryName(copy));
            Assert.Equal(bytes, File.ReadAllBytes(copy));
            Assert.Equal(bytes, File.ReadAllBytes(original));
            Assert.True(await ClipArchive.VerifyAsync(archive, clip, CancellationToken.None));

            File.WriteAllBytes(copy, [4, 3, 2, 1]);
            Assert.False(await ClipArchive.VerifyAsync(archive, clip, CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() => ClipArchive.CopyAsync(archive, clip, CancellationToken.None));
            Assert.Equal(new byte[] { 4, 3, 2, 1 }, File.ReadAllBytes(copy));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task MissingArchiveFolderDoesNotCreateNewDestination()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var missing = Path.Combine(root.FullName, "unavailable");
            var clip = new Clip(Guid.NewGuid(), "clip.mp4", "Clip", DateTimeOffset.UtcNow, 5, null);
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => ClipArchive.CopyAsync(missing, clip, CancellationToken.None));
            Assert.False(Directory.Exists(missing));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task HandlesMultiChunkFilesEmptyClipAndBlankGameFallback()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var archive = root.CreateSubdirectory("archive").FullName;
            var empty = Path.Combine(root.FullName, "empty.mp4");
            File.WriteAllBytes(empty, []);
            var emptyClip = new Clip(Guid.NewGuid(), empty, "", DateTimeOffset.UtcNow, 0, null, Game: "   ");
            await Assert.ThrowsAsync<IOException>(() => ClipArchive.CopyAsync(archive, emptyClip, CancellationToken.None));
            Assert.False(await ClipArchive.VerifyAsync(archive, emptyClip, CancellationToken.None));

            // Multi-chunk (> 64 KiB) file with blank Game and blank Name falls back to "Clip"
            var large = Path.Combine(root.FullName, "large.mp4");
            var payload = new byte[150_000];
            Random.Shared.NextBytes(payload);
            File.WriteAllBytes(large, payload);
            var clip = new Clip(Guid.NewGuid(), large, "   ", new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero),
                payload.Length, TimeSpan.FromSeconds(5), Game: "");

            Assert.True(await ClipArchive.CopyAsync(archive, clip, CancellationToken.None));
            var copy = Assert.Single(Directory.GetFiles(archive, "*", SearchOption.AllDirectories));
            Assert.Contains("_Clip_", Path.GetFileName(copy));
            Assert.True(await ClipArchive.VerifyAsync(archive, clip, CancellationToken.None));

            // VerifyAsync returns false if source was removed
            File.Delete(large);
            Assert.False(await ClipArchive.VerifyAsync(archive, clip, CancellationToken.None));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RejectsSymbolicLinksInCopyAndVerify()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var realArchive = root.CreateSubdirectory("real-archive").FullName;
            var linkArchive = Path.Combine(root.FullName, "link-archive");
            try { Directory.CreateSymbolicLink(linkArchive, realArchive); }
            catch (Exception) { return; } // Skip on environments without symlink privilege

            var original = Path.Combine(root.FullName, "clip.mp4");
            File.WriteAllBytes(original, [1, 2, 3, 4]);
            var clip = new Clip(Guid.NewGuid(), original, "Game", DateTimeOffset.UtcNow, 4, null);

            await Assert.ThrowsAsync<IOException>(() => ClipArchive.CopyAsync(linkArchive, clip, CancellationToken.None));
            Assert.True(await ClipArchive.CopyAsync(realArchive, clip, CancellationToken.None));
            Assert.False(await ClipArchive.VerifyAsync(linkArchive, clip, CancellationToken.None));
        }
        finally { root.Delete(recursive: true); }
    }
}
