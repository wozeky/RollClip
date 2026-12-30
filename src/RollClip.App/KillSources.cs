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
        [EnumeratorCancellation] CancellationToken token, ScanWindow? plan = null, bool ace = false)
    {
        Validate(path, segment);
        token.ThrowIfCancellationRequested();
        var info = CreateInfo();
        void Add(params string[] args)
        {
            foreach (var arg in args) info.ArgumentList.Add(arg);
        }
        Add("-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file",
            "-threads", "1", "-filter_threads", "1");
        // The encoder forces one keyframe per second. Avoid decoding the whole
        // game stream during capture. Saved MP4s may have much longer GOPs.
        if (segment) Add("-skip_frame", "nokey");
        if (plan is { } range && range.Start > 0)
            Add("-ss", range.Start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        Add("-f", segment ? "mpegts" : "mov", "-i", path, "-map", "0:v:0", "-an", "-sn", "-dn");
        if (segment) Add("-frames:v", "1");
        if (plan is { } scan)
            Add("-t", scan.Length.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        Add("-vf", segment ? (ace ? AceCrop : Crop) : $"fps={plan?.Fps ?? 2}:start_time=0," + Crop, "-pix_fmt", "bgra", "-threads", "1", "-f", "rawvideo", "pipe:1");
        using var decoder = Launch(info);
        using var stop = token.Register(() =>
        {
            try { decoder.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
        });
        var errors = decoder.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            var pixels = new byte[(ace ? 1280 * 432 : RecordedHud.Width * RecordedHud.Height) * 4];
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
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
            try
            {
                using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await decoder.WaitForExitAsync(exitTimeout.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
            await errors;
        }
    }

    private const string AceCrop = "crop=iw*2/3:ih*2/5:iw-ow:0,scale=1280:432:flags=bilinear";
    private const string Crop = "crop=iw/3:ih/3:iw-ow:0,scale=640:360:flags=bilinear";

    private static void Validate(string path, bool segment)
    {
        if (!Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            new Uri(path).IsUnc ||
            !Path.GetExtension(path).Equals(segment ? ".ts" : ".mp4", StringComparison.OrdinalIgnoreCase) ||
            ClipStore.HasSymbolicLinkAncestor(path))
            throw new InvalidDataException("Expected a local replay.");
    }

    private static ProcessStartInfo CreateInfo() => new(Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };

    private static Process Launch(ProcessStartInfo info)
    {
        var decoder = Process.Start(info) ?? throw new IOException("Cannot start video decoder.");
        try { decoder.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return decoder;
    }

    // One process per active capture, one request in flight. Any ambiguity
    // drops back to the independent file reader for the rest of the session.
    internal sealed class SegmentReader(bool ace = false) : IAsyncDisposable
    {
        private Process? _decoder;
        private Task _errors = Task.CompletedTask;
        private byte[] _input = [];
        private readonly byte[] _output = new byte[(ace ? 1280 * 432 : RecordedHud.Width * RecordedHud.Height) * 4];
        private bool _standalone;
        internal int? DecoderId => _decoder?.Id;

        internal async Task<byte[]> ReadAsync(string path, CancellationToken token)
        {
            Validate(path, true);
            token.ThrowIfCancellationRequested();
            if (!_standalone)
            {
                try
                {
                    int length = await LoadAsync(path, token);
                    if (length > 0 && ReplayTransport.HasSingleVideoStart(_input.AsSpan(0, length)))
                    {
                        _decoder ??= Start();
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                        limit.CancelAfter(TimeSpan.FromSeconds(2));
                        using var stop = limit.Token.Register(Stop);
                        // Drain concurrently. Both pipes can fill well before the end of a segment.
                        var read = _decoder.StandardOutput.BaseStream.ReadExactlyAsync(_output, limit.Token);
                        var write = WriteAndFlushAsync(_decoder.StandardInput.BaseStream, _input.AsMemory(0, length), limit.Token);
                        await Task.WhenAll(read.AsTask(), write);
                        limit.Token.ThrowIfCancellationRequested();
                        return _output;
                    }
                }
                catch (Exception e) when (!token.IsCancellationRequested &&
                    e is IOException or InvalidOperationException or OperationCanceledException) { }
                await DisposeAsync();
                _standalone = true;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            byte[]? sample = null;
            await foreach (var pixels in FramesAsync(path, true, timeout.Token, ace: ace)) sample = pixels;
            return sample ?? throw new InvalidDataException("No keyframe.");
        }

        internal async Task<byte[]> ReadRamAsync(RamSegment segment, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            const int maxSegmentBytes = 67_108_864;
            var length = segment.CopyToBuffer(ref _input, includePsiPrefix: true, maxBytes: maxSegmentBytes);
            if (length < 188)
                throw new InvalidDataException("RAM segment exceeds size limit or is empty.");
            return await DecodeFromInputBufferAsync(length, token);
        }

        private async Task<byte[]> DecodeFromInputBufferAsync(int length, CancellationToken token)
        {
            if (!_standalone)
            {
                try
                {
                    if (length > 0 && ReplayTransport.HasSingleVideoStart(_input.AsSpan(0, length)))
                    {
                        _decoder ??= Start();
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                        limit.CancelAfter(TimeSpan.FromSeconds(2));
                        using var stop = limit.Token.Register(Stop);
                        var read = _decoder.StandardOutput.BaseStream.ReadExactlyAsync(_output, limit.Token);
                        var write = WriteAndFlushAsync(_decoder.StandardInput.BaseStream, _input.AsMemory(0, length), limit.Token);
                        await Task.WhenAll(read.AsTask(), write);
                        limit.Token.ThrowIfCancellationRequested();
                        return _output;
                    }
                }
                catch (Exception e) when (!token.IsCancellationRequested &&
                    e is IOException or InvalidOperationException or OperationCanceledException) { }
                await DisposeAsync();
                _standalone = true;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            return await DecodeSingleFromPipeAsync(_input.AsMemory(0, length), timeout.Token);
        }

        private static async Task WriteAndFlushAsync(Stream stdin, ReadOnlyMemory<byte> data, CancellationToken token)
        {
            await stdin.WriteAsync(data, token);
            await stdin.FlushAsync(token);
        }

        private async Task<byte[]> DecodeSingleFromPipeAsync(ReadOnlyMemory<byte> mpegTs, CancellationToken token)
        {
            var info = CreateInfo();
            info.RedirectStandardInput = true;
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "pipe",
                "-threads", "1", "-filter_threads", "1", "-skip_frame", "nokey",
                "-f", "mpegts", "-i", "pipe:0", "-map", "0:v:0", "-an", "-sn", "-dn", "-frames:v", "1",
                "-vf", ace ? AceCrop : Crop, "-pix_fmt", "bgra", "-threads", "1", "-f", "rawvideo", "pipe:1" })
                info.ArgumentList.Add(arg);
            using var decoder = Launch(info);
            using var stop = token.Register(() =>
            {
                try { decoder.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
            });
            var errors = decoder.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                var write = WriteAndCloseAsync(decoder.StandardInput.BaseStream, mpegTs, token);
                var read = decoder.StandardOutput.BaseStream.ReadExactlyAsync(_output, token).AsTask();
                await Task.WhenAll(write, read);
                await decoder.WaitForExitAsync(token);
                token.ThrowIfCancellationRequested();
                if (decoder.ExitCode != 0) throw new InvalidDataException("No readable video frames.");
                return _output;
            }
            finally
            {
                try { if (!decoder.HasExited) decoder.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
                try
                {
                    using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await decoder.WaitForExitAsync(exitTimeout.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
                await errors;
            }
        }

        private static async Task WriteAndCloseAsync(Stream stdin, ReadOnlyMemory<byte> data, CancellationToken token)
        {
            try
            {
                await stdin.WriteAsync(data, token);
                await stdin.FlushAsync(token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or ObjectDisposedException) { }
            finally
            {
                try { stdin.Close(); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            }
        }

        private async Task<int> LoadAsync(string path, CancellationToken token)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            const int maxSegmentBytes = 67_108_864;
            if (stream.Length is < 188 or > maxSegmentBytes) return 0;
            int length = (int)stream.Length;
            if (_input.Length < length) _input = new byte[Math.Max(length, Math.Min(maxSegmentBytes, length * 2))];
            await stream.ReadExactlyAsync(_input.AsMemory(0, length), token);
            return length;
        }

        private Process Start()
        {
            var info = CreateInfo();
            info.RedirectStandardInput = true;
            foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error",
                "-protocol_whitelist", "pipe", "-threads", "1", "-filter_threads", "1",
                // The recorder writes no B frames. Do not wait for the next
                // segment to release this keyframe or estimate frame rate.
                "-flags", "+low_delay", "-fpsprobesize", "0", "-analyzeduration", "1", "-probesize", "8192", "-skip_frame", "nokey",
                "-f", "mpegts", "-i", "pipe:0", "-map", "0:v:0", "-an", "-sn", "-dn",
                "-vf", ace ? AceCrop : Crop, "-pix_fmt", "bgra", "-threads", "1", "-fps_mode", "passthrough",
                "-flush_packets", "1", "-f", "rawvideo", "pipe:1" })
                info.ArgumentList.Add(arg);
            var process = Launch(info);
            _errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            return process;
        }

        private void Stop()
        {
            try { _decoder?.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
        }

        public async ValueTask DisposeAsync()
        {
            if (_decoder is null) return;
            Stop();
            using var decoder = _decoder;
            _decoder = null;
            try
            {
                using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await decoder.WaitForExitAsync(exitTimeout.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
            await _errors;
        }
    }
}
