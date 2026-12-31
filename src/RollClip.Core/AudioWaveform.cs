using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public sealed record WaveformData(float[] Peaks, double DurationSeconds, int SampleRate);

/// <summary>
/// Extracts compact normalized audio peak envelopes from local media via FFmpeg
/// and detects high-energy audio spikes (hype moments, reactions, explosions, clutches)
/// across any game without OCR or external libraries.
/// </summary>
public static class AudioWaveform
{
    public const int DefaultSampleRate = 8000;
    public const int MinBuckets = 16;
    public const int MaxBuckets = 512;
    public const double DefaultSensitivity = 2.6;
    public const double DefaultMinGapSeconds = 4.0;
    public const int DefaultMaxSpikes = 30;

    public static float[] ComputeEnvelope(ReadOnlySpan<short> pcm, int bucketCount)
    {
        bucketCount = Math.Clamp(bucketCount, MinBuckets, MaxBuckets);
        var peaks = new float[bucketCount];
        if (pcm.IsEmpty)
            return peaks;

        if (BloodEngine.IsActive)
        {
            var n = BloodNative.rcb_waveform_envelope(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pcm),
                (nuint)pcm.Length,
                bucketCount,
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(peaks.AsSpan()),
                (nuint)peaks.Length);
            if (n == bucketCount)
                return peaks;
        }

        // C# fallback (used only when ROLLCLIP_DISABLE_BLOOD=1 or native library is absent)
        var globalMax = 0f;
        for (var i = 0; i < bucketCount; i++)
        {
            var start = (int)((long)i * pcm.Length / bucketCount);
            var end = (int)((long)(i + 1) * pcm.Length / bucketCount);
            if (end <= start)
                end = Math.Min(pcm.Length, start + 1);

            var maxAbs = 0;
            double sumSquares = 0;
            var count = end - start;
            for (var s = start; s < end; s++)
            {
                var sample = pcm[s];
                var abs = sample == short.MinValue ? 32768 : Math.Abs(sample);
                if (abs > maxAbs)
                    maxAbs = abs;
                sumSquares += (double)abs * abs;
            }

            var peak = maxAbs / 32768f;
            var rms = count > 0 ? (float)(Math.Sqrt(sumSquares / count) / 32768.0) : 0f;
            // Blend RMS and peak so sustained excitement stands out while preserving sharp transients.
            var energy = peak * 0.45f + rms * 0.55f;
            peaks[i] = energy;
            if (energy > globalMax)
                globalMax = energy;
        }

        if (globalMax > 1e-4f)
        {
            for (var i = 0; i < peaks.Length; i++)
                peaks[i] = Math.Clamp(peaks[i] / globalMax, 0f, 1f);
        }
        else
        {
            Array.Clear(peaks);
        }

