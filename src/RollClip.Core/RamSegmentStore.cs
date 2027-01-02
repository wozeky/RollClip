namespace RollClip.Core;

/// <summary>
/// Fixed-size block pool for compressed replay segments. Blocks default to 64 KiB (below the .NET 85 KB LOH
/// threshold) and are allocated uninitialized to avoid zero-fill overhead, LOH fragmentation, and Gen-2 churn.
/// Once the ring fills, evicted segments return blocks that the next incoming segment immediately reuses.
/// </summary>
public sealed class PooledBlockAllocator
{
    public const int DefaultBlockSize = 65_536;
    public const int DefaultMaxFreeBlocks = 1024; // 64 MiB idle reuse ceiling (covers 200 Mbps 2s GOP reuse)

    private readonly object _lock = new();
    private readonly Stack<byte[]> _free = new();
    private readonly int _maxFreeBlocks;
    private long _totalAllocations;
    private long _rentedBlocks;

    public PooledBlockAllocator(int blockSize = DefaultBlockSize, int maxFreeBlocks = DefaultMaxFreeBlocks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(blockSize, 188);
        BlockSize = blockSize;
        _maxFreeBlocks = Math.Max(0, maxFreeBlocks);
    }

    public int BlockSize { get; }

    public int FreeBlocks
    {
        get { lock (_lock) return _free.Count; }
    }

    public long RentedBlocks
    {
        get { lock (_lock) return _rentedBlocks; }
    }

    public long TotalAllocations
    {
        get { lock (_lock) return _totalAllocations; }
    }

    public byte[] Rent()
    {
        lock (_lock)
        {
            if (_free.Count > 0)
            {
                _rentedBlocks++;
                return _free.Pop();
            }
        }

        // Allocate outside the lock so OOM never leaves accounting corrupted.
        var block = GC.AllocateUninitializedArray<byte>(BlockSize);
        lock (_lock)
        {
            _totalAllocations++;
            _rentedBlocks++;
        }
        return block;
    }

    public void Return(byte[] block)
    {
        if (block.Length != BlockSize)
            return;
        lock (_lock)
        {
            if (_rentedBlocks > 0)
                _rentedBlocks--;
            if (_free.Count < _maxFreeBlocks)
                _free.Push(block);
        }
    }

    public void Trim()
    {
        lock (_lock) _free.Clear();
    }
}

/// <summary>
/// One completed compressed MPEG-TS GOP segment held in RAM. Immutable once committed to
/// <see cref="RamSegmentStore"/>. Its pooled blocks return to the allocator only when both evicted
/// from the ring and unpinned by every active save or kill-scan consumer.
/// </summary>
public sealed class RamSegment
{
    internal readonly List<byte[]> Blocks;
    internal int LastBlockUsed;
    internal int Pins;
    internal bool Evicted;
    internal bool Released;

    internal RamSegment(
        long sequence,
        double startSeconds,
        double endSeconds,
        long totalBytes,
        List<byte[]> blocks,
        int lastBlockUsed,
        byte[] psiHeader,
        bool startsWithPat,
        long closedTimestamp,
        long startPts90k = -1,
        int videoPid = -1,
        int pmtPid = -1)
    {
        Sequence = sequence;
        StartSeconds = startSeconds;
        EndSeconds = endSeconds;
        TotalBytes = totalBytes;
        Blocks = blocks;
        LastBlockUsed = lastBlockUsed;
        PsiHeader = psiHeader;
        StartsWithPat = startsWithPat;
        ClosedTimestamp = closedTimestamp;
        StartPts90k = startPts90k;
        VideoPid = videoPid;
        PmtPid = pmtPid;
    }

    public long Sequence { get; }
    public double StartSeconds { get; }
    public double EndSeconds { get; }
    public double Duration => Math.Max(0, EndSeconds - StartSeconds);
    public long TotalBytes { get; }
    public byte[] PsiHeader { get; }
    public bool StartsWithPat { get; }
    public long ClosedTimestamp { get; }
    public long StartPts90k { get; }
    public int VideoPid { get; }
    public int PmtPid { get; }

    public int ChunkCount => Blocks.Count;

    public ReadOnlyMemory<byte> GetChunk(int index)
    {
        var block = Blocks[index];
        var length = index == Blocks.Count - 1 ? LastBlockUsed : block.Length;
        return new ReadOnlyMemory<byte>(block, 0, length);
    }

