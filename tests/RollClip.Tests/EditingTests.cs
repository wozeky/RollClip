using RollClip.Core;

namespace RollClip.Tests;

public sealed class EditingTests
{
    [Theory]
    [InlineData(0L, false, null)]
    [InlineData(0L, true, ClipExport.DiscordBytes)]
    [InlineData(10_000_000L, true, 10_000_000L)]
    [InlineData(50_000_000L, true, ClipExport.DiscordBytes)]
    [InlineData(50_000_000L, false, 50_000_000L)]
    public void OriginalQualityDoesNotSetAZeroByteUploadLimit(long preset, bool webhook, long? expected)
    {
        Assert.Equal(expected, ClipExport.ShareLimit(preset, webhook));
    }

    [Theory]
    [InlineData("0,25", "1.75")]
    [InlineData("0.25", "1,75")]
    public void TrimAcceptsBothDecimalSeparators(string from, string to)
    {
        Assert.True(ClipRange.TryRead(from, to, 2, out var start, out var end));
        Assert.Equal(0.25, start);
        Assert.Equal(1.75, end);
    }

    [Theory]
    [InlineData("1.2,3", "2")]
    [InlineData("NaN", "1")]
    [InlineData("0", "Infinity")]
    [InlineData("-1", "2")]
    [InlineData("0", "2.01")]
    [InlineData("1.8", "2")]
    public void TrimRejectsInvalidTimes(string from, string to)
    {
        Assert.False(ClipRange.TryRead(from, to, 2, out _, out _));
    }

    [Fact]
    public void TrimClampsRoundedEndBeforeCheckingMinimumDuration()
    {
        Assert.True(ClipRange.TryRead("0", "2", 1.9999, out _, out var end));
        Assert.Equal(1.9999, end);
        Assert.False(ClipRange.TryRead("1.75", "2", 1.9999, out _, out _));
    }

    [Fact]
    public void VerifiedBackupClearsOldPendingFolderEvenWhenFileAlreadyExists()
    {
        var now = DateTimeOffset.UtcNow;
        var clip = new Clip(Guid.NewGuid(), "clip.mp4", "Game", now, 10, null, PendingArchiveFolder: "old");
        var saved = clip.WithVerifiedBackup("current", now);
        Assert.Equal("current", saved.BackupFolder);
        Assert.Equal(now, saved.BackupCopiedAt);
        Assert.Null(saved.PendingArchiveFolder);
        var pending = saved with { PendingArchiveFolder = "old" };
        Assert.Equal(saved, pending.WithVerifiedBackup("current", now.AddMinutes(1)));
    }

    [Fact]
    public void TrimRejectsNullAndNormalizesNegativeZero()
    {
        Assert.False(ClipRange.TryRead(null!, "1", 5, out _, out _));
        Assert.False(ClipRange.TryRead("0", null!, 5, out _, out _));
        Assert.True(ClipRange.TryRead("-0", "1", 5, out var start, out var end));
        Assert.Equal(0.0, start);
        Assert.False(double.IsNegative(start));
        Assert.Equal(1.0, end);
    }
}
