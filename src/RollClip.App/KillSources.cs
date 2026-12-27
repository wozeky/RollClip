using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using RollClip.Core;

namespace RollClip.App;

// Inputs are a closed recorder segment or a user-selected MP4. No capture
// devices, audio, network protocols, frame dumps or game-specific services.
internal static class KillSources
{
    internal static async IAsyncEnumerable<byte[]> FramesAsync(string path, bool segment,
        [EnumeratorCancellation] CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || new Uri(path).IsUnc ||
            !Path.GetExtension(path).Equals(segment ? ".ts" : ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a local replay.");
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        void Add(params string[] args)
        {
            foreach (var arg in args) info.ArgumentList.Add(arg);
        }
        Add("-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file",
            "-threads", "1", "-filter_threads", "1");
        // The encoder forces one keyframe per second. Avoid decoding the whole
        // game stream during capture. Saved MP4s may have much longer GOPs.
        if (segment) Add("-skip_frame", "nokey");
        Add("-f", segment ? "mpegts" : "mov", "-i", path, "-map", "0:v:0", "-an", "-sn", "-dn");
        if (segment) Add("-frames:v", "1");
        var crop = "crop=iw/3:ih/3:iw-ow:0,scale=640:360:flags=bilinear";
        Add("-vf", segment ? crop : "fps=2," + crop, "-pix_fmt", "bgra", "-threads", "1", "-f", "rawvideo", "pipe:1");
        using var decoder = Process.Start(info) ?? throw new IOException("Cannot start video decoder.");
        try { decoder.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        using var stop = token.Register(() =>
        {
            try { decoder.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var errors = decoder.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            var pixels = new byte[RecordedHud.Width * RecordedHud.Height * 4];
            var output = decoder.StandardOutput.BaseStream;
            bool any = false;
            while (await output.ReadAsync(pixels.AsMemory(0, 1), token) != 0)
            {
                await output.ReadExactlyAsync(pixels.AsMemory(1), token);
                any = true;
                yield return pixels; // Consumed synchronously before the next read.
            }
            await decoder.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (!any || decoder.ExitCode != 0) throw new InvalidDataException("No readable video frames.");
        }
        finally
        {
            try { if (!decoder.HasExited) decoder.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            await decoder.WaitForExitAsync();
            await errors;
        }
    }
}
