using System.Globalization;

namespace RollClip.Core;

public enum ReplayBufferMode { Auto, Ram, Disk }

public enum ReplayBufferStorage { Disk, Ram, DiskFallback }

public enum ReplayBufferReason
{
    FitsRam,
    RamChosen,
    DiskChosen,
    OverBudget,
    LowMemory,
    MemoryPressureFallback
}

public sealed record ReplayBufferSettings(ReplayBufferMode Mode = ReplayBufferMode.Auto, int? ManualRamLimitMb = null)
{
    public const int MinManualRamLimitMb = 256;
    public const int MaxManualRamLimitMb = 16384;

    public static ReplayBufferSettings Default { get; } = new();

    public ReplayBufferSettings Normalize()
    {
        var mode = Enum.IsDefined(Mode) ? Mode : ReplayBufferMode.Auto;
        int? manual = ManualRamLimitMb is { } mb
            ? Math.Clamp(mb, MinManualRamLimitMb, MaxManualRamLimitMb)
            : null;
        return new ReplayBufferSettings(mode, manual);
    }
}

public sealed record ReplayBufferPlan(
    ReplayBufferStorage Storage,
    ReplayBufferReason Reason,
    long EstimatedBytes,
    long BudgetBytes,
    int RetentionSeconds,
    bool ExceedsBudget)
{
    public bool UsesRam => Storage == ReplayBufferStorage.Ram;
}

public sealed record ReplayBufferNotice(
    ReplayBufferStorage Storage,
    ReplayBufferReason Reason,
    long BudgetBytes,
    long BytesInUse);

public static class ReplayBufferPlanner
{
    public const long DefaultFallbackBudgetBytes = 2048L << 20;
    public const long AutoMaxDynamicBudgetBytes = 4096L << 20;
    public const double DynamicRamShare = 0.20;
    public const double SafetyFloorShare = 0.10;
    public const long SafetyFloorMinBytes = 1536L << 20;
    public const long SafetyFloorMaxBytes = 3072L << 20;
    public const long AutoMinTotalPhysicalBytes = 12L << 30;
    public const long AutoGameHeadroomBytes = 2048L << 20;
    public const long SoftPressureMarginBytes = 512L << 20;
    public const long MinimumUsableRamBudgetBytes = 64L << 20;
    public const double ContainerOverhead = 1.15;
    public const int AudioTrackBitsPerSecond = 160_000;

    public static long SafetyFloorBytes(long totalPhysicalBytes)
    {
        if (BloodEngine.IsActive)
            return BloodNative.rcb_policy_safety_floor(totalPhysicalBytes);
        if (totalPhysicalBytes <= 0)
            return SafetyFloorMinBytes;
        return Math.Clamp((long)(totalPhysicalBytes * SafetyFloorShare), SafetyFloorMinBytes, SafetyFloorMaxBytes);
    }

    public static long ConfiguredBudgetBytes(ReplayBufferSettings? settings, SystemMemorySnapshot? memory)
    {
        var normalized = (settings ?? ReplayBufferSettings.Default).Normalize();
        if (BloodEngine.IsActive)
        {
            var hasMem = memory is { IsValid: true };
            var snapVal = memory.GetValueOrDefault();
            return BloodNative.rcb_policy_configured_budget(
                normalized.ManualRamLimitMb.HasValue,
                normalized.ManualRamLimitMb ?? 0,
                hasMem,
                snapVal.TotalPhysicalBytes,
                snapVal.AvailablePhysicalBytes);
        }
        if (normalized.ManualRamLimitMb is { } manualMb)
            return (long)manualMb << 20;
        if (memory is not { IsValid: true } snap)
            return DefaultFallbackBudgetBytes;
        var shareBytes = (long)(snap.TotalPhysicalBytes * DynamicRamShare);
        return Math.Clamp(shareBytes, (long)ReplayBufferSettings.MinManualRamLimitMb << 20, AutoMaxDynamicBudgetBytes);
    }

    public static double EstimatedBytesPerSecond(int videoMbps, int audioTracks)
    {
        if (BloodEngine.IsActive)
            return BloodNative.rcb_policy_estimated_bps(videoMbps, audioTracks);
        var videoBits = Math.Max(1, videoMbps) * 1_000_000d;
        var audioBits = Math.Max(0, audioTracks) * (double)AudioTrackBitsPerSecond;
        return (videoBits + audioBits) / 8d * ContainerOverhead;
    }

