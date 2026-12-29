using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using RollClip.Core;
using static RollClip.Core.RecordedHud;

namespace RollClip.App;

// Both the editor and the replay buffer supply the same top-right video crop.
internal sealed class RecordedFeed(string game, string alias)
{
    private OcrEngine? _engine;
    private OcrEngine Engine => _engine ??= OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new NotSupportedException();
    private readonly FeedTracker _feed = new();
    private readonly RecordedKda _score = new();
    private readonly string _name = Normalize(alias);
    private readonly byte[] _mask = new byte[Width * Height * 4];

    public long EventTime => game == "LoL" ? _score.EventTime : _feed.EventTime;
    private byte[]? _previousMask;
    private OcrResult? _lastResult;

    private static string Normalize(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private byte[]? _feedPixels;
    public bool BuyPhase { get; private set; }
    public int Headshots { get; private set; }
    public async Task<(int Count, bool Ace)> ObserveAceAsync(byte[] pixels, long ms, bool clutch = false)
    {
        // One decoded keyframe. Left half holds the round banner, right half the feed.
        _feedPixels ??= new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
            Buffer.BlockCopy(pixels, (y * 1280 + 640) * 4, _feedPixels, y * Width * 4, Width * 4);
        int count = await ObserveAsync(_feedPixels, ms);
        const int top = 120, height = 312;
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(pixels, (y + top) * 1280 * 4, _feedPixels, y * Width * 4, Width * 4);
        using var banner = SoftwareBitmap.CreateCopyFromBuffer(_feedPixels.AsBuffer(0, Width * height * 4),
            BitmapPixelFormat.Bgra8, Width, height);
        var lines = (await Engine.RecognizeAsync(banner)).Lines;
        BuyPhase = false;
        foreach (var title in lines)
        {
            if (title.Words.Count == 0) continue;
            var box = title.Words[0].BoundingRect;
            var center = (box.Left + title.Words[^1].BoundingRect.Right) / 2;
            if (box.Height < 30 || Math.Abs(center - 320) > 65) continue;
            if (AceTracker.IsBuyPhase(title.Text)) { BuyPhase = true; continue; }
            foreach (var player in lines)
            {
                if (player.Words.Count == 0) continue;
                var first = player.Words[0].BoundingRect;
                var mid = (first.Left + player.Words[^1].BoundingRect.Right) / 2;
                if (first.Top >= box.Bottom - 4 && first.Top < box.Bottom + 105 &&
                    Math.Abs(mid - 320) <= 80 && AceTracker.Matches(title.Text, player.Text, _name, clutch))
                    return (count, true);
            }
        }
        return (count, false);
    }

    public async Task<int> ObserveAsync(byte[] pixels, long ms)
    {
        Headshots = 0;
        bool cs = game == "CS2", league = game == "LoL";
        int height = league ? 54 : Height;
        int zoom = OcrEngine.MaxImageDimension >= Width * 2 ? 2 : 1;

        bool Panel(int left, int right, int y, bool ally)
        {
            int hits = 0, opposite = 0;
            for (int x = Math.Max(0, left); x < Math.Min(Width, right); x += 3)
            {
                int i = (y * Width + x) * 4;
                int b = pixels[i], g = pixels[i+1], r = pixels[i+2];
                bool green = g > r + 24 && g > b - 15;
                bool red = r > g + 35 && r > b + 20;
                if (ally ? green : red) hits++;
                if (ally ? red : green) opposite++;
            }
            return hits > Width / 60 && hits > opposite;
        }
        bool Row(int y) => Panel(Width / 5, Width * 3 / 4, y, true) && Panel(Width * 3 / 4, Width, y, false);
        var portraits = !league && !cs ? ValorantVision.PersonalRows(pixels) : [];
        if (!league && !cs && _name.Length == 0)
        {
            int hits = _feed.Observe(portraits.Select(_ => ""), ms);
            if (hits > 0) Headshots = portraits.TakeLast(hits).Count(y => ValorantVision.Headshot(pixels, y));
            return hits;
        }
        if (!league && !cs && portraits.Count == 0 && !Enumerable.Range(0, height / 5).Any(i => Row(i * 5))) return _feed.Observe([], ms);

        int size = Width * height * zoom * zoom;
        Array.Fill(_mask, (byte)255, 0, size);
        int goldPixels = 0, bluePixels = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < Width; x++)
        {
            int offset = (y * Width + x) * 4;
            int r = pixels[offset+2], g = pixels[offset+1], b = pixels[offset];
            if (cs)
            {
                if (IsCsName(r,g,b,true)) goldPixels++;
                else if (IsCsName(r,g,b,false)) bluePixels++;
                else continue;
            }
            else if (!FeedGeometry.IsLetter(r,g,b)) continue;
            int pos = (y * Width * zoom + x) * zoom;
            _mask[pos] = 0;
            if (zoom == 2) _mask[pos+1] = _mask[pos+Width*2] = _mask[pos+Width*2+1] = 0;
        }
        if (cs && (goldPixels < 9 || bluePixels < 9)) return _feed.Observe([], ms);
        // Reuse OCR only on a byte-identical text mask. Still run tracking
        // and validate team colors on the current frame.
        _previousMask ??= new byte[size];
        if (_lastResult is null || !_mask.AsSpan(0, size).SequenceEqual(_previousMask))
        {
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(_mask.AsBuffer(0, size),
                BitmapPixelFormat.Gray8, Width * zoom, height * zoom);
            _lastResult = await Engine.RecognizeAsync(bitmap);
            Array.Copy(_mask, _previousMask, size);
        }
        var result = _lastResult;
        if (league) return _score.Observe(result.Text, ms);

        int Team(OcrWord word)
        {
            var box = word.BoundingRect;
            int gold = 0, blue = 0;
            for (int y = Math.Max(0, (int)(box.Top / zoom)); y < Math.Min(Height, box.Bottom / zoom); y++)
            for (int x = Math.Max(0, (int)(box.Left / zoom)); x < Math.Min(Width, box.Right / zoom); x++)
            {
                int i = (y * Width + x) * 4;
                if (IsCsName(pixels[i+2], pixels[i+1], pixels[i], true)) gold++;
                if (IsCsName(pixels[i+2], pixels[i+1], pixels[i], false)) blue++;
            }
            return gold > Math.Max(8, blue * 2) ? 1 : blue > Math.Max(8, gold * 2) ? -1 : 0;
        }

        var rows = new List<(int Y, string Victim)>();
        var allWords = result.Lines.SelectMany(line => line.Words).OrderBy(w => w.BoundingRect.Left).ToArray();
        foreach (var line in result.Lines)
        {
            var words = line.Words.Where(w => w.BoundingRect.Right < Width * (double)zoom * (cs ? 0.92 : 0.80)).ToArray();
            for (int i = 0; i < words.Length; i++)
            {
                var partBuilder = new System.Text.StringBuilder();
                for (int j = i; j < words.Length && partBuilder.Length < _name.Length; j++)
                {
                    partBuilder.Append(Normalize(words[j].Text));
                    if (partBuilder.ToString() != _name) continue;
                    var box = words[i].BoundingRect;
                    int y = Math.Clamp((int)((box.Y + box.Height / 2) / zoom), 0, height - 1);
                    var right = words[j].BoundingRect.Right;
                    if (rows.Any(other => Math.Abs(other.Y - y) <= 16)) continue;
                    bool SameLine(OcrWord w) => Math.Abs((w.BoundingRect.Y + w.BoundingRect.Height / 2) / zoom - y) <= 12;
                    if (cs)
                    {
                        int team = Team(words[i]);
                        if (team == 0 || allWords.Any(w => SameLine(w) && w.BoundingRect.Right < box.Left && Team(w) != 0)) continue;
                        var victim = string.Concat(allWords.Where(w => SameLine(w) &&
                            w.BoundingRect.Left >= right + 28.0 * zoom && Team(w) == -team).Select(w => Normalize(w.Text)));
                        if (victim.Length > 0) rows.Add((y, victim));
                        continue;
                    }
                    if (!FeedGeometry.KillerSide((box.X + right) / (2.0 * zoom), Width) ||
                        !Row(y) || !Panel((int)box.X / zoom - 46, (int)right / zoom + 12, y, true)) continue;
                    var key = string.Concat(allWords.Where(w => SameLine(w) &&
                        w.BoundingRect.Left / zoom > Width * 0.60 && (w.BoundingRect.X + w.BoundingRect.Width / 2) / zoom < Width * 0.9 &&
                        Panel((int)w.BoundingRect.Left / zoom - 32, (int)w.BoundingRect.Right / zoom + 32, y, false))
                        .Select(w => Normalize(w.Text)));
                    rows.Add((y, key.Length >= 3 ? key : ""));
                }
            }
        }
        foreach (var y in portraits)
            if (!rows.Any(row => Math.Abs(row.Y - y) <= 16))
                rows.Add((y, ""));
        rows.Sort((a, b) => a.Y.CompareTo(b.Y));
        int confirmed = _feed.Observe(rows.Select(row => row.Victim), ms);
        if (!cs && confirmed > 0)
            Headshots = rows.TakeLast(confirmed).Count(row => ValorantVision.Headshot(pixels, row.Y));
        return confirmed;
    }
}
