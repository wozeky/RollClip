using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private async void OnMotionDemoRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnMotionDemoRendered;
        const double width = 1000;
        const double height = 750;

        Process? backdropProcess = null;
        string? hwndFile = null;
        string? reportPath = null;
        var reportLines = new List<string>();

        void RecordDiag(string phase)
        {
            var line = $"[{DateTime.UtcNow:HH:mm:ss.fff}] {phase}: {FormatDesktopGlassDiagnostics()}";
            reportLines.Add(line);
            Trace.WriteLine(line);
        }

        try
        {
            var markerPath = Path.GetFullPath(_smokeMarker!);
            var markerDirectory = Path.GetDirectoryName(markerPath)!;
            Directory.CreateDirectory(markerDirectory);
            Directory.CreateDirectory(_root);
            reportPath = Path.Combine(markerDirectory, "rollclip-motion-demo.txt");

            // ToolTipOpening is direct. Suppress it at each owner (including disabled buttons)
            // for the lifetime of this dedicated --motion-demo process.
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(static (_, e) => e.Handled = true));
            CloseOpenToolTips();

            Width = width;
            Height = height;
            WindowState = WindowState.Normal;
            var workArea = SystemParameters.WorkArea;
            var centerLeft = Math.Max(workArea.Left + 12, workArea.Left + (workArea.Width - width) * 0.5);
            var centerTop = Math.Max(workArea.Top + 9, workArea.Top + (workArea.Height - height) * 0.5);
            Left = centerLeft;
            Top = centerTop;

            reportLines.Add($"MotionDemo start: screen={SystemParameters.PrimaryScreenWidth:F0}x{SystemParameters.PrimaryScreenHeight:F0}, workArea={workArea.Width:F0}x{workArea.Height:F0}, window={width:F0}x{height:F0} at ({centerLeft:F0},{centerTop:F0})");

            SyncMotionCraft();
            ShowPanel("home");
            UpdateLayout();

            // Launch a separate-process animated backdrop so XamlTemplates.FX.Wpf can bind a foreign
            // top-level HWND via CaptureSourceWindow and keep the glass window visible to external gdigrab.
            hwndFile = Path.Combine(_root, "motion-backdrop.hwnd");
            var (process, backdropHwnd, launchStatus) = await StartMotionBackdropProcessAsync(hwndFile);
            backdropProcess = process;
            reportLines.Add($"MotionBackdropWindow launch: {launchStatus}, pid={process?.Id.ToString(CultureInfo.InvariantCulture) ?? "none"}, exited={process?.HasExited}, hwnd=0x{backdropHwnd:X}");

            Topmost = true;
            Activate();
            if (backdropHwnd != 0)
            {
                await Task.Delay(320);
                AttachMotionBackdropSource(backdropHwnd, out var attachResult);
                reportLines.Add($"CaptureSourceWindow bind: {attachResult}");
                await Task.Delay(650);
                RecordDiag("after-attach-default");
            }
            else
            {
                reportLines.Add("CaptureSourceWindow bind: skipped (no valid foreign HWND)");
                RecordDiag("fallback-start");
            }

            async Task GlideToAsync(double offsetX, double offsetY, int durationMs)
            {
                var maxX = Math.Max(0, (workArea.Width - width) * 0.45);
                var maxY = Math.Max(0, (workArea.Height - height) * 0.42);
                var targetLeft = centerLeft + Math.Clamp(offsetX, -maxX, maxX);
                var targetTop = centerTop + Math.Clamp(offsetY, -maxY, maxY);
                var startLeft = Left;
                var startTop = Top;

                var sw = Stopwatch.StartNew();
                while (true)
                {
                    var progress = Math.Clamp(sw.Elapsed.TotalMilliseconds / Math.Max(1, durationMs), 0.0, 1.0);
                    // Smooth cubic ease-in-out so the live refraction glides organically across the backdrop.
                    var eased = progress < 0.5
                        ? 4.0 * progress * progress * progress
                        : 1.0 - Math.Pow(-2.0 * progress + 2.0, 3.0) / 2.0;

                    Left = startLeft + (targetLeft - startLeft) * eased;
                    Top = startTop + (targetTop - startTop) * eased;

                    if (progress >= 1.0)
                        break;
                    await Task.Delay(16);
                }
            }

            // 1. Home: live desktop refraction glide + DurationFillPill Morph/Fold + Glass Toast open/close
            await Task.Delay(650);
            await GlideToAsync(+78, -32, 900);
            await GlideToAsync(-74, +34, 1100);
            await GlideToAsync(0, 0, 800);

            ReplayLength.SelectedIndex = 4; // 180s (Morph expand)
            await Task.Delay(620);
            ReplayLength.SelectedIndex = 1; // 30s (Fold fast shrink)
            await Task.Delay(520);
            await MotionCraft.DemoPressAsync(SaveReplayButton);
            ShowSuccessFeedback("Clip saved · F8", SaveReplayButton);
            await Task.Delay(720);
            DismissToast();
            await Task.Delay(420);

            // 2. Library: Sliding ActiveNavThumb + Asymmetric Gooey+ (Unfold open & Fold close)
            var fixtureFolder = Path.Combine(markerDirectory, "rollclip-replay");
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

            CloseOpenToolTips();
            await DemoNavDragAsync();
            if (!LibraryPanel.IsVisible)
                throw new InvalidOperationException("Navigation drag did not select Library.");
            await Task.Delay(680);
            await MotionCraft.DemoPressAsync(GooeyPlusButton);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Unfold open
            await Task.Delay(620);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Fold fast close
            await Task.Delay(480);

            // Exercise the standard menu template without executing any file or sharing commands.
            var menu = new ContextMenu
            {
                PlacementTarget = GallerySearch,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                Items = { new MenuItem { Header = T("Yapıştır", "Paste") }, new MenuItem { Header = T("Tümünü seç", "Select all") } }
            };
            menu.IsOpen = true;
            await Task.Delay(720);
            menu.IsOpen = false;
            await Task.Delay(240);

            // 3. Settings: Sliding ActiveNavThumb + GlassStyleProfile (Frosted/Crystal/Lite) + ReduceTransparency + Morph Dropdown
            CloseOpenToolTips();
            ShowPanel("settings");
            await Task.Delay(620);
            SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
            await Task.Delay(320);

            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Frosted;
            await Task.Delay(650);
            RecordDiag("settings-frosted");
            await GlideToAsync(+48, -14, 650);

            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Crystal;
            await Task.Delay(450);
            RecordDiag("settings-crystal");
            await GlideToAsync(-52, +22, 850);
            await GlideToAsync(0, 0, 620);

            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Lite;
            await Task.Delay(800);
            RecordDiag("settings-lite");

            ReduceTransparency.IsChecked = true;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
            await Task.Delay(800);
            RecordDiag("settings-reduce-transparency");

            ReduceTransparency.IsChecked = false;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());

            // 3b. Apple Liquid Glass (shayann07/liquidglass SkSL) live showcase in the recorded video
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.AppleLiquidGlass;
            await Task.Delay(700);
            RecordDiag("settings-apple-liquid-glass");

            SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
            await Task.Delay(320);
            await DemoGainSweepAsync();

            CloseOpenToolTips();
            if (_appleNavController is not null)
                await _appleNavController.DemoDragToAsync(1);
            ShowPanel("library");
            await Task.Delay(520);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
            await Task.Delay(580);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs());
            await Task.Delay(460);

            ShowPanel("home");
            await Task.Delay(420);
            _homeMergeHost?.PulseButtonForDemo(0, true);
            await Task.Delay(260);
            _homeMergeHost?.PulseButtonForDemo(0, false);
            await Task.Delay(360);
            _homeMergeHost?.PulseButtonForDemo(2, true);
            await Task.Delay(240);
            _homeMergeHost?.PulseButtonForDemo(2, false);
            await Task.Delay(420);

            // Calibration only: stationary control without pointer input, with
            // known stripes crossing the edge to make displacement visible.
            if (AppleLiquidGlassSession.TryGet(BackdropStage, out var calibration) && calibration is not null)
            {
                var stripes = new System.Windows.Media.LinearGradientBrush
                {
                    MappingMode = System.Windows.Media.BrushMappingMode.Absolute,
                    StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(26, 14),
                    SpreadMethod = System.Windows.Media.GradientSpreadMethod.Repeat
                };
                var dark = System.Windows.Media.Color.FromRgb(16, 29, 63);
                var blue = System.Windows.Media.Color.FromRgb(54, 159, 194);
                stripes.GradientStops.Add(new System.Windows.Media.GradientStop(dark, 0));
                stripes.GradientStops.Add(new System.Windows.Media.GradientStop(dark, 0.68));
                stripes.GradientStops.Add(new System.Windows.Media.GradientStop(blue, 0.70));
                stripes.GradientStops.Add(new System.Windows.Media.GradientStop(blue, 0.98));
                var band = new System.Windows.Controls.Border
                {
                    Background = stripes, Opacity = 0.76, IsHitTestVisible = false
                };
                BackdropStage.Children.Add(band);
                try
                {
                    UpdateLayout();
                    calibration.InvalidateBackdrop(recapturingNow: true);
                    await Task.Delay(600);
                    if (LiquidGlassEffect.ShellStatus == "ps_3_0 compiled" && !DurationPillHost.HasRestingFold)
                        throw new InvalidOperationException("Idle lens missed the new calibration backdrop.");
                    RecordDiag("apple-fold-idle");
                    var capturesBefore = calibration.BackdropCaptureCount;
                    RecordDiag("apple-stage-motion-start");
                    for (var frame = 1; frame <= 36; frame++)
                    {
                        TrackGlassTransition(0.5 - 0.5 * Math.Cos(Math.PI * frame / 18));
                        await Task.Delay(33);
                    }
                    TrackGlassTransition(0);
                    RecordDiag("apple-stage-motion-end");
                    // No layout, stage transform or Skia invalidation here.
                    // Only the background brush moves under the stationary faces.
                    var sweep = new System.Windows.Media.TranslateTransform();
                    calibration.SetBackdropMotion(true);
                    if (LiquidGlassEffect.ShellStatus == "ps_3_0 compiled" && !DurationPillHost.HasRestingFold)
                        throw new InvalidOperationException("Moving backdrop sampler was not bound.");
                    stripes.Transform = sweep;
                    for (var step = 1; step <= 48; step++)
                    {
                        sweep.X = 32 * (1 - Math.Cos(Math.PI * step / 24));
                        await Task.Delay(33);
                    }
                    stripes.Transform = System.Windows.Media.Transform.Identity;
                    calibration.SetBackdropMotion(false);
                    if (LiquidGlassEffect.ShellStatus == "ps_3_0 compiled" && !DurationPillHost.HasRestingFold)
                        throw new InvalidOperationException("Static backdrop sampler did not resume.");
                    RecordDiag("apple-live-sweep-end");
                    reportLines.Add($"Stage motion backdrop captures: {calibration.BackdropCaptureCount - capturesBefore}");
                    async Task CheckFaces(Window window, string page)
                    {
                        window.UpdateLayout();
                        await Task.Delay(950);
                        var count = FoldEdge.CountActive(window);
                        reportLines.Add($"Resting glass faces on {page}: {count}");
                        if (LiquidGlassEffect.ShellStatus == "ps_3_0 compiled" && count < 2)
                            throw new InvalidOperationException($"Missing template glass on {page}");
                    }
                    await CheckFaces(this, "Home");
                    ShowPanel("library");
                    await CheckFaces(this, "Library");
                    ShowPanel("settings");
                    SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
                    await CheckFaces(this, "Settings");

                    async Task CheckDialog(Window dialog, string stageName, string page)
                    {
                        dialog.Owner = this;
                        if (dialog.FindName(stageName) is not Grid stage)
                            throw new InvalidOperationException("No backdrop on " + page);
                        // Install the optical target before the first snapshot. Wait for
                        // the actual content render, not just the Loaded notification.
                        var painted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        dialog.ContentRendered += (_, _) => painted.TrySetResult(true);
                        stage.Children.Add(new Border { Background = stripes, Opacity = 0.76, IsHitTestVisible = false });
                        dialog.Show();
                        try
                        {
                            await painted.Task.WaitAsync(TimeSpan.FromSeconds(30));
                            await CheckFaces(dialog, page);
                            await Task.Delay(1200);
                        }
                        finally { dialog.Close(); }
                    }
                    if (File.Exists(firstReplay))
                    {
                        var sample = new Clip(Guid.NewGuid(), firstReplay, "Glass check", DateTimeOffset.UtcNow,
                            new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay));
                        await CheckDialog(new ClipEditor(sample, fixtureFolder, markerDirectory, true, _ => { }),
                            "EditorBackdrop", "Editor");
                    }
                    await CheckDialog(new DiscordShareDialog(true, markerDirectory), "DiscordBackdrop", "Sharing");
                    ShowPanel("home");
                }
                finally
                {
                    BackdropStage.Children.Remove(band);
                    UpdateLayout();
                    calibration.InvalidateBackdrop(recapturingNow: true);
                }
            }

            // Restore Default so existing CI assertions stay unchanged.
            ShowPanel("settings");
            SettingsTab_Click(SettingsTabAppearance, new RoutedEventArgs());
            await Task.Delay(260);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Default;
            await Task.Delay(750);
            RecordDiag("settings-default-restored");

            LanguageChoice.IsDropDownOpen = true;
            await Task.Delay(520);
            LanguageChoice.IsDropDownOpen = false;
            await Task.Delay(340);

            SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
            await Task.Delay(380);
            var originalAudio = DesktopAudio.IsChecked;
            DesktopAudio.IsChecked = originalAudio != true;
            await Task.Delay(460);
            DesktopAudio.IsChecked = originalAudio;
            await Task.Delay(320);
            await DemoGainSweepAsync();
            RecordDiag("controls-exercised");

            // 4. Return to Home (sliding thumb back) + gentle settling glide
            CloseOpenToolTips();
            ShowPanel("home");
            await Task.Delay(150);
            ShowPanel("library");
            await Task.Delay(150);
            ShowPanel("home");
            await Task.Delay(450);
            await GlideToAsync(+40, -16, 600);
            await GlideToAsync(0, 0, 600);
            await Task.Delay(500);

            RecordDiag("completed");
            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            reportLines.Add("Motion demo failed: " + error);
            Trace.WriteLine("Motion demo failed: " + error);
            Application.Current.Shutdown(1);
        }
        finally
        {
            CloseOpenToolTips();
            Topmost = false;
            DetachMotionBackdropSource();
            var stopSummary = StopMotionBackdropProcess(backdropProcess, hwndFile);
            reportLines.Add("MotionBackdropWindow cleanup: " + stopSummary);
            if (!string.IsNullOrEmpty(reportPath))
            {
                try { File.WriteAllLines(reportPath, reportLines); }
                catch (Exception ioError) when (ioError is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine("Could not write motion demo report: " + ioError.Message);
                }
            }
        }
    }

    private async Task DemoGainSweepAsync()
    {
        var start = SystemGain.Value;
        MotionCraft.SetDemoSliderDrag(SystemGain, true);
        try
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 1200)
            {
                var phase = elapsed.Elapsed.TotalMilliseconds / 1200;
                SystemGain.Value = Math.Round(start + (165 - start) * Math.Pow(Math.Sin(Math.PI * phase), 2));
                await Task.Delay(16);
            }
        }
        finally
        {
            SystemGain.Value = start;
            MotionCraft.SetDemoSliderDrag(SystemGain, false);
        }
        await Task.Delay(360);
    }

    private static async Task<(Process? Process, nint Hwnd, string Status)> StartMotionBackdropProcessAsync(string hwndFile)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
            return (null, 0, "missing executable path");

        try
        {
            if (File.Exists(hwndFile))
                File.Delete(hwndFile);

            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("--motion-backdrop");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add(hwndFile);

            var process = Process.Start(startInfo);
            if (process is null)
                return (null, 0, "Process.Start returned null");

            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (process.HasExited)
                    return (process, 0, $"exited prematurely (code={process.ExitCode})");

                if (File.Exists(hwndFile))
                {
                    try
                    {
                        var text = (await File.ReadAllTextAsync(hwndFile)).Trim();
                        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw)
                            && raw != 0
                            && IsBackdropWindowValid((nint)raw))
                        {
                            return (process, (nint)raw, $"ready in {deadline.ElapsedMilliseconds}ms");
                        }
                    }
                    catch (IOException)
                    {
                        // Retry briefly if file move is still settling.
                    }
                }

                await Task.Delay(50);
            }

            return (process, 0, "timed out waiting for HWND");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine("Motion backdrop launch failed: " + error.Message);
            return (null, 0, $"exception ({error.GetType().Name}: {error.Message})");
        }
    }

    private static string StopMotionBackdropProcess(Process? process, string? hwndFile)
    {
        var summary = "not started";
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(1500))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(2000);
                        summary = $"killed (code={process.ExitCode})";
                    }
                    else
                    {
                        summary = $"closed cleanly (code={process.ExitCode})";
                    }
                }
                else
                {
                    summary = $"already exited (code={process.ExitCode})";
                }
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                summary = $"cleanup error ({error.GetType().Name}: {error.Message})";
                Trace.WriteLine("Motion backdrop cleanup notice: " + error.Message);
            }
            finally
            {
                process.Dispose();
            }
        }

        if (!string.IsNullOrEmpty(hwndFile))
        {
            try
            {
                if (File.Exists(hwndFile))
                    File.Delete(hwndFile);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine("Motion backdrop hwnd cleanup notice: " + error.Message);
            }
        }

        return summary;
    }

    [DllImport("user32.dll", EntryPoint = "IsWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsBackdropWindowValid(nint hwnd);
}
