using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using RollClip.Core;

namespace RollClip.App;

internal sealed class ValorantFeed
{
    private byte[] _pixels = [];
    private byte[] _mask = [];
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);

    public static async Task WatchAsync(nint hwnd, uint pid, string name, Action<KillPulse> signal, CancellationToken token)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new NotSupportedException();
        var feed = new FeedTracker();
        var scanner = new ValorantFeed();
        var target = Normalize(name);
        while (!token.IsCancellationRequested)
        {
            string[]? rows = null;
            if (WindowsCapture.ForegroundWindow == hwnd && WindowsCapture.ProcessId(hwnd) == pid)
            {
                try { rows = await scanner.ScanAsync(engine, hwnd, target); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or ExternalException or ArgumentException) { }
            }
            if (rows is null) feed = new();
            long now = Environment.TickCount64;
            signal(new(now, rows is not null, rows is null ? 0 : feed.Observe(rows, now)));
            await Task.Delay(rows is null ? 800 : 350, token);
        }
    }

    private static string Normalize(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private async Task<string[]?> ScanAsync(OcrEngine engine, nint hwnd, string name)
    {
        var origin = new Point();
        if (!GetClientRect(hwnd, out var rect) || !ClientToScreen(hwnd, ref origin) || rect.Bottom < 480) return null;
        var (width, height, top) = FeedGeometry.Region(rect.Right, rect.Bottom);
        if (width < 150 || Math.Max(width, height) > OcrEngine.MaxImageDimension) return null;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(origin.X + rect.Right - width, origin.Y + top, 0, 0, bitmap.Size);
        if (WindowsCapture.ForegroundWindow != hwnd) return null;
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        if (_pixels.Length != width * height * 4) _pixels = new byte[width * height * 4];
        var pixels = _pixels;
        try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        // Look for ally/enemy panels before invoking Windows OCR. Never write frames to disk.
        bool Panel(int left, int right, int y, bool ally)
        {
            int hits = 0, opposite = 0;
            for (int x = Math.Max(0, left); x < Math.Min(width, right); x += 3)
            {
                int i = (y * width + x) * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                bool green = g > r + 24 && g > b - 15;
                bool red = r > g + 35 && r > b + 20;
                if (ally ? green : red) hits++;
                if (ally ? red : green) opposite++;
            }
            return hits > width / 60 && hits > opposite;
        }
        bool Row(int y) => Panel(width / 5, width * 3 / 4, y, true) && Panel(width * 3 / 4, width, y, false);
        if (!Enumerable.Range(0, height / 5).Any(i => Row(i * 5))) return [];

        // The feed lettering is small and white. Preserve the color buffer for team checks.
        var zoom = width * 2 <= OcrEngine.MaxImageDimension && height * 2 <= OcrEngine.MaxImageDimension ? 2 : 1;
        if (_mask.Length != width * height * zoom * zoom) _mask = new byte[width * height * zoom * zoom];
        var mask = _mask;
        Array.Fill(mask, (byte)255);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            if (!FeedGeometry.IsLetter(pixels[offset+2], pixels[offset+1], pixels[offset])) continue;
            int pos = (y * width * zoom + x) * zoom;
            mask[pos] = 0;
            if (zoom == 2) mask[pos+1] = mask[pos+width*2] = mask[pos+width*2+1] = 0;
        }
        using var software = SoftwareBitmap.CreateCopyFromBuffer(mask.AsBuffer(), BitmapPixelFormat.Gray8, width * zoom, height * zoom);
        var result = await engine.RecognizeAsync(software);
        var rows = new List<(int Y, string Victim)>();
        var allWords = result.Lines.SelectMany(line => line.Words).ToArray();
        foreach (var line in result.Lines)
        {
            var words = line.Words.Where(w => w.BoundingRect.Right < width * zoom * 0.78).ToArray();
            for (int i = 0; i < words.Length; i++)
            {
                string part = "";
                for (int j = i; j < words.Length && part.Length < name.Length; j++)
                {
                    part += Normalize(words[j].Text);
                    if (part != name) continue;
                    var box = words[i].BoundingRect;
                    int y = Math.Clamp((int)((box.Y + box.Height / 2) / zoom), 0, height - 1);
                    var right = words[j].BoundingRect.Right;
                    if (!FeedGeometry.KillerSide((box.X + right) / (2 * zoom), width) ||
                        !Row(y) || !Panel((int)box.X / zoom - width / 14, (int)right / zoom + width / 18, y, true) ||
                        rows.Any(other => Math.Abs(other.Y - y) <= height / 14)) continue;
                    var victim = string.Concat(allWords.Where(w =>
                    {
                        var b = w.BoundingRect;
                        return Math.Abs((b.Y + b.Height / 2) / zoom - y) < height / 18 &&
                            b.Left / zoom > width * 0.60 && (b.X + b.Width / 2) / zoom < width * 0.89 &&
                            Panel((int)b.Left / zoom - width / 20, (int)b.Right / zoom + width / 20, y, false);
                    }).OrderBy(w => w.BoundingRect.Left).Select(w => Normalize(w.Text)));
                    string key = string.Concat(victim.Where(char.IsLetterOrDigit));
                    rows.Add((y, key.Length >= 3 ? key : ""));
                }
            }
        }
        return rows.Select(row => row.Victim).ToArray();
    }
}