    public int CopyToBuffer(ref byte[] destination, bool includePsiPrefix, int maxBytes = int.MaxValue)
    {
        var prefixLen = includePsiPrefix && !StartsWithPat ? PsiHeader.Length : 0;
        if (TotalBytes < 0 || TotalBytes > (long)maxBytes - prefixLen)
            return 0;
        var total = prefixLen + (int)TotalBytes;
        if (destination.Length < total)
        {
            var doubled = (long)destination.Length * 2;
            var targetLen = (int)Math.Min((long)maxBytes, Math.Max((long)total, doubled));
            destination = GC.AllocateUninitializedArray<byte>(targetLen);
        }
        var offset = 0;
        if (prefixLen > 0)
        {
            PsiHeader.CopyTo(destination, 0);
            offset = prefixLen;
        }
        for (var i = 0; i < Blocks.Count; i++)
        {
            var chunk = GetChunk(i);
            chunk.Span.CopyTo(destination.AsSpan(offset));
            offset += chunk.Length;
        }
        return total;
    }
}

public sealed class RamSegmentPin : IDisposable
{
    private RamSegmentStore? _store;
    private readonly RamSegment[] _segments;

    internal RamSegmentPin(RamSegmentStore store, RamSegment[] segments)
    {
        _store = store;
        _segments = segments;
    }

    public IReadOnlyList<RamSegment> Segments => _segments;

    public void Dispose()
    {
        var store = Interlocked.Exchange(ref _store, null);
        store?.Unpin(_segments);
    }
}

/// <summary>
/// Thread-safe, hard-budgeted in-memory ring of compressed MPEG-TS segments with reference-counted pinning.
/// </summary>
public sealed class RamSegmentStore : IDisposable
{
    private readonly object _lock = new();
    private readonly LinkedList<RamSegment> _segments = new();
    private readonly PooledBlockAllocator _pool;
    private long _budgetBytes;
    private long _heldBlocks;
    private long _peakHeldBlocks;
    private long _payloadBytes;
    private long _nextSequence;
    private bool _disposed;

    public RamSegmentStore(long budgetBytes, PooledBlockAllocator? pool = null)
    {
        _pool = pool ?? new PooledBlockAllocator();
        _budgetBytes = Math.Max(_pool.BlockSize * 4L, budgetBytes);
    }

    public int BlockSize => _pool.BlockSize;

    public long BudgetBytes
    {
        get { lock (_lock) return _budgetBytes; }
    }

    public long BytesInUse
    {
        get { lock (_lock) return _heldBlocks * _pool.BlockSize; }
    }

    public long PeakBytesInUse
    {
        get { lock (_lock) return _peakHeldBlocks * _pool.BlockSize; }
    }

    public long PayloadBytes
    {
        get { lock (_lock) return _payloadBytes; }
    }

    public int SegmentCount
    {
        get { lock (_lock) return _segments.Count; }
    }

    public long TotalPoolAllocations => _pool.TotalAllocations;

    public int FreePooledBlocks => _pool.FreeBlocks;

    public bool LastRentOutOfMemory => Volatile.Read(ref _lastRentOom) != 0;
    private int _lastRentOom;

    public long NextSequence()
    {
        lock (_lock) return ++_nextSequence;
    }

    // A pinned save can temporarily occupy the whole ring. Do not skip over
    // its oldest segment and evict newer frames from the middle of the replay.
    internal bool WriterBlockedByPins()
    {
        lock (_lock)
        {
            if ((_heldBlocks + 1) * _pool.BlockSize <= _budgetBytes)
                return false;
            return _segments.First?.Value.Pins > 0;
        }
    }

    public byte[]? RentBlockForWriter()
    {
        Volatile.Write(ref _lastRentOom, 0);
        List<byte[]>? toRelease = null;
        lock (_lock)
        {
            if (_disposed)
                return null;
            while ((_heldBlocks + 1) * _pool.BlockSize > _budgetBytes)
            {
                if (!EvictOldestUnpinnedLocked(ref toRelease))
                    break;
            }
            if ((_heldBlocks + 1) * _pool.BlockSize > _budgetBytes)
            {
                // Return any evicted blocks outside the lock below, then fail budget check.
                goto ReturnAndFail;
            }
            // Reserve the slot atomically so concurrent callers or ShrinkBudget cannot overshoot budget.
            _heldBlocks++;
            if (_heldBlocks > _peakHeldBlocks)
                _peakHeldBlocks = _heldBlocks;
        }

        if (toRelease is not null)
        {
            foreach (var evicted in toRelease)
                _pool.Return(evicted);
        }

        byte[] block;
        try
        {
            block = _pool.Rent();
        }
        catch (OutOfMemoryException)
        {
            Volatile.Write(ref _lastRentOom, 1);
            lock (_lock)
                _heldBlocks = Math.Max(0, _heldBlocks - 1);
            return null;
        }

        var disposedAfterRent = false;
        lock (_lock)
        {
            if (_disposed)
            {
                _heldBlocks = Math.Max(0, _heldBlocks - 1);
                disposedAfterRent = true;
            }
        }
        if (disposedAfterRent)
        {
            _pool.Return(block);
            return null;
        }
        return block;

    ReturnAndFail:
        if (toRelease is not null)
        {
            foreach (var evicted in toRelease)
                _pool.Return(evicted);
        }
        return null;
    }

