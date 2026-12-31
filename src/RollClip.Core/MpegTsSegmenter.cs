using System.Diagnostics;

namespace RollClip.Core;

/// <summary>
/// Streaming 188-byte MPEG-TS keyframe segmenter. Splits a continuous FFmpeg MPEG-TS pipe stream
/// into self-contained GOP segments directly into <see cref="RamSegmentStore"/> pooled blocks,
/// caching the latest PAT/PMT tables and unwrapping 33-bit 90 kHz PTS timestamps without per-packet
/// heap allocations.
/// </summary>
public sealed class MpegTsSegmenter : IDisposable
{
    public const int PacketSize = 188;
    private const byte SyncByte = 0x47;
    private const int PatPid = 0x0000;
    private const double ClockHz = 90_000d;

    private readonly RamSegmentStore _store;
    private ulong _bloodHandle;
    private readonly long[] _bloodSeqScratch = new long[64];
    private readonly byte[] _carry = new byte[PacketSize];
    private int _carryLength;

    private int _pmtPid = -1;
    private int _videoPid = -1;
    private byte[]? _patPacket;
    private byte[]? _pmtPacket;
    private byte[] _psiHeader = [];

    private bool _hasUnwrappedPts;
    private long _lastPts90k;
    private long _firstPts90k;

    private List<byte[]>? _openBlocks;
    private int _openLastBlockUsed;
    private long _openBytes;
    private double _openStartSeconds;
    private byte[] _openPsiHeader = [];
    private bool _openStartsWithPat;
    private bool _openCorrupted;

    // Tiny pending PAT+PMT packets that FFmpeg often emits immediately before a video keyframe
    // when `-mpegts_flags +resend_headers` is enabled.
    private readonly byte[] _pendingPsi = new byte[PacketSize * 2];
    private int _pendingPsiBytes;

    public MpegTsSegmenter(RamSegmentStore store)
    {
        _store = store;
        var sh = store.BloodHandle;
        if (sh != 0)
            _bloodHandle = BloodNative.rcb_seg_create(sh);
    }

    private bool _budgetExhausted;
    private long _droppedSegments;

    public bool BudgetExhausted
    {
        get
        {
            var h = Volatile.Read(ref _bloodHandle);
            if (h != 0)
            {
                Span<long> st = stackalloc long[2];
                if (BloodNative.rcb_seg_status(h, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(st), 2) == 1)
                    return st[0] != 0;
            }
            return _budgetExhausted;
        }
        private set => _budgetExhausted = value;
    }

    public long DroppedSegments
    {
        get
        {
            var h = Volatile.Read(ref _bloodHandle);
            if (h != 0)
            {
                Span<long> st = stackalloc long[2];
                if (BloodNative.rcb_seg_status(h, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(st), 2) == 1)
                    return st[1];
            }
            return _droppedSegments;
        }
        private set => _droppedSegments = value;
    }

    /// <summary>
    /// Feeds a chunk of MPEG-TS bytes from FFmpeg stdout and invokes <paramref name="onSegment"/>
    /// synchronously for each completed keyframe-bounded segment.
    /// </summary>
    public void Feed(ReadOnlySpan<byte> data, Action<RamSegment> onSegment)
    {
        var h = Volatile.Read(ref _bloodHandle);
        if (h != 0)
        {
            if (data.IsEmpty)
                return;
            var closedTs = Stopwatch.GetTimestamp();
            var maxPossible = data.Length / PacketSize + 1;
            var seqBuf = maxPossible > _bloodSeqScratch.Length ? new long[maxPossible] : _bloodSeqScratch;
            var count = BloodNative.rcb_seg_feed(
                h,
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data),
                (nuint)data.Length,
                closedTs,
                ref seqBuf[0],
                (nuint)seqBuf.Length);
            var deliver = (int)Math.Min(count, seqBuf.Length);
            for (var i = 0; i < deliver; i++)
            {
                if (_store.MaterializeBloodSegment(seqBuf[i]) is { } seg)
                    onSegment(seg);
            }
            return;
        }

        // C# fallback
        var offset = 0;

