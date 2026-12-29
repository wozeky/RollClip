using System.Buffers.Binary;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class ClipStoreTests
{
    [Fact]
    public void UnchangedClipKeepsCachedSnapshotAndPersistedIndex()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "library.json");
            var store = new ClipStore(path);
            var clip = new Clip(Guid.NewGuid(), "a.mp4", "A", DateTimeOffset.UtcNow, 8, null);
            store.Add(clip);
            var before = store.Snapshot();
            Assert.Equal(clip, store.Change(clip.Id, c => c with { Favorite = false }));
            Assert.Same(before, store.Snapshot());
            store.Change(clip.Id, c => c with { Favorite = true });
            Assert.NotSame(before, store.Snapshot());
            Assert.True(new ClipStore(path).Find(clip.Id)!.Favorite);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PendingArchiveFolderSurvivesRestartAndUploadUpdates()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var index = Path.Combine(root.FullName, "library.json");
            var archive = Path.Combine(root.FullName, "archive");
            var clip = new Clip(Guid.NewGuid(), "clip.mp4", "Clip", DateTimeOffset.UtcNow, 8, null,
                PendingArchiveFolder: archive);
            var store = new ClipStore(index);
            store.Add(clip);
            store.Change(clip.Id, current => current with { State = UploadState.Queued });

            var reopened = new ClipStore(index);
            Assert.Equal(archive, reopened.Find(clip.Id)!.PendingArchiveFolder);
            reopened.Change(clip.Id, current => current with { PendingArchiveFolder = null });
            var completed = new ClipStore(index).Find(clip.Id)!;
            Assert.Null(completed.PendingArchiveFolder);
            Assert.Equal(UploadState.Queued, completed.State);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void RecoversOnlyMissingManagedClipsAsLocalAndPersistsWithoutDuplicates()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var index = Path.Combine(root.FullName, "library.json");
            var store = new ClipStore(index);
            var id = Guid.NewGuid();
            var path = Path.Combine(root.FullName, $"Klip 2026-11-08 22-10-00-{id:N}.mp4");
            var bytes = new byte[45];
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(36), 9);
            "mdat"u8.CopyTo(bytes.AsSpan(40));
            BinaryPrimitives.WriteUInt32BigEndian(bytes, 36);
            "moov"u8.CopyTo(bytes.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 28);
            "mvhd"u8.CopyTo(bytes.AsSpan(12));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28), 1000);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(32), 2500);
            File.WriteAllBytes(path, bytes);
            File.WriteAllBytes(Path.Combine(root.FullName, "unmanaged.mp4"), bytes);
            File.WriteAllBytes(Path.Combine(root.FullName, $"{Guid.NewGuid():N}.mp4.partial"), bytes);
            File.WriteAllBytes(Path.Combine(root.FullName, $"{Guid.NewGuid():N}.mp4"), []);

            Assert.Equal(1, store.RecoverLocalClips(root.FullName));
            Assert.Equal(0, store.RecoverLocalClips(root.FullName));
            var recovered = Assert.Single(new ClipStore(index).Snapshot());
            Assert.Equal(id, recovered.Id);
            Assert.Equal(path, recovered.FilePath);
            Assert.Equal(UploadState.Local, recovered.State);
            Assert.Equal(TimeSpan.FromSeconds(2.5), recovered.Duration);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(1, store.RecoverLocalClips(root.FullName, sessionStartedUtc: DateTime.UtcNow.AddSeconds(1)));
            Assert.Equal(0, store.RecoverLocalClips(root.FullName, sessionStartedUtc: DateTime.UtcNow.AddSeconds(1)));
            Assert.Equal(2, store.Snapshot().Count);
        }
        finally { root.Delete(recursive: true); }
    }
    [Fact]
    public void ChangingTheLibraryInvalidatesTheSnapshotAndPreservesEarlierReaders()
    {
        using var root = new TemporaryDirectory();
        var store = new ClipStore(Path.Combine(root.Path, "library.json"));
        var before = store.Snapshot();
        var clip = new Clip(Guid.NewGuid(), "owned.mp4", "Clip", DateTimeOffset.UtcNow, 4, null);
        store.Add(clip);
        var added = store.Snapshot();
        store.Change(clip.Id, item => item with { Favorite = true });
        Assert.Empty(before);
        Assert.False(Assert.Single(added).Favorite);
        Assert.True(Assert.Single(store.Snapshot()).Favorite);
    }

    [Fact]
    public void FavoritePersistsAndDeletionRejectsActiveUploadsAndExternalFiles()
    {
        using var root = new TemporaryDirectory();
        var managed = Directory.CreateDirectory(Path.Combine(root.Path, "managed")).FullName;
        var local = Path.Combine(managed, "owned.mp4");
        var external = Path.Combine(root.Path, "external.mp4");
        File.WriteAllBytes(local, [1, 2, 3]);
        File.WriteAllBytes(external, [4, 5, 6]);
        var index = Path.Combine(root.Path, "library.json");
        var store = new ClipStore(index);
        var clip = new Clip(Guid.NewGuid(), local, "Local", DateTimeOffset.UtcNow, 3, null);
        var other = clip with { Id = Guid.NewGuid(), FilePath = external };
        store.Add(clip);
        store.Add(other);
        store.Change(clip.Id, item => item with { Favorite = true, State = UploadState.Queued });

        store = new ClipStore(index);
        Assert.True(store.Find(clip.Id)!.Favorite);
        Assert.False(store.DeleteLocal(clip.Id, managed, out _));
        Assert.False(store.DeleteLocal(other.Id, managed, out _));
        store.Change(clip.Id, item => item with { State = UploadState.Local });
        Assert.True(store.DeleteLocal(clip.Id, managed, out var pending));
        Assert.Null(pending);
        Assert.False(File.Exists(local));
        Assert.True(File.Exists(external));
        Assert.Null(new ClipStore(index).Find(clip.Id));
    }

    [Fact]
    public void StorageCleanupCanRetainUploadHistory()
    {
        using var root = new TemporaryDirectory();
        var local = Path.Combine(root.Path, "owned.mp4");
        File.WriteAllBytes(local, [1, 2, 3]);
        var index = Path.Combine(root.Path, "library.json");
        var store = new ClipStore(index);
        var clip = new Clip(Guid.NewGuid(), local, "Local", DateTimeOffset.UtcNow, 3, null,
            State: UploadState.Uploaded, ShareUrl: "https://example.com/clip");
        store.Add(clip);

        Assert.True(store.DeleteLocal(clip.Id, root.Path, out _, keepHistory: true));
        Assert.False(store.DeleteLocal(clip.Id, root.Path, out _, keepHistory: true));
        var retained = Assert.Single(new ClipStore(index).Snapshot());
        Assert.NotNull(retained.LocalRemovedAt);
        Assert.Equal(clip.ShareUrl, retained.ShareUrl);
        Assert.False(File.Exists(local));

        byte[] replacement = [4, 5, 6];
        File.WriteAllBytes(local, replacement);
        Assert.True(store.DeleteLocal(clip.Id, root.Path, out var deferred));
        Assert.Null(deferred);
        Assert.Empty(new ClipStore(index).Snapshot());
        Assert.Equal(replacement, File.ReadAllBytes(local));
    }

    [Fact]
    public void RecoveryDoesNotRenamePartialFilesUnderLinkedParent()
    {
        using var root = new TemporaryDirectory();
        var real = Directory.CreateDirectory(Path.Combine(root.Path, "real"));
        var clips = real.CreateSubdirectory("clips");
        var link = Path.Combine(root.Path, "link");
        try { Directory.CreateSymbolicLink(link, real.FullName); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException error) when (OperatingSystem.IsWindows() && error.HResult == unchecked((int)0x80070522)) { return; }

        var staged = Path.Combine(clips.FullName, $"{Guid.NewGuid():N}.mp4.partial");
        File.WriteAllBytes(staged, BuildMp4(2));
        var store = new ClipStore(Path.Combine(root.Path, "library.json"));
        Assert.Equal(0, store.RecoverLocalClips(Path.Combine(link, "clips"), sessionStartedUtc: DateTime.UtcNow.AddMinutes(1)));
        Assert.True(File.Exists(staged));
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public void ReplaceLocalUpdatesBytesDurationBookmarksAndRejectsInvalidSources()
    {
        using var root = new TemporaryDirectory();
        var managed = Directory.CreateDirectory(Path.Combine(root.Path, "clips")).FullName;
        var original = Path.Combine(managed, "match.mp4");
        var prepared = Path.Combine(root.Path, "trimmed.mp4");
        File.WriteAllBytes(original, BuildMp4(5.0));
        File.WriteAllBytes(prepared, BuildMp4(2.5));

        var index = Path.Combine(root.Path, "library.json");
        var store = new ClipStore(index);
        var clip = new Clip(Guid.NewGuid(), original, "Match", DateTimeOffset.UtcNow, new FileInfo(original).Length,
            TimeSpan.FromSeconds(5), SeparateMicrophone: true);
        store.Add(clip);

        // Same path and missing prepared path are rejected
        Assert.Null(store.ReplaceLocal(clip.Id, original, managed, [1.0], null));
        Assert.Null(store.ReplaceLocal(clip.Id, Path.Combine(root.Path, "missing.mp4"), managed, [1.0], null));

        var bookmarks = new[] { 0.5, 1.5 };
        var updated = store.ReplaceLocal(clip.Id, prepared, managed, bookmarks, "/backup");
        Assert.NotNull(updated);
        bookmarks[0] = 999; // Mutating caller array must not mutate stored clip
        Assert.NotNull(updated!.Bookmarks);
        Assert.Equal([0.5, 1.5], updated.Bookmarks!);
        Assert.Equal(TimeSpan.FromSeconds(2.5), updated.Duration);
        Assert.False(updated.SeparateMicrophone);
        Assert.Equal("/backup", updated.PendingArchiveFolder);
        Assert.Equal(TimeSpan.FromSeconds(2.5), Mp4.ReadDuration(original));

        // Now PendingArchiveFolder is set, so CanReplaceLocal is false
        Assert.False(updated.CanReplaceLocal);
        Assert.Null(store.ReplaceLocal(clip.Id, prepared, managed, [], null));
    }

    [Fact]
    public void ReplaceLocalRejectsPreparedFileUnderSymbolicLinkAncestor()
    {
        using var root = new TemporaryDirectory();
        var managed = Directory.CreateDirectory(Path.Combine(root.Path, "clips")).FullName;
        var real = Directory.CreateDirectory(Path.Combine(root.Path, "real"));
        var link = Path.Combine(root.Path, "link");
        try { Directory.CreateSymbolicLink(link, real.FullName); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException error) when (OperatingSystem.IsWindows() && error.HResult == unchecked((int)0x80070522)) { return; }

        var original = Path.Combine(managed, "match.mp4");
        var preparedReal = Path.Combine(real.FullName, "trimmed.mp4");
        var preparedLinked = Path.Combine(link, "trimmed.mp4");
        File.WriteAllBytes(original, BuildMp4(5.0));
        File.WriteAllBytes(preparedReal, BuildMp4(2.5));

        var store = new ClipStore(Path.Combine(root.Path, "library.json"));
        var clip = new Clip(Guid.NewGuid(), original, "Match", DateTimeOffset.UtcNow, new FileInfo(original).Length,
            TimeSpan.FromSeconds(5));
        store.Add(clip);

        Assert.Null(store.ReplaceLocal(clip.Id, preparedLinked, managed, [], null));
        Assert.Equal(TimeSpan.FromSeconds(5.0), Mp4.ReadDuration(original));
        Assert.True(File.Exists(preparedReal));
    }

    [Fact]
    public void ToleratesDuplicateAndNullEntriesInLibraryAndHandlesMissingRecoveryDir()
    {
        using var root = new TemporaryDirectory();
        var index = Path.Combine(root.Path, "library.json");
        var id = Guid.NewGuid();
        var clipA = new Clip(id, Path.Combine(root.Path, "a.mp4"), "First", DateTimeOffset.UtcNow, 10, null,
            State: UploadState.Uploading, NextAttempt: DateTimeOffset.UtcNow.AddMinutes(5));
        var clipB = clipA with { Name = "Second" };
        AtomicJson.Write(index, new Clip?[] { null, clipA, clipB });

        Assert.Null(AtomicJson.Read<Clip[]>(Path.Combine(root.Path, "absent.json")));
        var raw = AtomicJson.Read<Clip?[]>(index);
        Assert.Equal(3, raw!.Length);

        var store = new ClipStore(index);
        var loaded = Assert.Single(store.Snapshot());
        Assert.Equal("Second", loaded.Name);
        Assert.Equal(UploadState.Failed, loaded.State);
        Assert.Null(loaded.NextAttempt);

        // Missing directory returns 0 safely instead of throwing
        Assert.Equal(0, store.RecoverLocalClips(Path.Combine(root.Path, "does-not-exist")));

        // Leading-hyphen GUID filename falls back to "Recovered clip" title
        var recoverDir = Directory.CreateDirectory(Path.Combine(root.Path, "recover")).FullName;
        var guid = Guid.NewGuid();
        File.WriteAllBytes(Path.Combine(recoverDir, $"-{guid:N}.mp4"), BuildMp4(1.5));
        Assert.Equal(1, store.RecoverLocalClips(recoverDir));
        Assert.Equal("Recovered clip", store.Find(guid)!.Name);
    }

    private static byte[] BuildMp4(double seconds)
    {
        var bytes = new byte[45];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 36);
        "moov"u8.CopyTo(bytes.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 28);
        "mvhd"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(32), (uint)Math.Round(seconds * 1000));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(36), 9);
        "mdat"u8.CopyTo(bytes.AsSpan(40));
        return bytes;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
