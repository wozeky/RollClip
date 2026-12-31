using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RollClip.Core;

/// <summary>
/// Runtime bridge status for the RollClip Blood Edition native core library
/// (<c>rollclip_blood.dll</c> on Windows x64, <c>librollclip_blood.so</c> on Linux x64).
/// </summary>
public static class BloodEngine
{
    public const uint ExpectedAbiVersion = 1u;

    private static readonly object InitLock = new();
    private static readonly AsyncLocal<bool> ForceFallback = new();
    private static bool _initialized;
    private static bool _active;
    private static string _engineInfo = "Blood Native Core unavailable (C# fallback active)";
    private static string _loadedPath = "";
    private static string _fallbackReason = "";

    private sealed class FallbackScope(bool previous) : IDisposable
    {
        public void Dispose() => ForceFallback.Value = previous;
    }

    internal static IDisposable ForceFallbackForTesting()
    {
        var prev = ForceFallback.Value;
        ForceFallback.Value = true;
        return new FallbackScope(prev);
    }

    public static IReadOnlyList<string> ActiveSubsystems { get; } = new ReadOnlyCollection<string>(
    [
        "RamSegmentStore (PooledBlockAllocator + RefCounted Pins + Atomic File Flush)",
        "MpegTsSegmenter (PAT/PMT + RAI + H.264/HEVC/MPEG-2 NAL + 33-bit PTS)",
        "AudioWaveform (ComputeEnvelope + DetectSpikes + StreamingAccumulator)",
        "ReplayBufferPlanner (Budget + Safety Floor + Adaptive Pressure Classifier)",
        "RecordingFormat & CapturePipeline (WGC/DXGI/GDI Attempt Builder)",
        "Mp4 & Mp4FrameTiming & Fragmented MP4 Recovery Scanner",
        "ClipTimeline, ClipExport & ClipMerge Core Rules",
        "ClipStore Atomic Persistence & SessionRecorder Progress Parser",
        "Multi-worker std.tasks.PoolTasks & Native FFmpeg Probe"
    ]);

    public static bool IsActive
    {
        get
        {
            if (ForceFallback.Value)
                return false;
            EnsureInitialized();
            return _active;
        }
    }

    public static string EngineInfo
    {
        get
        {
            EnsureInitialized();
            return _engineInfo;
        }
    }

    public static string LoadedLibraryPath
    {
        get
        {
            EnsureInitialized();
            return _loadedPath;
        }
    }

    public static string FallbackReason
    {
        get
        {
            EnsureInitialized();
            return _fallbackReason;
        }
    }

    public static string RuntimeDescription => IsActive
        ? $"{_engineInfo} [{Path.GetFileName(_loadedPath)}]"
        : $"C# Fallback ({(_fallbackReason.Length > 0 ? _fallbackReason : "native library not loaded")})";

    public static int LastTrapCode()
    {
        if (!IsActive) return 0;
        try { return BloodNative.blood_last_trap_code(); }
        catch { return 0; }
    }

    public static string LastTrapMessage()
    {
        if (!IsActive) return "";
        try
        {
            var ptr = BloodNative.blood_last_trap_msg();
            return ptr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
        }
        catch { return ""; }
    }

    public static double ParallelEnvelopeChecksum(ReadOnlySpan<float> values)
    {
        if (!IsActive || values.IsEmpty)
            return 0;
        return BloodNative.rcb_parallel_envelope_checksum(
            ref MemoryMarshal.GetReference(values),
            (nuint)values.Length);
    }

    public static string? ProbeFfmpegVersion(string ffmpegPath)
    {
        if (!IsActive || string.IsNullOrWhiteSpace(ffmpegPath))
            return null;
        var pathBytes = Encoding.UTF8.GetBytes(ffmpegPath);
        var buf = new byte[512];
        var len = BloodNative.rcb_ffmpeg_probe_version(
            ref MemoryMarshal.GetReference(pathBytes.AsSpan()), (nuint)pathBytes.Length,
            ref MemoryMarshal.GetReference(buf.AsSpan()), (nuint)buf.Length);
        if (len <= 0)
            return null;
        if (len > buf.Length)
        {
            buf = new byte[len];
            len = BloodNative.rcb_ffmpeg_probe_version(
                ref MemoryMarshal.GetReference(pathBytes.AsSpan()), (nuint)pathBytes.Length,
                ref MemoryMarshal.GetReference(buf.AsSpan()), (nuint)buf.Length);
            if (len <= 0)
                return null;
        }
        return Encoding.UTF8.GetString(buf, 0, (int)Math.Min(len, buf.Length));
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            InitializeLocked();
            _initialized = true;
        }
    }

    private static void InitializeLocked()
    {
        var disabled = Environment.GetEnvironmentVariable("ROLLCLIP_DISABLE_BLOOD");
        if (disabled is "1" or "true" or "TRUE")
        {
            _fallbackReason = "ROLLCLIP_DISABLE_BLOOD=1";
            return;
        }

        var libName = OperatingSystem.IsWindows() ? "rollclip_blood.dll" : "librollclip_blood.so";
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, libName),
            Path.Combine(AppContext.BaseDirectory, "native", libName)
        };

        var foundPath = "";
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out _))
            {
                foundPath = candidate;
                break;
            }
        }

        if (foundPath.Length == 0 && NativeLibrary.TryLoad(libName, out _))
            foundPath = libName;

        if (foundPath.Length == 0)
        {
            _fallbackReason = $"{libName} not found next to executable";
            return;
        }

        try
        {
            var abi = BloodNative.rcb_abi_version();
            if (abi != ExpectedAbiVersion)
            {
                _fallbackReason = $"ABI mismatch: expected {ExpectedAbiVersion}, got {abi}";
                return;
            }

            var buf = new byte[256];
            var n = BloodNative.rcb_engine_info(ref MemoryMarshal.GetReference(buf.AsSpan()), (nuint)buf.Length);
            if (n > 0 && n <= buf.Length)
                _engineInfo = Encoding.UTF8.GetString(buf, 0, n);
            else
                _engineInfo = "Blood Native Core (ABI v1)";

            _loadedPath = foundPath;
            _active = true;
            _fallbackReason = "";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _fallbackReason = ex.Message;
            _active = false;
        }
    }
}
