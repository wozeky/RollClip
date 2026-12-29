using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public static class ImageExport
{
    public const int MaxGifSeconds = 15;

    // Generate each frame's palette independently so FFmpeg need not buffer the whole selection.
    private const string GifFilter = "fps=12,scale=w='min(640,iw)':h='min(640,ih)':force_original_aspect_ratio=decrease," +
        "split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=bayer";

    public static Task SaveFrameAsync(string ffmpeg, string source, string destination, double position,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(position) || position < 0)
            throw new ArgumentOutOfRangeException(nameof(position));
        if (position == 0)
            position = 0;
        return ExportAsync(ffmpeg, source, destination, position, null, cancellationToken, null);
    }

    public static Task SaveGifAsync(string ffmpeg, string source, string destination, double start, double end,
        CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        var seconds = end - start;
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(end) || seconds is < 0.25 or > MaxGifSeconds)
            throw new ArgumentException($"Select between 0.25 and {MaxGifSeconds} seconds for a GIF.");
        if (start == 0)
            start = 0;
        return ExportAsync(ffmpeg, source, destination, start, seconds, cancellationToken, progress);
    }

    private static async Task ExportAsync(string ffmpeg, string source, string destination, double start, double? seconds,
        CancellationToken cancellationToken, IProgress<double>? progress)
    {
        if (!string.Equals(Path.GetExtension(destination), seconds is null ? ".png" : ".gif", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Destination must match the image format.", nameof(destination));

        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(destination);
        if (File.Exists(path))
            throw new IOException("The image already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        var args = new List<string> { "-abort_on", "empty_output", "-xerror", "-ss", start.ToString("F6", CultureInfo.InvariantCulture) };
        if (seconds is { } length)
            args.AddRange(["-t", length.ToString("F6", CultureInfo.InvariantCulture)]);
        args.AddRange(["-protocol_whitelist", "file", "-f", "mov", "-i", Path.GetFullPath(source), "-map", "0:v:0", "-an"]);
        if (seconds is null)
            args.AddRange(["-frames:v", "1", "-c:v", "png", "-f", "image2pipe", temporary]);
        else
            args.AddRange(["-vf", GifFilter, "-loop", "0", "-f", "gif", temporary]);

        try
        {
            await ClipExport.RunAsync(ffmpeg, args, seconds ?? 1, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(temporary).Length == 0)
                throw new IOException("The selection contains no video frames.");
            File.Move(temporary, path);
            progress?.Report(1);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Trace.WriteLine(error.Message); }
        }
    }
}