        return peaks;
    }

    /// <summary>
    /// Detects prominent audio spikes using median + MAD adaptive thresholding,
    /// returning sorted timestamps in seconds clamped within [startSeconds, endSeconds].
    /// </summary>
    public static double[] DetectSpikes(
        IReadOnlyList<float> peaks,
        double durationSeconds,
        double sensitivity = DefaultSensitivity,
        double minGapSeconds = DefaultMinGapSeconds,
        double startSeconds = 0,
        double? endSeconds = null,
        int maxMarkers = DefaultMaxSpikes)
    {
        if (peaks.Count == 0 || !double.IsFinite(durationSeconds) || durationSeconds <= 0 || maxMarkers <= 0)
            return [];

        if (BloodEngine.IsActive)
        {
            var arr = peaks as float[] ?? peaks.ToArray();
            var outSpikes = new double[maxMarkers];
            var n = BloodNative.rcb_waveform_detect_spikes(
                ref arr[0], (nuint)arr.Length,
                durationSeconds, sensitivity, minGapSeconds,
                startSeconds, endSeconds.HasValue, endSeconds ?? 0.0, maxMarkers,
                ref outSpikes[0], (nuint)outSpikes.Length);
            if (n >= 0 && n <= outSpikes.Length)
                return n == 0 ? [] : outSpikes[..(int)n];
        }

        // C# fallback
        var rangeStart = Math.Clamp(double.IsFinite(startSeconds) ? startSeconds : 0, 0, durationSeconds);
        var rangeEnd = endSeconds is { } rawEnd && double.IsFinite(rawEnd)
            ? Math.Clamp(rawEnd, rangeStart, durationSeconds)
            : durationSeconds;
        if (rangeEnd - rangeStart < 0.25)
            return [];

        var firstBucket = Math.Clamp((int)Math.Floor(rangeStart / durationSeconds * peaks.Count), 0, peaks.Count - 1);
        var lastBucket = Math.Clamp((int)Math.Ceiling(rangeEnd / durationSeconds * peaks.Count) - 1, firstBucket, peaks.Count - 1);
        var sliceCount = lastBucket - firstBucket + 1;
        if (sliceCount < 3)
            return [];

        var sorted = new float[sliceCount];
        var maxPeak = 0f;
        for (var i = 0; i < sliceCount; i++)
        {
            var value = Math.Clamp(peaks[firstBucket + i], 0f, 1f);
            sorted[i] = value;
            if (value > maxPeak)
                maxPeak = value;
        }

        // Ignore nearly silent tracks.
        if (maxPeak < 0.12f)
            return [];

        Array.Sort(sorted);
        var median = sorted[sliceCount / 2];

        var deviations = new float[sliceCount];
        for (var i = 0; i < sliceCount; i++)
            deviations[i] = Math.Abs(sorted[i] - median);
        Array.Sort(deviations);
        var mad = deviations[sliceCount / 2];

        // Scale MAD to Gaussian-equivalent sigma (1.4826) with a safe minimum spread.
        var sigma = Math.Max(mad * 1.4826, 0.045);
        var clampedSensitivity = Math.Clamp(double.IsFinite(sensitivity) ? sensitivity : DefaultSensitivity, 1.0, 6.0);
        var threshold = Math.Clamp(median + clampedSensitivity * sigma, Math.Max(0.28, median + 0.14), 0.96);
        var gap = Math.Clamp(double.IsFinite(minGapSeconds) ? minGapSeconds : DefaultMinGapSeconds, 0.5, 60.0);

        // Collect local maxima exceeding threshold, then greedily select strongest separated by minGapSeconds.
        var candidates = new List<(double Time, float Energy)>();
        for (var b = firstBucket; b <= lastBucket; b++)
        {
            var value = Math.Clamp(peaks[b], 0f, 1f);
            if (value < threshold)
                continue;
            var prev = b > firstBucket ? peaks[b - 1] : 0f;
            var next = b < lastBucket ? peaks[b + 1] : 0f;
            if (value < prev || value < next)
                continue;

            var time = Math.Clamp((b + 0.5) / peaks.Count * durationSeconds, rangeStart, rangeEnd);
            candidates.Add((Math.Round(time, 2), value));
        }

        candidates.Sort((a, b) => b.Energy.CompareTo(a.Energy));
        var chosen = new List<double>();
        foreach (var (time, _) in candidates)
        {
            if (chosen.Count >= maxMarkers)
                break;
            if (chosen.All(existing => Math.Abs(existing - time) >= gap))
                chosen.Add(time);
        }

        chosen.Sort();
        return chosen.ToArray();
    }

    public static async Task<WaveformData?> ExtractAsync(
        string ffmpeg,
        string mediaPath,
        int bucketCount,
        CancellationToken cancellationToken,
        int audioStreamIndex = 0,
        double? knownDurationSeconds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        ArgumentOutOfRangeException.ThrowIfNegative(audioStreamIndex);

        var fullPath = Path.GetFullPath(mediaPath);
        if (!File.Exists(fullPath) || ClipStore.HasSymbolicLinkAncestor(fullPath))
            return null;

        bucketCount = Math.Clamp(bucketCount, MinBuckets, MaxBuckets);
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-protocol_whitelist", "file", "-i", fullPath,
            "-vn", "-map", FormattableString.Invariant($"0:a:{audioStreamIndex}?"),
            "-ac", "1", "-ar", DefaultSampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "pipe:1"
        })
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info) ?? throw new IOException("Could not start audio waveform extractor.");
        if (OperatingSystem.IsWindows())
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        }

        using var kill = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        });

        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var accumulator = new StreamingAccumulator();
        var buffer = new byte[16_384];
        var carryByte = (byte)0;
        var hasCarry = false;
        var stdout = process.StandardOutput.BaseStream;

        try
        {
            int read;
            while ((read = await stdout.ReadAsync(buffer, cancellationToken)) > 0)
            {
                var offset = 0;
                if (hasCarry)
                {
                    var sample = BinaryPrimitives.ReadInt16LittleEndian([carryByte, buffer[0]]);
                    accumulator.AddSample(sample);
                    hasCarry = false;
                    offset = 1;
                }

                while (offset + 1 < read)
                {
                    var sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2));
                    accumulator.AddSample(sample);
                    offset += 2;
                }

                if (offset < read)
                {
                    carryByte = buffer[offset];
                    hasCarry = true;
                }
            }

            await process.WaitForExitAsync(cancellationToken);
            _ = await stderrTask;
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
            try
            {
                using var exitWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(exitWait.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
            try { await stderrTask; }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            throw;
        }

        if (process.ExitCode != 0 || accumulator.TotalSamples == 0)
            return null;

        var duration = knownDurationSeconds is { } known && double.IsFinite(known) && known > 0
            ? known
            : accumulator.TotalSamples / (double)DefaultSampleRate;
        var peaks = accumulator.Finish(bucketCount);
        return new WaveformData(peaks, duration, DefaultSampleRate);
    }

    /// <summary>
    /// Constant-memory streaming peak/RMS pyramid (~32 KiB) so even multi-hour sessions
    /// never allocate unbounded PCM arrays.
    /// </summary>
    internal sealed class StreamingAccumulator
    {
        private const int Capacity = 4096;
        private ulong _bloodHandle;
        private readonly float[] _slotPeak = new float[Capacity];
        private readonly double[] _slotSumSq = new double[Capacity];
        private int _slotCount;
        private int _samplesPerSlot = 1;
        private int _currentCount;
        private float _currentPeak;
        private double _currentSumSq;
        private readonly short[] _batchBuf = new short[256];
        private int _batchLen;

        public StreamingAccumulator()
        {
            if (BloodEngine.IsActive)
                _bloodHandle = BloodNative.rcb_wave_acc_create();
        }

        ~StreamingAccumulator()
        {
            var h = Interlocked.Exchange(ref _bloodHandle, 0);
            if (h != 0)
            {
                try { BloodNative.rcb_wave_acc_destroy(h); }
                catch { }
            }
        }

        public long TotalSamples { get; private set; }

        private void FlushBloodBatch()
        {
            if (_batchLen > 0 && _bloodHandle != 0)
            {
                BloodNative.rcb_wave_acc_feed_samples(_bloodHandle, ref _batchBuf[0], (nuint)_batchLen);
                _batchLen = 0;
            }
        }

        public void AddSample(short sample)
        {
            TotalSamples++;
            if (_bloodHandle != 0)
            {
                _batchBuf[_batchLen++] = sample;
                if (_batchLen == _batchBuf.Length)
                    FlushBloodBatch();
                return;
            }
            var abs = (sample == short.MinValue ? 32768 : Math.Abs(sample)) / 32768f;
            if (abs > _currentPeak)
                _currentPeak = abs;
            _currentSumSq += (double)abs * abs;
            _currentCount++;

            if (_currentCount >= _samplesPerSlot)
                CommitCurrentSlot();
        }

        public void AddSamples(ReadOnlySpan<short> samples)
        {
            if (_bloodHandle != 0 && !samples.IsEmpty)
            {
                FlushBloodBatch();
                TotalSamples += samples.Length;
                BloodNative.rcb_wave_acc_feed_samples(
                    _bloodHandle,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(samples),
                    (nuint)samples.Length);
                return;
            }
            for (var i = 0; i < samples.Length; i++)
                AddSample(samples[i]);
        }

        public float[] Finish(int bucketCount)
        {
            bucketCount = Math.Clamp(bucketCount, MinBuckets, MaxBuckets);
            var peaks = new float[bucketCount];
            if (TotalSamples == 0)
                return peaks;

            if (_bloodHandle != 0)
            {
                FlushBloodBatch();
                long total = 0;
                var n = BloodNative.rcb_wave_acc_finish(_bloodHandle, bucketCount, ref peaks[0], (nuint)peaks.Length, ref total, 1);
                if (n == bucketCount)
                    return peaks;
            }

            var totalSlots = _slotCount;
            var hasPartial = _currentCount > 0;
            var effectiveSlots = totalSlots + (hasPartial ? 1 : 0);
            if (effectiveSlots == 0)
                return peaks;

            var slotEnergies = new float[effectiveSlots];
            for (var i = 0; i < totalSlots; i++)
            {
                var rms = (float)Math.Sqrt(_slotSumSq[i] / _samplesPerSlot);
                slotEnergies[i] = _slotPeak[i] * 0.45f + rms * 0.55f;
            }
            if (hasPartial)
            {
                var rms = (float)Math.Sqrt(_currentSumSq / _currentCount);
                slotEnergies[totalSlots] = _currentPeak * 0.45f + rms * 0.55f;
            }

            var globalMax = 0f;
            for (var b = 0; b < bucketCount; b++)
            {
                var start = (int)((long)b * effectiveSlots / bucketCount);
                var end = (int)((long)(b + 1) * effectiveSlots / bucketCount);
                if (end <= start)
                    end = Math.Min(effectiveSlots, start + 1);

                var best = 0f;
                for (var s = start; s < end; s++)
                {
                    if (slotEnergies[s] > best)
                        best = slotEnergies[s];
                }
                peaks[b] = best;
                if (best > globalMax)
                    globalMax = best;
            }

            if (globalMax > 1e-4f)
            {
                for (var i = 0; i < peaks.Length; i++)
                    peaks[i] = Math.Clamp(peaks[i] / globalMax, 0f, 1f);
            }
            else
            {
                Array.Clear(peaks);
            }

            return peaks;
        }

        private void CommitCurrentSlot()
        {
            if (_slotCount >= Capacity)
                Compact();
            _slotPeak[_slotCount] = _currentPeak;
            _slotSumSq[_slotCount] = _currentSumSq;
            _slotCount++;
            _currentPeak = 0f;
            _currentSumSq = 0;
            _currentCount = 0;
        }

        private void Compact()
        {
            var half = _slotCount / 2;
            for (var i = 0; i < half; i++)
            {
                var a = i * 2;
                var b = a + 1;
                _slotPeak[i] = Math.Max(_slotPeak[a], _slotPeak[b]);
                _slotSumSq[i] = _slotSumSq[a] + _slotSumSq[b];
            }
            _slotCount = half;
            _samplesPerSlot *= 2;
        }
    }
}
