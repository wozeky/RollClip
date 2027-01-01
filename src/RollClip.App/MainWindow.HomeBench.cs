using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private async Task MeasureHomeAsync(string folder)
    {
        var log = Path.Combine(folder, "home.txt");
        void Report(string line) => File.AppendAllText(log, line + Environment.NewLine);

        static double Percentile(List<double> sorted, double p)
            => sorted[Math.Clamp((int)Math.Floor((sorted.Count - 1) * p), 0, sorted.Count - 1)];

        static void SavePng(BitmapSource bmp, string path)
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var output = File.Create(path);
            png.Save(output);
        }

        static void SaveCrop(BitmapSource bmp, Int32Rect rect, string path)
        {
            var x = Math.Clamp(rect.X, 0, Math.Max(0, bmp.PixelWidth - 1));
            var y = Math.Clamp(rect.Y, 0, Math.Max(0, bmp.PixelHeight - 1));
            var w = Math.Clamp(rect.Width, 1, Math.Max(1, bmp.PixelWidth - x));
            var h = Math.Clamp(rect.Height, 1, Math.Max(1, bmp.PixelHeight - y));
            SavePng(new CroppedBitmap(bmp, new Int32Rect(x, y, w, h)), path);
        }

        async Task WaitSpringsSettledAsync()
        {
            var deadline = Stopwatch.StartNew();
            while (MotionCraft.Springs.ActiveCount > 0 && deadline.ElapsedMilliseconds < 2500)
                await Task.Delay(30);
        }

        async Task Idle(string name)
        {
            await WaitSpringsSettledAsync();
            await Task.Delay(800);
            using var process = Process.GetCurrentProcess();
            long dispatch = _homeRenderer?.Dispatches ?? 0, present = _homeRenderer?.Presents ?? 0;
            int layouts = 0;
            void Layout(object? s, EventArgs e) => layouts++;
            RootSurface.LayoutUpdated += Layout;
            var start = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            await Task.Delay(2500);
            var cpu = 100 * (process.TotalProcessorTime - start).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount;
            RootSurface.LayoutUpdated -= Layout;
            long draws = (_homeRenderer?.Dispatches ?? 0) - dispatch;
            long shown = (_homeRenderer?.Presents ?? 0) - present;
            Report($"{name} cpu={cpu:F2}% layouts={layouts} timer={_bufferTimer.IsEnabled} glow={HomeGlow.HasAnimatedProperties} springs={MotionCraft.Springs.ActiveCount} dispatches={draws} presents={shown}");
            if (_homeActive && (draws != 0 || shown != 0))
                throw new InvalidOperationException($"Non-static idle frame on {name}: dispatches={draws}, presents={shown}");
        }

        Report($"AllowsTransparency={AllowsTransparency} processors={Environment.ProcessorCount}");
        _profilingLegacy = true;
        _settings = _settings with { GlassStyle = GlassStyleProfile.AppleLiquidGlass, ReduceTransparency = false, Motion = true };
        _initializingAppearance = true;
        GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.AppleLiquidGlass;
        _initializingAppearance = false;
        UpdateInterfaceMotion();
        await Idle("old");
        HomeGlow.BeginAnimation(OpacityProperty, null);
        await Idle("old-no-glow");
        _profilingLegacy = false;
        UpdateInterfaceMotion();
        await Idle("tiled-home");
        if (!_homeActive || _homeRenderer == null)
            throw new InvalidOperationException("No WARP stage glass presenter");
        if (!AllowsTransparency) return;

        // Seed two deterministic Library clips with thumbnails when fixtures are present.
        var fixtureFolder = Path.Combine(Path.GetDirectoryName(folder) ?? folder, "rollclip-replay");
        var firstReplay = Path.Combine(fixtureFolder, "replay-0.mp4");
        var secondReplay = Path.Combine(fixtureFolder, "replay-1.mp4");
        if (File.Exists(firstReplay) && File.Exists(secondReplay) && _store is not null)
        {
            var c1 = new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
                new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant", Favorite: true,
                Tags: ["clutch", "ace"]);
            var c2 = new Clip(Guid.NewGuid(), secondReplay, "Ace round", DateTimeOffset.UtcNow.AddMinutes(-2),
                new FileInfo(secondReplay).Length, Mp4.ReadDuration(secondReplay), Game: "Counter-Strike 2");
            foreach (var clip in new[] { c1, c2 })
            {
                _store.Add(clip);
                await VideoThumbnail.LoadAsync(clip, Path.Combine(_root, "thumbnails"), _shutdown.Token);
            }
            GalleryGrid.IsChecked = true;
            RefreshLibrary(c1.Id);
            Report($"Seeded 2 library clips with thumbnails from {fixtureFolder}");
        }

        ShowPanel("library");
        RootSurface.UpdateLayout();
        await Task.Delay(1200);
        await Dispatcher.Yield(DispatcherPriority.Render);
        await Idle("tiled-library");
        Report($"Library after entry: pending thumbnails={_thumbnailRequests.Count}, preview={_galleryPreview is not null}");
        await Idle("tiled-library-settled");

        ShowPanel("settings");
        SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
        RootSurface.UpdateLayout();
        await Task.Delay(600);
        await Idle("tiled-settings");

        ShowPanel("home");
        RootSurface.UpdateLayout();
        await WaitSpringsSettledAsync();

        // Exercise the same tile lists with many independent groups, an odd
        // resolution, 125% DPI and a final clip across a shape. Offscreen only.
        using (var probe = new HomeRenderer(1001, 751, true, 0, () => { }))
        {
            var stress = new GlassScene();
            for (int index = 0; index < 50; index++)
            {
                var rect = new System.Numerics.Vector4(8 + index % 10 * 100, 20 + index / 10 * 145, 82, 58);
                stress.Add(new(rect, new(0, 0, 951, 751), default, 22, 0, (uint)index, 0, 0));
            }
            var elapsed = new List<double>();
            for (int i = 0; i < 13; i++)
            {
                var timer = Stopwatch.StartNew();
                probe.Draw(stress, 0, 1.25f, 20);
                if (i > 0) elapsed.Add(timer.Elapsed.TotalMilliseconds);
            }
            elapsed.Sort();
            Report($"WARP 50 groups 1001x751 static backdrop 12 redraws median={(elapsed[5] + elapsed[6]) / 2:F2} ms");
        }

        // Dark reference plate at 2x. Render through the same shader and
        // glyph cache as the live window, without recording any input.
        using (var plate = new HomeRenderer(800, 220, true, 0, () => { }))
        {
            var labels = _navGlyphs.Get("Home", "Library", "Settings");
            var empty = new GlassScene();
            var frame = (BitmapSource)plate.Presenter.Source;
            foreach (var (name, slot, lift) in new[] {
                ("rest", 0f, 0f), ("press", 1f, 1f), ("travel", .53f, 1f), ("end", 2f, 0f) })
            {
                plate.Draw(empty, -1, 2, 0, navLens: new(224+176*slot,110,88,52),
                    lensParams: new(lift,0,1,1), navTrack: new(136,58,528,104), glyphs: labels);
                SavePng(frame, Path.Combine(folder, $"nav-{name}.png"));
            }
        }

        _homeManual = true;
        var pixels = new byte[1000 * 750 * 4];
        var target = new RenderTargetBitmap(1000, 750, 96, 96, PixelFormats.Pbgra32);

        (double X, double Width) NavTarget(Button btn)
        {
            var p = btn.TranslatePoint(default, TopNavTrack);
            return (p.X, btn.ActualWidth);
        }

        void SetNavThumbManual(double x, double width, double swell)
        {
            _navThumbCurrentX = x;
            _navThumbCurrentWidth = width;
            _navSwellScale = swell;
            ActiveNavThumbTranslate.X = x;
            ActiveNavThumb.Width = width;
            ActiveNavThumbScale.ScaleX = Math.Clamp(swell, 0.96, 1.12);
            ActiveNavThumbScale.ScaleY = Math.Clamp(1.0 + (swell - 1.0) * 0.65, 0.92, 1.08);
        }

        // 1. Home sequence (210 frames)
        var homeNav = NavTarget(HomeNav);
        var libraryNav = NavTarget(LibraryNav);
        var settingsNav = NavTarget(SettingsNav);
        SetNavThumbManual(homeNav.X, homeNav.Width, 1.0);
        var homeTimes = new List<double>();
        var estimates = new Dictionary<int, string>();
        using (var file = File.Create(Path.Combine(folder, "home.bgra")))
        {
            for (int i = 0; i < 210; i++)
            {
                double t = i / 60.0;
                _hover = (float)(.5 - .5 * Math.Cos(Math.Min(1, t / 2) * 2 * Math.PI));
                _press = (i >= 52 && i <= 68) ? (float)Math.Sin((i - 52) / 16.0 * Math.PI) : 0f;
                double phase = Math.Clamp((t - .65) / 2.6, 0, 1);
                MoveLens(ReplayLength.ActualWidth * (.5 - .43 * Math.Cos(phase * 2 * Math.PI)));
                if (ReplayLength.SelectedItem is int secondsSelected)
                    estimates[secondsSelected] = ClipSizeEstimate.Text;
                RootSurface.UpdateLayout();
                var point = ReplayLength.TranslatePoint(new Point(_drag ?? 0, ReplayLength.ActualHeight * .5), RootSurface);
                _flowGain = 1;
                _homeFlow = t < .65
                    ? new((float)(386 + 340 * t), 366, 3.8f, 1.2f)
                    : new((float)point.X, (float)point.Y, (float)(4 * Math.Sin(phase * 2 * Math.PI)), 0);
                var clock = Stopwatch.StartNew();
                DrawHome((float)t);
                homeTimes.Add(clock.Elapsed.TotalMilliseconds);
                target.Clear();
                target.Render(RootSurface);
                target.CopyPixels(pixels, 4000, 0);
                file.Write(pixels);
                if (i == 0 || i == 60)
                    SavePng(target, Path.Combine(folder, $"home-{i}.png"));
                if (i == 60)
                    SaveCrop(target, new Int32Rect(220, 260, 560, 340), Path.Combine(folder, "home-crop.png"));
                if (i % 8 == 0) await System.Windows.Threading.Dispatcher.Yield();
            }
        }
        if (estimates.Count < 2 || estimates.Values.Any(string.IsNullOrWhiteSpace) ||
            estimates.Values.Distinct().Count() != estimates.Count)
            throw new InvalidOperationException("Clip size estimate did not follow duration changes.");
        Report("Clip estimates " + string.Join(", ", estimates.Select(item => $"{item.Key}s={item.Value}")));
        homeTimes.Sort();
        Report($"WARP home {_homeRenderer.Width}x{_homeRenderer.Height} 210 frames: median={Percentile(homeTimes, 0.50):F2} ms p95={Percentile(homeTimes, 0.95):F2} ms p99={Percentile(homeTimes, 0.99):F2} ms");

        // 2. Library sequence (120 frames): nav glide Home -> Library + Gooey+ SDF liquid union
        _hover = _press = _stretch = 0;
        _drag = null;
        ShowPanel("library");
        MotionCraft.Springs.CancelOwner(GooeyActionsTray);
        MotionCraft.Springs.CancelOwner(GooeyPlusRotate);
        MotionCraft.Springs.CancelOwner(ActiveNavThumb);
        GooeyActionsTray.MaxWidth = 0;
        GooeyActionsTray.Opacity = 0;
        GooeyPlusRotate.Angle = 0;
        RootSurface.UpdateLayout();
        var libTimes = new List<double>();
        using (var file = File.Create(Path.Combine(folder, "library.bgra")))
        {
            for (int i = 0; i < 120; i++)
            {
                double t = i / 60.0;
                if (i <= 24)
                {
                    double u = i / 24.0;
                    double e = u * u * (3 - 2 * u);
                    SetNavThumbManual(
                        homeNav.X + (libraryNav.X - homeNav.X) * e,
                        homeNav.Width + (libraryNav.Width - homeNav.Width) * e,
                        1.0 + 0.08 * Math.Sin(Math.PI * u));
                }
                else
                {
                    SetNavThumbManual(libraryNav.X, libraryNav.Width, 1.0);
                }

                double gooey = 0.0;
                if (i >= 24 && i <= 60)
                {
                    double u = (i - 24) / 36.0;
                    gooey = u * u * (3 - 2 * u);
                }
                else if (i > 60 && i <= 96)
                {
                    double u = (i - 60) / 36.0;
                    gooey = 1.0 - u * u * (3 - 2 * u);
                }
                GooeyActionsTray.MaxWidth = 236.0 * gooey;
                GooeyActionsTray.Opacity = Math.Clamp(gooey * 1.25, 0.0, 1.0);
                GooeyPlusRotate.Angle = 45.0 * gooey;
                _flowGain = 0.85f;
                _homeFlow = new((float)(200 + i * 5), 148, 2.2f, 0.4f);

                RootSurface.UpdateLayout();
                var clock = Stopwatch.StartNew();
                DrawHome((float)(t + 4.0));
                libTimes.Add(clock.Elapsed.TotalMilliseconds);
                target.Clear();
                target.Render(RootSurface);
                target.CopyPixels(pixels, 4000, 0);
                file.Write(pixels);
                if (i == 24)
                    SavePng(target, Path.Combine(folder, "library-0.png"));
                if (i == 60)
                {
                    SavePng(target, Path.Combine(folder, "library-60.png"));
                    SaveCrop(target, new Int32Rect(0, 0, 1000, 230), Path.Combine(folder, "library-crop.png"));
                }
                if (i % 8 == 0) await System.Windows.Threading.Dispatcher.Yield();
            }
        }
        GooeyActionsTray.MaxWidth = 0;
        GooeyActionsTray.Opacity = 0;
        GooeyPlusRotate.Angle = 0;
        libTimes.Sort();
        Report($"WARP library {_homeRenderer.Width}x{_homeRenderer.Height} 120 frames: median={Percentile(libTimes, 0.50):F2} ms p95={Percentile(libTimes, 0.95):F2} ms p99={Percentile(libTimes, 0.99):F2} ms");

        // 3. Settings sequence (120 frames): nav glide Library -> Settings + Appearance rest + Audio crystal slider lens
        ShowPanel("settings");
        SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
        MotionCraft.Springs.CancelOwner(ActiveNavThumb);
        RootSurface.UpdateLayout();
        var setTimes = new List<double>();
        var baseGain = SystemGain.Value;
        using (var file = File.Create(Path.Combine(folder, "settings.bgra")))
        {
            for (int i = 0; i < 120; i++)
            {
                double t = i / 60.0;
                if (i <= 24)
                {
                    double u = i / 24.0;
                    double e = u * u * (3 - 2 * u);
                    SetNavThumbManual(
                        libraryNav.X + (settingsNav.X - libraryNav.X) * e,
                        libraryNav.Width + (settingsNav.Width - libraryNav.Width) * e,
                        1.0 + 0.08 * Math.Sin(Math.PI * u));
                }
                else
                {
                    SetNavThumbManual(settingsNav.X, settingsNav.Width, 1.0);
                }

                if (i == 32)
                {
                    SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
                    _activeStageSlider = SystemGain;
                    RootSurface.UpdateLayout();
                }

                if (i >= 32)
                {
                    double u = (i - 32) / 87.0;
                    _sliderLensGain = (float)Math.Clamp(Math.Sin(Math.PI * u) * 1.15, 0.0, 1.0);
                    SystemGain.Value = Math.Round(60.0 + 105.0 * Math.Pow(Math.Sin(Math.PI * u), 1.4));
                }
                else
                {
                    _sliderLensGain = 0f;
                    _activeStageSlider = null;
                }

                _flowGain = 0.55f;
                _homeFlow = new(140, (float)(180 + i * 2.2), 0.6f, 1.6f);
                RootSurface.UpdateLayout();
                var clock = Stopwatch.StartNew();
                DrawHome((float)(t + 8.0));
                setTimes.Add(clock.Elapsed.TotalMilliseconds);
                target.Clear();
                target.Render(RootSurface);
                target.CopyPixels(pixels, 4000, 0);
                file.Write(pixels);
                if (i == 24)
                    SavePng(target, Path.Combine(folder, "settings-0.png"));
                if (i == 60)
                {
                    SavePng(target, Path.Combine(folder, "settings-60.png"));
                    SaveCrop(target, new Int32Rect(16, 52, 968, 690), Path.Combine(folder, "settings-crop.png"));
                }
                if (i % 8 == 0) await System.Windows.Threading.Dispatcher.Yield();
            }
        }
        SystemGain.Value = baseGain;
        _activeStageSlider = null;
        _sliderLensGain = 0f;
        setTimes.Sort();
        Report($"WARP settings {_homeRenderer.Width}x{_homeRenderer.Height} 120 frames: median={Percentile(setTimes, 0.50):F2} ms p95={Percentile(setTimes, 0.95):F2} ms p99={Percentile(setTimes, 0.99):F2} ms");

        // 4. Turkish localization check on Settings Appearance tab
        _initializingLanguage = true;
        LanguageChoice.SelectedIndex = 1;
        _initializingLanguage = false;
        _settings = _settings with { English = false };
        EnglishUi.ApplyLanguage(false);
        ApplyDynamicLanguageRefresh();
        SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        await Dispatcher.Yield(DispatcherPriority.Render);
        await Task.Delay(120);
        var trSettingsNav = NavTarget(SettingsNav);
        SetNavThumbManual(trSettingsNav.X, trSettingsNav.Width, 1.0);
        RootSurface.UpdateLayout();
        HomeGlassLayer.InvalidateVisual();
        DrawHome(12.0f);

        byte srcAlpha = 0;
        if (HomeGlassLayer.Source is BitmapSource srcBmp && srcBmp.PixelWidth > 500 && srcBmp.PixelHeight > 375)
        {
            var px = new byte[4];
            srcBmp.CopyPixels(new Int32Rect(500, 375, 1, 1), px, 4, 0);
            srcAlpha = px[3];
        }

        var trTarget = new RenderTargetBitmap(1000, 750, 96, 96, PixelFormats.Pbgra32);
        trTarget.Render(RootSurface);
        var trPixels = new byte[1000 * 750 * 4];
        trTarget.CopyPixels(trPixels, 4000, 0);
        var trAlpha = trPixels[(375 * 1000 + 500) * 4 + 3];
        byte snapAlpha = trAlpha;

        if (trAlpha < 240 && srcAlpha >= 240 && HomeGlassLayer.Source is BitmapSource liveSrc)
        {
            int bw = liveSrc.PixelWidth, bh = liveSrc.PixelHeight, stride = bw * 4;
            var raw = new byte[stride * bh];
            liveSrc.CopyPixels(raw, stride, 0);
            var frozen = BitmapSource.Create(bw, bh, 96, 96, PixelFormats.Pbgra32, null, raw, stride);
            frozen.Freeze();
            HomeGlassLayer.Source = frozen;
            RootSurface.UpdateLayout();
            trTarget.Clear();
            trTarget.Render(RootSurface);
            trTarget.CopyPixels(trPixels, 4000, 0);
            snapAlpha = trPixels[(375 * 1000 + 500) * 4 + 3];
            HomeGlassLayer.Source = _homeRenderer.Presenter.Source;
            trAlpha = snapAlpha;
        }

        SavePng(trTarget, Path.Combine(folder, "settings-tr.png"));
        Report($"Captured settings-tr.png (trAlpha={trAlpha}, srcAlpha={srcAlpha}, snapAlpha={snapAlpha}, img={HomeGlassLayer.ActualWidth:F0}x{HomeGlassLayer.ActualHeight:F0}, op={HomeGlassLayer.Opacity:F2}, vis={HomeGlassLayer.Visibility}, root={RootSurface.ActualWidth:F0}x{RootSurface.ActualHeight:F0}, rnd={_homeRenderer.Width}x{_homeRenderer.Height}, active={_homeActive})");
        if (trAlpha < 240)
            throw new InvalidOperationException($"Transparent backdrop in settings-tr.png: trAlpha={trAlpha}, srcAlpha={srcAlpha}, snapAlpha={snapAlpha}, img={HomeGlassLayer.ActualWidth:F0}x{HomeGlassLayer.ActualHeight:F0}, op={HomeGlassLayer.Opacity:F2}, vis={HomeGlassLayer.Visibility}, root={RootSurface.ActualWidth:F0}x{RootSurface.ActualHeight:F0}, active={_homeActive}");

        // Restore English cleanly.
        _initializingLanguage = true;
        LanguageChoice.SelectedIndex = 0;
        _initializingLanguage = false;
        _settings = _settings with { English = true };
        EnglishUi.ApplyLanguage(true);
        ApplyDynamicLanguageRefresh();

        // Inspect the editor using only the synthetic test clip.
        if (File.Exists(firstReplay))
        {
            var clip = new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
                new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant");
            ChromeGlass.ApplyGlobalStyle(GlassStyleProfile.AppleLiquidGlass, false);
            var editor = new ClipEditor(clip, fixtureFolder, _root, true, _ => { })
                { Width = 1000, Height = 750, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                editor.Show();
                await Task.Delay(500);
                await Dispatcher.Yield(DispatcherPriority.Render);
                editor.UpdateLayout();
                var view = new RenderTargetBitmap(1000, 750, 96, 96, PixelFormats.Pbgra32);
                view.Render(editor.EditorRoot);
                SavePng(view, Path.Combine(folder, "editor.png"));
            }
            finally { editor.Close(); }
        }
    }
}

