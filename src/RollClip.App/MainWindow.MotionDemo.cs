using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
                "-c:v", "h264_mf", "-b:v", "6000k",
                "-pix_fmt", "nv12", "-movflags", "+faststart",
                outputMp4
            })
                info.ArgumentList.Add(arg);

            using var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
            var stderrTask = process.StandardError.ReadToEndAsync();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var pixels = new byte[stride * height];
            using var recordingCts = new CancellationTokenSource();

            var pumpTask = Task.Run(async () =>
            {
                var stream = process.StandardInput.BaseStream;
                var clockStart = Stopwatch.GetTimestamp();
                var framesWritten = 0L;
                while (!recordingCts.IsCancellationRequested)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        RootSurface.UpdateLayout();
                        bitmap.Render(RootSurface);
                        bitmap.CopyPixels(pixels, stride, 0);
                    });

                    var elapsedSeconds = Stopwatch.GetElapsedTime(clockStart).TotalSeconds;
                    var targetFrames = Math.Max(framesWritten + 1, (long)Math.Round(elapsedSeconds * fps));
                    var repeat = (int)Math.Clamp(targetFrames - framesWritten, 1, 15);
                    for (var i = 0; i < repeat; i++)
                        await stream.WriteAsync(pixels, recordingCts.Token);
                    framesWritten += repeat;

                    var nextFrameSeconds = (framesWritten + 1) / (double)fps;
                    var sleepMs = (int)Math.Round((nextFrameSeconds - Stopwatch.GetElapsedTime(clockStart).TotalSeconds) * 1000.0);
                    if (sleepMs > 2)
                        await Task.Delay(sleepMs, recordingCts.Token);
                }
            });

            // 1. Home: Text Reveal, Shimmer Text, Asymmetric DurationFillPill (expand + shrink), Number Pop-In, Success Check + Confetti Burst
            await Task.Delay(550);
            ReplayLength.SelectedIndex = 3; // 120s (Morph expand)
            await Task.Delay(500);
            ReplayLength.SelectedIndex = 4; // 180s (Morph expand)
            await Task.Delay(500);
            ReplayLength.SelectedIndex = 1; // 30s (Fold fast shrink)
            await Task.Delay(450);
            ShowSuccessFeedback("Clip saved · F8", SaveReplayButton);
            await Task.Delay(900);
            DismissToast();
            await Task.Delay(350);

            // 2. Library: Sliding ActiveNavThumb, Panel Reveal, Count Pop-In, Skeleton->Reveal, Avatar Spread, Asymmetric Gooey+ (open & close), Like Burst, Clear Dissolve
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
            await Task.Delay(850);
            AnimateAvatarSpread(expanded: true);
            await Task.Delay(600);
            AnimateAvatarSpread(expanded: false);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Unfold open
            await Task.Delay(700);
            GooeyPlus_Click(GooeyPlusButton, new RoutedEventArgs()); // Fold fast close
            await Task.Delay(450);
            GalleryFavorites.IsChecked = true;
            GalleryFavorites_Click(GalleryFavorites, new RoutedEventArgs());
            await Task.Delay(700);
            GalleryFavorites.IsChecked = false;
            GalleryFavorites_Click(GalleryFavorites, new RoutedEventArgs());
            GallerySearch.Text = "Clutch";
            await Task.Delay(600);
            if (GallerySearch.Template?.FindName("PART_ClearButton", GallerySearch) is Button clearButton)
                clearButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(500);

            // 3. Settings: Sliding ActiveNavThumb, AnimatedCheckBox, GlassStyleProfile (Frosted/Crystal/Lite), ReduceTransparency, Dropdown Morph, Error Shake
            ShowPanel("settings");
            await Task.Delay(600);
            AutoCopy.IsChecked = true;
            AutoFallback.IsChecked = true;
            await Task.Delay(550);
            SettingsAppearanceSection.BringIntoView();
            await Task.Delay(350);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Frosted;
            await Task.Delay(500);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Crystal;
            await Task.Delay(500);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Lite;
            await Task.Delay(450);
            ReduceTransparency.IsChecked = true;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
            await Task.Delay(500);
            ReduceTransparency.IsChecked = false;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Default;
            await Task.Delay(400);
            LanguageChoice.IsDropDownOpen = true;
            await Task.Delay(650);
            LanguageChoice.IsDropDownOpen = false;
            await Task.Delay(250);
            ShowErrorFeedback("Enter a rate limit between 0 and 100000.", SpeedLimit);
            await Task.Delay(900);
            DismissToast();
            await Task.Delay(350);

            // 4. Return to Home & finish
            ShowPanel("home");
            await Task.Delay(700);

            recordingCts.Cancel();
            try { await pumpTask; } catch (OperationCanceledException) { }
            process.StandardInput.Close();
            await process.WaitForExitAsync();
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg exited with {process.ExitCode}: {stderr}");

            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            Trace.WriteLine("Motion demo failed: " + error);
            Application.Current.Shutdown(1);
        }
    }
}
