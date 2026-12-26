namespace RollClip.Core;

/// <summary>Statistics of a small display-referred luma grid, sampled before the glass coating.</summary>
public readonly record struct AdaptiveSurface(double Light, double Blur, double Wash, bool DarkInk)
{
    public static AdaptiveSurface Measure(ReadOnlySpan<byte> samples, bool wasDark)
    {
        if (samples.IsEmpty) throw new ArgumentException("Empty luma grid", nameof(samples));
        double sum = 0, squares = 0;
        foreach (var value in samples)
        {
            var x = value / 255d;
            sum += x;
            squares += x * x;
        }
        var light = sum / samples.Length;
        var detail = Math.Min(1, 3.5 * Math.Sqrt(Math.Max(0, squares / samples.Length - light * light)));
        var dark = light > (wasDark ? .63 : .77);
        return new(light, detail * 5, Math.Min(.48, .24 * detail + .35 * (dark ? 1 - light : light)), dark);
    }
}
