using System.Globalization;

namespace RollClip.Core;

public sealed record DisplayOutput(
    int Index,
    string DeviceName,
    string FriendlyName,
    int Width,
    int Height,
    int RefreshHz,
    bool IsPrimary)
{
    public string FormatLabel(bool english)
    {
        var num = Index + 1;
        var primary = IsPrimary ? (english ? " (Primary)" : " (Birincil)") : "";
        var prefix = english ? $"Display {num}" : $"Ekran {num}";
        var res = Width >= 2 && Height >= 2 ? FormattableString.Invariant($"{Width}×{Height}") : "";
        var hz = RefreshHz > 0 ? FormattableString.Invariant($" @ {RefreshHz} Hz") : "";
        var name = !string.IsNullOrWhiteSpace(FriendlyName) &&
            !string.Equals(FriendlyName, DeviceName, StringComparison.OrdinalIgnoreCase)
            ? $" · {FriendlyName}"
            : "";
        var spec = res.Length > 0 ? $" · {res}{hz}" : "";
        return $"{prefix}{name}{spec}{primary}";
    }
}

public static class DisplayTopology
{
    public const int MaxSupportedOutputIndex = 15;

    public static int ClampOutputIndex(int requestedIndex, int availableCount)
    {
        if (availableCount <= 0)
            return Math.Clamp(requestedIndex, 0, MaxSupportedOutputIndex);
        return Math.Clamp(requestedIndex, 0, Math.Min(availableCount - 1, MaxSupportedOutputIndex));
    }

    public static (int Width, int Height)? ResolveSize(IReadOnlyList<DisplayOutput> outputs, int outputIndex)
    {
        if (outputs.Count == 0)
            return null;
        var clamped = ClampOutputIndex(outputIndex, outputs.Count);
        var match = outputs.FirstOrDefault(o => o.Index == clamped) ?? outputs[clamped];
        return match.Width >= 2 && match.Height >= 2 ? (match.Width, match.Height) : null;
    }

    public static string SourceLabel(int outputIndex) =>
        FormattableString.Invariant($"DXGI · Output {Math.Clamp(outputIndex, 0, MaxSupportedOutputIndex)}");

    public static bool IsValidSourceLabel(string? source)
    {
        if (string.IsNullOrEmpty(source) || !source.StartsWith("DXGI · Output ", StringComparison.Ordinal))
            return false;
        return int.TryParse(source.AsSpan(14), NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
            index is >= 0 and <= MaxSupportedOutputIndex;
    }
}
