namespace RollClip.Core;

public enum HomeCaptureState
{
    Waiting,
    Preparing,
    FillingHistory,
    Ready,
    Paused,
    FullRecording,
    Finalizing,
    SourceLost,
    PermissionDenied,
    HotkeyConflict,
    EditorOnly,
    Error
}

public enum AudioInputState
{
    Active,
    Muted,
    Disconnected,
    AccessDenied,
    NoDevice,
    PendingNextRecording
}

public enum CaptureDecisionKind
{
    None,
    BlockedEditorOnly,
    BlockedShutdownOrRecovery,
    BlockedPaused,
    BlockedTransitionOrRecording,
    KeepActiveReplay,
    AwaitDwell,
    AttachAutoGame,
    PermissionDenied,
    BackoffWait,
    ManualRetryRequired
}

public sealed record CaptureCandidate(
    nint Handle,
    uint ProcessId,
    string? ProcessName,
    string Title,
    int Width,
    int Height,
    bool IsForeground,
    bool IsElevatedInaccessible,
    bool IsFullscreen,
    bool IsKnownGame,
    bool IsRememberedGame,
    bool HasAutoStartProfile,
    bool IsManualMethodAllowed = true);

public sealed record CaptureDecision(
    CaptureDecisionKind Kind,
    CaptureCandidate? Candidate = null,
    string? NormalizedProcess = null,
    string? Reason = null);

/// <summary>
/// Monotonic generation token preventing stale async capture/status callbacks from overwriting newer sessions.
/// </summary>
public sealed class CaptureSessionGuard
{
    private long _generation;

    public long Current => Volatile.Read(ref _generation);

    public long Next() => Interlocked.Increment(ref _generation);

    public bool IsCurrent(long generation) => generation == Current;

    public void Invalidate() => Interlocked.Increment(ref _generation);
}

/// <summary>
/// Tracks process names persistently ignored by automatic game capture (manual capture remains allowed).
/// </summary>
public static class IgnoredProcessPolicy
{
    public static string Normalize(string? processName) => GameCatalog.NormalizeProcessName(processName);

