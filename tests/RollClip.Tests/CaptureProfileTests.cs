using RollClip.Core;

namespace RollClip.Tests;

public sealed class CaptureProfileTests
{
    [Theory]
    [InlineData("vgtray")]
    [InlineData("  vgtray.exe  ")]
    [InlineData(@"C:\Program Files\Riot Vanguard\vgtray.exe")]
    [InlineData("/opt/games/RiotClientServices.exe")]
    [InlineData("RiotClientServices.exe")]
    [InlineData("easyanticheat_eos.EXE")]
    [InlineData("BEService_x64")]
    [InlineData("DayZ_BE")]
    public void KnownLauncherAndAntiCheatProcessesAreExcluded(string executable) =>
        Assert.True(CaptureTargets.IsExcluded(executable));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("VALORANT-Win64-Shipping")]
    [InlineData("RiotGame")]
    [InlineData("cs2.exe")]
    public void ActualGamesRemainCaptureTargets(string? executable) =>
        Assert.False(CaptureTargets.IsExcluded(executable));

    [Fact]
    public void CaptureProfileDefaultsPreserveAudioAndSerialization()
    {
        var audio = new CaptureAudio();
        Assert.Null(audio.MicrophoneId);
        Assert.Equal(100, audio.SystemPercent);
        Assert.Equal(100, audio.MicrophonePercent);

        var profile = new CaptureProfile(RecordingQuality.High, 60, true, false, true, CaptureMethod.Wgc, "Valorant", AutoStart: true, Audio: audio);
        var json = System.Text.Json.JsonSerializer.Serialize(profile);
        var restored = System.Text.Json.JsonSerializer.Deserialize<CaptureProfile>(json);
        Assert.Equal(profile, restored);
    }

    [Fact]
    public void SharingPresetsKeepDiscordAsTheDefault()
    {
        Assert.Equal(new long[] { 19_000_000, 10_000_000, 50_000_000, 100_000_000, 500_000_000 },
            ClipExport.SizePresets.Select(preset => preset.Bytes));
    }
}
