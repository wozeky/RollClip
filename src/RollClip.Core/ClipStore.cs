using System.Diagnostics;
using System.Text.Json;

namespace RollClip.Core;

public enum LocalDeleteStatus
{
    Deleted,
    NotFoundOrBlocked,
    RecycleBinFailed,
    RollbackIncomplete
}

// The desktop process holds a single-instance mutex. The lock coordinates its UI and upload worker.
public sealed class ClipStore
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<Guid, Clip> _clips;
    private IReadOnlyList<Clip>? _snapshot;

    public ClipStore(string path)
    {
        _path = Path.GetFullPath(path);
        _clips = LoadClips(_path);
        if (_clips.Values.Any(clip => clip.State == UploadState.Uploading))
        {
            // The previous request might have reached the server before the process exited.
            var recovered = _clips.Values.Select(clip => clip.State == UploadState.Uploading
                ? clip with { State = UploadState.Failed, NextAttempt = null, Error = "Upload interrupted. You can retry." }
                : clip).ToDictionary(clip => clip.Id);
            Save(recovered);
        }
    }

    private static Dictionary<Guid, Clip> LoadClips(string path)
    {
        if (!File.Exists(path))
            return [];
        var raw = JsonSerializer.Deserialize<Clip?[]>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("Could not read clip library.");
        var loaded = new Dictionary<Guid, Clip>();
        foreach (var clip in raw)
        {
            if (clip is not null)
                loaded[clip.Id] = clip;
        }
        return loaded;
    }

    public IReadOnlyList<Clip> Snapshot()
    {
        lock (_gate)
            return _snapshot ??= Array.AsReadOnly(_clips.Values.OrderByDescending(clip => clip.CreatedAt).ToArray());
    }

    public Clip? Find(Guid id)
    {
        lock (_gate)
            return _clips.GetValueOrDefault(id);
    }

    public void Add(Clip clip)
    {
        lock (_gate)
        {
            var updated = new Dictionary<Guid, Clip>(_clips);
            updated.Add(clip.Id, clip);
            Save(updated);
        }
    }

    public int RecoverLocalClips(string directory, CancellationToken cancellationToken = default, DateTime? sessionStartedUtc = null)
    {
        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory) || HasSymbolicLinkAncestor(directory))
            return 0;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        if (sessionStartedUtc is { } cutoff)
        {
            // Restore stranded recycle operations only from this app's staging directories.
            // Never overwrite a newly created file or follow a link.
            lock (_gate)
            {
                foreach (var stage in Directory.EnumerateDirectories(directory, ".rollclip-trash-*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Guid.TryParseExact(Path.GetFileName(stage).AsSpan(".rollclip-trash-".Length), "N", out _) ||
                        HasSymbolicLinkAncestor(stage))
                        continue;
                    try
                    {
                        if (Directory.GetCreationTimeUtc(stage) >= cutoff)
                            continue;
                        foreach (var file in Directory.EnumerateFiles(stage, "*.mp4", options))
                        {
                            var target = Path.Combine(directory, Path.GetFileName(file));
                            if (!File.Exists(target) && !IsSymbolicLink(file))
                                File.Move(file, target, overwrite: false);
                        }
                        TryDeleteDirectorySafe(stage);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { Trace.WriteLine(error.Message); }
                }
            }
            foreach (var staged in Directory.EnumerateFiles(directory, "*.mp4.partial", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var final = Path.ChangeExtension(staged, null);
                var name = Path.GetFileNameWithoutExtension(final);
                if (!Guid.TryParseExact(name.AsSpan(name.LastIndexOf('-') + 1), "N", out _))
                    continue;
                try
                {
                    if (!File.Exists(final) && File.GetLastWriteTimeUtc(staged) < cutoff && Mp4.ReadDuration(staged) is not null)
                        File.Move(staged, final);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Trace.WriteLine(error.Message); }
            }
        }
        var knownIds = Snapshot().Select(clip => clip.Id).ToHashSet();
        var recovered = new List<Clip>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.mp4", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(path);
            var suffixStart = name.LastIndexOf('-') + 1;
            if (!Guid.TryParseExact(name.AsSpan(suffixStart), "N", out var id) || knownIds.Contains(id))
                continue;
            try
            {
                if (Mp4.ReadDuration(path) is { } duration)
                {
                    var info = new FileInfo(path);
                    var rawTitle = suffixStart <= 1 ? "" : name[..(suffixStart - 1)].Trim();
                    var title = rawTitle.Length == 0 ? "Recovered clip" : rawTitle;
                    recovered.Add(new Clip(id, path, title, info.LastWriteTimeUtc, info.Length, duration));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A file may be in use, moved, or inaccessible while the directory is scanned.
            }
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var updated = new Dictionary<Guid, Clip>(_clips);
            foreach (var clip in recovered)
            {
                if (File.Exists(clip.FilePath))
                    updated.TryAdd(clip.Id, clip);
            }
            var added = updated.Count - _clips.Count;
            if (added > 0)
                Save(updated);
            return added;
        }
    }

    public Clip? Change(Guid id, Func<Clip, Clip?> update)
    {
        lock (_gate)
        {
            if (!_clips.TryGetValue(id, out var existing) || update(existing) is not { } clip)
                return null;
            if (existing == clip)
                return existing;
            Save(new Dictionary<Guid, Clip>(_clips) { [id] = clip });
            return clip;
        }
    }

    public Clip? ReplaceLocal(Guid id, string prepared, string managedFolder, double[] bookmarks, string? archiveFolder, KillCue[]? cues = null)
    {
        var preparedPath = Path.GetFullPath(prepared);
        var bookmarksCopy = bookmarks.Length == 0 ? Array.Empty<double>() : bookmarks.ToArray();
        lock (_gate)
        {
            if (!_clips.TryGetValue(id, out var clip) || !clip.CanReplaceLocal ||
                !IsManagedFile(clip, managedFolder) || !File.Exists(clip.FilePath) ||
                !File.Exists(preparedPath) ||
                string.Equals(preparedPath, Path.GetFullPath(clip.FilePath), PathComparison) ||
                IsSymbolicLink(clip.FilePath) || HasSymbolicLinkAncestor(preparedPath) ||
                Mp4.ReadDuration(preparedPath) is not { } duration)
                return null;
            var updated = clip with
            {
                Bytes = new FileInfo(preparedPath).Length,
                Duration = duration,
                Bookmarks = bookmarksCopy,
                KillCues = cues?.ToArray(),
                SeparateMicrophone = false,
                PendingArchiveFolder = archiveFolder
            };
            var previous = clip.FilePath + "." + Guid.NewGuid().ToString("N") + ".original";
            ReplaceFileSafe(preparedPath, clip.FilePath, previous);
            try { Save(new Dictionary<Guid, Clip>(_clips) { [id] = updated }); }
            catch
            {
                try { File.Move(previous, clip.FilePath, overwrite: true); }
                catch (Exception rollbackError) { Trace.WriteLine(rollbackError.Message); }
                throw;
            }
            try { File.Delete(previous); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Trace.WriteLine(error.Message); }
            return updated;
        }
    }

    private static void ReplaceFileSafe(string source, string destination, string backup)
    {
        try
        {
            File.Replace(source, destination, backup);
        }
        catch (IOException)
        {
            // Cross-volume fallback: stage a local copy next to destination, then replace atomically.
            var staged = destination + "." + Guid.NewGuid().ToString("N") + ".staged";
            try
            {
                File.Copy(source, staged, overwrite: true);
                File.Replace(staged, destination, backup);
                try { File.Delete(source); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Trace.WriteLine(error.Message); }
            }
            catch
            {
                try { if (File.Exists(staged)) File.Delete(staged); }
                catch (Exception cleanupError) { Trace.WriteLine(cleanupError.Message); }
                throw;
            }
        }
    }

    private bool IsManagedFile(Clip clip, string managedFolder)
    {
        var path = Path.GetFullPath(clip.FilePath);
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedFolder));
        return string.Equals(Path.GetDirectoryName(path), parent, PathComparison) &&
            string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(parent) &&
            !HasSymbolicLinkAncestor(parent) &&
            !_clips.Values.Any(other => other.Id != clip.Id &&
                string.Equals(Path.GetFullPath(other.FilePath), path, PathComparison));
    }

    public static string[] SanitizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
            return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var cleaned = raw.Trim().TrimStart('#').Trim();
            if (cleaned.Length == 0)
                continue;
            if (cleaned.Length > 24)
                cleaned = cleaned[..24].Trim();
            if (cleaned.Length > 0 && seen.Add(cleaned))
            {
                result.Add(cleaned);
                if (result.Count >= 12)
                    break;
            }
        }
        return result.ToArray();
    }

    public static string[] ParseTagsInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var parts = raw.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<string>();
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Contains('#'))
            {
                foreach (var hashPart in trimmed.Split('#', StringSplitOptions.RemoveEmptyEntries))
                    tokens.Add(hashPart);
            }
            else
            {
                tokens.Add(trimmed);
            }
        }
        return SanitizeTags(tokens);
    }

    public static bool MatchesSearch(Clip clip, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        var trimmed = query.Trim();
        if (trimmed.StartsWith('#') && trimmed.Length > 1)
        {
            var tagQuery = trimmed[1..].Trim();
            return clip.Tags is { Length: > 0 } tags &&
                tags.Any(tag => tag.Contains(tagQuery, StringComparison.CurrentCultureIgnoreCase));
        }

        if (clip.Name.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))
            return true;
        if (clip.Game is { Length: > 0 } game && game.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))
            return true;
        if (clip.Notes is { Length: > 0 } notes && notes.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))
            return true;
        if (clip.Tags is { Length: > 0 } clipTags &&
            clipTags.Any(tag => tag.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)))
            return true;
        return false;
    }

    public Clip? UpdateMetadata(Guid id, string? name, string? game, string? notes, IEnumerable<string>? tags)
    {
        return Change(id, existing =>
        {
            var nextName = string.IsNullOrWhiteSpace(name) ? existing.Name : name.Trim();
            if (nextName.Length > 120)
                nextName = nextName[..120].Trim();
            var nextGame = string.IsNullOrWhiteSpace(game) ? null : game.Trim();
            if (nextGame is { Length: > 80 })
                nextGame = nextGame[..80].Trim();
            var nextNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
            if (nextNotes is { Length: > 500 })
                nextNotes = nextNotes[..500].Trim();
            var sanitizedTags = SanitizeTags(tags);
            var nextTags = sanitizedTags.Length == 0 ? null : sanitizedTags;

            var sameTags = (existing.Tags is null && nextTags is null) ||
                (existing.Tags is not null && nextTags is not null && existing.Tags.SequenceEqual(nextTags, StringComparer.Ordinal));
            if (existing.Name == nextName && existing.Game == nextGame && existing.Notes == nextNotes && sameTags)
                return existing;

            return existing with
            {
                Name = nextName,
                Game = nextGame,
                Notes = nextNotes,
                Tags = nextTags
            };
        });
    }

    public bool DeleteLocal(Guid id, string managedFolder, out string? deferredDelete, Func<Clip, bool>? allow = null,
        bool keepHistory = false, Func<string, bool>? trashFile = null) =>
        TryDeleteLocal(id, managedFolder, out deferredDelete, allow, keepHistory, trashFile) == LocalDeleteStatus.Deleted;

    public LocalDeleteStatus TryDeleteLocal(Guid id, string managedFolder, out string? deferredDelete, Func<Clip, bool>? allow = null,
        bool keepHistory = false, Func<string, bool>? trashFile = null)
    {
        deferredDelete = null;
        lock (_gate)
        {
            if (!_clips.TryGetValue(id, out var clip) || clip.State is UploadState.Queued or UploadState.Uploading ||
                (allow is not null && !allow(clip)))
                return LocalDeleteStatus.NotFoundOrBlocked;
            if (clip.LocalRemovedAt is not null)
            {
                if (keepHistory)
                    return LocalDeleteStatus.NotFoundOrBlocked;
                // History no longer owns the path, even if a file exists there again.
                var remaining = new Dictionary<Guid, Clip>(_clips);
                remaining.Remove(id);
                Save(remaining);
                return LocalDeleteStatus.Deleted;
            }
            var path = Path.GetFullPath(clip.FilePath);
            if (!IsManagedFile(clip, managedFolder))
                return LocalDeleteStatus.NotFoundOrBlocked;

            string? trashStageDir = null;
            string staged;
            if (trashFile is not null)
            {
                trashStageDir = Path.Combine(Path.GetDirectoryName(path)!, ".rollclip-trash-" + Guid.NewGuid().ToString("N"));
                staged = Path.Combine(trashStageDir, Path.GetFileName(path));
            }
            else
            {
                staged = path + "." + Guid.NewGuid().ToString("N") + ".deleting";
            }

            var moved = File.Exists(path);
            if (moved)
            {
                if (IsSymbolicLink(path))
                    return LocalDeleteStatus.NotFoundOrBlocked;
                try
                {
                    if (trashStageDir is not null)
                        Directory.CreateDirectory(trashStageDir);
                    File.Move(path, staged);
                }
                catch (FileNotFoundException)
                {
                    moved = false;
                    TryDeleteDirectorySafe(trashStageDir);
                }
                catch
                {
                    TryDeleteDirectorySafe(trashStageDir);
                    throw;
                }
            }

            var previous = new Dictionary<Guid, Clip>(_clips);
            try
            {
                var updated = new Dictionary<Guid, Clip>(_clips);
                if (keepHistory)
                    updated[id] = clip with { LocalRemovedAt = DateTimeOffset.UtcNow };
                else
                    updated.Remove(id);
                Save(updated);
            }
            catch
            {
                if (moved)
                {
                    try { File.Move(staged, path); }
                    catch (Exception rollbackError) { Trace.WriteLine(rollbackError.Message); }
                }
                TryDeleteDirectorySafe(trashStageDir);
                throw;
            }

            if (moved)
            {
                if (trashFile is not null)
                {
                    var trashed = false;
                    try { trashed = trashFile(staged); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
                    {
                        Trace.WriteLine(error.Message);
                    }

                    if (!trashed || File.Exists(staged))
                    {
                        // Never permanently delete when Recycle Bin fails; restore both file and library entry.
                        var restored = false;
                        if (File.Exists(staged) && !File.Exists(path))
                        {
                            try
                            {
                                File.Move(staged, path);
                                restored = File.Exists(path);
                            }
                            catch (Exception rollbackError) { Trace.WriteLine(rollbackError.Message); }
                        }
                        TryDeleteDirectorySafe(trashStageDir);
                        try { Save(previous); }
                        catch (Exception rollbackError)
                        {
                            Trace.WriteLine(rollbackError.Message);
                            restored = false;
                        }
                        return restored ? LocalDeleteStatus.RecycleBinFailed : LocalDeleteStatus.RollbackIncomplete;
                    }

                    TryDeleteDirectorySafe(trashStageDir);
                }
                else
                {
                    try { File.Delete(staged); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { deferredDelete = staged; }
                }
            }
            return LocalDeleteStatus.Deleted;
        }
    }

    private static void TryDeleteDirectorySafe(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
            return;
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
        }
    }

    internal static bool IsSymbolicLink(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static bool HasSymbolicLinkAncestor(string path)
    {
        for (string? component = Path.GetFullPath(path); component is not null; component = Path.GetDirectoryName(component))
        {
            if (IsSymbolicLink(component))
                return true;
        }
        return false;
    }

    private void Save(Dictionary<Guid, Clip> updated)
    {
        AtomicJson.Write(_path, updated.Values);
        _clips = updated;
        _snapshot = null;
    }
}

public static class AtomicJson
{
    public static T? Read<T>(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : default;

    public static void Write<T>(string path, T value)
    {
        path = Path.GetFullPath(path);
        if (BloodEngine.IsActive)
        {
            var pathBytes = System.Text.Encoding.UTF8.GetBytes(path);
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value);
            if (jsonBytes.Length > 0 &&
                BloodNative.rcb_clipstore_atomic_write(
                    ref pathBytes[0], (nuint)pathBytes.Length,
                    ref jsonBytes[0], (nuint)jsonBytes.Length) == 1)
            {
                return;
            }
        }
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine(error.Message);
            }
        }
    }
}
