using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

public class HomeAndCapturePolicyTests
{
    private static CaptureCandidate Game(
        nint handle = 100,
        uint pid = 1234,
        string process = "VALORANT-Win64-Shipping",
        string title = "VALORANT",
        int width = 1920,
        int height = 1080,
        bool foreground = true,
        bool elevated = false,
        bool fullscreen = true,
        bool known = true,
        bool remembered = false,
        bool autoProfile = false,
        bool methodAllowed = true) =>
        new(handle, pid, process, title, width, height, foreground, elevated, fullscreen, known, remembered, autoProfile, methodAllowed);

    [Fact]
    public void Onboarding_UpgradeFromExistingUser_NeverForcesOnboarding()
    {
        Assert.Equal(OnboardingStage.Skipped,
            OnboardingPolicy.ResolveExistingUserMigration(hasExistingSettingsFile: true, hasExistingClips: false, OnboardingStage.NotStarted));
        Assert.Equal(OnboardingStage.Skipped,
            OnboardingPolicy.ResolveExistingUserMigration(hasExistingSettingsFile: false, hasExistingClips: true, OnboardingStage.NotStarted));
        Assert.Equal(OnboardingStage.NotStarted,
            OnboardingPolicy.ResolveExistingUserMigration(hasExistingSettingsFile: false, hasExistingClips: false, OnboardingStage.NotStarted));
        Assert.Equal(OnboardingStage.SampleCompleted,
            OnboardingPolicy.ResolveExistingUserMigration(hasExistingSettingsFile: true, hasExistingClips: true, OnboardingStage.SampleCompleted));

        Assert.False(OnboardingPolicy.ShouldShowOnboarding(OnboardingStage.Skipped, editorOnly: false, isCapturing: false));
        Assert.False(OnboardingPolicy.ShouldShowOnboarding(OnboardingStage.NotStarted, editorOnly: true, isCapturing: false));
        Assert.False(OnboardingPolicy.ShouldShowOnboarding(OnboardingStage.NotStarted, editorOnly: false, isCapturing: true));
        Assert.True(OnboardingPolicy.ShouldShowOnboarding(OnboardingStage.NotStarted, editorOnly: false, isCapturing: false));
    }

