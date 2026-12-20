using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public static class ClipArchive
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static async Task<bool> CopyAsync(string archiveFolder, Clip clip, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (clip.LocalRemovedAt is not null)
            throw new FileNotFoundException("The local clip has been removed.");
        if (!Directory.Exists(archiveFolder))
            throw new DirectoryNotFoundException("Backup folder is not accessible.");

        var destination = Destination(archiveFolder, clip);
        var directory = Path.GetDirectoryName(destination)!;
        if (ClipStore.HasSymbolicLinkAncestor(directory))
            throw new IOException("Backup folder cannot use symbolic links.");
        if (string.Equals(Path.GetFullPath(clip.FilePath), Path.GetFullPath(destination), PathComparison))
            return false;
        if (ClipStore.HasSymbolicLinkAncestor(clip.FilePath))
            throw new IOException("Cannot back up a symbolic link.");

        await using var source = new FileStream(clip.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (source.Length == 0)
            throw new IOException("Cannot back up an empty clip.");
        if (File.Exists(destination))
        {
            if (ClipStore.IsSymbolicLink(destination))
                throw new IOException("Backup destination cannot be a symbolic link.");
            if (await MatchesAsync(source, destination, cancellationToken))
                return false;
            throw new IOException("A different file with the same name already exists in the backup folder. Existing file preserved.");
        }

        Directory.CreateDirectory(directory);
        if (ClipStore.HasSymbolicLinkAncestor(directory))
            throw new IOException("Backup folder cannot use symbolic links.");
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                await source.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            return true;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine(error.Message);
            }
        }
    }

    private static string Destination(string archiveFolder, Clip clip)
    {
        var date = clip.CreatedAt.UtcDateTime;
        var directory = Path.Combine(archiveFolder, date.ToString("yyyy", CultureInfo.InvariantCulture),
            date.ToString("MM", CultureInfo.InvariantCulture));
        var raw = !string.IsNullOrWhiteSpace(clip.Game) ? clip.Game : clip.Name ?? "";
        var label = string.Concat(raw.Take(48)
            .Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_')).Trim();
        if (label.Length == 0)
            label = "Clip";
        return Path.Combine(directory, FormattableString.Invariant($"{date:yyyy-MM-dd_HH-mm-ss}Z_{label}_{clip.Id:N}.mp4"));
    }

    public static async Task<bool> VerifyAsync(string archiveFolder, Clip clip, CancellationToken token)
    {
        if (clip.LocalRemovedAt is not null)
            return false;
        var path = Destination(archiveFolder, clip);
        if (!File.Exists(path) || !File.Exists(clip.FilePath) ||
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(clip.FilePath), PathComparison))
            return false;
        // Reject symbolic links / junctions (which could resolve to the local file),
        // while allowing OneDrive / Google Drive cloud-placeholder reparse points.
        if (ClipStore.HasSymbolicLinkAncestor(path) || ClipStore.HasSymbolicLinkAncestor(clip.FilePath))
            return false;
        await using var source = new FileStream(clip.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return source.Length > 0 && await MatchesAsync(source, path, token);
    }

    private static async Task<bool> MatchesAsync(FileStream source, string destination, CancellationToken token)
    {
        await using var archived = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (archived.Length != source.Length)
            return false;

        var sourceBuffer = new byte[65536];
        var archiveBuffer = new byte[65536];
        try
        {
            for (var remaining = source.Length; remaining > 0;)
            {
                var count = (int)Math.Min(sourceBuffer.Length, remaining);
                await source.ReadExactlyAsync(sourceBuffer.AsMemory(0, count), token);
                await archived.ReadExactlyAsync(archiveBuffer.AsMemory(0, count), token);
                if (!sourceBuffer.AsSpan(0, count).SequenceEqual(archiveBuffer.AsSpan(0, count)))
                    return false;
                remaining -= count;
            }
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }
}
