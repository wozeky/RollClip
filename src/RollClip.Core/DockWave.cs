namespace RollClip.Core;

/// <summary>A finite pressure wave. Separate arrival times keep the three lobes out of lockstep.</summary>
public readonly record struct DockWave(double Left, double Middle, double Right)
{
    public static DockWave At(int origin, double phase)
    {
        double Sample(int index)
        {
            int steps = Math.Abs(origin - index);
            var t = (phase - steps * .16) / .68;
            if (t <= 0 || t >= 1) return 0;
            var pulse = Math.Sin(2 * Math.PI * t);
            return pulse * (1 - .9 * t) * (pulse < 0 ? .57 : 1) / (1 + .20 * steps);
        }

        return new(Sample(0), Sample(1), Sample(2));
    }
}
