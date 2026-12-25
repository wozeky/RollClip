using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private async void OnMotionDemoRendered(object? sender, EventArgs args)
    {
        ContentRendered -= OnMotionDemoRendered;

        try
        {
            // Keep the window centered and strictly inside the visible work area so no edge is clipped.
            var workArea = SystemParameters.WorkArea;
            var targetWidth = Math.Min(1000.0, Math.Max(MinWidth, workArea.Width - 24));
            var targetHeight = Math.Min(750.0, Math.Max(MinHeight, workArea.Height - 24));
            Width = targetWidth;
            Height = targetHeight;
            Left = Math.Max(workArea.Left, workArea.Left + (workArea.Width - targetWidth) / 2.0);
            Top = Math.Max(workArea.Top, workArea.Top + (workArea.Height - targetHeight) / 2.0);

            ToolTipService.SetIsEnabled(this, false);
            CloseOpenToolTips();

            Activate();
            SyncMotionCraft();
            ShowPanel("home");
            UpdateLayout();
            SeedMotionDemoLibrary();

            // 1. Let the animated chrome backdrop settle and breathe (~1.5 s).
            await Task.Delay(1500);

            // 2. Trigger the "Clip saved · F8" toast and let both enter and exit springs complete.
            ShowSuccessFeedback("Clip saved · F8", SaveReplayButton);
            await Task.Delay(1200);
            DismissToast();
            await Task.Delay(500);

            // 3. Smoothly adjust the Clip length selector.
            ReplayLength.SelectedIndex = 4; // 180s
            await Task.Delay(700);
            ReplayLength.SelectedIndex = 1; // 30s
            await Task.Delay(700);

            // 4. Switch tabs: Home -> Library -> Settings.
            ShowPanel("library");
            await Task.Delay(1250);

            ShowPanel("settings");
            await Task.Delay(1250);
            SettingsAppearanceSection.BringIntoView();
            await Task.Delay(250);

            // 5. Cycle Glass material modes and toggle Reduce transparency in Settings.
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Frosted;
            await Task.Delay(1000);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Crystal;
            await Task.Delay(1000);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Lite;
            await Task.Delay(1000);
            GlassStyleChoice.SelectedIndex = (int)GlassStyleProfile.Default;
            await Task.Delay(1000);

            ReduceTransparency.IsChecked = true;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
            await Task.Delay(1000);
            ReduceTransparency.IsChecked = false;
            ReduceTransparency_Click(ReduceTransparency, new RoutedEventArgs());
            await Task.Delay(1000);

            // 6. Return to Home and let the final transition settle.
            ShowPanel("home");
            await Task.Delay(1250);

            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            Trace.WriteLine("Motion demo failed: " + error);
            Application.Current.Shutdown(1);
        }
    }

    private void SeedMotionDemoLibrary()
    {
        if (_store is null)
            return;

        var baseDir = !string.IsNullOrWhiteSpace(_smokeMarker)
            ? Path.GetDirectoryName(Path.GetFullPath(_smokeMarker)) ?? Path.GetTempPath()
            : Path.GetTempPath();
        var fixtureFolder = Path.Combine(baseDir, "rollclip-replay");
        var firstReplay = Path.Combine(fixtureFolder, "replay-0.mp4");
        var secondReplay = Path.Combine(fixtureFolder, "replay-1.mp4");
        if (!File.Exists(firstReplay) || !File.Exists(secondReplay))
            return;

        _store.Add(new Clip(Guid.NewGuid(), firstReplay, "Clutch highlight", DateTimeOffset.UtcNow,
            new FileInfo(firstReplay).Length, Mp4.ReadDuration(firstReplay), Game: "Valorant", Favorite: true));
        _store.Add(new Clip(Guid.NewGuid(), secondReplay, "Ace round", DateTimeOffset.UtcNow.AddMinutes(-2),
            new FileInfo(secondReplay).Length, Mp4.ReadDuration(secondReplay), Game: "Counter-Strike 2"));
        RefreshLibrary();
    }
}
