using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using RollClip.Core;

namespace RollClip.App;

public partial class MergeClipsDialog : Window
{
    private static readonly string Ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
    private readonly string _clipsFolder;
    private readonly bool _english;
    private readonly List<ClipEntry> _selected = [];
    private CancellationTokenSource? _mergeCts;

    internal string? MergedPath { get; private set; }
    internal Guid MergedId { get; private set; }
    internal string? MergedTitle { get; private set; }
    internal string? MergedGame { get; private set; }
    internal bool MergedSeparateMicrophone { get; private set; }

    private sealed record ClipEntry(Clip Clip)
    {
        public string Label
        {
            get
            {
                var dur = Clip.Duration is { } d
                    ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : d.ToString(@"m\:ss", CultureInfo.InvariantCulture))
                    : "—";
                return $"{Clip.Name}  ({dur})";
            }
        }
    }

    internal MergeClipsDialog(IReadOnlyList<Clip> clips, Clip? preselected, string clipsFolder, bool english)
    {
        InitializeComponent();
        _clipsFolder = clipsFolder;
        _english = english;
        EnglishUi.ApplyLanguage(_english);

        var localClips = clips.Where(c => c.LocalRemovedAt is null && File.Exists(c.FilePath))
            .Select(c => new ClipEntry(c)).ToArray();
        AvailableList.ItemsSource = localClips;
        if (localClips.Length > 0)
            AvailableList.SelectedIndex = 0;

        if (preselected is { LocalRemovedAt: null } initial && File.Exists(initial.FilePath))
            _selected.Add(new ClipEntry(initial));

        MontageTitleBox.Text = EnglishUi.Choose(_english, "Montaj ", "Montage ") +
            DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
        RefreshSequence();
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        WindowBackdrop.Apply(this, enableSystemBackdrop: false);
    }

    private void RefreshSequence(int selectIndex = -1)
    {
        SelectedList.ItemsSource = _selected.ToArray();
        if (selectIndex >= 0 && selectIndex < _selected.Count)
            SelectedList.SelectedIndex = selectIndex;

        var totalSeconds = _selected.Sum(entry => entry.Clip.Duration?.TotalSeconds ?? 0);
        TotalDurationText.Text = TimeSpan.FromSeconds(totalSeconds).ToString(@"m\:ss", CultureInfo.InvariantCulture);

        var idle = _mergeCts is null;
        MergeButton.IsEnabled = idle && _selected.Count >= ClipMerge.MinClips && _selected.Count <= ClipMerge.MaxClips;
        AddClipButton.IsEnabled = idle && _selected.Count < ClipMerge.MaxClips && AvailableList.Items.Count > 0;
        var idx = SelectedList.SelectedIndex;
        MoveUpButton.IsEnabled = idle && idx > 0;
        MoveDownButton.IsEnabled = idle && idx >= 0 && idx < _selected.Count - 1;
        RemoveClipButton.IsEnabled = idle && idx >= 0;
    }

    private void Selected_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args) =>
        RefreshSequence(SelectedList.SelectedIndex);

    private void Available_DoubleClick(object sender, MouseButtonEventArgs args) => AddClip_Click(sender, args);

    private void AddClip_Click(object sender, RoutedEventArgs args)
    {
        if (_mergeCts is not null || AvailableList.SelectedItem is not ClipEntry entry)
            return;
        if (_selected.Count >= ClipMerge.MaxClips)
        {
            StatusText.Text = EnglishUi.Choose(_english, $"En fazla {ClipMerge.MaxClips} klip birleştirilebilir.", $"You can merge up to {ClipMerge.MaxClips} clips.");
            return;
        }
        _selected.Add(entry);
        RefreshSequence(_selected.Count - 1);
    }

    private void MoveUp_Click(object sender, RoutedEventArgs args)
    {
        var idx = SelectedList.SelectedIndex;
        if (_mergeCts is not null || idx <= 0)
            return;
        (_selected[idx - 1], _selected[idx]) = (_selected[idx], _selected[idx - 1]);
        RefreshSequence(idx - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs args)
    {
        var idx = SelectedList.SelectedIndex;
        if (_mergeCts is not null || idx < 0 || idx >= _selected.Count - 1)
            return;
        (_selected[idx], _selected[idx + 1]) = (_selected[idx + 1], _selected[idx]);
        RefreshSequence(idx + 1);
    }

    private void RemoveClip_Click(object sender, RoutedEventArgs args)
    {
        var idx = SelectedList.SelectedIndex;
        if (_mergeCts is not null || idx < 0)
            return;
        _selected.RemoveAt(idx);
        RefreshSequence(Math.Min(idx, _selected.Count - 1));
    }

    private async void Merge_Click(object sender, RoutedEventArgs args)
    {
        if (_mergeCts is not null || _selected.Count < ClipMerge.MinClips)
            return;

        if (!File.Exists(Ffmpeg))
        {
            StatusText.Text = EnglishUi.Choose(_english, "FFmpeg bulunamadı.", "FFmpeg not found.");
            return;
        }

        using var cts = new CancellationTokenSource();
        _mergeCts = cts;
        MergeProgress.Value = 0;
        MergeProgress.Visibility = Visibility.Visible;
        AvailableList.IsEnabled = SelectedList.IsEnabled = MontageTitleBox.IsEnabled = false;
        RefreshSequence(SelectedList.SelectedIndex);

        var id = Guid.NewGuid();
        var title = string.IsNullOrWhiteSpace(MontageTitleBox.Text)
            ? EnglishUi.Choose(_english, "Montaj", "Montage")
            : MontageTitleBox.Text.Trim();
        var safeFilePrefix = EnglishUi.Choose(_english, "Montaj", "Montage");
        var destination = Path.Combine(_clipsFolder, $"{safeFilePrefix}-{id:N}.mp4");
        var sources = _selected.Select(entry => entry.Clip.FilePath).ToArray();
        var distinctGames = _selected.Select(e => e.Clip.Game).Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var game = distinctGames.Length == 1 ? distinctGames[0] : null;

        StatusText.Text = EnglishUi.Choose(_english, "Klipler birleştiriliyor…", "Merging clips…");
        var progress = new Progress<double>(fraction =>
        {
            if (_mergeCts == cts)
                MergeProgress.Value = fraction * 100;
        });

        try
        {
            var result = await ClipMerge.MergeDetailedAsync(Ffmpeg, sources, destination, cts.Token, progress, ClipExport.HardwareFallbackEncoders);
            MergedPath = result.FilePath;
            MergedId = id;
            MergedTitle = title;
            MergedGame = game;
            MergedSeparateMicrophone = result.SeparateMicrophone;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = EnglishUi.Choose(_english, "Birleştirme iptal edildi.", "Merge cancelled.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText.Text = EnglishUi.Choose(_english, "Klipler birleştirilemedi. ", "Could not merge clips. ") + error.Message;
        }
        finally
        {
            _mergeCts = null;
            MergeProgress.Visibility = Visibility.Collapsed;
            AvailableList.IsEnabled = SelectedList.IsEnabled = MontageTitleBox.IsEnabled = true;
            RefreshSequence(SelectedList.SelectedIndex);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs args)
    {
        if (_mergeCts is not null)
            _mergeCts.Cancel();
        else
            DialogResult = false;
    }

    protected override void OnClosing(CancelEventArgs args)
    {
        if (_mergeCts is not null)
        {
            _mergeCts.Cancel();
            args.Cancel = true;
        }
        base.OnClosing(args);
    }
}