    public void ReturnUnusedWriterBlocks(List<byte[]> blocks)
    {
        if (blocks.Count == 0)
            return;
        lock (_lock)
        {
            _heldBlocks = Math.Max(0, _heldBlocks - blocks.Count);
        }
        foreach (var block in blocks)
            _pool.Return(block);
        blocks.Clear();
    }

    public bool CommitSegment(RamSegment segment, double retentionSeconds)
    {
        List<byte[]>? toRelease = null;
        lock (_lock)
        {
            if (_disposed)
            {
                _heldBlocks = Math.Max(0, _heldBlocks - segment.Blocks.Count);
                segment.Released = true;
                toRelease = new List<byte[]>(segment.Blocks);
                segment.Blocks.Clear();
            }
            else
            {
                _segments.AddLast(segment);
                _payloadBytes += segment.TotalBytes;
                PruneByRetentionLocked(retentionSeconds, segment.EndSeconds, ref toRelease);
                while (_heldBlocks * _pool.BlockSize > _budgetBytes && _segments.Count > 1)
                {
                    if (!EvictOldestUnpinnedLocked(ref toRelease))
                        break;
                }
            }
        }

        if (toRelease is not null)
        {
            foreach (var block in toRelease)
                _pool.Return(block);
        }
        return !segment.Released;
    }

    public long ShrinkBudget(long newBudgetBytes)
    {
        List<byte[]>? toRelease = null;
        long freedBlocks;
        lock (_lock)
        {
            var before = _heldBlocks;
            _budgetBytes = Math.Max(_pool.BlockSize * 4L, newBudgetBytes);
            while (_heldBlocks * _pool.BlockSize > _budgetBytes && EvictOldestUnpinnedLocked(ref toRelease)) { }
            freedBlocks = Math.Max(0, before - _heldBlocks);
        }
        if (toRelease is not null)
        {
            foreach (var block in toRelease)
                _pool.Return(block);
        }
        _pool.Trim();
        return freedBlocks * _pool.BlockSize;
    }

    /// <summary>
    /// Increases the RAM ceiling up to the caller-validated safe limit without restarting capture.
    /// </summary>
    public bool TryGrowBudget(long newBudgetBytes)
    {
        if (newBudgetBytes <= 0)
            return false;
        lock (_lock)
        {
            if (_disposed)
                return false;
            var minimum = _pool.BlockSize * 4L;
            var target = Math.Max(minimum, newBudgetBytes);
            if (target > _budgetBytes)
                _budgetBytes = target;
            return true;
        }
    }

    /// <summary>
    /// Sets a ceiling large enough to stage a single incoming segment before flushing it to disk
    /// during disk fallback, without retaining completed segments in RAM.
    /// </summary>
    public void SetStagingBudget(long stagingBytes)
    {
        lock (_lock)
            _budgetBytes = Math.Max(_pool.BlockSize * 4L, stagingBytes);
    }

    public RamSegmentPin? PinSelected(int bufferSeconds, int? requestedSeconds)
    {
        lock (_lock)
        {
            if (_disposed || _segments.Count == 0)
                return null;
            var latestEnd = _segments.Last!.Value.EndSeconds;
            var fullWindow = requestedSeconds is null || requestedSeconds.Value >= bufferSeconds;
            var cutoff = fullWindow ? double.NegativeInfinity : latestEnd - Math.Max(1, requestedSeconds!.Value) + 0.05;
            var selected = new List<RamSegment>(_segments.Count);
            foreach (var segment in _segments)
            {
                if (fullWindow || segment.EndSeconds > cutoff)
                {
                    segment.Pins++;
                    selected.Add(segment);
                }
            }
            return selected.Count == 0 ? null : new RamSegmentPin(this, selected.ToArray());
        }
    }

    public RamSegmentPin? PinSingle(long sequence)
    {
        lock (_lock)
        {
            if (_disposed)
                return null;
            for (var node = _segments.Last; node is not null; node = node.Previous)
            {
                if (node.Value.Sequence == sequence)
                {
                    node.Value.Pins++;
                    return new RamSegmentPin(this, [node.Value]);
                }
            }
            return null;
        }
    }

    public (double BufferedSeconds, long LatestSequence)? GetWindowSummary()
    {
        lock (_lock)
        {
            if (_segments.Count == 0)
                return null;
            var first = _segments.First!.Value;
            var last = _segments.Last!.Value;
            return (Math.Max(0, last.EndSeconds - first.StartSeconds), last.Sequence);
        }
    }

