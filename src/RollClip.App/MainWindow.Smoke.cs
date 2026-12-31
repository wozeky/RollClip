using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using RollClip.Core;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace RollClip.App;

public partial class MainWindow
{
    private static async Task VerifyAceOcrAsync()
    {
        var portrait = new RecordedFeed("VALORANT", "");
        byte[] crop = new byte[640 * 360 * 4];
        await portrait.ObserveAsync(crop, 0);
        await portrait.ObserveAsync(crop, 1000);
        for (int y = 86; y <= 116; y++)
        for (int x = 250; x <= 565; x++)
        {
            int p = (640 * y + x) * 4;
            if (x < 300 && (y == 86 || y == 116)) crop[p+1] = crop[p+2] = 245;
            else if (x < 460) crop[p+1] = 192;
            else crop[p+2] = 210;
        }
        if (await portrait.ObserveAsync(crop, 2000) != 0 || await portrait.ObserveAsync(crop, 3000) != 1 ||
            await portrait.ObserveAsync(crop, 4000) != 0)
            throw new InvalidOperationException("Expected a single confirmed portrait kill.");
        if (global::Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Count == 0) return;
        var detector = new RecordedFeed("VALORANT", "RollClip");
        foreach (var title in new[] { "ACE", "BELA", "TEAM ACE" })
        {
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 1280, 432));
                void Center(string text, double size, double y)
                {
                    var line = new FormattedText(text, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                        new Typeface("Arial"), size, Brushes.White, 1.0);
                    dc.DrawText(line, new Point(320 - line.Width / 2, y));
                }
                Center(title, 80, 155);
                Center("RollClip", 32, 270);
            }
            var bitmap = new RenderTargetBitmap(1280, 432, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var pixels = new byte[1280 * 432 * 4];
            bitmap.CopyPixels(pixels, 1280 * 4, 0);
            var result = await detector.ObserveAceAsync(pixels, 1000);
            if (result.Ace != (title != "TEAM ACE")) throw new InvalidOperationException($"Unexpected OCR for {title}");
        }
    }

    private static string _smokeDecoder = "untested";
    private static async Task VerifyRecordedHudAsync(string replay)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int count = 0;
        await foreach (var frame in KillSources.FramesAsync(replay, false, stop.Token))
        {
            if (frame.Length != RecordedHud.Width * RecordedHud.Height * 4)
                throw new InvalidOperationException("Unexpected video crop size.");
            if (++count == 2) break;
        }
        if (count < 2) throw new InvalidOperationException("Could not read saved video.");
        int detailed = 0;
        await foreach (var _ in KillSources.FramesAsync(replay, false, stop.Token, new ScanWindow(0, 1, 2, true)))
            detailed++;
        if (detailed != 8) throw new InvalidOperationException("Unexpected 4 fps sample count.");

        // The bench MP4 is MPEG-2 on Windows. Encode two distinct seconds
        // with the app's software H.264 path to exercise the actual stream.
        var ts = Path.Combine(Path.GetDirectoryName(replay)!, "rollclip-hud-" + Guid.NewGuid().ToString("N") + ".ts");
        await using var reader = new KillSources.SegmentReader();
        int? id = null;
        byte[]? previous = null;
        for (int i = 0; i < 2; i++)
        {
            try
            {
                var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"))
                {
                    CreateNoWindow = true, UseShellExecute = false,
                    ArgumentList = { "-nostdin", "-loglevel", "error", "-ss", i.ToString(CultureInfo.InvariantCulture),
                        "-i", replay, "-map", "0:v:0", "-map", "0:a:0", "-t", "1", "-vf", "scale=1280:720,format=nv12",
                        "-c:v", "h264_mf", "-hw_encoding", "0", "-b:v", "4M", "-bf", "0", "-g", "30",
                        "-c:a", "aac", "-f", "mpegts", ts }
                };
                using var mux = Process.Start(info)!;
                using var abort = stop.Token.Register(() =>
                {
                    try { if (!mux.HasExited) mux.Kill(); }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
                });
                await mux.WaitForExitAsync(stop.Token);
                if (mux.ExitCode != 0) throw new IOException("H.264 replay fixture failed.");
                byte[]? direct = null;
                await foreach (var frame in KillSources.FramesAsync(ts, true, stop.Token)) direct = frame;
                if (i == 0)
                {
                    await using var wide = new KillSources.SegmentReader(true);
                    var banner = await wide.ReadAsync(ts, stop.Token);
                    if (banner.Length != 1280 * 432 * 4) throw new InvalidOperationException("Invalid banner crop.");
                }
                var pixels = await reader.ReadAsync(ts, stop.Token);
                if (direct is null || !pixels.SequenceEqual(direct) || (previous is not null && previous.SequenceEqual(pixels)))
                    throw new InvalidOperationException("Segment reader changed or repeated a frame.");
                previous = direct;
                if (reader.DecoderId is null || (i != 0 && reader.DecoderId != id))
                    throw new InvalidOperationException("H.264 segments did not share one decoder.");
                id = reader.DecoderId;
            }
            finally { File.Delete(ts); }
        }
        _smokeDecoder = "reused H.264";
    }

    // Sample the actual WPF control at fixed phases, independent of CI frame timing.
    private void VerifyCaptureLens()
    {
        if (LiquidGlassEffect.ActiveShaderProfile == "ps_3_0" && !LiquidGlassEffect.CaptureShaderReady)
            throw new InvalidOperationException("Capture lens compilation failed: " + LiquidGlassEffect.CaptureShaderError);

        const int width = 512, height = 216, frames = 17;
        var strip = new WriteableBitmap(width, height * frames, 96, 96, PixelFormats.Pbgra32, null);
        var face = (FrameworkElement)VisualTreeHelper.GetParent(CaptureActions);
        var origin = new Point(44, 54);
        var pixels = new byte[width * height * 4];
        var initial = new byte[pixels.Length];
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            var area = new Rect(0, 0, 256, 108);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(12, 17, 28)), null, area);
            dc.DrawRectangle(new VisualBrush(face)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                // A VisualBrush includes the sampled canvas' 1.2x layout transform.
                Viewbox = face.LayoutTransform.TransformBounds(area),
                Stretch = Stretch.Fill
            }, null, area);
        }

        for (int i = 0; i < frames; i++)
        {
            CaptureActions.RenderWaveFrame(origin, (double)i / (frames - 1));
            var frame = new RenderTargetBitmap(width, height, 192, 192, PixelFormats.Pbgra32);
            frame.Render(drawing);
            frame.CopyPixels(pixels, width * 4, 0);
            if (i == 0)
            {
                var right = ((height / 2 + 1) * width - 1) * 4;
                if (!pixels.AsSpan(right, 4).SequenceEqual(pixels.AsSpan(0, 4)) ||
                    pixels.AsSpan(right - 20 * 4, 4).SequenceEqual(pixels.AsSpan(0, 4)))
                    throw new InvalidOperationException("Glass preview is missing or crops the share button.");
                pixels.CopyTo(initial, 0);
            }
            if (i == 2 && pixels.AsSpan().SequenceEqual(initial))
                throw new InvalidOperationException("No visible response to a glass press.");
            if (i == frames - 1 && !pixels.AsSpan().SequenceEqual(initial))
                throw new InvalidOperationException("Glass did not return to rest.");
            strip.WritePixels(new Int32Rect(0, i * height, width, height), pixels, width * 4, 0);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(strip));
        using var output = File.Create(Path.ChangeExtension(_smokeMarker!, "glass-frames.png"));
        encoder.Save(output);
    }

    private async void OnSmokeRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnSmokeRendered;
        try
        {
            if (_store is null || _queue is null || Library.Items.Count != 0 || !IsLoaded)
                throw new InvalidOperationException("Startup or isolated library failed.");
            if (SaveReplayButton.IsEnabled || OpenButton.IsEnabled || CopyButton.IsEnabled || QuickUploadButton.IsEnabled)
                throw new InvalidOperationException("Unavailable actions must be disabled.");
            if (ChromeMovie.Source is not null || _moviePlaying)
                throw new InvalidOperationException("Smoke mode must not run decorative video.");

            void ExportPng(string suffix, double width = 1000, double height = 750)
            {
                // Keep a real HWND and fit inside the hosted display. Detaching a video/glass
                // tree drops inherited templates; oversizing it clips at the HWND boundary.
                Width = width;
                Height = height;
                UpdateLayout();
                RootSurface.UpdateLayout();
                var actualWidth = (int)Math.Round(RootSurface.ActualWidth);
                var actualHeight = (int)Math.Round(RootSurface.ActualHeight);
                if (Math.Abs(actualWidth-width) > 2 || Math.Abs(actualHeight-height) > 2)
                    throw new InvalidOperationException("Hosted display cannot fit the requested UI test size.");
                var screenshot = new RenderTargetBitmap(actualWidth, actualHeight, 96, 96, PixelFormats.Pbgra32);
                screenshot.Render(RootSurface);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(screenshot));
                using var output = File.Create(Path.ChangeExtension(_smokeMarker!, suffix + ".png"));
                encoder.Save(output);
            }
            void VerifyIcon(System.Windows.Controls.ContentControl icon, string resource)
            {
                icon.ApplyTemplate();
                if (icon.Template.FindName("IconPath", icon) is not System.Windows.Shapes.Path path ||
                    !ReferenceEquals(path.Data, FindResource(resource)) || path.Fill is null)
                    throw new InvalidOperationException($"The icon did not render the expected Fluent geometry: {resource}.");
            }

            ShowPanel("home");
            UpdateLayout();
            if (!LiquidGlassEffect.IsShaderReady)
                throw new InvalidOperationException("Liquid glass pixel shader failed to compile: " + LiquidGlassEffect.ShaderCompileError);
            if (_settings.GlassStyle != GlassStyleProfile.Frosted || !CaptureActions.CrystalAccent ||
                !ArmButton.IsVisible || !SessionRecordButton.IsVisible || !SaveReplayButton.IsVisible || SaveReplayButton.IsEnabled)
                throw new InvalidOperationException("Expected both capture choices and frosted glass on first run.");
            if (!CaptureActions.IsAncestorOf(ArmButton) || !CaptureActions.IsAncestorOf(SaveReplayButton) ||
                !CaptureActions.IsAncestorOf(QuickUploadButton))
                throw new InvalidOperationException("The glass surface must receive pointer events across all three controls.");
            ExportPng("");
            void VerifySwitch(System.Windows.Controls.Control control, string name, string knobName, bool on)
            {
                control.ApplyTemplate();
                var brush = on ? "SwitchOnBrush" : "SwitchOffBrush";
                var alignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                if (control.Template.FindName(knobName, control) is not FrameworkElement knob ||
                    (knobName == "Knob" && MotionCraft.GetSwitchOn(knob) != on) ||
                    knob.HorizontalAlignment != alignment || !knob.RenderTransform.Value.IsIdentity ||
                    control.Template.FindName(name, control) is not System.Windows.Controls.Border track ||
                    track.Background is not SolidColorBrush actual ||
                    control.FindResource(brush) is not SolidColorBrush expected || actual.Color != expected.Color)
                    throw new InvalidOperationException($"Incorrect switch position or color: {name}, {brush}.");
            }
            VerifySwitch(ArmButton, "ArmTrack", "Led", false);
            VerifySwitch(AutoUpload, "Track", "Knob", false);
            if (!CanSampleDesktop(false, false, false, true, false) ||
                CanSampleDesktop(true, false, false, true, false) ||
                CanSampleDesktop(false, true, false, true, false) ||
                CanSampleDesktop(false, false, true, true, false) ||
                CanSampleDesktop(false, false, false, false, false) ||
                CanSampleDesktop(false, false, false, true, true))
                throw new InvalidOperationException("Unexpected desktop glass capture state.");
            SetReplayArmed(true);
            if (CaptureActions.StartWave(new Point(44, 54)))
                throw new InvalidOperationException("Decorative wave started during replay.");
            AutoUpload.IsChecked = true;
            VerifySwitch(ArmButton, "ArmTrack", "Led", true);
            VerifySwitch(AutoUpload, "Track", "Knob", true);
            if (SessionRecordButton.IsEnabled || !SessionRecordButton.IsVisible || CaptureTarget.IsEnabled || !SaveReplayButton.IsVisible || !SaveReplayButton.IsEnabled ||
                !InstantScreenshotButton.IsEnabled || !DropMarkerButton.IsEnabled || ReplayLength.IsEnabled)
                throw new InvalidOperationException("Unexpected instant replay actions.");
            var fillBeforeLayout = BufferTickBar.Progress;
            UpdateDurationPill();
            if (BufferTickBar.Progress != fillBeforeLayout)
                throw new InvalidOperationException("Layout replaced live buffer progress with the selected duration.");
            ExportPng("switches-on");
            SetReplayArmed(false);
            SetSessionRecordingState(true);
            if (CaptureTarget.IsEnabled || ArmButton.IsVisible || SaveReplayButton.IsVisible || ReplayLength.IsVisible ||
                InstantScreenshotButton.IsVisible || AutoUpload.IsVisible || !DropMarkerButton.IsEnabled || !SessionRecordButton.IsVisible ||
                CanAnimateInterface || HomeGlow.HasAnimatedProperties)
                throw new InvalidOperationException("Unexpected full recording actions or active background motion.");
            ExportPng("full-recording");
            SetSessionRecordingState(false);
            if (!CaptureTarget.IsEnabled || !AutoUpload.IsVisible || !ReplayLength.IsVisible || !ReplayLength.IsEnabled || !ArmButton.IsVisible || !SessionRecordButton.IsVisible)
                throw new InvalidOperationException("Leaving recording did not restore both capture choices.");
            AutoUpload.IsChecked = false;
            VerifySwitch(ArmButton, "ArmTrack", "Led", false);
            VerifySwitch(AutoUpload, "Track", "Knob", false);
            for (var i = 0; i < 6; i++)
            {
                AutoUpload.IsChecked = i % 2 == 0;
                VerifySwitch(AutoUpload, "Track", "Knob", i % 2 == 0);
            }
            if (!CaptureTarget.IsVisible || !ReplayLength.IsVisible || HomePanel.ActualHeight <= 0)
                throw new InvalidOperationException("Home controls are not visible.");
            if (CaptureTarget.Template.FindName("DropDownToggle", CaptureTarget) is not FrameworkElement toggle
                || toggle.ActualWidth < CaptureTarget.ActualWidth - 3)
                throw new InvalidOperationException("The source selector surface does not fill its hit target.");
            var comboToggle = (System.Windows.Controls.Primitives.ToggleButton)toggle;
            comboToggle.ApplyTemplate();
            if (comboToggle.Template.FindName("DropDownChevron", comboToggle) is not System.Windows.Controls.ContentControl chevron)
                throw new InvalidOperationException("The selector is missing its Fluent chevron.");
            VerifyIcon(chevron, "FluentChevronDown");
            comboToggle.IsChecked = true;
            if (!CaptureTarget.IsDropDownOpen)
                throw new InvalidOperationException("The selector no longer opens from its toggle.");
            comboToggle.IsChecked = false;
            if (CaptureTarget.IsDropDownOpen)
                throw new InvalidOperationException("The selector no longer closes from its toggle.");
            static void VerifyBundledFont(FontFamily family, FontWeight weight, string file)
            {
                var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
                if (!typeface.TryGetGlyphTypeface(out var face))
                    throw new InvalidOperationException($"No glyph face for {family.Source} ({weight}).");
                if (!face.FontUri.ToString().Contains(file, StringComparison.OrdinalIgnoreCase)
                    || face.Weight != weight)
                    throw new InvalidOperationException($"Bundled font did not resolve: {file}; actual {face.FontUri}, weight {face.Weight}, requested {weight}, source {family.Source}.");
                foreach (char character in "İıŞşĞğÇçÖöÜü0123456789")
                    if (!face.CharacterToGlyphMap.ContainsKey(character))
                        throw new InvalidOperationException($"Missing character {character} in {file}.");
            }
            VerifyBundledFont(RollClipHeading.FontFamily, RollClipHeading.FontWeight, "outfit-semibold.ttf");
            VerifyBundledFont(HomeHeroTitle.FontFamily, HomeHeroTitle.FontWeight, "outfit-semibold.ttf");
            VerifyBundledFont(FontFamily, FontWeight, "dmsans-regular.ttf");
            VerifyBundledFont((FontFamily)FindResource("BodyStrongFont"), FontWeights.SemiBold, "dmsans-semibold.ttf");
            VerifyBundledFont((FontFamily)FindResource("MonoFont"), FontWeights.Normal, "ibmplexmono-regular.ttf");
            VerifyBundledFont((FontFamily)FindResource("MonoStrongFont"), FontWeights.SemiBold, "ibmplexmono-semibold.ttf");
            VerifyBundledFont(SaveReplayButton.FontFamily, SaveReplayButton.FontWeight, "ibmplexmono-semibold.ttf");
            VerifyBundledFont(SettingsTabCapture.FontFamily, SettingsTabCapture.FontWeight, "dmsans-semibold.ttf");
            VerifyBundledFont(SettingsHeading.FontFamily, SettingsHeading.FontWeight, "outfit-semibold.ttf");
            VerifyBundledFont(LibraryHeading.FontFamily, LibraryHeading.FontWeight, "outfit-semibold.ttf");
            UiSounds.VerifyWaves();
            SettingsNav.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ExportPng("settings");
            if (JsonSerializer.Deserialize<ClipSettings>("""{"AutoKills":true}""")?.AutoKills != false)
                throw new InvalidOperationException("Old settings must not enable video analysis.");
            if (AutoKills.IsChecked == true || KillOptions.IsVisible)
                throw new InvalidOperationException("Auto detection must be opt-in.");
            AutoKills.IsChecked = true;
            KillThreshold.SelectedIndex = 3;
            if (KillGap.IsEnabled || KillLength.SelectedIndex != 2 || !SaveSettings() || !_settings.AceOnly || !_settings.DynamicRound)
                throw new InvalidOperationException("Ace mode was not saved.");
            KillThreshold.SelectedIndex = 4;
            if (!SaveSettings() || !_settings.ClutchOnly || _settings.AceOnly)
                throw new InvalidOperationException("Clutch mode was not saved.");
            KillThreshold.SelectedIndex = 1;
            KillLength.SelectedIndex = 1;
            KillGap.SelectedIndex = 2;
            KillName.Text = "RollClip";
            UpdateLayout();
            KillOptions.BringIntoView();
            UpdateLayout();
            if (!KillOptions.IsVisible || !SaveSettings() || AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json"))
                is not { AutoKills: true, KillMinimum: 2, KillLong: true, KillAlias: "RollClip", KillGapSeconds: 7 })
                throw new InvalidOperationException("Automatic clip preferences did not persist.");
            ExportPng("auto-kills");
            AutoGame.IsChecked = true;
            EditorOnly.IsChecked = true;
            if (!SaveSettings() || !_settings.EditorOnly || HasAutomaticGame || _settings.AutoKills ||
                ArmButton.IsEnabled || CaptureTarget.IsEnabled || ChooseCaptureWindow.IsEnabled ||
                XamlTemplates.FX.Wpf.Glass.GetIsEnabled(this) ||
                AutoKills.IsEnabled || AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not { EditorOnly: true, AutoKills: false })
                throw new InvalidOperationException("Editor-only mode did not lock capture.");
            RefreshWindows_Click(this, new RoutedEventArgs());
            if (CaptureTarget.ItemsSource is not null) throw new InvalidOperationException("Editor enumerated windows.");
            ExportPng("editor-only");
            AutoGame.IsChecked = false;
            EditorOnly.IsChecked = false;
            if (!SaveSettings() || _settings.EditorOnly || !ArmButton.IsEnabled || !CaptureTarget.IsEnabled ||
                !AutoKills.IsEnabled || _settings.AutoKills)
                throw new InvalidOperationException("Unlock must preserve the opt-out.");
            KillThreshold.SelectedIndex = KillLength.SelectedIndex = KillGap.SelectedIndex = 0;
            KillName.Clear();
            SettingsScroll.ScrollToTop();
            // With transitions disabled, the thumb must react and reset synchronously.
            var initialGain = SystemGain.Value;
            var droplet = MotionCraft.SetDemoSliderDrag(SystemGain, true);
            if (droplet.RenderTransform.Value.M11 <= 1)
                throw new InvalidOperationException("The slider droplet did not expand.");
            MotionCraft.SetDemoSliderDrag(SystemGain, false);
            if (SystemGain.Value != initialGain ||
                Math.Abs(droplet.RenderTransform.Value.M11 - MotionCraft.GetDropletScale(droplet)) > 0.001)
                throw new InvalidOperationException("Slider gesture changed gain or left the droplet stretched.");
            ArchiveSettings.IsExpanded = true;
            UpdateLayout();
            ArchiveSettings.BringIntoView();
            UpdateLayout();
            if (!ArchiveFolderBox.IsVisible)
                throw new InvalidOperationException("Archive settings did not expand.");
            ExportPng("archive");
            ArchiveSettings.IsExpanded = false;
            SettingsScroll.ScrollToTop();
            if (!ProviderChoice.IsVisible || !MotionEnabled.IsVisible || !RecordingQualityChoice.IsVisible
                || !ReplayKeyChoice.IsVisible || SettingsPanel.HasAnimatedProperties || SettingsPanel.RenderTransform.HasAnimatedProperties)
                throw new InvalidOperationException("Settings navigation failed.");
            MarkerKeyChoice.SelectedIndex = 3; // F8 belongs to replay.
            if (SaveSettings())
                throw new InvalidOperationException("A marker key shadowed the replay key.");
            MarkerKeyChoice.SelectedIndex = 2;
            ScreenshotKeyChoice.SelectedIndex = 2; // Both F7.
            if (SaveSettings())
                throw new InvalidOperationException("A screenshot key shadowed the marker key.");
            MarkerKeyChoice.SelectedIndex = ScreenshotKeyChoice.SelectedIndex = 0;
            if (!SaveSettings() || _settings.MarkerKey != 0 || _settings.ScreenshotKey != 0)
                throw new InvalidOperationException("Disabled shortcuts must not collide.");
            MarkerKeyChoice.SelectedIndex = 2;
            ScreenshotKeyChoice.SelectedIndex = 5;
            ReplayKeyChoice.SelectedIndex = 3; // F9
            RecordingQualityChoice.SelectedIndex = (int)RecordingQuality.Custom;
            CustomResolutionChoice.SelectedIndex = (int)RecordingResolution.P1440;
            CustomFpsChoice.SelectedIndex = 2; // 120 FPS
            CustomBitrateMode.SelectedIndex = 1; // Manual
            CustomBitrateBox.Text = "45";
            ReplayBufferModeChoice.SelectedIndex = (int)ReplayBufferMode.Ram;
            RamLimitModeChoice.SelectedIndex = 1; // Manual
            ManualRamLimitBox.Text = "1024";
            UpdateLayout();
            if (!CustomQualityPanel.IsVisible || !CustomBitrateBox.IsVisible || !ReplayBufferPanel.IsVisible || !ManualRamLimitBox.IsVisible)
                throw new InvalidOperationException("Custom quality or replay buffer panel did not expand.");
            foreach (FrameworkElement control in new FrameworkElement[]
                     { CustomQualityPanel, CustomResolutionChoice, CustomFpsChoice, CustomBitrateMode, CustomBitrateBox, CustomQualityHint,
                       ReplayBufferPanel, ReplayBufferModeChoice, RamLimitModeChoice, ManualRamLimitBox, ReplayBufferEstimateText,
                       LiveToolsPanel, MarkerKeyChoice, ScreenshotKeyChoice, HudEnabled, GamepadEnabled, AutoKnownGames, RecycleBinDelete })
            {
                if (control.ActualWidth <= 0 || control.ActualHeight <= 0)
                    throw new InvalidOperationException($"Settings control did not measure: {control.Name}");
                var rightEdge = control.TransformToAncestor(SettingsCaptureSection).Transform(new Point(control.ActualWidth, 0)).X;
                if (rightEdge > SettingsCaptureSection.ActualWidth + 1.0)
                    throw new InvalidOperationException($"Settings control overflowed horizontally: {control.Name}");
            }
            if (string.IsNullOrWhiteSpace(ReplayBufferEstimateText.Text))
                throw new InvalidOperationException("Replay buffer memory estimate did not populate.");
            var legacyDefaults = JsonSerializer.Deserialize<ClipSettings>("""{"ReplayKey":8}""");
            if (legacyDefaults is not { HudEnabled: false, GamepadEnabled: false, AutoKnownGames: false, RecycleBinDelete: true })
                throw new InvalidOperationException("Old settings must keep new live tools opt-in and Recycle Bin safe default.");
            HudEnabled.IsChecked = true;
            HudCornerChoice.SelectedIndex = (int)HudCorner.BottomLeft;
            GamepadEnabled.IsChecked = true;
            GamepadPresetChoice.SelectedIndex = (int)GamepadComboPreset.BumpersAndMenu;
            AutoKnownGames.IsChecked = true;
            UpdateLayout();
            if (!HudCornerChoice.IsVisible || !GamepadPresetChoice.IsVisible)
                throw new InvalidOperationException("HUD corner or Gamepad preset picker did not expand.");
            ExportPng("settings-custom");
            if (!SaveSettings() ||
                AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                    { Quality: RecordingQuality.Custom, CustomQuality: { Resolution: RecordingResolution.P1440, Fps: 120, BitrateMbps: 45 },
                      BufferMode: ReplayBufferMode.Ram, ManualRamLimitMb: 1024,
                      HudEnabled: true, HudCorner: HudCorner.BottomLeft,
                      GamepadEnabled: true, GamepadPreset: GamepadComboPreset.BumpersAndMenu,
                      AutoKnownGames: true, RecycleBinDelete: true })
                throw new InvalidOperationException("Custom recording quality, replay buffer, or live tools settings did not persist.");
            HudEnabled.IsChecked = false;
            GamepadEnabled.IsChecked = false;
            AutoKnownGames.IsChecked = false;
            ReplayBufferModeChoice.SelectedIndex = (int)ReplayBufferMode.Auto;
            RamLimitModeChoice.SelectedIndex = 0;
            RecordingQualityChoice.SelectedIndex = (int)RecordingQuality.Light;
            var backupFolder = Path.Combine(_root, "backup");
            ArchiveFolderBox.Text = backupFolder;
            InterfaceSounds.IsChecked = false;
            InterfaceSounds_Click(InterfaceSounds, new RoutedEventArgs());
            if (UiSounds.Enabled || AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not { InterfaceSounds: false })
                throw new InvalidOperationException("UI sound preference was not persisted.");
            if (!SaveSettings() || SaveReplayButton.Content as string != "F9"
                || AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                    { ReplayKey: 9, Quality: RecordingQuality.Light, Motion: true } saved
                || saved.ArchiveFolder != backupFolder || !ArchiveExistingButton.IsEnabled)
                throw new InvalidOperationException("Recording controls did not persist or update the hotkey label.");
            var click = System.Windows.Controls.Primitives.ButtonBase.ClickEvent;
            CopySavedClip.IsChecked = true;
            CopySavedClip.RaiseEvent(new RoutedEventArgs(click));
            ShowPanel("home");
            if (!AutoUpload.IsEnabled)
                throw new InvalidOperationException("Clipboard mode disabled the automatic upload switch.");
            var previousSpeedLimit = SpeedLimit.Text;
            SpeedLimit.Text = "";
            AutoUpload.IsChecked = true;
            AutoUpload.RaiseEvent(new RoutedEventArgs(click));
            if (AutoUpload.IsChecked != true || CopySavedClip.IsChecked == true ||
                AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                    { AutoUpload: true, CopySavedClip: false })
                throw new InvalidOperationException("Automatic upload could not be enabled from clipboard mode.");
            AutoUpload.IsChecked = false;
            AutoUpload.RaiseEvent(new RoutedEventArgs(click));
            if (AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                { AutoUpload: false, CopySavedClip: false })
                throw new InvalidOperationException("Automatic upload could not be disabled.");
            AutoUpload.IsChecked = true;
            AutoUpload.RaiseEvent(new RoutedEventArgs(click));
            SpeedLimit.Text = previousSpeedLimit;
            ShowPanel("settings");
            CopySavedClip.IsChecked = true;
            CopySavedClip.RaiseEvent(new RoutedEventArgs(click));
            if (AutoUpload.IsChecked == true ||
                AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                    { CopySavedClip: true, AutoUpload: false })
                throw new InvalidOperationException("Clipboard mode could not be enabled from automatic upload.");
            SmoothTransitions.IsChecked = false;
            if (!SaveSettings() ||
                AtomicJson.Read<ClipSettings>(Path.Combine(_root, "settings.json")) is not
                    { CopySavedClip: true, AutoUpload: false, SmoothTransitions: false })
                throw new InvalidOperationException("Clip clipboard and transition settings did not persist.");
            if (!_settings.English || LanguageChoice.SelectedIndex != 0)
                throw new InvalidOperationException("English must be the default language.");
            ReplayKeyChoice.SelectedIndex = 2;
            RecordingQualityChoice.SelectedIndex = 0;
            LanguageChoice.SelectedIndex = 1;
            if (!SaveSettings() || _settings.English || !Equals(FindResource("Str_Settings"), "Ayarlar"))
                throw new InvalidOperationException("Switching to Turkish in Settings did not apply.");
            ShowPanel("home");
            if (!Equals(ArmButton.Content, FindResource("Str_StartCapture")) ||
                !Equals(SessionRecordButton.Content, FindResource("Str_FullSessionRec")) ||
                !Equals(HomeHeroTitle.Text, FindResource("Str_HomeHeroTitle")))
                throw new InvalidOperationException("Capture actions did not switch to Turkish.");
            DismissToast();
            StatusMessage.Text = "";
            CaptureTarget.ItemsSource = new[] { new WindowsCapture.CaptureWindow(0, "Counter-Strike 2") };
            CaptureTarget.SelectedIndex = 0;
            UpdateLayout();
            if (CaptureTarget.Text != "Counter-Strike 2" || SaveReplayButton.Content as string != "F8")
                throw new InvalidOperationException("The home screen must show only the window title and the selected shortcut.");
            var originalLength = ReplayLength.SelectedIndex;
            ReplayLength.SelectedItem = 120;
            ExportPng("home-tr", 1000, 700);
            VerifyCaptureLens();
            ReplayLength.SelectedIndex = originalLength;
            EditorOnly.IsChecked = true;
            await ToggleSessionRecordAsync();
            if (_settings.EditorOnly || _sessionRecording || !StatusMessage.Text.Contains("Yalnızca editör"))
                throw new InvalidOperationException("Pending editor-only mode must prevent starting a new session.");
            EditorOnly.IsChecked = false;
            CaptureTarget.ItemsSource = null;
            ShowPanel("settings");
            LanguageChoice.SelectedIndex = 0;
            if (!SaveSettings() || !_settings.English || !Equals(FindResource("Str_Settings"), "Settings"))
                throw new InvalidOperationException("Switching back to English in Settings did not apply.");
            CopySavedClip.IsChecked = false;
            SmoothTransitions.IsChecked = true;
            InterfaceSounds.IsChecked = true;
            ReplayKeyChoice.SelectedIndex = 2;
            RecordingQualityChoice.SelectedIndex = 0;
            ArchiveFolderBox.Text = "";
            if (!SaveSettings())
                throw new InvalidOperationException("Could not restore default settings in the isolated smoke profile.");
            StatusMessage.Text = "";
            ShowPanel("library");
            UpdateLayout();
            VerifyIcon(FavoriteFilterIcon, "FluentStar");
            GalleryFavorites.IsChecked = true;
            VerifyIcon(FavoriteFilterIcon, "FluentStarFilled");
            GalleryFavorites.IsChecked = false;
            VerifyIcon(GalleryViewIcon, "FluentList");
            var fixtureFolder = Path.Combine(Path.GetDirectoryName(_smokeMarker!)!, "rollclip-replay");
            var firstReplay = Path.Combine(fixtureFolder, "replay-0.mp4");
            var secondReplay = Path.Combine(fixtureFolder, "replay-1.mp4");
            if (File.Exists(firstReplay) && File.Exists(secondReplay))
            {
                if (!await TryCopySavedClipAsync(firstReplay) || !Clipboard.GetFileDropList().Contains(firstReplay))
                    throw new InvalidOperationException("The clipboard did not contain the MP4 file.");
                await using (var transfer = await PhoneTransfer.StartAsync(System.Net.IPAddress.Loopback, firstReplay, _shutdown.Token))
                {
                    if (PhoneWindow.RenderCode(transfer.Url).PixelWidth < 100)
                        throw new InvalidOperationException("Missing transfer QR.");
                    using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
                    using var denied = await client.GetAsync(new Uri(new Uri(transfer.Url), "/RollClip.mp4"));
                    if (denied.StatusCode != System.Net.HttpStatusCode.NotFound)
                        throw new InvalidOperationException("Transfer requires a private link.");
                    using var request = new HttpRequestMessage(HttpMethod.Get, transfer.Url);
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 127);
                    using var response = await client.SendAsync(request);
                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    var expected = new byte[128];
                    using var input = File.OpenRead(firstReplay);
                    input.ReadExactly(expected);
                    if (response.StatusCode != System.Net.HttpStatusCode.PartialContent || !bytes.SequenceEqual(expected))
                        throw new InvalidOperationException("Transfer range mismatch.");
                }
                var first = new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
                    new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant", Favorite: true,
                    Notes: "Last round defuse", Tags: ["clutch", "ace"]);
                var second = new Clip(Guid.NewGuid(), secondReplay, "Match replay", first.CreatedAt.AddMinutes(-2),
                    new FileInfo(secondReplay).Length, Mp4.ReadDuration(secondReplay), Game: "Valorant");
                foreach (var clip in new[] { first, second })
                {
                    _store.Add(clip);
                    if (await VideoThumbnail.LoadAsync(clip, Path.Combine(_root, "thumbnails"), _shutdown.Token) is null)
                        throw new InvalidOperationException("The gallery could not render a thumbnail for the synthetic replay.");
                }
                GallerySort.SelectedIndex = 4;
                using (var scanDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    while (_duplicateScan is not null)
                        await Task.Delay(25, scanDeadline.Token);
                }
                if (_galleryRows.Count != 0)
                    throw new InvalidOperationException("Distinct rolling replays were marked as copies.");
                GallerySort.SelectedIndex = 0;
                GallerySearch.Text = "#clutch";
                if (Library.Items.Count != 1 || _galleryRows.Single().Clip.Id != first.Id)
                    throw new InvalidOperationException("Gallery #tag filtering did not find the correct clip.");
                GallerySearch.Text = "Clutch";
                if (Library.Items.Count != 1 || _galleryRows.Single().Clip.Id != first.Id)
                    throw new InvalidOperationException("Gallery text filtering did not find the correct clip.");
                GallerySearch.Clear();
                GalleryGrid.IsChecked = true;
                VerifyIcon(GalleryViewIcon, "FluentGrid");
                RefreshLibrary(first.Id);
                if (Library.Items.Count != 1 || _galleryRows.Count != 2 || SelectedClip?.Id != first.Id)
                    throw new InvalidOperationException("Gallery grid or clip selection failed.");
                if (!MergeClipsButton.IsEnabled || !EditMetadataButton.IsEnabled)
                    throw new InvalidOperationException("Merge clips or Edit details button did not enable.");
                UpdateLayout();
                await Task.Delay(450, _shutdown.Token);
            }
            ExportPng("library");
            if (!Library.IsVisible || Library.ActualHeight <= 0 || !RecoverClipsButton.IsVisible)
                throw new InvalidOperationException("Library navigation failed.");
            async Task ExportWindowPngAsync(Window child, string suffix)
            {
                child.WindowStartupLocation = WindowStartupLocation.Manual;
                child.Left = 40;
                child.Top = 40;
                child.Show();
                child.UpdateLayout();
                VerifyBundledFont(child.FontFamily, child.FontWeight, "dmsans-regular.ttf");
                await Task.Delay(250, _shutdown.Token);
                child.UpdateLayout();
                if (child.Content is FrameworkElement content && content.ActualWidth > 10 && content.ActualHeight > 10)
                {
                    var targetWidth = (int)Math.Round(content.ActualWidth);
                    var targetHeight = (int)Math.Round(content.ActualHeight);
                    var screenshot = new RenderTargetBitmap(targetWidth, targetHeight, 96, 96, PixelFormats.Pbgra32);
                    screenshot.Render(content);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(screenshot));
                    using var output = File.Create(Path.ChangeExtension(_smokeMarker!, suffix + ".png"));
                    encoder.Save(output);
                }
                child.Close();
            }
            if (File.Exists(firstReplay))
            {
                await VerifyAceOcrAsync();
                await VerifyRecordedHudAsync(firstReplay);
                var editorSample = new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
                    new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant", Favorite: true, SeparateMicrophone: true, Bookmarks: [0.8, 2.0]);
                var aceSample = editorSample with { KillCues = [new(0.8, 2), new(2, 0, true)] };
                await ExportWindowPngAsync(new ClipEditor(aceSample, Path.Combine(_root, "share-smoke"), _root, _settings.English, _ => { }), "editor");
                var compact = new ClipEditor(editorSample with { Bookmarks = [] }, Path.Combine(_root, "share-smoke"), _root, _settings.English, _ => { });
                compact.VerifyCompactEditor();
                await ExportWindowPngAsync(compact, "editor-export");
                double[]? savedMarks = null;
                var review = new ClipEditor(editorSample, Path.Combine(_root, "share-smoke"), _root, _settings.English,
                    marks => savedMarks = marks, "RollClip");
                review.VerifyKillReview();
                if (savedMarks is null || !savedMarks.SequenceEqual(new[] { 0.8, 2.0 }))
                    throw new InvalidOperationException("Scan undo changed existing bookmarks.");
                await ExportWindowPngAsync(review, "kill-review");
                await ExportWindowPngAsync(new MergeClipsDialog(_store.Snapshot(), _store.Snapshot().FirstOrDefault(), _clipsPath, _settings.English), "merge");
                await ExportWindowPngAsync(new ClipMetadataDialog(_store.Snapshot()[0], _settings.English), "metadata");
            }
            await ExportWindowPngAsync(new DiscordShareDialog(_settings.English, _root), "discord");
            Activate();
            ShowPanel("home");
            ExportPng("compact", 900, 700);
            ExportPng("wide", 1000, 700);
            DiagnosticsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (!Clipboard.GetText().Contains("Diagnostics report", StringComparison.Ordinal))
                throw new InvalidOperationException("Diagnostics clipboard failed.");
            VerifyIcon(MinimizeWindowIcon, "FluentMinimize");
            VerifyIcon(CloseWindowIcon, "FluentDismiss");
            VerifyIcon(MaximizeWindowIcon, "FluentMaximize");
            MaximizeWindowButton.RaiseEvent(new RoutedEventArgs(click));
            if (WindowState != WindowState.Maximized)
                throw new InvalidOperationException("The window did not maximize.");
            VerifyIcon(MaximizeWindowIcon, "FluentRestore");
            MaximizeWindowButton.RaiseEvent(new RoutedEventArgs(click));
            if (WindowState != WindowState.Normal)
                throw new InvalidOperationException("The window did not restore.");
            VerifyIcon(MaximizeWindowIcon, "FluentMaximize");
            MinimizeWindowButton.RaiseEvent(new RoutedEventArgs(click));
            if (WindowState != WindowState.Minimized)
                throw new InvalidOperationException("The window did not minimize.");
            WindowState = WindowState.Normal;
            var closing = false;
            void CheckClose(object? _, CancelEventArgs closeArgs) { closing = true; closeArgs.Cancel = true; }
            Closing += CheckClose;
            CloseWindowButton.RaiseEvent(new RoutedEventArgs(click));
            Closing -= CheckClose;
            if (!closing)
                throw new InvalidOperationException("The close control did not raise Closing.");
            File.WriteAllText(_smokeMarker!, $"PASS: {_smokeDecoder} decoder, candidate review and undo, editor-only lock, recorded video reader, opt-in migration, auto kill preferences, native WPF home/settings/library, 3 window ratios, disabled actions, motion isolation, persisted profile and shortcut, diagnostics clipboard, Fluent icons, window controls UI sound preferences and bundled Outfit, DM Sans and IBM Plex Mono fonts with Turkish glyph coverage.");
            Application.Current.Shutdown();
        }
        catch (Exception error)
        {
            File.WriteAllText(_smokeMarker!, "FAIL: " + error);
            Application.Current.Shutdown(1);
        }
    }

    private async void OnSmokeCaptureRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnSmokeCaptureRendered;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var label = new System.Windows.Controls.TextBlock
        {
            FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.Black
        };
        var sample = new System.Windows.Controls.Border
        {
            Background = System.Windows.Media.Brushes.Gold, Child = label
        };
        Content = sample;
        var redraw = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        redraw.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            label.Text = now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            sample.Background = now.Millisecond < 500 ? System.Windows.Media.Brushes.Gold : System.Windows.Media.Brushes.Cyan;
        };
        redraw.Start();
        int result = 0;
        try
        {
            await using var capture = new WindowsCapture();
            await capture.StartAsync(new WindowInteropHelper(this).Handle, _root, 3, false, false, timeout.Token, RecordingQuality.Light);
            using var app = Process.GetCurrentProcess();
            var started = Stopwatch.GetTimestamp();
            var appStart = app.TotalProcessorTime;
            var recorderStart = capture.SampleRecorderUsage();
            await Task.Delay(5000, timeout.Token);
            var recorderEnd = capture.SampleRecorderUsage();
            app.Refresh();
            var appElapsed = app.TotalProcessorTime - appStart;
            var appWorkingSet = app.WorkingSet64;
            var sampleSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            var machineCpuSeconds = sampleSeconds * Environment.ProcessorCount;
            var recorderCpu = (recorderEnd.CpuTime - recorderStart.CpuTime).TotalSeconds / machineCpuSeconds;
            var appCpu = appElapsed.TotalSeconds / machineCpuSeconds;
            var clip = await capture.SaveAsync(Path.Combine(_clipsPath, "window.mp4"), timeout.Token);
            var duration = Mp4.ReadDuration(clip) ?? throw new CaptureException("No window capture MP4.");
            File.WriteAllLines(_smokeMarker!,
                [$"{capture.Source} · {capture.Encoder} · {capture.FormatLabel} · {duration.TotalSeconds:F2}s",
                 clip, capture.FallbackDetails,
                 FormattableString.Invariant($"Hosted capture sample {sampleSeconds:F1}s, {Environment.ProcessorCount} logical CPUs"),
                 FormattableString.Invariant($"RollClip CPU {appCpu:P1} · working set {appWorkingSet / 1048576d:F1} MiB"),
                 FormattableString.Invariant($"FFmpeg CPU {recorderCpu:P1} · working set {recorderEnd.WorkingSetBytes / 1048576d:F1} MiB")]);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            File.WriteAllText(_smokeMarker!, error.Message);
            result = 1;
        }
        finally
        {
            redraw.Stop();
            Application.Current.Shutdown(result);
        }
    }
}