        while (_carryLength > 0)
        {
            var needed = PacketSize - _carryLength;
            if (data.Length - offset < needed)
            {
                data[offset..].CopyTo(_carry.AsSpan(_carryLength));
                _carryLength += data.Length - offset;
                return;
            }
            data.Slice(offset, needed).CopyTo(_carry.AsSpan(_carryLength));
            offset += needed;
            _carryLength = 0;
            if (_carry[0] == SyncByte)
            {
                ProcessPacket(_carry, onSegment);
                break;
            }
            ResyncCarry(_carry);
        }

        while (offset + PacketSize <= data.Length)
        {
            if (data[offset] != SyncByte)
            {
                var nextSync = data[offset..].IndexOf(SyncByte);
                if (nextSync < 0)
                    return;
                offset += nextSync;
                if (offset + PacketSize > data.Length)
                    break;
            }
            ProcessPacket(data.Slice(offset, PacketSize), onSegment);
            offset += PacketSize;
        }

        var remaining = data.Length - offset;
        if (remaining > 0)
        {
            data[offset..].CopyTo(_carry);
            _carryLength = remaining;
        }
    }

    public void DiscardOpenSegment(bool clearPendingPsi = true)
    {
        var h = Volatile.Read(ref _bloodHandle);
        if (h != 0)
        {
            BloodNative.rcb_seg_discard_open(h, clearPendingPsi);
            return;
        }
        if (_openBlocks is not null)
        {
            _store.ReturnUnusedWriterBlocks(_openBlocks);
            _openBlocks = null;
        }
        _openLastBlockUsed = 0;
        _openBytes = 0;
        _openCorrupted = false;
        if (clearPendingPsi)
            _pendingPsiBytes = 0;
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _bloodHandle, 0);
        if (h != 0)
            BloodNative.rcb_seg_destroy(h);
        else
            DiscardOpenSegment();
    }

    private void ResyncCarry(ReadOnlySpan<byte> buffer)
    {
        var sync = buffer.IndexOf(SyncByte);
        if (sync > 0 && sync < buffer.Length)
        {
            var tail = buffer[sync..];
            tail.CopyTo(_carry);
            _carryLength = tail.Length;
        }
    }

    private void ProcessPacket(ReadOnlySpan<byte> packet, Action<RamSegment> onSegment)
    {
        // Transport Error Indicator set -> skip corrupted packet.
        if ((packet[1] & 0x80) != 0)
            return;

        var pusi = (packet[1] & 0x40) != 0;
        var pid = ((packet[1] & 0x1F) << 8) | packet[2];

        if (pid == PatPid)
        {
            UpdatePat(packet, pusi);
            BufferOrAppendPsi(packet);
            return;
        }

        if (_pmtPid >= 0 && pid == _pmtPid)
        {
            UpdatePmt(packet, pusi);
            BufferOrAppendPsi(packet);
            return;
        }

        if (pusi && IsVideoKeyframeStart(packet, pid, out var ptsSeconds, out var rawPts90k))
        {
            var nextStartSeconds = ptsSeconds;
            if (_openBlocks is not null && !_openCorrupted && _openBytes > 0)
            {
                var endSeconds = ptsSeconds > _openStartSeconds ? ptsSeconds : _openStartSeconds + 1.0;
                nextStartSeconds = Math.Max(ptsSeconds, endSeconds);
                var completed = new RamSegment(
                    _store.NextSequence(),
                    _openStartSeconds,
                    endSeconds,
                    _openBytes,
                    _openBlocks,
                    _openLastBlockUsed,
                    _openPsiHeader,
                    _openStartsWithPat,
                    Stopwatch.GetTimestamp(),
                    _openStartPts90k,
                    _videoPid,
                    _pmtPid);
                _openBlocks = null;
                _openLastBlockUsed = 0;
                _openBytes = 0;
                onSegment(completed);
            }
            else if (_openBlocks is not null)
            {
                DiscardOpenSegment(clearPendingPsi: false);
            }

            StartNewSegment(nextStartSeconds, rawPts90k);
            if (_pendingPsiBytes > 0)
            {
                AppendBytes(_pendingPsi.AsSpan(0, _pendingPsiBytes));
                _pendingPsiBytes = 0;
            }
            AppendBytes(packet);
            return;
        }

        if (_pendingPsiBytes > 0)
        {
            if (_openBlocks is not null)
                AppendBytes(_pendingPsi.AsSpan(0, _pendingPsiBytes));
            _pendingPsiBytes = 0;
        }

        if (_openBlocks is not null)
            AppendBytes(packet);
    }

    private void BufferOrAppendPsi(ReadOnlySpan<byte> packet)
    {
        if (_pendingPsiBytes + PacketSize <= _pendingPsi.Length)
        {
            packet.CopyTo(_pendingPsi.AsSpan(_pendingPsiBytes, PacketSize));
            _pendingPsiBytes += PacketSize;
            return;
        }
        if (_openBlocks is not null)
            AppendBytes(_pendingPsi.AsSpan(0, _pendingPsiBytes));
        packet.CopyTo(_pendingPsi.AsSpan(0, PacketSize));
        _pendingPsiBytes = PacketSize;
    }

    private long _openStartPts90k = -1;
    private byte _videoStreamType;

    private void StartNewSegment(double startSeconds, long startPts90k)
    {
        _openBlocks = [];
        _openLastBlockUsed = 0;
        _openBytes = 0;
        _openStartSeconds = startSeconds;
        _openStartPts90k = startPts90k;
        _openPsiHeader = _psiHeader;
        _openStartsWithPat = _pendingPsiBytes >= PacketSize &&
            (((_pendingPsi[1] & 0x1F) << 8) | _pendingPsi[2]) == PatPid;
        _openCorrupted = false;
        BudgetExhausted = false;
    }

    private void AppendBytes(ReadOnlySpan<byte> bytes)
    {
        if (_openBlocks is null || _openCorrupted || bytes.Length == 0)
            return;

        var offset = 0;
        while (offset < bytes.Length)
        {
            if (_openBlocks.Count == 0 || _openLastBlockUsed == _store.BlockSize)
            {
                var block = _store.RentBlockForWriter();
                if (block is null)
                {
                    BudgetExhausted = true;
                DroppedSegments++;
                    _openCorrupted = true;
                    _store.ReturnUnusedWriterBlocks(_openBlocks);
                    _openBlocks = null;
                    _openLastBlockUsed = 0;
                    _openBytes = 0;
                    return;
                }
                _openBlocks.Add(block);
                _openLastBlockUsed = 0;
            }

            var current = _openBlocks[^1];
            var space = current.Length - _openLastBlockUsed;
            var toCopy = Math.Min(space, bytes.Length - offset);
            bytes.Slice(offset, toCopy).CopyTo(current.AsSpan(_openLastBlockUsed, toCopy));
            _openLastBlockUsed += toCopy;
            _openBytes += toCopy;
            offset += toCopy;
        }
    }

    private void UpdatePat(ReadOnlySpan<byte> packet, bool pusi)
    {
        if (!pusi)
            return;
        _patPacket ??= new byte[PacketSize];
        packet.CopyTo(_patPacket);
        RebuildPsiHeader();

        if (!TryGetPayloadOffset(packet, out var offset))
            return;
        if (offset >= PacketSize)
            return;
        var pointer = packet[offset];
        var section = offset + 1 + pointer;
        if (section + 12 > PacketSize || packet[section] != 0x00)
            return;
        var sectionLength = ((packet[section + 1] & 0x0F) << 8) | packet[section + 2];
        var entriesStart = section + 8;
        var entriesEnd = Math.Min(PacketSize, section + 3 + sectionLength - 4);
        for (var i = entriesStart; i + 4 <= entriesEnd; i += 4)
        {
            var programNumber = (packet[i] << 8) | packet[i + 1];
            var pid = ((packet[i + 2] & 0x1F) << 8) | packet[i + 3];
            if (programNumber != 0 && pid != 0)
            {
                _pmtPid = pid;
                return;
            }
        }
    }

    private void UpdatePmt(ReadOnlySpan<byte> packet, bool pusi)
    {
        if (!pusi)
            return;
        _pmtPacket ??= new byte[PacketSize];
        packet.CopyTo(_pmtPacket);
        RebuildPsiHeader();

        if (!TryGetPayloadOffset(packet, out var offset))
            return;
        if (offset >= PacketSize)
            return;
        var pointer = packet[offset];
        var section = offset + 1 + pointer;
        if (section + 12 > PacketSize || packet[section] != 0x02)
            return;
        var sectionLength = ((packet[section + 1] & 0x0F) << 8) | packet[section + 2];
        var programInfoLen = ((packet[section + 10] & 0x0F) << 8) | packet[section + 11];
        var pos = section + 12 + programInfoLen;
        var end = Math.Min(PacketSize, section + 3 + sectionLength - 4);
        while (pos + 5 <= end)
        {
            var streamType = packet[pos];
            var esPid = ((packet[pos + 1] & 0x1F) << 8) | packet[pos + 2];
            var esInfoLen = ((packet[pos + 3] & 0x0F) << 8) | packet[pos + 4];
            if (IsVideoStreamType(streamType))
            {
                _videoPid = esPid;
                _videoStreamType = streamType;
                return;
            }
            pos += 5 + esInfoLen;
        }
    }

    private void RebuildPsiHeader()
    {
        if (_patPacket is null || _pmtPacket is null)
            return;
        if (_psiHeader.Length == PacketSize * 2 &&
            _patPacket.AsSpan(4).SequenceEqual(_psiHeader.AsSpan(4, PacketSize - 4)) &&
            _pmtPacket.AsSpan(4).SequenceEqual(_psiHeader.AsSpan(PacketSize + 4, PacketSize - 4)))
            return;
        var combined = new byte[PacketSize * 2];
        _patPacket.CopyTo(combined, 0);
        _pmtPacket.CopyTo(combined, PacketSize);
        _psiHeader = combined;
    }

    private static bool IsVideoStreamType(byte streamType) => streamType is 0x01 or 0x02 or 0x10 or 0x1B or 0x24;

    private bool IsVideoKeyframeStart(ReadOnlySpan<byte> packet, int pid, out double ptsSeconds, out long rawPts90k)
    {
        ptsSeconds = 0;
        rawPts90k = -1;
        if (!TryGetPayloadOffset(packet, out var payloadOffset))
            return false;
        if (payloadOffset + 9 > PacketSize)
            return false;

        // Verify PES video stream header: 00 00 01 Ex
        if (packet[payloadOffset] != 0 || packet[payloadOffset + 1] != 0 || packet[payloadOffset + 2] != 1 ||
            (packet[payloadOffset + 3] & 0xF0) != 0xE0)
            return false;

        if (_videoPid < 0)
            _videoPid = pid;
        else if (pid != _videoPid)
            return false;

        var hasAdaptation = (packet[3] & 0x20) != 0;
        var isRandomAccess = hasAdaptation && packet[4] > 0 && (packet[5] & 0x40) != 0;

        if (!isRandomAccess && !ContainsVideoKeyframeStartCode(packet, payloadOffset, _videoStreamType))
            return false;

        ptsSeconds = ExtractPtsSeconds(packet, payloadOffset, out rawPts90k);
        return true;
    }

    private static bool ContainsVideoKeyframeStartCode(ReadOnlySpan<byte> packet, int payloadOffset, byte streamType)
    {
        var pesHeaderDataLen = packet[payloadOffset + 8];
        var esStart = payloadOffset + 9 + pesHeaderDataLen;
        if (esStart + 3 >= PacketSize)
            return false;

        for (var i = esStart; i + 3 < PacketSize; i++)
        {
            if (packet[i] == 0 && packet[i + 1] == 0)
            {
                int nalPos;
                if (packet[i + 2] == 1)
                    nalPos = i + 3;
                else if (packet[i + 2] == 0 && i + 4 < PacketSize && packet[i + 3] == 1)
                    nalPos = i + 4;
                else
                    continue;

                var code = packet[nalPos];
                if (streamType == 0x24)
                {
                    // HEVC IDR_W_RADL (19), IDR_N_LP (20), CRA_NUT (21), or VPS (32)
                    var hevcNal = (code >> 1) & 0x3F;
                    if (hevcNal is 19 or 20 or 21 or 32)
                        return true;
                }
                else
                {
                    var h264Nal = code & 0x1F;
                    // H.264 IDR (5) or SPS (7), or MPEG-2 sequence header (0xB3)
                    if (h264Nal is 5 or 7 || code == 0xB3)
                        return true;
                }
            }
        }
        return false;
    }

    private double ExtractPtsSeconds(ReadOnlySpan<byte> packet, int payloadOffset, out long rawPts90k)
    {
        if (TryReadPesPts90kAt(packet, payloadOffset, out rawPts90k))
        {
            if (!_hasUnwrappedPts)
            {
                _hasUnwrappedPts = true;
                _firstPts90k = rawPts90k;
                _lastPts90k = rawPts90k;
                return 0d;
            }

            var delta = PtsDelta90k(rawPts90k, _lastPts90k);
            if (delta > 0)
                _lastPts90k += delta;
            return Math.Max(0d, (_lastPts90k - _firstPts90k) / ClockHz);
        }

        rawPts90k = -1;
        return _openBlocks is null ? 0d : _openStartSeconds + 1.0;
    }

    internal static bool TryReadPacketPts90k(ReadOnlySpan<byte> packet, out long rawPts90k)
    {
        rawPts90k = -1;
        if (BloodEngine.IsActive && !packet.IsEmpty)
        {
            long val = 0;
            if (BloodNative.rcb_ts_try_read_packet_pts_90k(
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(packet),
                    (nuint)packet.Length,
                    ref val, 1) == 1)
            {
                rawPts90k = val;
                return true;
            }
            return false;
        }
        if (packet.Length < PacketSize || packet[0] != SyncByte || (packet[1] & 0x40) == 0)
            return false;
        if (!TryGetPayloadOffset(packet, out var payloadOffset))
            return false;
        if (payloadOffset + 14 > PacketSize)
            return false;
        if (packet[payloadOffset] != 0 || packet[payloadOffset + 1] != 0 || packet[payloadOffset + 2] != 1)
            return false;
        return TryReadPesPts90kAt(packet, payloadOffset, out rawPts90k);
    }

    internal static long PtsDelta90k(long pts90k, long reference90k)
    {
        if (BloodEngine.IsActive)
            return BloodNative.rcb_ts_pts_delta_90k(pts90k, reference90k);
        const long mask33 = (1L << 33) - 1;
        var delta = (pts90k - (reference90k & mask33)) & mask33;
        if (delta >= (1L << 32))
            delta -= 1L << 33;
        return delta;
    }

    private static bool TryReadPesPts90kAt(ReadOnlySpan<byte> packet, int payloadOffset, out long rawPts90k)
    {
        var ptsDtsFlags = (packet[payloadOffset + 7] >> 6) & 0x03;
        if ((ptsDtsFlags & 0x02) != 0 && payloadOffset + 14 <= PacketSize)
        {
            rawPts90k =
                ((long)(packet[payloadOffset + 9] & 0x0E) << 29) |
                ((long)packet[payloadOffset + 10] << 22) |
                ((long)(packet[payloadOffset + 11] & 0xFE) << 14) |
                ((long)packet[payloadOffset + 12] << 7) |
                ((long)(packet[payloadOffset + 13] >> 1));
            return true;
        }
        rawPts90k = -1;
        return false;
    }

    private static bool TryGetPayloadOffset(ReadOnlySpan<byte> packet, out int offset)
    {
        var afc = (packet[3] >> 4) & 0x03;
        if (afc == 1)
        {
            offset = 4;
            return true;
        }
        if (afc == 3)
        {
            var adaptationLength = packet[4];
            offset = 5 + adaptationLength;
            return offset < PacketSize;
        }
        offset = PacketSize;
        return false;
    }
}
