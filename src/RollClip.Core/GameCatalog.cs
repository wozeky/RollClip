namespace RollClip.Core;

public sealed record GameCatalogEntry(string ProcessName, string DisplayName, bool AutoDetectEligible = true);

/// <summary>
/// Built-in offline catalog of popular PC games (zero telemetry, zero network requests).
/// Maps executable names to clean display names and supports opt-in automatic capture detection.
/// </summary>
public static class GameCatalog
{
    private static readonly Dictionary<string, GameCatalogEntry> Entries = BuildCatalog();

    public static int Count => Entries.Count;

    public static bool TryResolve(string? processName, out GameCatalogEntry entry)
    {
        entry = default!;
        var normalized = NormalizeProcessName(processName);
        if (normalized.Length == 0 || CaptureTargets.IsExcluded(normalized))
            return false;
        return Entries.TryGetValue(normalized, out entry!);
    }

    public static string? ResolveDisplayName(string? processName) =>
        TryResolve(processName, out var entry) ? entry.DisplayName : null;

    public static bool IsAutoDetectableGame(string? processName) =>
        TryResolve(processName, out var entry) && entry.AutoDetectEligible;

    internal static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return "";
        var trimmed = processName.Trim();
        var sep = trimmed.LastIndexOfAny(['\\', '/']);
        var file = sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    private static Dictionary<string, GameCatalogEntry> BuildCatalog()
    {
        GameCatalogEntry[] list =
        [
            new("VALORANT-Win64-Shipping", "VALORANT"),
            new("cs2", "Counter-Strike 2"),
            new("csgo", "Counter-Strike"),
            new("League of Legends", "League of Legends"),
            new("r5apex", "Apex Legends"),
            new("r5apex_dx12", "Apex Legends"),
            new("Overwatch", "Overwatch 2"),
            new("FortniteClient-Win64-Shipping", "Fortnite"),
            new("Marvel-Win64-Shipping", "Marvel Rivals"),
            new("RocketLeague", "Rocket League"),
            new("RainbowSix", "Rainbow Six Siege"),
            new("RainbowSix_DX11", "Rainbow Six Siege"),
            new("RainbowSix_Vulkan", "Rainbow Six Siege"),
            new("cod", "Call of Duty"),
            new("ModernWarfare", "Call of Duty"),
            new("TslGame", "PUBG: BATTLEGROUNDS"),
            new("dota2", "Dota 2"),
            new("EscapeFromTarkov", "Escape from Tarkov"),
            new("RustClient", "Rust"),
            new("eldenring", "ELDEN RING"),
            new("Cyberpunk2077", "Cyberpunk 2077"),
            new("GTA5", "Grand Theft Auto V"),
            new("GTA5_Enhanced", "Grand Theft Auto V"),
            new("FiveM_GTAProcess", "FiveM"),
            new("FiveM_b2802_GTAProcess", "FiveM"),
            new("FiveM_b3095_GTAProcess", "FiveM"),
            new("DeadByDaylight-Win64-Shipping", "Dead by Daylight"),
            new("tf_win64", "Team Fortress 2"),
            new("Deadlock", "Deadlock"),
            new("project8", "Deadlock"),
            new("helldivers2", "Helldivers 2"),
            new("DeltaForceClient-Win64-Shipping", "Delta Force"),
            new("Discovery", "THE FINALS"),
            new("Warframe.x64", "Warframe"),
            new("destiny2", "Destiny 2"),
            new("PathOfExileSteam", "Path of Exile"),
            new("PathOfExile_x64Steam", "Path of Exile"),
            new("PathOfExile2Steam", "Path of Exile 2"),
            new("PathOfExile2", "Path of Exile 2"),
            new("GenshinImpact", "Genshin Impact"),
            new("StarRail", "Honkai: Star Rail"),
            new("ZenlessZoneZero", "Zenless Zone Zero"),
            new("Minecraft.Windows", "Minecraft"),
            new("javaw", "Minecraft", AutoDetectEligible: false),
            new("osu!", "osu!"),
            new("FC25", "EA SPORTS FC 25"),
            new("FC26", "EA SPORTS FC 26"),
            new("BF2042", "Battlefield 2042"),
            new("bf6", "Battlefield"),
            new("Hades2", "Hades II"),
            new("bg3", "Baldur's Gate 3"),
            new("bg3_dx11", "Baldur's Gate 3"),
            new("witcher3", "The Witcher 3"),
            new("RDR2", "Red Dead Redemption 2"),
            new("MonsterHunterWilds", "Monster Hunter Wilds"),
            new("MonsterHunterWorld", "Monster Hunter: World"),
            new("Palworld-Win64-Shipping", "Palworld"),
            new("valheim", "Valheim"),
            new("Lethal Company", "Lethal Company"),
            new("REPO", "R.E.P.O."),
            new("Schedule I", "Schedule I"),
            new("SplitFiction", "Split Fiction"),
            new("b1-Win64-Shipping", "Black Myth: Wukong"),
            new("ForzaHorizon5", "Forza Horizon 5"),
            new("iRacingSim64DX11", "iRacing"),
            new("AC2-Win64-Shipping", "Assetto Corsa Competizione"),
            new("acs", "Assetto Corsa"),
            new("eurotrucks2", "Euro Truck Simulator 2"),
            new("WorldOfTanks", "World of Tanks"),
            new("aces", "War Thunder"),
            new("RobloxPlayerBeta", "Roblox"),
            new("Stardew Valley", "Stardew Valley"),
            new("Terraria", "Terraria"),
            new("factorio", "Factorio"),
            new("hollow_knight", "Hollow Knight"),
            new("ArcRaiders-Win64-Shipping", "ARC Raiders"),
            new("DayZ_x64", "DayZ"),
            new("SCPSL", "SCP: Secret Laboratory"),
            new("Phasmophobia", "Phasmophobia"),
            new("Among Us", "Among Us"),
            new("FallGuys_client_game", "Fall Guys")
        ];

        var map = new Dictionary<string, GameCatalogEntry>(list.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
            map[item.ProcessName] = item;
        return map;
    }
}
