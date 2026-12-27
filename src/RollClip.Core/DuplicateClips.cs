using System.Security.Cryptography;

namespace RollClip.Core;

public static class DuplicateClips
{
    // Only hash files with another candidate of the same length. Never modify a clip.
    public static async Task<IReadOnlyDictionary<Guid, string>> ScanAsync(
        IReadOnlyList<Clip> library, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var matches = new Dictionary<Guid, string>();
        var candidates = library.Where(c => c.LocalRemovedAt is null && c.Bytes > 0)
            .DistinctBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .GroupBy(c => c.Bytes).Where(g => g.Count() > 1);
        foreach (var group in candidates)
        {
            var first = new Dictionary<string, Guid>();
            foreach (var clip in group)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await using var input = new FileStream(clip.FilePath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    if (input.Length != clip.Bytes) continue;
                    var digest = Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                    if (!first.TryAdd(digest, clip.Id))
                    {
                        matches[first[digest]] = digest;
                        matches[clip.Id] = digest;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    // A missing or busy file cannot be confirmed as a duplicate.
                }
            }
        }
        return matches;
    }
}
