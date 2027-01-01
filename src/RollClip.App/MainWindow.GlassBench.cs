using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private sealed record GlassBenchPhaseResult(
        string Mode,
        string Phase,
        double DurationSeconds,
        double CpuPercentMachine,
        double WorkingSetMiB,
        double PrivateMemoryMiB,
        double GcHeapMiB,
        long GcAllocatedBytesDelta,
        long BackdropCaptures,
        double LastBackdropCaptureMs,
        long SurfaceRedraws,
        double AvgSurfaceRedrawMs,
        long NavLensRedraws,
        long MergeRedraws,
        int ActiveSpringsAtEnd,
        long Trims);

    private sealed record GlassVisualMetrics(
        double HomeMeanAbsRgbDiffVsLegacy,
        double HomeMaxChannelDiffVsLegacy,
        double HomePanelDiffPercentPixels,
        double AppleHomeRimPeakLuminance,
        double LegacyHomeRimPeakLuminance,
        double NavLensDragMeanDiff,
        double SliderLensDragMeanDiff,
        double MetaballMergeMeanDiff,
        double BackdropMeanAbsRgbDiffAppleVsRaw,
        string? Error);

    private async void OnGlassBenchRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnGlassBenchRendered;
        var outDir = Path.GetFullPath(_smokeMarker!);
        Directory.CreateDirectory(outDir);

        var phases = new List<GlassBenchPhaseResult>();
        var foldBound = false;
        var notes = new List<string>();
        GlassVisualMetrics visual = new(0, 0, 0, 0, 0, 0, 0, 0, 0, null);
        var wpfTier = RenderCapability.Tier >> 16;

        try
        {
            const double width = 1000;
            const double height = 750;
            Width = width;
            Height = height;
            WindowState = WindowState.Normal;
            Left = 24;
            Top = 24;
            SyncMotionCraft();
            ShowPanel("home");
            UpdateLayout();
            await Task.Delay(250);

            if (_homeBench)
            {
                await MeasureHomeAsync(outDir);
                Application.Current.Shutdown(0);
                return;
            }
            // Seed two deterministic library clips if fixtures exist next to marker.
            var fixtureFolder = Path.Combine(Path.GetDirectoryName(outDir) ?? outDir, "rollclip-replay");
            var firstReplay = Path.Combine(fixtureFolder, "replay-0.mp4");
            var secondReplay = Path.Combine(fixtureFolder, "replay-1.mp4");
            if (File.Exists(firstReplay) && File.Exists(secondReplay) && _store is not null)
            {
                _store.Add(new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
                    new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant", Favorite: true));
                _store.Add(new Clip(Guid.NewGuid(), secondReplay, "Ace round", DateTimeOffset.UtcNow.AddMinutes(-2),
                    new FileInfo(secondReplay).Length, Mp4.ReadDuration(secondReplay), Game: "Counter-Strike 2"));
                RefreshLibrary();
            }

            RenderTargetBitmap CaptureRoot()
            {
                UpdateLayout();
                RootSurface.UpdateLayout();
                ChromeGlass.ForceAppleGlassRedrawAll();
                _appleNavController?.ForceRender();
                var w = Math.Max(1, (int)Math.Round(RootSurface.ActualWidth));
                var h = Math.Max(1, (int)Math.Round(RootSurface.ActualHeight));
                var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(RootSurface);
                return bmp;
            }

            static void SavePng(BitmapSource bmp, string path)
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(path);
                enc.Save(fs);
            }

            static byte[] CopyBgra(BitmapSource bmp)
            {
                var stride = bmp.PixelWidth * 4;
                var buf = new byte[stride * bmp.PixelHeight];
                bmp.CopyPixels(buf, stride, 0);
                return buf;
            }

            static (double MeanDiff, double MaxDiff, double PctChanged) ComparePixels(byte[] a, byte[] b)
            {
                var len = Math.Min(a.Length, b.Length);
                if (len < 4) return (0, 0, 0);
                long sum = 0;
                int max = 0;
                long changed = 0;
                long pixels = len / 4;
                for (var i = 0; i < len; i += 4)
                {
                    var db = Math.Abs(a[i] - b[i]);
                    var dg = Math.Abs(a[i + 1] - b[i + 1]);
                    var dr = Math.Abs(a[i + 2] - b[i + 2]);
                    sum += dr + dg + db;
                    var pxMax = Math.Max(dr, Math.Max(dg, db));
                    if (pxMax > max) max = pxMax;
                    if (pxMax > 4) changed++;
                }
                return (sum / (double)(pixels * 3), max, (changed * 100.0) / pixels);
            }

            static double PeakLuminance(byte[] bgra, int w, int h, int x0, int y0, int x1, int y1)
            {
                x0 = Math.Clamp(x0, 0, w - 1);
                x1 = Math.Clamp(x1, x0, w - 1);
                y0 = Math.Clamp(y0, 0, h - 1);
                y1 = Math.Clamp(y1, y0, h - 1);
                double peak = 0;
                for (var y = y0; y <= y1; y++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        var i = (y * w + x) * 4;
                        var luma = 0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i];
                        if (luma > peak) peak = luma;
                    }
                }
                return peak;
            }

            static void SaveDiffHeatmap(byte[] a, byte[] b, int w, int h, string path)
            {
                var outPx = new byte[w * h * 4];
                for (var i = 0; i < Math.Min(a.Length, Math.Min(b.Length, outPx.Length)); i += 4)
                {
                    var diff = (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2])) / 3.0;
                    var amp = (byte)Math.Clamp(diff * 5.0, 0, 255);
                    outPx[i] = (byte)Math.Clamp(amp * 1.15, 0, 255);     // B
                    outPx[i + 1] = (byte)Math.Clamp(amp * 0.65, 0, 255); // G
                    outPx[i + 2] = amp;                                   // R
                    outPx[i + 3] = 255;
                }
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, outPx, w * 4);
                SavePng(bmp, path);
            }

            async Task<GlassBenchPhaseResult> RunPhaseAsync(string modeName, string phaseName, Func<Task> action)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                var appleSession = AppleLiquidGlassSession.TryGet(BackdropStage, out var s) ? s : null;
                appleSession?.ResetTelemetry();
                var startNavCount = _appleNavController?.RenderCount ?? 0;
                var startMergeCount = (_homeMergeHost?.RenderCount ?? 0) + (_gooeyMergeHost?.RenderCount ?? 0);

                using var proc = Process.GetCurrentProcess();
                var cpuStart = proc.TotalProcessorTime;
                var gcStart = GC.GetTotalAllocatedBytes(precise: false);
                var sw = Stopwatch.StartNew();

                await action();

                sw.Stop();
                proc.Refresh();
                var cpuElapsed = (proc.TotalProcessorTime - cpuStart).TotalSeconds;
                var machineCpuSec = Math.Max(0.001, sw.Elapsed.TotalSeconds * Environment.ProcessorCount);
                var gcDelta = Math.Max(0L, GC.GetTotalAllocatedBytes(precise: false) - gcStart);

                appleSession = AppleLiquidGlassSession.TryGet(BackdropStage, out var sAfter) ? sAfter : appleSession;
                var redraws = appleSession?.SurfaceRedrawCount ?? 0;
                var avgRedraw = redraws > 0 ? (appleSession!.TotalSurfaceRedrawMs / redraws) : 0.0;

                return new GlassBenchPhaseResult(
                    Mode: modeName,
                    Phase: phaseName,
                    DurationSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                    CpuPercentMachine: Math.Round((cpuElapsed / machineCpuSec) * 100.0, 2),
                    WorkingSetMiB: Math.Round(proc.WorkingSet64 / 1048576.0, 2),
                    PrivateMemoryMiB: Math.Round(proc.PrivateMemorySize64 / 1048576.0, 2),
                    GcHeapMiB: Math.Round(GC.GetTotalMemory(forceFullCollection: false) / 1048576.0, 2),
                    GcAllocatedBytesDelta: gcDelta,
                    BackdropCaptures: appleSession?.BackdropCaptureCount ?? 0,
                    LastBackdropCaptureMs: Math.Round(appleSession?.LastBackdropCaptureMs ?? 0.0, 2),
                    SurfaceRedraws: redraws,
                    AvgSurfaceRedrawMs: Math.Round(avgRedraw, 2),
                    NavLensRedraws: (_appleNavController?.RenderCount ?? 0) - startNavCount,
                    MergeRedraws: ((_homeMergeHost?.RenderCount ?? 0) + (_gooeyMergeHost?.RenderCount ?? 0)) - startMergeCount,
                    ActiveSpringsAtEnd: MotionCraft.Springs.ActiveCount,
                    Trims: appleSession?.TrimCount ?? 0);
            }

            void SetStyle(GlassStyleProfile style)
            {
                _settings = _settings with { GlassStyle = style, ReduceTransparency = false };
                GlassStyleChoice.SelectedIndex = (int)style;
                SyncGlassStyle();
                UpdateLayout();
            }

            async Task RunInteractiveSequenceAsync()
            {
                ShowPanel("home");
                await Task.Delay(120);
                _homeMergeHost?.PulseButtonForDemo(0, true);
                await Task.Delay(180);
                _homeMergeHost?.PulseButtonForDemo(0, false);
                await Task.Delay(160);
                ShowPanel("library");
                await Task.Delay(220);
                GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
                await Task.Delay(260);
                GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
                await Task.Delay(220);
                ShowPanel("settings");
                SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
                await Task.Delay(180);
                MotionCraft.SetDemoSliderDrag(SystemGain, true);
                for (var i = 0; i <= 10; i++)
                {
                    SystemGain.Value = 60 + i * 10;
                    await Task.Delay(25);
                }
                MotionCraft.SetDemoSliderDrag(SystemGain, false);
                SystemGain.Value = 100;
                await Task.Delay(180);
                ShowPanel("home");
                await Task.Delay(200);
            }

            // Benchmark all legacy presets + AppleLiquidGlass
            var styles = new (string Name, GlassStyleProfile Profile)[]
            {
                ("LegacyDefault", GlassStyleProfile.Default),
                ("LegacyFrosted", GlassStyleProfile.Frosted),
                ("LegacyCrystal", GlassStyleProfile.Crystal),
                ("LegacyLite", GlassStyleProfile.Lite),
                ("AppleLiquidGlass", GlassStyleProfile.AppleLiquidGlass)
            };

            RenderTargetBitmap? legacyHomeBmp = null;
            RenderTargetBitmap? appleHomeBmp = null;
            byte[]? rawBackdropPx = null;

            // Capture raw BackdropStage for reference.
            var rawBmp = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            rawBmp.Render(BackdropStage);
            rawBackdropPx = CopyBgra(rawBmp);

            foreach (var (name, profile) in styles)
            {
                if (profile == GlassStyleProfile.AppleLiquidGlass)
                {
                    phases.Add(await RunPhaseAsync(name, "cold_switch", async () =>
                    {
                        SetStyle(profile);
                        await Task.Delay(320);
                        ShowPanel("home");
                        UpdateLayout();
                    }));
                }
                else
                {
                    SetStyle(profile);
                    await Task.Delay(320);
                    ShowPanel("home");
                    UpdateLayout();
                }

                phases.Add(await RunPhaseAsync(name, "idle_2s", () => Task.Delay(2000)));
                phases.Add(await RunPhaseAsync(name, "interactive", RunInteractiveSequenceAsync));

                if (profile == GlassStyleProfile.Default)
                {
                    ShowPanel("home");
                    legacyHomeBmp = CaptureRoot();
                    SavePng(legacyHomeBmp, Path.Combine(outDir, "01-legacy-default-home.png"));

                    ShowPanel("library");
                    await Task.Delay(200);
                    SavePng(CaptureRoot(), Path.Combine(outDir, "03-legacy-default-library.png"));

                    ShowPanel("settings");
                    SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
                    await Task.Delay(200);
                    SavePng(CaptureRoot(), Path.Combine(outDir, "05-legacy-default-settings.png"));
                }
                else if (profile == GlassStyleProfile.AppleLiquidGlass)
                {
                    // Capture Home (rest)
                    ShowPanel("home");
                    await Task.Delay(200);
                    appleHomeBmp = CaptureRoot();
                    SavePng(appleHomeBmp, Path.Combine(outDir, "02-apple-liquid-glass-home.png"));

                    foldBound = DurationPillHost.HasRestingFold;
                    if (LiquidGlassEffect.ShellStatus == "ps_3_0 compiled" && !foldBound)
                        throw new InvalidOperationException("Duration pill did not bind the full fold at rest.");

                    // Capture Library (rest)
                    ShowPanel("library");
                    await Task.Delay(220);
                    SavePng(CaptureRoot(), Path.Combine(outDir, "04-apple-liquid-glass-library.png"));

                    // Capture Library Gooey+ open merge neck
                    GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
                    await Task.Delay(280);
                    SavePng(CaptureRoot(), Path.Combine(outDir, "09b-apple-gooey-merge.png"));
                    GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
                    await Task.Delay(220);

                    // Capture Settings Appearance
                    ShowPanel("settings");
                    SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
                    await Task.Delay(220);
                    SavePng(CaptureRoot(), Path.Combine(outDir, "06-apple-liquid-glass-settings.png"));

                    // Capture Top Nav Lens mid-drag (between Home and Library)
                    ShowPanel("home");
                    await Task.Delay(150);
                    var navRestPx = CopyBgra(CaptureRoot());
                    _appleNavController?.HoldAtMidpointForCapture(0, 1);
                    var navDragBmp = CaptureRoot();
                    SavePng(navDragBmp, Path.Combine(outDir, "07-apple-nav-lens-drag.png"));
                    var navDragDiff = ComparePixels(navRestPx, CopyBgra(navDragBmp)).MeanDiff;
                    _appleNavController?.NotifyTabSelected(0, animate: false);

                    // Capture Lensed Slider mid-drag on Settings -> Audio
                    ShowPanel("settings");
                    SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
                    await Task.Delay(200);
                    SystemGain.Value = 128;
                    UpdateLayout();
                    var sliderRestPx = CopyBgra(CaptureRoot());
                    double RailY() => SystemGain.TranslatePoint(new Point(0, SystemGain.ActualHeight / 2), this).Y;
                    var restY = RailY();
                    MotionCraft.SetDemoSliderDrag(SystemGain, true);
                    await Task.Delay(220);
                    LiquidGlassSliderDecorator.ForceRenderForCapture(SystemGain);
                    foreach (var gain in new[] { 0, 100, 200, 128 })
                    {
                        SystemGain.Value = gain;
                        UpdateLayout();
                        var lensY = LiquidGlassSliderDecorator.LensCenterY(SystemGain, this);
                        if (Math.Abs(RailY() - restY) > 1 || Math.Abs(lensY - RailY()) > 1)
                            throw new InvalidOperationException($"Slider drift at {gain}: rest={restY}, rail={RailY()}, lens={lensY}");
                    }
                    var sliderDragBmp = CaptureRoot();
                    SavePng(sliderDragBmp, Path.Combine(outDir, "08-apple-slider-lens-drag.png"));
                    var sliderDragDiff = ComparePixels(sliderRestPx, CopyBgra(sliderDragBmp)).MeanDiff;
                    MotionCraft.SetDemoSliderDrag(SystemGain, false);

                    // Capture Metaball Merge (Home 3-button pulled)
                    ShowPanel("home");
                    await Task.Delay(180);
                    var mergeRestPx = CopyBgra(CaptureRoot());
                    _homeMergeHost?.PulseButtonForDemo(0, true);
                    await Task.Delay(180);
                    var mergePulledBmp = CaptureRoot();
                    SavePng(mergePulledBmp, Path.Combine(outDir, "09-apple-metaball-merge.png"));
                    var mergeDiff = ComparePixels(mergeRestPx, CopyBgra(mergePulledBmp)).MeanDiff;
                    _homeMergeHost?.PulseButtonForDemo(0, false);

                    // Gaming / Armed Pause Phase — must trigger 0 redraws and trim Skia buffers!
                    phases.Add(await RunPhaseAsync("AppleLiquidGlass_ArmedPaused", "armed_idle_2s", async () =>
                    {
                        SetReplayArmed(true);
                        await Task.Delay(2000);
                    }));
                    SetReplayArmed(false);

                    // Compute visual quality metrics from real pixels.
                    if (legacyHomeBmp is not null && appleHomeBmp is not null)
                    {
                        var legPx = CopyBgra(legacyHomeBmp);
                        var appPx = CopyBgra(appleHomeBmp);
                        var (meanDiff, maxDiff, pct) = ComparePixels(legPx, appPx);
                        var appVsRaw = ComparePixels(appPx, rawBackdropPx).MeanDiff;
                        var appRim = PeakLuminance(appPx, appleHomeBmp.PixelWidth, appleHomeBmp.PixelHeight, 320, 0, 680, 72);
                        var legRim = PeakLuminance(legPx, legacyHomeBmp.PixelWidth, legacyHomeBmp.PixelHeight, 320, 0, 680, 72);
                        SaveDiffHeatmap(legPx, appPx, appleHomeBmp.PixelWidth, appleHomeBmp.PixelHeight,
                            Path.Combine(outDir, "10-apple-vs-legacy-diff.png"));

                        visual = new GlassVisualMetrics(
                            Math.Round(meanDiff, 2),
                            maxDiff,
                            Math.Round(pct, 2),
                            Math.Round(appRim, 1),
                            Math.Round(legRim, 1),
                            Math.Round(navDragDiff, 2),
                            Math.Round(sliderDragDiff, 2),
                            Math.Round(mergeDiff, 2),
                            Math.Round(appVsRaw, 2),
                            null);
                    }

                    notes.Add(FormatDesktopGlassDiagnostics());
                }
            }

            // Record environment details honestly.
            var gpuInfo = TryQueryGpuName();
            var report = new
            {
                timestampUtc = DateTimeOffset.UtcNow,
                os = Environment.OSVersion.VersionString,
                logicalCpus = Environment.ProcessorCount,
                wpfRenderTier = wpfTier,
                gpuAdapter = gpuInfo,
                softwareOrWarpLikely = wpfTier == 0 || gpuInfo.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) || gpuInfo.Contains("WARP", StringComparison.OrdinalIgnoreCase),
                measurementCaveat = "Measured inside hosted CI window via Process.TotalProcessorTime, WorkingSet64, PrivateMemorySize64, and LiquidGlass.Wpf timers. Hardware GPU frame-time/VRAM cannot be generalized from a software/virtualized adapter.",
                phases,
                visual,
                notes
            };

            var jsonPath = Path.Combine(outDir, "glass-benchmark.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

            var md = new StringBuilder();
            md.AppendLine("# RollClip Glass Engine Benchmark (Measured)");
            md.AppendLine();
            md.AppendLine($"- Duration pill full refraction bound at rest without input: {foldBound}");
            md.AppendLine($"- Optical shell: {LiquidGlassEffect.ShellStatus}");
            md.AppendLine("- Slider center drift within 1 DIP at 0, 100, 200 and 128.");
            md.AppendLine($"- **OS:** `{Environment.OSVersion.VersionString}`");
            md.AppendLine($"- **Logical CPUs:** `{Environment.ProcessorCount}`");
            md.AppendLine($"- **WPF Render Tier:** `{wpfTier}`");
            md.AppendLine($"- **GPU Adapter:** `{gpuInfo}`");
            md.AppendLine();
            md.AppendLine("| Mode | Phase | Dur (s) | CPU % | Working Set (MiB) | Private (MiB) | GC Alloc (KiB) | Backdrop Caps | Cap (ms) | Redraws | Avg Redraw (ms) | Nav | Merge | Springs | Trims |");
            md.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var p in phases)
            {
                md.AppendLine(FormattableString.Invariant(
                    $"| {p.Mode} | {p.Phase} | {p.DurationSeconds:F2} | {p.CpuPercentMachine:F2}% | {p.WorkingSetMiB:F1} | {p.PrivateMemoryMiB:F1} | {p.GcAllocatedBytesDelta / 1024.0:F0} | {p.BackdropCaptures} | {p.LastBackdropCaptureMs:F2} | {p.SurfaceRedraws} | {p.AvgSurfaceRedrawMs:F2} | {p.NavLensRedraws} | {p.MergeRedraws} | {p.ActiveSpringsAtEnd} | {p.Trims} |"));
            }
            md.AppendLine();
            md.AppendLine("## Visual Pixel Metrics");
            md.AppendLine(FormattableString.Invariant($"- Home mean abs RGB diff (Apple vs Legacy Default): `{visual.HomeMeanAbsRgbDiffVsLegacy:F2}` (max `{visual.HomeMaxChannelDiffVsLegacy}`, `{visual.HomePanelDiffPercentPixels:F2}%` pixels changed > 4)"));
            md.AppendLine(FormattableString.Invariant($"- Apple Home rim peak luminance: `{visual.AppleHomeRimPeakLuminance:F1}` vs Legacy: `{visual.LegacyHomeRimPeakLuminance:F1}`"));
            md.AppendLine(FormattableString.Invariant($"- Nav bar lens drag mean RGB diff (mid-drag vs rest): `{visual.NavLensDragMeanDiff:F2}`"));
            md.AppendLine(FormattableString.Invariant($"- Slider lens drag mean RGB diff (drag vs rest): `{visual.SliderLensDragMeanDiff:F2}`"));
            md.AppendLine(FormattableString.Invariant($"- Home metaball merge pull mean RGB diff (pulled vs rest): `{visual.MetaballMergeMeanDiff:F2}`"));
            md.AppendLine(FormattableString.Invariant($"- Apple Home vs raw backdrop mean RGB diff: `{visual.BackdropMeanAbsRgbDiffAppleVsRaw:F2}`"));
            File.WriteAllText(Path.Combine(outDir, "glass-benchmark.md"), md.ToString());

            // Assert gaming pause contract.
            var armed = phases.FirstOrDefault(p => p.Mode == "AppleLiquidGlass_ArmedPaused");
            if (armed is not null && armed.SurfaceRedraws > 0)
                throw new InvalidOperationException($"AppleLiquidGlass redrew {armed.SurfaceRedraws} times while armed!");

            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(outDir, "glass-benchmark-error.txt"), error.ToString());
            Trace.WriteLine("Glass bench failed: " + error);
            Application.Current.Shutdown(1);
        }
    }

    private static string TryQueryGpuName()
    {
        if (!OperatingSystem.IsWindows())
            return "Non-Windows host";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"(Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name) -join '; '\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "Unknown";
            var text = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(4000);
            return string.IsNullOrWhiteSpace(text) ? "Unknown" : text;
        }
        catch (Exception error)
        {
            return $"Query failed ({error.GetType().Name})";
        }
    }
}