    public static bool Contains(IEnumerable<string>? ignored, string? processName)
    {
        if (ignored is null)
            return false;
        var key = Normalize(processName);
        if (key.Length == 0)
            return false;
        foreach (var entry in ignored)
        {
            if (string.Equals(Normalize(entry), key, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string[] Add(IEnumerable<string>? existing, string? processName)
    {
        var key = Normalize(processName);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existing is not null)
        {
            foreach (var entry in existing)
            {
                var norm = Normalize(entry);
                if (norm.Length > 0)
                    set.Add(norm);
            }
        }
        if (key.Length > 0)
            set.Add(key);
        return set.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string[] Remove(IEnumerable<string>? existing, string? processName)
    {
        if (existing is null)
            return [];
        var key = Normalize(processName);
        return existing
            .Select(Normalize)
            .Where(entry => entry.Length > 0 && !string.Equals(entry, key, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

/// <summary>
/// Deterministic, pure evaluator enforcing strict auto-capture eligibility, priority, dwell stability,
/// Alt+Tab preservation, HWND reuse validation, and bounded retry backoff.
/// </summary>
public sealed class CaptureCandidateEvaluator
{
    public const int MinAutoWidth = 640;
    public const int MinAutoHeight = 360;
    public const int MaxAutoRetries = 3;

    public static readonly TimeSpan DefaultDwell = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30)
    ];

    private static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows shell & desktop
        "explorer", "dwm", "searchhost", "shellexperiencehost", "startmenuexperiencehost",
        "applicationframehost", "textinputhost", "taskmgr", "systemsettings", "lockapp",
        "logonui", "sihost", "ctfmon", "widgets", "gamebar", "xboxgamebar",
        // Browsers
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc",
        "chromium", "zen", "floorp", "waterfox",
        // Media players & streaming / fullscreen video
        "vlc", "mpv", "potplayer", "potplayermini", "potplayermini64", "mpc-hc", "mpc-hc64",
        "mpc-be", "mpc-be64", "wmplayer", "video.ui", "netflix", "spotify", "stremio",
        // Recording / overlays / launchers / chat / dev tools
        "rollclip", "clipbridge", "discord", "discordptb", "discordcanary", "slack", "teams",
        "obs", "obs64", "obs32", "streamlabs", "streamlabsobs", "sharex", "nvidia overlay",
        "nvcontainer", "geforceexperience", "amdow", "radeonsoftware", "ubisoftconnect",
        "upc", "eadesktop", "origin", "gogalaxy", "galaxyclient", "playnite",
        "code", "devenv", "rider64", "windowsterminal", "powershell", "pwsh", "cmd", "conhost",
        "notepad", "notepad++", "wt"
    };

    private (nint Handle, uint ProcessId, string Process)? _pendingCandidate;
    private DateTimeOffset _pendingSince;
    private int _consecutiveFailures;
    private DateTimeOffset? _nextRetryAtUtc;

    public TimeSpan DwellDuration { get; }

    public int ConsecutiveFailures => _consecutiveFailures;
    public DateTimeOffset? NextRetryAtUtc => _nextRetryAtUtc;
    public bool RequiresManualRetry => _consecutiveFailures >= MaxAutoRetries;

    public CaptureCandidateEvaluator(TimeSpan? dwellDuration = null)
    {
        DwellDuration = dwellDuration ?? DefaultDwell;
    }

    public static bool IsNonGameProcess(string? processName)
    {
        var norm = IgnoredProcessPolicy.Normalize(processName);
        if (norm.Length == 0)
            return true;
        return CaptureTargets.IsExcluded(norm) || NonGameProcesses.Contains(norm);
    }

    public static bool IsAutoEligible(CaptureCandidate candidate, IEnumerable<string>? ignoredProcesses)
    {
        if (candidate.Handle == 0 || candidate.ProcessId == 0)
            return false;
        if (candidate.IsElevatedInaccessible)
            return false;
        if (!candidate.IsManualMethodAllowed)
            return false;
        if (candidate.Width < MinAutoWidth || candidate.Height < MinAutoHeight)
            return false;
        var norm = IgnoredProcessPolicy.Normalize(candidate.ProcessName);
        if (norm.Length == 0 || IsNonGameProcess(norm))
            return false;
        if (IgnoredProcessPolicy.Contains(ignoredProcesses, norm))
            return false;

        // Require explicit game evidence: known game catalog, remembered game, or explicit per-game auto-start profile.
        // Plain fullscreen windows (video players, browsers, etc.) are never eligible on their own.
        return candidate.IsKnownGame || candidate.IsRememberedGame || candidate.HasAutoStartProfile;
    }

    public static bool IsActiveSourceStillValid(nint activeHandle, uint activePid, string? activeProcessName,
        uint currentPid, string? currentProcessName)
    {
        if (activeHandle == 0 || activePid == 0 || currentPid != activePid)
            return false;
        var expected = IgnoredProcessPolicy.Normalize(activeProcessName);
        var actual = IgnoredProcessPolicy.Normalize(currentProcessName);
        if (expected.Length > 0 && actual.Length > 0)
            return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        return true;
    }

    public void RecordStartFailure(DateTimeOffset nowUtc)
    {
        _consecutiveFailures++;
        _pendingCandidate = null;
        if (_consecutiveFailures < MaxAutoRetries)
        {
            var idx = Math.Clamp(_consecutiveFailures - 1, 0, BackoffSchedule.Length - 1);
            _nextRetryAtUtc = nowUtc + BackoffSchedule[idx];
        }
        else
        {
            _nextRetryAtUtc = null;
        }
    }

    public void ResetBackoff()
    {
        _consecutiveFailures = 0;
        _nextRetryAtUtc = null;
    }

    public void ClearPending() => _pendingCandidate = null;

    public CaptureDecision Evaluate(
        IReadOnlyList<CaptureCandidate> candidates,
        DateTimeOffset nowUtc,
        bool isShuttingDownOrRecovering,
        bool isEditorOnly,
        bool isPausedByUser,
        bool isFullRecordingOrTransitioning,
        bool isReplayActive,
        bool autoCaptureEnabled,
        IEnumerable<string>? ignoredProcesses)
    {
        // Priority 1: shutdown, recovery, Editor-only
        if (isShuttingDownOrRecovering)
            return new(CaptureDecisionKind.BlockedShutdownOrRecovery);
        if (isEditorOnly)
            return new(CaptureDecisionKind.BlockedEditorOnly);

        // Priority 2: active full recording or mode transition
        if (isFullRecordingOrTransitioning)
            return new(CaptureDecisionKind.BlockedTransitionOrRecording);

        // Priority 3: user pause persists across Alt+Tab and game switches until explicit resume
        if (isPausedByUser)
        {
            _pendingCandidate = null;
            return new(CaptureDecisionKind.BlockedPaused);
        }

        // Priority 4: keep active replay session intact across Alt+Tab focus loss
        if (isReplayActive)
        {
            _pendingCandidate = null;
            return new(CaptureDecisionKind.KeepActiveReplay);
        }

        if (!autoCaptureEnabled)
        {
            _pendingCandidate = null;
            return new(CaptureDecisionKind.None);
        }

        // Priority 5: bounded backoff on repeated automatic failures
        if (_consecutiveFailures >= MaxAutoRetries)
            return new(CaptureDecisionKind.ManualRetryRequired);
        if (_nextRetryAtUtc is { } retryAt && nowUtc < retryAt)
            return new(CaptureDecisionKind.BackoffWait);

        // Prefer foreground verified game, then any verified non-ignored game window.
        var match = candidates.FirstOrDefault(c => c.IsForeground && IsAutoEligible(c, ignoredProcesses))
                    ?? candidates.FirstOrDefault(c => IsAutoEligible(c, ignoredProcesses));

        if (match is null)
        {
            _pendingCandidate = null;
            var blockedElevated = candidates.FirstOrDefault(c =>
                c.IsElevatedInaccessible && c.IsForeground && c.Width >= MinAutoWidth && c.Height >= MinAutoHeight);
            if (blockedElevated is not null)
                return new(CaptureDecisionKind.PermissionDenied, blockedElevated, Reason: "elevated_window");
            return new(CaptureDecisionKind.None);
        }

        var normalized = IgnoredProcessPolicy.Normalize(match.ProcessName);
        var identity = (match.Handle, match.ProcessId, normalized);
        if (_pendingCandidate is not { } pending || pending != identity)
        {
            _pendingCandidate = identity;
            _pendingSince = nowUtc;
            if (DwellDuration > TimeSpan.Zero)
                return new(CaptureDecisionKind.AwaitDwell, match, normalized, "dwell");
        }

        if (nowUtc - _pendingSince < DwellDuration)
            return new(CaptureDecisionKind.AwaitDwell, match, normalized, "dwell");

        _pendingCandidate = null;
        return new(CaptureDecisionKind.AttachAutoGame, match, normalized);
    }
}

/// <summary>
/// Safe transition decisions for Replay <-> Full Recording handoff without double encoders or dropped clips.
/// </summary>
public static class ReplayTransitionPolicy
{
    public enum FullRecordStartPlan
    {
        Blocked,
        StartDirectly,
        SwitchFromReplayAfterFlush
    }

    public enum PostStopPlan
    {
        StayWaiting,
        RestoreReplayIfValid,
        StayPaused
    }

    public static FullRecordStartPlan PlanFullRecordingStart(
        bool editorOnly,
        bool isRecovering,
        bool isFinalizing,
        bool isBusy,
        bool isSessionRecording,
        bool isReplayArmed,
        bool hasValidTarget)
    {
        if (editorOnly || isRecovering || isFinalizing || isBusy || isSessionRecording || !hasValidTarget)
            return FullRecordStartPlan.Blocked;
        return isReplayArmed
            ? FullRecordStartPlan.SwitchFromReplayAfterFlush
            : FullRecordStartPlan.StartDirectly;
    }

    public static PostStopPlan PlanAfterFullRecordingStop(
        bool remuxVerified,
        bool hadReplayBeforeFullRecord,
        bool wasPausedByUser,
        bool targetStillValid,
        bool editorOnly)
    {
        if (editorOnly || !remuxVerified)
            return PostStopPlan.StayWaiting;
        if (wasPausedByUser)
            return PostStopPlan.StayPaused;
        return hadReplayBeforeFullRecord && targetStillValid
            ? PostStopPlan.RestoreReplayIfValid
            : PostStopPlan.StayWaiting;
    }

    public static HomeCaptureState ResolveHomeState(
        bool editorOnly,
        bool isFinalizing,
        bool isSessionRecording,
        bool isPreparing,
        bool isPausedByUser,
        bool sourceLost,
        bool permissionDenied,
        bool hasError,
        bool hotkeyConflict,
        bool isReplayArmed,
        bool isHistoryFilled)
    {
        if (editorOnly) return HomeCaptureState.EditorOnly;
        if (isFinalizing) return HomeCaptureState.Finalizing;
        if (isSessionRecording) return HomeCaptureState.FullRecording;
        if (isPreparing) return HomeCaptureState.Preparing;
        if (isPausedByUser) return HomeCaptureState.Paused;
        if (sourceLost) return HomeCaptureState.SourceLost;
        if (permissionDenied) return HomeCaptureState.PermissionDenied;
        if (hasError) return HomeCaptureState.Error;
        if (isReplayArmed)
        {
            if (hotkeyConflict) return HomeCaptureState.HotkeyConflict;
            return isHistoryFilled ? HomeCaptureState.Ready : HomeCaptureState.FillingHistory;
        }
        if (hotkeyConflict) return HomeCaptureState.HotkeyConflict;
        return HomeCaptureState.Waiting;
    }
}
