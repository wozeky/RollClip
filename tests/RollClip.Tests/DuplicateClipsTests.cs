using RollClip.Core;

namespace RollClip.Tests;

public sealed class DuplicateClipsTests
{
    [Fact]
    public async Task OnlyListsByteIdenticalLocalFilesWithoutChangingThem()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Clip Sample(string name, byte value)
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllBytes(path, [value, 2, 3]);
                return new Clip(Guid.NewGuid(), path, name, DateTimeOffset.UtcNow, 3, null);
            }
            var a = Sample("a.mp4", 1);
            var b = Sample("b.mp4", 1);
            var c = Sample("c.mp4", 4);
            var removed = Sample("d.mp4", 1) with { LocalRemovedAt = DateTimeOffset.UtcNow };
            var missing = Sample("missing.mp4", 1);
            File.Delete(missing.FilePath);
            var library = new[] { a, b, c, removed, missing, a with { Id = Guid.NewGuid() } };
            var matches = await DuplicateClips.ScanAsync(library, CancellationToken.None);
            Assert.Equal(2, matches.Count);
            Assert.Equal(matches[a.Id], matches[b.Id]);
            Assert.Equal(4, root.GetFiles().Length);
            Assert.Empty(await DuplicateClips.ScanAsync([a, c], CancellationToken.None));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                DuplicateClips.ScanAsync(library, new CancellationToken(true)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task SkipsFilesUnderSymbolicLinkAncestors()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var real = Directory.CreateDirectory(Path.Combine(root.FullName, "real"));
            var link = Path.Combine(root.FullName, "link");
            try { Directory.CreateSymbolicLink(link, real.FullName); }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
            catch (IOException error) when (OperatingSystem.IsWindows() && error.HResult == unchecked((int)0x80070522)) { return; }

            var direct = Path.Combine(real.FullName, "a.mp4");
            var other = Path.Combine(root.FullName, "b.mp4");
            File.WriteAllBytes(direct, [7, 8, 9]);
            File.WriteAllBytes(other, [7, 8, 9]);

            var directClip = new Clip(Guid.NewGuid(), direct, "direct", DateTimeOffset.UtcNow, 3, null);
            var linkedClip = new Clip(Guid.NewGuid(), Path.Combine(link, "a.mp4"), "linked", DateTimeOffset.UtcNow, 3, null);
            var otherClip = new Clip(Guid.NewGuid(), other, "other", DateTimeOffset.UtcNow, 3, null);

            var matches = await DuplicateClips.ScanAsync([directClip, linkedClip, otherClip], CancellationToken.None);
            Assert.Equal(2, matches.Count);
            Assert.True(matches.ContainsKey(directClip.Id));
            Assert.True(matches.ContainsKey(otherClip.Id));
            Assert.False(matches.ContainsKey(linkedClip.Id));
        }
        finally { root.Delete(true); }
    }
}
