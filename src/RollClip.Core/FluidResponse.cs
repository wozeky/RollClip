namespace RollClip.Core;

public static class FluidResponse
{
    public static double Pull(double delta) => 12 * Math.Tanh(delta / 34);

    // Normalized dimensions, independent of window scale and monitor DPI.
    public static (double X, double Width, double Height) Open(double progress, double origin)
    {
        var p = Math.Clamp(progress, 0, 1);
        var width = 1 - .88 * (1 - p) * (1 - p);
        return ((1 - width) * Math.Clamp(origin, 0, 1), width, .065 + .935 * p);
    }
}
