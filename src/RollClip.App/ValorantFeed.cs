using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using RollClip.Core;

namespace RollClip.App;

internal static class ValorantFeed
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);

    public static async Task WatchAsync(nint hwnd, uint pid, string name, Action<int, bool> signal, CancellationToken token)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new NotSupportedException();
        var feed = new KillSignals.Feed();
        var target = Normalize(name);
        while (!token.IsCancellationRequested)
        {
            int? rows = null;
            if (WindowsCapture.ForegroundWindow == hwnd && WindowsCapture.ProcessId(hwnd) == pid)
            {
                try { rows = await ScanAsync(engine, hwnd, target); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or ExternalException or ArgumentException) { }
            }
            if (rows is null) feed = new();
            signal(rows is { } count ? feed.Observe(count) : 0, rows.HasValue);
            await Task.Delay(rows.HasValue ? 400 : 800, token);
        }
    }

    private static string Normalize(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private static async Task<int?> ScanAsync(OcrEngine engine, nint hwnd, string name)
    {
        var origin = new Point();
        if (!GetClientRect(hwnd, out var rect) || !ClientToScreen(hwnd, ref origin) || rect.Bottom < 480) return null;
        int width = Math.Min(rect.Right, (int)(rect.Bottom * 0.60)), height = (int)(rect.Bottom * 0.28);
        if (width < 150 || Math.Max(width, height) > OcrEngine.MaxImageDimension) return null;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(origin.X + rect.Right - width, origin.Y + rect.Bottom * 7 / 100, 0, 0, bitmap.Size);
        if (WindowsCapture.ForegroundWindow != hwnd) return null;
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        byte[] pixels = new byte[width * height * 4];
        try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        // Look for ally/enemy panels before invoking Windows OCR. Never write frames to disk.
        bool Panel(int left, int right, int y, bool ally)
        {
            int hits = 0;
            for (int x = Math.Max(0, left); x < Math.Min(width, right); x += 3)
            {
                int i = (y * width + x) * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (ally ? g > r + 24 && g > b - 15 : r > g + 35 && r > b + 20) hits++;
            }
            return hits > width / 60;
        }
        bool Row(int y) => Panel(width / 5, width * 3 / 4, y, true) && Panel(width * 3 / 4, width, y, false);
        if (!Enumerable.Range(0, height / 5).Any(i => Row(i * 5))) return 0;

        using var software = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(software);
        var rows = new List<int>();
        foreach (var line in result.Lines)
        {
            var words = line.Words.Where(w => w.BoundingRect.Right < width * 0.78).ToArray();
            for (int i = 0; i < words.Length; i++)
            {
                string part = "";
                for (int j = i; j < words.Length && part.Length < name.Length; j++)
                {
                    part += Normalize(words[j].Text);
                    if (part != name) continue;
                    var box = words[i].BoundingRect;
                    int y = Math.Clamp((int)(box.Y + box.Height / 2), 0, height - 1);
                    if (Row(y) && Panel((int)box.X - width / 14, (int)words[j].BoundingRect.Right + width / 18, y, true)
                        && rows.All(other => Math.Abs(other - y) > height / 14))
                        rows.Add(y);
                }
            }
        }
        return rows.Count;
    }
}
