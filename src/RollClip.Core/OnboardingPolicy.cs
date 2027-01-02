namespace RollClip.Core;

public enum OnboardingStage
{
    NotStarted,
    Skipped,
    SampleCompleted
}

public enum ShortcutHintState
{
    Hidden,
    ShowKey,
    ShowConflict,
    ShowMissing
}

public sealed record ShortcutHintDecision(
    ShortcutHintState State,
    string? KeyLabel,
    bool IsOneShotReminder,
    TimeSpan? AutoHideAfter);

/// <summary>
/// Deterministic rules for single-scene onboarding, safe upgrade migration, shortcut hints,
/// and strict isolation of temporary sample clips from the real user library and clipboard/uploads.
/// </summary>
public static class OnboardingPolicy
{
    public static readonly TimeSpan ReminderAbsenceThreshold = TimeSpan.FromDays(14);
    public static readonly TimeSpan ReminderDuration = TimeSpan.FromSeconds(5);

    public static OnboardingStage ResolveExistingUserMigration(
        bool hasExistingSettingsFile,
        bool hasExistingClips,
        OnboardingStage savedStage)
    {
        if (savedStage != OnboardingStage.NotStarted)
            return savedStage;

        // Never force existing users updating RollClip into onboarding.
        return hasExistingSettingsFile || hasExistingClips
            ? OnboardingStage.Skipped
            : OnboardingStage.NotStarted;
    }

    public static bool ShouldShowOnboarding(
        OnboardingStage stage,
        bool editorOnly,
        bool isCapturing,
        bool suppressForAutomation = false)
    {
        if (suppressForAutomation || editorOnly || isCapturing)
            return false;
        return stage == OnboardingStage.NotStarted;
    }

    public static string? FormatKeyLabel(int replayKey) =>
        replayKey is >= 6 and <= 12 ? $"F{replayKey}" : null;

    public static ShortcutHintDecision EvaluateShortcutHint(
        OnboardingStage stage,
        bool firstRealClipCompleted,
        DateTimeOffset? lastActiveUtc,
        DateTimeOffset nowUtc,
        bool reminderAlreadyShownThisSession,
        int replayKey,
        bool hotkeyConflict,
        bool isReadyOrArmed)
    {
        var keyLabel = FormatKeyLabel(replayKey);
        if (keyLabel is null)
            return new(ShortcutHintState.ShowMissing, null, IsOneShotReminder: false, AutoHideAfter: null);

        if (hotkeyConflict)
            return new(ShortcutHintState.ShowConflict, keyLabel, IsOneShotReminder: false, AutoHideAfter: null);

        if (!isReadyOrArmed)
            return new(ShortcutHintState.Hidden, keyLabel, IsOneShotReminder: false, AutoHideAfter: null);

        // If the user skipped onboarding, show a quiet hint until their first real clip succeeds.
        if (stage == OnboardingStage.Skipped && !firstRealClipCompleted)
            return new(ShortcutHintState.ShowKey, keyLabel, IsOneShotReminder: false, AutoHideAfter: null);

        // One-shot 5-second reminder when returning after a long absence (>= 14 days).
        if (!reminderAlreadyShownThisSession &&
            lastActiveUtc is { } lastSeen &&
            nowUtc - lastSeen >= ReminderAbsenceThreshold)
        {
            return new(ShortcutHintState.ShowKey, keyLabel, IsOneShotReminder: true, AutoHideAfter: ReminderDuration);
        }

        return new(ShortcutHintState.Hidden, keyLabel, IsOneShotReminder: false, AutoHideAfter: null);
    }

    /// <summary>
    /// Ensures temporary onboarding sample clip operations stay strictly inside the dedicated temp folder
    /// and never touch the user's real clips archive.
    /// </summary>
    public static bool IsIsolatedSamplePath(string candidatePath, string onboardingTempRoot, string realClipsRoot)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) ||
            string.IsNullOrWhiteSpace(onboardingTempRoot) ||
            string.IsNullOrWhiteSpace(realClipsRoot))
            return false;

        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath);
            var fullTemp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(onboardingTempRoot))
                           + Path.DirectorySeparatorChar;
            var fullReal = Path.TrimEndingDirectorySeparator(Path.GetFullPath(realClipsRoot))
                         + Path.DirectorySeparatorChar;

            var comp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            var insideTemp = fullCandidate.StartsWith(fullTemp, comp);
            var insideReal = fullCandidate.StartsWith(fullReal, comp);
            return insideTemp && !insideReal;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