    /// <summary>
    /// Pins a non-destructive snapshot of all currently buffered segments so a memory-pressure
    /// disk fallback can flush history while concurrent F8 saves, Auto-Kill scans, and screenshots
    /// keep reading the live RAM ring uninterrupted. If the disk write fails, disposing the pin
    /// leaves all buffered RAM history intact.
    /// </summary>
    public RamSegmentPin PinAllSnapshot()
    {
        RamSegment[] snapshot;
        lock (_lock)
        {
            if (_disposed || _segments.Count == 0)
                return new RamSegmentPin(this, []);
            snapshot = new RamSegment[_segments.Count];
            var i = 0;
            foreach (var seg in _segments)
            {
                seg.Pins++;
                snapshot[i++] = seg;
            }
        }
        return new RamSegmentPin(this, snapshot);
    }

    /// <summary>
    /// Evicts all segments with sequence &lt;= <paramref name="maxSequence"/> from the active RAM ring
    /// once they have been durably committed to disk fallback. Any segment still pinned by an in-flight
    /// consumer retains its pooled blocks safely until that consumer disposes its pin.
    /// </summary>
    public void EvictThrough(long maxSequence)
    {
        List<byte[]>? toRelease = null;
        lock (_lock)
        {
            var node = _segments.First;
            while (node is not null)
            {
                var next = node.Next;
                var seg = node.Value;
                if (seg.Sequence <= maxSequence)
                {
                    _segments.Remove(node);
                    _payloadBytes = Math.Max(0, _payloadBytes - seg.TotalBytes);
                    seg.Evicted = true;
                    if (seg.Pins == 0 && !seg.Released)
                        ReleaseLocked(seg, ref toRelease);
                }
                node = next;
            }
        }
        if (toRelease is not null)
        {
            foreach (var block in toRelease)
                _pool.Return(block);
        }
        _pool.Trim();
    }

    internal void Unpin(RamSegment[] segments)
    {
        List<byte[]>? toRelease = null;
        lock (_lock)
        {
            foreach (var segment in segments)
            {
                if (segment.Pins > 0)
                    segment.Pins--;
                if (segment.Pins == 0 && segment.Evicted && !segment.Released)
                    ReleaseLocked(segment, ref toRelease);
            }
        }
        if (toRelease is not null)
        {
            foreach (var block in toRelease)
                _pool.Return(block);
        }
    }

    public void TrimPool() => _pool.Trim();

    public void Dispose()
    {
        List<byte[]>? toRelease = null;
        lock (_lock)
        {
            _disposed = true;
            while (_segments.First is { } node)
            {
                var segment = node.Value;
                _segments.RemoveFirst();
                _payloadBytes = Math.Max(0, _payloadBytes - segment.TotalBytes);
                segment.Evicted = true;
                if (segment.Pins == 0 && !segment.Released)
                    ReleaseLocked(segment, ref toRelease);
            }
        }
        if (toRelease is not null)
        {
            foreach (var block in toRelease)
                _pool.Return(block);
        }
        _pool.Trim();
    }

    private void PruneByRetentionLocked(double retentionSeconds, double latestEnd, ref List<byte[]>? toRelease)
    {
        while (_segments.Count > 1 && _segments.First is { } first &&
               first.Value.EndSeconds <= latestEnd - retentionSeconds + 0.05)
        {
            var seg = first.Value;
            _segments.RemoveFirst();
            _payloadBytes = Math.Max(0, _payloadBytes - seg.TotalBytes);
            seg.Evicted = true;
            if (seg.Pins == 0 && !seg.Released)
                ReleaseLocked(seg, ref toRelease);
        }
    }

    private bool EvictOldestUnpinnedLocked(ref List<byte[]>? toRelease)
    {
        for (var node = _segments.First; node is not null; node = node.Next)
        {
            var seg = node.Value;
            if (seg.Pins > 0)
                continue;
            _segments.Remove(node);
            _payloadBytes = Math.Max(0, _payloadBytes - seg.TotalBytes);
            seg.Evicted = true;
            ReleaseLocked(seg, ref toRelease);
            return true;
        }
        return false;
    }

    private void ReleaseLocked(RamSegment segment, ref List<byte[]>? toRelease)
    {
        segment.Released = true;
        _heldBlocks = Math.Max(0, _heldBlocks - segment.Blocks.Count);
        toRelease ??= new List<byte[]>(segment.Blocks.Count);
        toRelease.AddRange(segment.Blocks);
        segment.Blocks.Clear();
        segment.LastBlockUsed = 0;
    }
}
