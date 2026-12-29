namespace RollClip.Core;

// Coordinates in the recorded 640 x 360 upper-right crop. No game process or screen access.
public static class ValorantVision
{
    private const int Width = RecordedHud.Width;
    private const int Height = RecordedHud.Height;

    private static bool Gold(byte[] p, int i) =>
        p[i+2] >= 182 && p[i+1] >= 170 && p[i] + 48 < Math.Min(p[i+2], p[i+1]);

    // Look for a pair of horizontal edges around the killer portrait, a teal
    // panel next to that portrait and a red opponent panel farther right.
    public static List<int> PersonalRows(byte[] pixels)
    {
        List<int> result = [];
        if (pixels.Length < Width * Height * 4) return result;
        for (int top = 58; top < 304 && result.Count < 5; top++)
        {
            int run = 0;
            bool matched = false;
            for (int x = 1; x < 466; x++)
            {
                if (!Gold(pixels, (top * Width + x) * 4)) { run = 0; continue; }
                if (++run < 27) continue;
                for (int h = 24; h <= 37; h++)
                {
                    int bottom = (top + h) * Width;
                    int paired = 0;
                    for (int j = x - 26; j <= x; j += 2)
                        if (Gold(pixels, (bottom + j) * 4)) paired++;
                    if (paired < 10) continue;
                    int y = top + h / 2;
                    // A second highlighted portrait can be a self-revive.
                    int gold = 0;
                    for (int v = y - 7; v <= y + 7; v++)
                    for (int u = 595; u < 622; u++)
                        if (Gold(pixels, (v * Width + u) * 4)) gold++;
                    if (gold > 90) continue;
                    int passing = 0;
                    for (int dy = -6; dy <= 6; dy += 6)
                    {
                        int green = 0, red = 0, ally = 0;
                        for (int u = x + 15; u < 596; u += 2)
                        {
                            int i = ((y + dy) * Width + u) * 4;
                            int b = pixels[i], g = pixels[i+1], r = pixels[i+2];
                            if (u < x + 105 && g > r + 22 && g >= b - 20) green++;
                            if (u < Math.Max(448, x + 105)) continue;
                            if (r > g + 38 && r > b + 23) red++;
                            if (g > r + 22 && g >= b - 20) ally++;
                        }
                        if (green >= 10 && red >= Math.Max(9, ally + 3)) passing++;
                    }
                    if (passing < 2) continue;
                    result.Add(y);
                    top += h;
                    matched = true;
                    break;
                }
                if (matched) break;
                if (run >= 70) run = 0;
            }
        }
        return result;
    }

    // Linear glyph classifier fitted on procedural masks by tools/train_headshot.py.
    // Only scores already confirmed kills. Never starts a recording.
    private static ReadOnlySpan<short> Filter =>
    [
        0, -35, -33, 18, -7, 83, -7, 18, -33, -35, 0,
        -35, 46, -39, -25, 8, -27, 8, -25, -39, 46, -35,
        -33, -39, 134, 75, -15, 65, -15, 75, 134, -39, -33,
        18, -25, 75, -56, 13, 109, 13, -56, 75, -25, 18,
        -7, 8, -15, 13, -39, -14, -39, 13, -15, 8, -7,
        83, -27, 65, 109, -14, -122, -14, 109, 65, -27, 83,
        -7, 8, -15, 13, -39, -14, -39, 13, -15, 8, -7,
        18, -25, 75, -56, 13, 109, 13, -56, 75, -25, 18,
        -33, -39, 134, 75, -15, 65, -15, 75, 134, -39, -33,
        -35, 46, -39, -25, 8, -27, 8, -25, -39, 46, -35,
        0, -35, -33, 18, -7, 83, -7, 18, -33, -35, 0
    ];

    public static bool Headshot(byte[] pixels, int row)
    {
        if (row < 20 || row >= Height - 20 || pixels.Length < Width * Height * 4) return false;
        bool White(int x, int y)
        {
            int i = (y * Width + x) * 4;
            int b = pixels[i], g = pixels[i+1], r = pixels[i+2];
            int low = Math.Min(b, Math.Min(g, r));
            return low > 173 && Math.Max(b, Math.Max(g, r)) - low < 49;
        }
        Span<int> offsets = stackalloc int[11];
        for (int radius = 8; radius <= 14; radius += 2)
        {
            for (int i = 0; i < 11; i++) offsets[i] = (int)Math.Round((i - 5) * (double)radius / 5d);
            for (int y = row - 4; y <= row + 4; y++)
            for (int x = 270; x < 539; x++)
            {
                if (White(x, y) || (!White(x - radius, y) && !White(x + radius, y)) ||
                    (!White(x, y - radius) && !White(x, y + radius))) continue;
                // The glyph sits immediately before the red victim panel.
                int reds = 0;
                for (int dx = 16; dx <= 55; dx += 3)
                {
                    int p = (y * Width + x + dx) * 4;
                    if (pixels[p+2] > pixels[p+1] + 38 && pixels[p+2] > pixels[p] + 23) reds++;
                }
                if (reds < 4) continue;
                int score = -225;
                for (int i = 0; i < 11; i++)
                for (int j = 0; j < 11; j++)
                    if (White(x + offsets[j], y + offsets[i])) score += Filter[i * 11 + j];
                if (score >= 820) return true;
            }
        }
        return false;
    }
}
