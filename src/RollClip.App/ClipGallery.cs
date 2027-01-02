using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RollClip.Core;

namespace RollClip.App;

public sealed class GalleryCoverHeightConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => value is double width && width > 0 ? Math.Clamp(width * 9 / 16, 152, 360) : 236d;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => System.Windows.Data.Binding.DoNothing;
}

public partial class MainWindow
{
    private readonly Dictionary<Image, CancellationTokenSource> _thumbnailRequests = [];
    private IReadOnlyList<ClipRow> _galleryRows = [];
    private Guid? _gallerySelection;
    private int _galleryCount;
    private bool _hasLocalClips;
    private bool _galleryMutating;
    private MediaElement? _galleryPreview;
    private CancellationTokenSource? _galleryPreviewDelay;

    private readonly System.Windows.Threading.DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(160) };

    private int GalleryColumns(double width) =>
        GalleryGrid.IsChecked == true ? Math.Clamp((int)(width / 380), 2, 5) : 1;

    private void InitializeGallery()
    {
        Library.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged && !_refreshingLibrary && Library.IsVisible &&
                GalleryColumns(args.NewSize.Width) != GalleryColumns(args.PreviousSize.Width))
                RefreshLibrary(_gallerySelection);
        };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshLibrary(); };
        Closed += (_, _) => _searchDelay.Stop();
        Deactivated += (_, _) => StopGalleryPreview();
        Closed += (_, _) => StopGalleryPreview();
        Library.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => StopGalleryPreview()));
        _refreshingLibrary = true;
        GalleryDate.ItemsSource = new[] { T("Tüm tarihler", "All dates"), T("Son 7 gün", "Last 7 days"), T("Son 30 gün", "Last 30 days") };
        GalleryUpload.ItemsSource = new[] { T("Tüm yüklemeler", "All uploads"), T("Yerel", "Local"), T("Sırada", "Queued"),
            T("Yükleniyor", "Uploading"), T("Yüklendi", "Uploaded"), T("Başarısız", "Failed"), T("İptal", "Cancelled") };
        GallerySort.ItemsSource = new[] { T("En yeni", "Newest"), T("En eski", "Oldest"), T("En uzun", "Longest"), T("En büyük", "Largest"), T("Kopyalar", "Copies") };
        GalleryDate.SelectedIndex = GalleryUpload.SelectedIndex = GallerySort.SelectedIndex = 0;
        _refreshingLibrary = false;
    }

    private CancellationTokenSource? _duplicateScan;
    private IReadOnlyList<Clip>? _duplicateSource;
    private IReadOnlyDictionary<Guid, string> _duplicates = new Dictionary<Guid, string>();

    private async Task ScanCopiesAsync(IReadOnlyList<Clip> clips, CancellationTokenSource scan)
    {
        using (scan)
        {
            try
            {
                var result = await Task.Run(() => DuplicateClips.ScanAsync(clips, scan.Token), scan.Token);
                if (scan.IsCancellationRequested || _duplicateScan != scan) return;
                _duplicates = result;
                _duplicateScan = null;
                RefreshLibrary();
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (_duplicateScan != scan) return;
                _duplicateScan = null;
                GallerySort.SelectedIndex = 0;
                ShowErrorFeedback(error.Message);
            }
            finally { if (_duplicateScan == scan) _duplicateScan = null; }
        }
    }

    private void RefreshLibrary(Guid? select = null)
    {
        _searchDelay.Stop();
        var clips = _store?.Snapshot() ?? [];
        var copies = GallerySort.SelectedIndex == 4;
        if (!copies || !ReferenceEquals(clips, _duplicateSource))
        {
            _duplicateScan?.Cancel();
            _duplicateScan = null;
            _duplicateSource = copies ? clips : null;
            if (_duplicates.Count != 0) _duplicates = new Dictionary<Guid, string>();
            if (copies)
            {
                _duplicateScan = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _ = ScanCopiesAsync(clips, _duplicateScan);
            }
        }
        _galleryCount = clips.Count;
        _hasLocalClips = clips.Any(clip => clip.LocalRemovedAt is null);
        var oldGame = GalleryGame.SelectedIndex > 0 ? GalleryGame.SelectedItem as string : null;
        var games = clips.Select(clip => clip.Game).OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).Prepend(T("Tüm oyunlar", "All games")).ToArray();
        if (oldGame is not null && !games.Contains(oldGame, StringComparer.CurrentCultureIgnoreCase))
            oldGame = null;
        var search = GallerySearch.Text.Trim();
        var after = GalleryDate.SelectedIndex switch { 1 => DateTimeOffset.UtcNow.AddDays(-7),
            2 => DateTimeOffset.UtcNow.AddDays(-30), _ => DateTimeOffset.MinValue };
        var filtered = clips.Where(clip => clip.CreatedAt >= after && (!GalleryFavorites.IsChecked.GetValueOrDefault() || clip.Favorite) &&
            (oldGame is null || string.Equals(clip.Game, oldGame, StringComparison.CurrentCultureIgnoreCase)) &&
            (GalleryUpload.SelectedIndex <= 0 || (int)clip.State == GalleryUpload.SelectedIndex - 1) &&
            ClipStore.MatchesSearch(clip, search));
        var sorted = GallerySort.SelectedIndex switch
        {
            1 => filtered.OrderBy(clip => clip.CreatedAt),
            2 => filtered.OrderByDescending(clip => clip.Duration),
            3 => filtered.OrderByDescending(clip => clip.Bytes),
            4 => filtered.Where(c => _duplicates.ContainsKey(c.Id)).OrderBy(c => _duplicates[c.Id], StringComparer.Ordinal),
            _ => filtered
        };
        var rows = sorted.Select(clip => new ClipRow(clip, _settings.English)).ToArray();
        var selectedId = select ?? _gallerySelection;
        var columns = GalleryColumns(Library.ActualWidth);
        Library.Tag = columns;
        _refreshingLibrary = true;
        try
        {
            if (GalleryGame.ItemsSource is not string[] existing || !existing.SequenceEqual(games))
            {
                GalleryGame.ItemsSource = games;
                GalleryGame.SelectedIndex = oldGame is null ? 0 : Math.Max(0, Array.IndexOf(games, oldGame));
            }
            if (Library.ItemsSource is not ClipRow[][] lines || lines.FirstOrDefault()?.Length != Math.Min(columns, rows.Length)
                || !_galleryRows.SequenceEqual(rows))
            {
                StopGalleryPreview();
                Library.ItemsSource = rows.Chunk(columns).ToArray();
            }
            _galleryRows = rows;
            var position = Array.FindIndex(rows, row => row.Clip.Id == selectedId);
            _gallerySelection = position >= 0 ? selectedId : null;
            Library.SelectedIndex = position < 0 ? -1 : position / columns;
            if (select is not null && Library.SelectedItem is { } item && Library.IsVisible)
                Library.ScrollIntoView(item);
        }
        finally { _refreshingLibrary = false; }
        var countText = rows.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        LibraryCountHost.Visibility = clips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!string.Equals(LibraryCountBadge.Text, countText, StringComparison.Ordinal))
        {
            LibraryCountBadge.Text = countText;
            MotionCraft.AnimateNumberPop(LibraryCountBadge);
        }
        GalleryEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        GalleryEmpty.Text = _duplicateScan is not null ? T("Aynı boyuttaki klipler karşılaştırılıyor…", "Comparing clips of the same size…")
            : copies ? T("Bu görünümde birebir kopya bulunamadı.", "No exact copies found in this view.")
            : _galleryCount == 0 ? T("Henüz klip yok. Klip al veya bir MP4’ü buraya bırak.", "No clips yet. Capture one or drop an MP4 here.")
            : T("Bu filtrelerle eşleşen klip yok.", "No clips match these filters.");
        UpdateGallerySelection();
    }

    private Clip? SelectedClip => _gallerySelection is { } id ? _store?.Find(id) : null;

    private void GalleryFilter_Changed(object sender, RoutedEventArgs args)
    {
        if (_refreshingLibrary || _store is null) return;
        if (sender == GallerySearch && GallerySearch.IsKeyboardFocusWithin && GallerySearch.Text.Length > 0)
        {
            _searchDelay.Stop();
            _searchDelay.Start();
            return;
        }
        RefreshLibrary();
    }

    private void Library_SelectionChanged(object sender, RoutedEventArgs args)
    {
        if (!_refreshingLibrary && Library.SelectedItem is ClipRow[] line)
        {
            if (!line.Any(row => row.Clip.Id == _gallerySelection))
                _gallerySelection = line[0].Clip.Id;
            UpdateGallerySelection();
        }
    }

    private void UpdateGallerySelection()
    {
        RefreshButtons();
        var row = _galleryRows.FirstOrDefault(item => item.Clip.Id == _gallerySelection);
        GallerySelection.DataContext = row;
        GallerySelection.Text = row is null ? "" : string.Join(" · ", new[] { row.Title, row.ShareLabel }.OfType<string>());
        LibrarySelectionChip.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LibraryMore_Click(object sender, RoutedEventArgs args)
    {
        if (LibraryMoreButton.ContextMenu is not { } menu)
            return;
        menu.PlacementTarget = LibraryMoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void GalleryCard_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ClipRow row })
        {
            _gallerySelection = row.Clip.Id;
            var line = Library.Items.OfType<ClipRow[]>().FirstOrDefault(items => items.Contains(row));
            Library.SelectedItem = line;
            UpdateGallerySelection();
        }
    }

    private async void GalleryCard_Open(object sender, MouseButtonEventArgs args)
    {
        StopGalleryPreview();
        if (!_galleryMutating && sender is FrameworkElement { DataContext: ClipRow row } && _store?.Find(row.Clip.Id) is { } clip)
        {
            args.Handled = true;
            await EditClipAsync(clip);
        }
    }

    private System.Drawing.Point? _galleryEntryPosition;

    private void GalleryPreview_Enter(object sender, MouseEventArgs args)
    {
        StopGalleryPreview();
        _galleryEntryPosition = System.Windows.Forms.Cursor.Position;
    }

    private async void GalleryPreview_Move(object sender, MouseEventArgs args)
    {
        // WPF synthesizes MouseMove when layout changes under a stationary pointer.
        // Use screen coordinates so the panel slide and card tilt cannot start a decoder.
        if (_galleryEntryPosition is not { } entry) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        if (Math.Abs(cursor.X - entry.X) < 2 && Math.Abs(cursor.Y - entry.Y) < 2) return;
        if (_galleryPreview is not null && ReferenceEquals(_galleryPreview.DataContext, (sender as Button)?.DataContext))
            return;
        StopGalleryPreview();
        if (!IsActive || _armed || _captureBusy || QuickPreviewBar.IsVisible || _editing || _galleryMutating || _shutdown.IsCancellationRequested ||
            sender is not Button { DataContext: ClipRow row, Content: Grid card } button ||
            card.Children.OfType<Border>().FirstOrDefault()?.Child is not Grid surface ||
            surface.Children.OfType<MediaElement>().FirstOrDefault() is not { } preview ||
            row.Clip.LocalRemovedAt is not null || !File.Exists(row.Clip.FilePath))
            return;

        using var delay = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _galleryEntryPosition = null; // Play once per hover, even if layout keeps changing.
        _galleryPreviewDelay = delay;
        _galleryPreview = preview;
        try
        {
            // Avoid opening a decoder while the pointer is just passing over cards.
            await Task.Delay(350, delay.Token);
            if (delay.IsCancellationRequested || !button.IsMouseOver || !preview.IsVisible ||
                !IsActive || _armed || _captureBusy || QuickPreviewBar.IsVisible || _editing || _galleryMutating || !ReferenceEquals(preview.DataContext, row))
            {
                if (_galleryPreview == preview)
                    StopGalleryPreview();
                return;
            }
            preview.Source = new Uri(row.Clip.FilePath, UriKind.Absolute);
            preview.Play();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Trace.WriteLine(error.Message);
            if (_galleryPreview == preview)
                StopGalleryPreview();
        }
        finally
        {
            if (_galleryPreviewDelay == delay)
                _galleryPreviewDelay = null;
        }
    }

    private void StopGalleryPreview()
    {
        _galleryPreviewDelay?.Cancel();
        _galleryPreviewDelay = null;
        if (_galleryPreview is not { } preview)
            return;
        _galleryPreview = null;
        preview.Opacity = 0;
        preview.Close();
        preview.Source = null;
    }

    private void GalleryPreview_Leave(object sender, MouseEventArgs args) => StopGalleryPreview();

    private void GalleryPreview_Opened(object sender, RoutedEventArgs args)
    {
        if (sender is MediaElement preview && _galleryPreview == preview)
            preview.Opacity = 1;
    }

    private void GalleryPreview_Ended(object sender, RoutedEventArgs args)
    {
        if (sender is MediaElement preview && _galleryPreview == preview)
            StopGalleryPreview();
    }

    private void GalleryPreview_Failed(object sender, ExceptionRoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _galleryPreview))
            StopGalleryPreview(); // Keep the thumbnail when Windows cannot decode the video.
    }

    private void GalleryPreview_Unloaded(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _galleryPreview))
            StopGalleryPreview();
    }

    private void GalleryPreview_ContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _galleryPreview))
            StopGalleryPreview();
    }

    private void GalleryPreview_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is MediaElement { IsVisible: false } && ReferenceEquals(sender, _galleryPreview))
            StopGalleryPreview();
    }

    private void GalleryImage_Loaded(object sender, RoutedEventArgs args) => UpdateGalleryImage((Image)sender);
    private void GalleryImage_Unloaded(object sender, RoutedEventArgs args) => CancelGalleryImage((Image)sender);
    private void GalleryImage_ContextChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateGalleryImage((Image)sender);
    private void GalleryImage_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateGalleryImage((Image)sender);

    private void CancelGalleryImage(Image image)
    {
        if (_thumbnailRequests.Remove(image, out var previous))
            previous.Cancel();
        image.BeginAnimation(UIElement.OpacityProperty, null);
        image.Source = null;
        if (FindThumbnailSkeleton(image) is { } skeleton)
        {
            skeleton.BeginAnimation(UIElement.OpacityProperty, null);
            skeleton.Opacity = 1;
            skeleton.Visibility = Visibility.Visible;
        }
    }

    private static FrameworkElement? FindThumbnailSkeleton(Image image)
        => image.Parent is Grid grid ? grid.Children.OfType<FrameworkElement>().FirstOrDefault(child => child.Name == "ThumbSkeleton") : null;

    private async void UpdateGalleryImage(Image image)
    {
        CancelGalleryImage(image);
        if (!image.IsLoaded || !image.IsVisible || image.DataContext is not ClipRow row ||
            row.Clip.LocalRemovedAt is not null || _shutdown.IsCancellationRequested)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _thumbnailRequests[image] = request;
        try
        {
            await Task.Delay(120, request.Token);
            while (_captureBusy)
                await Task.Delay(250, request.Token);
            var thumbnail = await VideoThumbnail.LoadAsync(row.Clip, Path.Combine(_root, "thumbnails"), request.Token);
            if (!request.IsCancellationRequested && thumbnail is not null)
            {
                image.Source = thumbnail;
                MotionCraft.RevealLoadedImage(image, FindThumbnailSkeleton(image));
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException)
        { Trace.WriteLine(error.Message); }
        finally
        {
            if (_thumbnailRequests.TryGetValue(image, out var current) && current == request)
                _thumbnailRequests.Remove(image);
        }
    }

    private async void CopyOriginal_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { } clip) return;
        var copied = File.Exists(clip.FilePath) && await TryCopySavedClipAsync(clip.FilePath);
        if (copied)
            ShowSuccessFeedback(T("Orijinal MP4 panoda.", "Original MP4 copied."), LibraryMoreButton);
        else
            ShowErrorFeedback(T("Orijinal MP4 panoya kopyalanamadı.", "Could not copy the original MP4."));
    }

    private async void PrepareDiscord_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is { } clip)
            await EditClipAsync(clip, prepareDiscord: true);
    }

    private async void Favorite_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { } clip || _store is not { } store || _galleryMutating)
            return;
        var becomingFavorite = !clip.Favorite;
        _galleryMutating = true;
        RefreshButtons();
        try
        {
            await Task.Run(() => store.Change(clip.Id, current => current with { Favorite = !current.Favorite }));
            RefreshLibrary(clip.Id);
            MotionCraft.AnimateIconSwap(FavoriteButton);
            if (becomingFavorite)
                MotionCraft.PlayLikeBurst(FavoriteButton, FxOverlayCanvas);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ShowErrorFeedback(error.Message); }
        finally { _galleryMutating = false; RefreshButtons(); }
    }

    private void ShowLocation_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { } clip)
            return;
        try
        {
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            info.ArgumentList.Add("/select," + clip.FilePath);
            using var explorer = Process.Start(info);
        }
        catch (Win32Exception error) { StatusMessage.Text = error.Message; }
    }

    private async void DeleteClip_Click(object sender, RoutedEventArgs args)
    {
        StopGalleryPreview();
        StopQuickPreview();
        if (_editing || _galleryMutating || SelectedClip is not { } clip || _store is not { } store || _queue?.IsActive(clip.Id) == true)
            return;
        var useRecycleBin = _settings.RecycleBinDelete && clip.LocalRemovedAt is null;
        var message = clip.LocalRemovedAt is not null
            ? T($"“{clip.Name}” geçmişten kaldırılsın mı? Yedek korunacak.",
                $"Remove “{clip.Name}” from history? The backup will be kept.")
            : useRecycleBin
                ? T($"“{clip.Name}” Geri Dönüşüm Kutusu’na taşınsın mı? {clip.Bytes / 1_000_000d:F1} MB",
                    $"Move “{clip.Name}” to the Recycle Bin? {clip.Bytes / 1_000_000d:F1} MB")
                : T($"“{clip.Name}” yerel arşivden kalıcı olarak silinsin mi? {clip.Bytes / 1_000_000d:F1} MB",
                    $"Permanently delete “{clip.Name}” from the local library? {clip.Bytes / 1_000_000d:F1} MB");
        if (MessageBox.Show(this, message, "RollClip", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!_archiveGate.Wait(0))
        {
            StatusMessage.Text = T("Yedekleme tamamlanınca yeniden deneyin.", "Try again after the backup finishes.");
            return;
        }
        _galleryMutating = true;
        RefreshButtons();
        var ownerHwnd = _windowSource?.Handle ?? 0;
        Func<string, bool>? trash = useRecycleBin ? path => RecycleBin.TryMoveToTrash(path, ownerHwnd) : null;
        try
        {
            var (status, staged) = await Task.Run(() => (store.TryDeleteLocal(clip.Id, _clipsPath, out var path, trashFile: trash), path));
            if (status == LocalDeleteStatus.Deleted)
            {
                StatusMessage.Text = staged is null
                    ? (useRecycleBin ? T("Klip Geri Dönüşüm Kutusu’na taşındı.", "Clip moved to Recycle Bin.") : T("Klip silindi.", "Clip deleted."))
                    : T("Klip arşivden çıkarıldı. Dosya henüz silinemedi.", "Clip removed. The staged file could not be deleted.");
            }
            else if (status == LocalDeleteStatus.RollbackIncomplete)
            {
                ShowErrorFeedback(T(
                    "Klip geri yüklenemedi. Arşiv kaydını, Geri Dönüşüm Kutusu’nu ve klip klasöründeki .rollclip-trash-* dizinlerini kontrol edin.",
                    "Restore incomplete. Check the library entry, Recycle Bin and .rollclip-trash-* folders inside the clip directory."));
            }
            else if (status == LocalDeleteStatus.RecycleBinFailed)
            {
                ShowErrorFeedback(T(
                    "Klip Geri Dönüşüm Kutusu’na taşınamadı; dosya ve arşiv kaydı korundu. Kalıcı silmek için Ayarlar’dan Geri Dönüşüm Kutusu seçeneğini kapatabilirsiniz.",
                    "Could not move clip to the Recycle Bin; the file and library entry were kept intact. Disable Recycle Bin in Settings to delete permanently."));
            }
            else
            {
                StatusMessage.Text = T("Klip etkin bir işte kullanılıyor veya yerel arşivin dışında.", "The clip is busy or outside the managed library.");
            }
            RefreshLibrary();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { StatusMessage.Text = error.Message; }
        finally
        {
            _galleryMutating = false;
            ReleaseArchiveGate();
            RefreshButtons();
        }
    }

    private bool _quickPreviewPlaying;

    private void Preview_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { LocalRemovedAt: null } clip || !File.Exists(clip.FilePath) ||
            !Uri.TryCreate(clip.FilePath, UriKind.Absolute, out var sourceUri))
            return;
        StopGalleryPreview();
        QuickPreviewTitle.Text = clip.Name;
        QuickPreviewPlayer.Source = sourceUri;
        QuickPreviewPlayer.IsMuted = false;
        _quickPreviewPlaying = true;
        RefreshQuickPreviewLabels();
        QuickPreviewBar.Visibility = Visibility.Visible;
        MotionCraft.AnimateToastOpen(QuickPreviewBar);
        QuickPreviewPlayer.Play();
    }

    private void RefreshQuickPreviewLabels()
    {
        QuickPreviewPlayButton.Content = _quickPreviewPlaying ? T("Duraklat", "Pause") : T("Oynat", "Play");
        QuickPreviewMuteButton.Content = QuickPreviewPlayer.IsMuted ? T("Sesi aç", "Unmute") : T("Sesi kapat", "Mute");
    }

    private void QuickPreviewPlay_Click(object sender, RoutedEventArgs args)
    {
        if (_quickPreviewPlaying)
            QuickPreviewPlayer.Pause();
        else
            QuickPreviewPlayer.Play();
        _quickPreviewPlaying = !_quickPreviewPlaying;
        RefreshQuickPreviewLabels();
    }

    private void QuickPreviewMute_Click(object sender, RoutedEventArgs args)
    {
        QuickPreviewPlayer.IsMuted = !QuickPreviewPlayer.IsMuted;
        RefreshQuickPreviewLabels();
    }

    private void QuickPreview_Ended(object sender, RoutedEventArgs args)
    {
        QuickPreviewPlayer.Position = TimeSpan.Zero;
        QuickPreviewPlayer.Play();
    }

    private void QuickPreviewClose_Click(object sender, RoutedEventArgs args) => StopQuickPreview();

    private void StopQuickPreview()
    {
        if (QuickPreviewBar.Visibility != Visibility.Visible)
            return;
        QuickPreviewPlayer.Stop();
        QuickPreviewPlayer.Close();
        QuickPreviewPlayer.Source = null;
        QuickPreviewBar.Visibility = Visibility.Collapsed;
        _quickPreviewPlaying = false;
    }
}