    /// <summary>
    /// Estimates compressed bitstream memory for <paramref name="retentionSeconds"/> of MPEG-TS segments
    /// (plus the active open segment, 1 s slack, and average half-block pooling tail per segment).
    /// Raw uncompressed frames are never stored in the replay buffer.
    /// </summary>
    public static long EstimateRingBytes(
        int retentionSeconds,
        int videoMbps,
        int audioTracks,
        int blockSize = PooledBlockAllocator.DefaultBlockSize)
    {
        if (BloodEngine.IsActive)
            return BloodNative.rcb_policy_estimate_ring_bytes(retentionSeconds, videoMbps, audioTracks, blockSize);
        var seconds = Math.Max(1, retentionSeconds) + 2;
        var payload = (long)Math.Ceiling(seconds * EstimatedBytesPerSecond(videoMbps, audioTracks));
        var blockOverhead = seconds * (Math.Max(188, blockSize) / 2L);
        return payload + blockOverhead;
    }

    public static ReplayBufferPlan Plan(
        ReplayBufferSettings? settings,
        int retentionSeconds,
        int videoMbps,
        int audioTracks,
        SystemMemorySnapshot? memory,
        int blockSize = PooledBlockAllocator.DefaultBlockSize)
    {
        var normalized = (settings ?? ReplayBufferSettings.Default).Normalize();
        if (BloodEngine.IsActive)
        {
            var hasMem = memory is { IsValid: true };
            var snapVal = memory.GetValueOrDefault();
            Span<long> outBuf = stackalloc long[6];
            if (BloodNative.rcb_policy_plan(
                    (int)normalized.Mode,
                    normalized.ManualRamLimitMb.HasValue,
                    normalized.ManualRamLimitMb ?? 0,
                    retentionSeconds,
                    videoMbps,
                    audioTracks,
                    hasMem,
                    snapVal.TotalPhysicalBytes,
                    snapVal.AvailablePhysicalBytes,
                    blockSize,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(outBuf),
                    6) == 1)
            {
                return new ReplayBufferPlan(
                    (ReplayBufferStorage)outBuf[0],
                    (ReplayBufferReason)outBuf[1],
                    outBuf[2],
                    outBuf[3],
                    (int)outBuf[4],
                    outBuf[5] != 0);
            }
        }

        // C# fallback
        var retention = Math.Max(1, retentionSeconds);
        var estimate = EstimateRingBytes(retention, videoMbps, audioTracks, blockSize);
        if (normalized.Mode == ReplayBufferMode.Disk)
            return new(ReplayBufferStorage.Disk, ReplayBufferReason.DiskChosen, estimate, 0, retention, false);

        var configuredBudget = ConfiguredBudgetBytes(normalized, memory);
        var availableRoom = memory is { IsValid: true } snap
            ? Math.Max(0L, snap.AvailablePhysicalBytes - SafetyFloorBytes(snap.TotalPhysicalBytes))
            : long.MaxValue;

        if (normalized.Mode == ReplayBufferMode.Auto)
        {
            if (memory is { IsValid: true } autoSnap)
            {
                if (autoSnap.TotalPhysicalBytes < AutoMinTotalPhysicalBytes ||
                    availableRoom < estimate + AutoGameHeadroomBytes)
                    return new(ReplayBufferStorage.Disk, ReplayBufferReason.LowMemory, estimate, configuredBudget, retention, false);
            }
            if (estimate > configuredBudget)
                return new(ReplayBufferStorage.Disk, ReplayBufferReason.OverBudget, estimate, configuredBudget, retention, true);

            var budget = Math.Max(MinimumUsableRamBudgetBytes, Math.Min(configuredBudget, availableRoom));
            return new(ReplayBufferStorage.Ram, ReplayBufferReason.FitsRam, estimate, budget, retention, false);
        }

        var ramBudget = Math.Min(configuredBudget, availableRoom);
        if (ramBudget < MinimumUsableRamBudgetBytes)
            return new(ReplayBufferStorage.DiskFallback, ReplayBufferReason.LowMemory, estimate, configuredBudget, retention, true);

        return new(ReplayBufferStorage.Ram, ReplayBufferReason.RamChosen, estimate, ramBudget, retention, estimate > ramBudget);
    }

    public static string FormatBytes(long bytes, bool english)
    {
        var value = Math.Max(0L, bytes);
        var culture = english ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("tr-TR");
        if (value >= 1L << 30)
            return (value / (double)(1L << 30)).ToString("0.#", culture) + " GB";
        return Math.Max(1, (long)Math.Round(value / (double)(1L << 20))).ToString(culture) + " MB";
    }