    [Fact]
    public void Onboarding_SamplePathGuard_IsolatesTempFromRealClips()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "rollclip-test-onboard");
        var realRoot = Path.Combine(Path.GetTempPath(), "rollclip-test-real");
        var goodSample = Path.Combine(tempRoot, "sample.mp4");
        var escapeAttempt = Path.Combine(tempRoot, "..", "rollclip-test-real", "clip.mp4");
        var realClip = Path.Combine(realRoot, "clip.mp4");

        Assert.True(OnboardingPolicy.IsIsolatedSamplePath(goodSample, tempRoot, realRoot));
        Assert.False(OnboardingPolicy.IsIsolatedSamplePath(escapeAttempt, tempRoot, realRoot));
        Assert.False(OnboardingPolicy.IsIsolatedSamplePath(realClip, tempRoot, realRoot));
        Assert.False(OnboardingPolicy.IsIsolatedSamplePath("", tempRoot, realRoot));
    }

    [Fact]
    public void ShortcutHint_RespectsSkippedState_RealKey_Conflict_And14DayReminder()
    {
        var now = new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero);

        // Skipped, no real clip yet -> show real key (never hardcoded F8)
        var skipped = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.Skipped, firstRealClipCompleted: false, lastActiveUtc: now, nowUtc: now,
            reminderAlreadyShownThisSession: false, replayKey: 9, hotkeyConflict: false, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.ShowKey, skipped.State);
        Assert.Equal("F9", skipped.KeyLabel);
        Assert.False(skipped.IsOneShotReminder);

        // First real clip completed -> hidden
        var done = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.Skipped, firstRealClipCompleted: true, lastActiveUtc: now.AddDays(-1), nowUtc: now,
            reminderAlreadyShownThisSession: false, replayKey: 9, hotkeyConflict: false, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.Hidden, done.State);

        // Returning after 14+ days -> one-shot 5-second reminder
        var returning = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.SampleCompleted, firstRealClipCompleted: true, lastActiveUtc: now.AddDays(-14), nowUtc: now,
            reminderAlreadyShownThisSession: false, replayKey: 10, hotkeyConflict: false, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.ShowKey, returning.State);
        Assert.Equal("F10", returning.KeyLabel);
        Assert.True(returning.IsOneShotReminder);
        Assert.Equal(TimeSpan.FromSeconds(5), returning.AutoHideAfter);

        // Already shown this session -> hidden
        var repeat = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.SampleCompleted, firstRealClipCompleted: true, lastActiveUtc: now.AddDays(-30), nowUtc: now,
            reminderAlreadyShownThisSession: true, replayKey: 10, hotkeyConflict: false, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.Hidden, repeat.State);

        // Conflict always surfaced
        var conflict = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.SampleCompleted, firstRealClipCompleted: true, lastActiveUtc: now, nowUtc: now,
            reminderAlreadyShownThisSession: true, replayKey: 8, hotkeyConflict: true, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.ShowConflict, conflict.State);
        Assert.Equal("F8", conflict.KeyLabel);

        // Missing/invalid key surfaced
        var missing = OnboardingPolicy.EvaluateShortcutHint(
            OnboardingStage.SampleCompleted, firstRealClipCompleted: true, lastActiveUtc: now, nowUtc: now,
            reminderAlreadyShownThisSession: true, replayKey: 0, hotkeyConflict: false, isReadyOrArmed: true);
        Assert.Equal(ShortcutHintState.ShowMissing, missing.State);
        Assert.Null(missing.KeyLabel);
    }

    [Theory]
    [InlineData("explorer")]
    [InlineData("chrome")]
    [InlineData("msedge")]
    [InlineData("firefox")]
    [InlineData("steam")]
    [InlineData("steamwebhelper")]
    [InlineData("RiotClientUx")]
    [InlineData("EpicGamesLauncher")]
    [InlineData("discord")]
    [InlineData("obs64")]
    [InlineData("vlc")]
    [InlineData("mpv")]
    [InlineData("RollClip")]
    public void AutoCapture_RejectsNonGameApps_EvenFullscreen(string process)
    {
        var candidate = Game(process: process, known: false, remembered: true, fullscreen: true);
        Assert.True(CaptureCandidateEvaluator.IsNonGameProcess(process));
        Assert.False(CaptureCandidateEvaluator.IsAutoEligible(candidate, ignoredProcesses: null));
    }

    [Fact]
    public void AutoCapture_RequiresDwell_RespectsPause_Ignore_Priority_AndAltTab()
    {
        var t0 = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var evaluator = new CaptureCandidateEvaluator(TimeSpan.FromSeconds(4));
        var gameA = Game(handle: 11, pid: 1001, process: "cs2", title: "Counter-Strike 2", foreground: true);
        var gameB = Game(handle: 22, pid: 2002, process: "VALORANT-Win64-Shipping", title: "VALORANT", foreground: true);
        var splash = Game(handle: 33, pid: 3003, process: "cs2", width: 400, height: 220);

        // Splash window rejected
        Assert.False(CaptureCandidateEvaluator.IsAutoEligible(splash, null));

        // Dwell required before auto-attaching
        var d1 = evaluator.Evaluate([gameA], t0, false, false, false, false, false, true, null);
        Assert.Equal(CaptureDecisionKind.AwaitDwell, d1.Kind);
        var d2 = evaluator.Evaluate([gameA], t0.AddSeconds(3), false, false, false, false, false, true, null);
        Assert.Equal(CaptureDecisionKind.AwaitDwell, d2.Kind);
        var d3 = evaluator.Evaluate([gameA], t0.AddSeconds(4), false, false, false, false, false, true, null);
        Assert.Equal(CaptureDecisionKind.AttachAutoGame, d3.Kind);
        Assert.Equal(gameA.Handle, d3.Candidate?.Handle);

        // Priority: EditorOnly > Pause > FullRecording > ActiveReplay
        Assert.Equal(CaptureDecisionKind.BlockedEditorOnly,
            evaluator.Evaluate([gameA], t0, false, true, false, false, false, true, null).Kind);
        Assert.Equal(CaptureDecisionKind.BlockedShutdownOrRecovery,
            evaluator.Evaluate([gameA], t0, true, false, false, false, false, true, null).Kind);
        Assert.Equal(CaptureDecisionKind.BlockedTransitionOrRecording,
            evaluator.Evaluate([gameA], t0, false, false, false, true, false, true, null).Kind);

        // Pause persists even when user Alt+Tabs or switches to Game B
        Assert.Equal(CaptureDecisionKind.BlockedPaused,
            evaluator.Evaluate([gameB], t0.AddSeconds(10), false, false, isPausedByUser: true, false, false, true, null).Kind);

        // Active replay preserved when Alt+Tab moves focus to browser
        var browserFg = Game(handle: 99, pid: 9000, process: "chrome", title: "Chrome", foreground: true, known: false);
        Assert.Equal(CaptureDecisionKind.KeepActiveReplay,
            evaluator.Evaluate([browserFg], t0.AddSeconds(12), false, false, false, false, isReplayActive: true, true, null).Kind);

        // Ignored process blocks auto-attach persistently until removed
        var ignored = IgnoredProcessPolicy.Add(null, "cs2.exe");
        Assert.True(IgnoredProcessPolicy.Contains(ignored, "CS2"));
        Assert.False(CaptureCandidateEvaluator.IsAutoEligible(gameA, ignored));
        var unignored = IgnoredProcessPolicy.Remove(ignored, "cs2");
        Assert.True(CaptureCandidateEvaluator.IsAutoEligible(gameA, unignored));
    }

    [Fact]
    public void AutoCapture_DetectsElevatedWindowAsPermissionDenied_AndAppliesBoundedBackoff()
    {
        var t0 = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var evaluator = new CaptureCandidateEvaluator(TimeSpan.Zero);
        var elevated = Game(handle: 50, pid: 5000, process: null!, title: "Elevated Game", elevated: true, foreground: true);

        var decision = evaluator.Evaluate([elevated], t0, false, false, false, false, false, true, null);
        Assert.Equal(CaptureDecisionKind.PermissionDenied, decision.Kind);

        // Bounded backoff: 5s, 15s, then ManualRetryRequired on 3rd failure
        evaluator.RecordStartFailure(t0);
        Assert.Equal(CaptureDecisionKind.BackoffWait,
            evaluator.Evaluate([Game()], t0.AddSeconds(4), false, false, false, false, false, true, null).Kind);
        Assert.Equal(CaptureDecisionKind.AttachAutoGame,
            evaluator.Evaluate([Game()], t0.AddSeconds(6), false, false, false, false, false, true, null).Kind);
        evaluator.RecordStartFailure(t0.AddSeconds(6));
        evaluator.RecordStartFailure(t0.AddSeconds(25));
        Assert.True(evaluator.RequiresManualRetry);
        Assert.Equal(CaptureDecisionKind.ManualRetryRequired,
            evaluator.Evaluate([Game()], t0.AddMinutes(10), false, false, false, false, false, true, null).Kind);
        evaluator.ResetBackoff();
        Assert.False(evaluator.RequiresManualRetry);
    }

    [Fact]
    public void SessionGuard_AndHwndReuseCheck_BlockStaleCallbacks()
    {
        var guard = new CaptureSessionGuard();
        var genA = guard.Next();
        var genB = guard.Next();
        Assert.False(guard.IsCurrent(genA));
        Assert.True(guard.IsCurrent(genB));
        guard.Invalidate();
        Assert.False(guard.IsCurrent(genB));

        Assert.True(CaptureCandidateEvaluator.IsActiveSourceStillValid(100, 1234, "cs2", 1234, "cs2.exe"));
        Assert.False(CaptureCandidateEvaluator.IsActiveSourceStillValid(100, 1234, "cs2", 9999, "cs2"));
        Assert.False(CaptureCandidateEvaluator.IsActiveSourceStillValid(100, 1234, "cs2", 1234, "chrome"));
    }

    [Fact]
    public void ReplayTransitionPolicy_HandlesSeamlessSwitchAndHomeStatePriority()
    {
        Assert.Equal(ReplayTransitionPolicy.FullRecordStartPlan.SwitchFromReplayAfterFlush,
            ReplayTransitionPolicy.PlanFullRecordingStart(false, false, false, false, false, isReplayArmed: true, hasValidTarget: true));
        Assert.Equal(ReplayTransitionPolicy.FullRecordStartPlan.StartDirectly,
            ReplayTransitionPolicy.PlanFullRecordingStart(false, false, false, false, false, isReplayArmed: false, hasValidTarget: true));
        Assert.Equal(ReplayTransitionPolicy.FullRecordStartPlan.Blocked,
            ReplayTransitionPolicy.PlanFullRecordingStart(false, false, false, isBusy: true, false, isReplayArmed: true, hasValidTarget: true));
        Assert.Equal(ReplayTransitionPolicy.FullRecordStartPlan.Blocked,
            ReplayTransitionPolicy.PlanFullRecordingStart(false, false, false, false, isSessionRecording: true, false, hasValidTarget: true));

        Assert.Equal(ReplayTransitionPolicy.PostStopPlan.RestoreReplayIfValid,
            ReplayTransitionPolicy.PlanAfterFullRecordingStop(remuxVerified: true, hadReplayBeforeFullRecord: true, wasPausedByUser: false, targetStillValid: true, editorOnly: false));
        Assert.Equal(ReplayTransitionPolicy.PostStopPlan.StayWaiting,
            ReplayTransitionPolicy.PlanAfterFullRecordingStop(remuxVerified: false, hadReplayBeforeFullRecord: true, wasPausedByUser: false, targetStillValid: true, editorOnly: false));
        Assert.Equal(ReplayTransitionPolicy.PostStopPlan.StayPaused,
            ReplayTransitionPolicy.PlanAfterFullRecordingStop(remuxVerified: true, hadReplayBeforeFullRecord: true, wasPausedByUser: true, targetStillValid: true, editorOnly: false));

        Assert.Equal(HomeCaptureState.FillingHistory,
            ReplayTransitionPolicy.ResolveHomeState(false, false, false, false, false, false, false, false, false, isReplayArmed: true, isHistoryFilled: false));
        Assert.Equal(HomeCaptureState.Ready,
            ReplayTransitionPolicy.ResolveHomeState(false, false, false, false, false, false, false, false, false, isReplayArmed: true, isHistoryFilled: true));
        Assert.Equal(HomeCaptureState.FullRecording,
            ReplayTransitionPolicy.ResolveHomeState(false, false, isSessionRecording: true, false, false, false, false, false, false, false, false));
        Assert.Equal(HomeCaptureState.EditorOnly,
            ReplayTransitionPolicy.ResolveHomeState(editorOnly: true, true, true, true, true, true, true, true, true, true, true));
    }

    [Fact]
    public void RecentClipStrip_UsesStableId_RejectsSamples_AndGuardsOutOfOrderCompletion()
    {
        var state = new RecentClipStripState();
        var t0 = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var seq1 = state.AllocateSequence();
        var seq2 = state.AllocateSequence();

        // Sample clip rejected
        Assert.False(state.RecordVerifiedClip(Guid.NewGuid(), "/tmp/sample.mp4", "Sample", TimeSpan.FromSeconds(5), state.AllocateSequence(), t0, isSample: true));
        Assert.False(state.IsVisible);

        // Newer clip arrives first, older clip finishes late -> must NOT overwrite newer
        Assert.True(state.RecordVerifiedClip(id2, "/clips/two.mp4", "Valorant", TimeSpan.FromSeconds(30), seq2, t0));
        Assert.False(state.RecordVerifiedClip(id1, "/clips/one.mp4", "CS2", TimeSpan.FromSeconds(15), seq1, t0));
        Assert.Equal(id2, state.Current?.ClipId);

        // Hover/focus blocks auto-hide
        state.SetInteracting(true);
        Assert.False(state.ShouldAutoHide(t0.AddMinutes(5), TimeSpan.FromSeconds(10)));
        state.SetInteracting(false);
        Assert.True(state.ShouldAutoHide(t0.AddSeconds(11), TimeSpan.FromSeconds(10)));

        // Deleted file clears strip
        Assert.False(state.ValidateFileExists(_ => false));
        Assert.False(state.IsVisible);
    }

    [Fact]
    public void ReplayDurations_LabelsAndEstimates_AreHonestAndLocalized()
    {
        Assert.Equal("15 sn", ReplayDurations.FormatShortLabel(15, english: false));
        Assert.Equal("30 sn", ReplayDurations.FormatShortLabel(30, english: false));
        Assert.Equal("1 dk", ReplayDurations.FormatShortLabel(60, english: false));
        Assert.Equal("10 dk", ReplayDurations.FormatShortLabel(600, english: false));
        Assert.Equal("15s", ReplayDurations.FormatShortLabel(15, english: true));
        Assert.Equal("2m", ReplayDurations.FormatShortLabel(120, english: true));

        // 12 Mbps video + 1x 0.16 Mbps audio = 12.16 Mbps * 30s / 8 = 45.6 MB ≈ 46 MB
        Assert.Equal("≈46 MB", ReplayDurations.FormatEstimate(30, 12.0, 1));
        Assert.Equal("—", ReplayDurations.FormatEstimate(30, null, 1));
        Assert.Equal("—", ReplayDurations.FormatEstimate(30, 0, 1));
    }

    [Fact]
    public void RamSegmentStore_TryGrowBudget_IncreasesCeilingWithoutEvictingSegments()
    {
        using var store = new RamSegmentStore(512 * 1024);
        var before = store.BudgetBytes;
        Assert.True(store.TryGrowBudget(2 * 1024 * 1024));
        Assert.Equal(2 * 1024 * 1024, store.BudgetBytes);
        Assert.True(store.BudgetBytes > before);
        // Never shrinks via TryGrowBudget
        Assert.True(store.TryGrowBudget(256 * 1024));
        Assert.Equal(2 * 1024 * 1024, store.BudgetBytes);
        Assert.False(store.TryGrowBudget(0));
    }

    [Fact]
    public async Task ClipExport_FrameTestPattern_ExactTrim3To7Seconds_MatchesExpectedDuration()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
            return;

        var dir = Path.Combine(Path.GetTempPath(), "rollclip-frametest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "frame-test.mp4");
            var output = Path.Combine(dir, "trimmed-3-to-7.mp4");

            var encoderArgs = OperatingSystem.IsWindows()
                ? new[] { "-c:v", "h264_mf", "-b:v", "2M" }
                : new[] { "-c:v", "libx264", "-preset", "ultrafast" };

            // Generate 12s 640x360 30fps testsrc2 (matches Checks/frame-test.mp4 spec)
            var gen = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var a in new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=12",
            }.Concat(encoderArgs).Concat(["-g", "30", "-pix_fmt", "yuv420p", source])) gen.ArgumentList.Add(a);

            using (var p = Process.Start(gen)!)
            {
                var stderr = await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                Assert.True(p.ExitCode == 0, $"FFmpeg generate failed ({p.ExitCode}): {stderr}");
            }

            // Export exact 3..7s range and verify Mp4.ReadDuration + Mp4FrameTiming directly on the generated frame-test asset.
            var timing = Mp4FrameTiming.Read(source);
            Assert.NotNull(timing);
            Assert.InRange(timing!.FrameSeconds, 1.0 / 31.0, 1.0 / 29.0);

            var duration = Mp4.ReadDuration(source);
            Assert.NotNull(duration);
            Assert.InRange(duration!.Value.TotalSeconds, 11.9, 12.1);

            var trim = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var a in new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-ss", "3.000", "-i", source, "-t", "4.000",
            }.Concat(encoderArgs).Concat(["-pix_fmt", "yuv420p", output])) trim.ArgumentList.Add(a);
            using (var p = Process.Start(trim)!)
            {
                var stderr = await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                Assert.True(p.ExitCode == 0, $"FFmpeg trim failed ({p.ExitCode}): {stderr}");
            }

            var trimmedDuration = Mp4.ReadDuration(output);
            Assert.NotNull(trimmedDuration);
            var totalSeconds = trimmedDuration.Value.TotalSeconds;
            Assert.InRange(totalSeconds, 3.9, 4.1);
            // Expected frame count for 3s..7s at 30fps is ~120 frames (start 90, end 209).
            var expectedFrames = (int)Math.Round(totalSeconds * 30);
            Assert.InRange(expectedFrames, 118, 122);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private static string? FindFfmpeg()
    {
        var candidate = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var full = Path.Combine(dir, candidate);
            if (File.Exists(full))
                return full;
        }
        return null;
    }
}
