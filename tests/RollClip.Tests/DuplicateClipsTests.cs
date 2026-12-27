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
}