    public static string DescribePlan(
        ReplayBufferPlan plan,
        ReplayBufferSettings? settings,
        int videoMbps,
        SystemMemorySnapshot? memory,
        bool english)
    {
        var normalized = (settings ?? ReplayBufferSettings.Default).Normalize();
        var est = FormatBytes(plan.EstimatedBytes, english);
        var capLabel = normalized.ManualRamLimitMb is { } manualMb
            ? FormatBytes((long)manualMb << 20, english)
            : FormatBytes(ConfiguredBudgetBytes(normalized, memory), english);
        var capKind = normalized.ManualRamLimitMb.HasValue
            ? (english ? "Manual RAM cap" : "Manuel RAM sınırı")
            : (english ? "Dynamic RAM cap" : "Dinamik RAM sınırı");

        if (normalized.Mode == ReplayBufferMode.Disk)
        {
            return english
                ? $"Estimated buffer: ~{est} ({plan.RetentionSeconds}s · {videoMbps} Mbps) · Disk mode writes temporary segments to cache."
                : $"Tahmini tampon: ~{est} ({plan.RetentionSeconds} sn · {videoMbps} Mbps) · Disk modu geçici parçaları önbelleğe yazar.";
        }

        var outcome = (plan.Storage, plan.Reason, plan.ExceedsBudget) switch
        {
            (ReplayBufferStorage.Ram, ReplayBufferReason.FitsRam, _) => english
                ? $"Auto selects RAM (zero temp disk writes)."
                : $"Otomatik mod RAM seçer (sıfır geçici disk yazma).",
            (ReplayBufferStorage.Ram, ReplayBufferReason.RamChosen, true) => english
                ? $"RAM mode active; older segments evict early to stay under the {FormatBytes(plan.BudgetBytes, true)} cap."
                : $"RAM modu aktif; {FormatBytes(plan.BudgetBytes, false)} sınırında kalmak için eski parçalar erken temizlenir.",
            (ReplayBufferStorage.Ram, ReplayBufferReason.RamChosen, false) => english
                ? "RAM mode active (zero temp disk writes; safe disk fallback under memory pressure)."
                : "RAM modu aktif (sıfır geçici disk yazma; bellek baskısında güvenli disk geçişi).",
            (_, ReplayBufferReason.OverBudget, _) => english
                ? "Auto selects Disk because estimated size exceeds the RAM cap."
                : "Tahmini boyut RAM sınırını aştığı için Otomatik mod Disk seçer.",
            (_, ReplayBufferReason.LowMemory, _) when normalized.Mode == ReplayBufferMode.Ram => english
                ? "Available RAM is below the safety floor — capture will fall back to Disk."
                : "Kullanılabilir RAM güvenlik sınırının altında — kayıt güvenli şekilde Disk'e geçer.",
            _ => english
                ? "Auto selects Disk to preserve free RAM for games."
                : "Oyunlar için boş RAM korumak amacıyla Otomatik mod Disk seçer."
        };

        return english
            ? $"Estimated compressed buffer: ~{est} ({plan.RetentionSeconds}s · {videoMbps} Mbps) · {capKind}: {capLabel}. {outcome}"
            : $"Tahmini sıkıştırılmış tampon: ~{est} ({plan.RetentionSeconds} sn · {videoMbps} Mbps) · {capKind}: {capLabel}. {outcome}";
    }

    public static string DescribeFallback(ReplayBufferReason reason, bool english) => reason switch
    {
        ReplayBufferReason.MemoryPressureFallback => english
            ? "Memory pressure detected — replay buffer safely switched to disk without stopping capture."
            : "Bellek baskısı algılandı — kayıt durdurulmadan tampon güvenli şekilde diske aktarıldı.",
        ReplayBufferReason.LowMemory => english
            ? "Free RAM was below the safety floor — started replay buffer on disk."
            : "Boş RAM güvenlik sınırının altındaydı — kayıt tamponu diskte başlatıldı.",
        ReplayBufferReason.OverBudget => english
            ? "Estimated replay size exceeded the RAM limit — using disk buffer."
            : "Tahmini kayıt boyutu RAM sınırını aştı — disk tamponu kullanılıyor.",
        _ => english
            ? "Replay buffer switched to disk."
            : "Kayıt tamponu diske geçti."
    };
}
