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
    private async void OnMotionDemoRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnMotionDemoRendered;
        const int width = 1000;
        const int height = 750;
        const int fps = 30;
        const double frameDt = 1.0 / fps;
        const int stride = width * 4;

        try
        {
            var outputMp4 = Path.GetFullPath(_smokeMarker!);
            Directory.CreateDirectory(Path.GetDirectoryName(outputMp4)!);
            var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
            if (!File.Exists(ffmpeg))
                throw new FileNotFoundException("FFmpeg executable not found for motion demo.", ffmpeg);

            Width = width;
            Height = height;
            Activate();
            SyncMotionCraft();
            ShowPanel("home");
            UpdateLayout();

            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[]
            {
                "-y", "-f", "rawvideo", "-pix_fmt", "bgra",
                "-s", $"{width}x{height}", "-r", $"{fps}",
                "-i", "pipe:0",
                "-c:v", "h264_mf", "-b:v", "8000k",
                "-pix_fmt", "nv12", "-movflags", "+faststart",
                outputMp4
            })
                info.ArgumentList.Add(arg);

            using var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
            var stderrTask = process.StandardError.ReadToEndAsync();
            var stream = process.StandardInput.BaseStream;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var pixels = new byte[stride * height];
            var framesWritten = 0;

            async Task RecordFramesAsync(int durationMs)
            {
                var count = Math.Max(1, (int)Math.Round(durationMs / (1000.0 / fps)));
                for (var i = 0; i < count; i++)
                {
                    // Advance spring physics by an exact 1/30s per rendered frame for silky-smooth unique 30fps output.
                    MotionCraft.Springs.StepManual(frameDt);
                    RootSurface.UpdateLayout();
                    bitmap.Render(RootSurface);
                    bitmap.CopyPixels(pixels, stride, 0);
                    await stream.WriteAsync(pixels);
                    framesWritten++;
                    await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background);
                }
            }

            MotionCraft.Springs.ManualClock = true;
            try
            {
                // 1. Home: Text Reveal, Shimmer Text, Asymmetric DurationFillPill (Morph expand + Fold shrink), Number Pop-In, Success Toast
                await RecordFramesAsync(500);
                ReplayLength.SelectedIndex = 3; // 120s (Morph expand)
                await RecordFramesAsync(600);
                ReplayLength.SelectedIndex = 4; // 180s (Morph expand)
                await RecordFramesAsync(600);
                ReplayLength.SelectedIndex = 1; // 30s (Fold fast shrink)
                await RecordFramesAsync(500);
                ShowSuccessFeedback("Clip saved · F8", SaveReplayButton);
                await RecordFramesAsync(900);
                DismissToast();
                await RecordFramesAsync(400);

                // 2. Library: Sliding ActiveNavThumb, Panel Reveal, Avatar Spread, Asymmetric Gooey+ (Unfold open & Fold close), Clear Dissolve
                var fixtureFolder = Path.Combine(Path.GetDirectoryName(outputMp4)!, "rollclip-replay");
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

                ShowPanel("library");
                await RecordFramesAsync(750);
                AnimateAvatarSpread(expanded: true);
                await RecordFramesAsync(450);
                AnimateAvatarSpread(expanded: false);
                GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Unfold open
                await RecordFramesAsync(650);
                GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Fold fast close
                await RecordFramesAsync(450);
                GallerySearch.Text = "Clutch";
                await RecordFramesAsync(450);
                if (GallerySearch.Template?.FindName("PART_ClearButton", GallerySearch) is Button clearButton)
                    clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await RecordFramesAsync(450);

                // 3. Settings: Sliding ActiveNavThumb, GlassStyleProfile (Frosted/Crystal/Lite), ReduceTransparency, Error Toast
                ShowPanel("settings");
                await RecordFramesAsync(600);
                SettingsAppearanceSection.BringIntoView();
                await RecordFramesAsync(350);
                GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Frosted;
                await RecordFramesAsync(600);
                GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Crystal;
                await RecordFramesAsync(650);
                GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Lite;
                await RecordFramesAsync(500);
                ReduceTransparency.IsChecked = true;
                ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
                await RecordFramesAsync(500);
                ReduceTransparency.IsChecked = false;
                ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
                GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Default;
                await RecordFramesAsync(450);
                LanguageChoice.IsDropDownOpen = true;
                await RecordFramesAsync(550);
                LanguageChoice.IsDropDownOpen = false;
                await RecordFramesAsync(300);
                ShowErrorFeedback("Enter a rate limit between 0 and 100000.", SpeedLimit);
                await RecordFramesAsync(750);
                DismissToast();
                await RecordFramesAsync(350);

                // 4. Return to Home & finish
                ShowPanel("home");
                await RecordFramesAsync(650);
            }
            finally
            {
                MotionCraft.Springs.ManualClock = false;
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync();
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg exited with {process.ExitCode}: {stderr}");

            Trace.WriteLine($"Motion demo rendered {framesWritten} unique frames at {fps} fps.");
            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            Trace.WriteLine("Motion demo failed: " + error);
            Application.Current.Shutdown(1);
        }
    }
}
