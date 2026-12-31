using System.Runtime.InteropServices;

namespace RollClip.Core;

internal static class BloodNative
{
    private const string LibName = "rollclip_blood";

    // Runtime & diagnostics
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint rcb_abi_version();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_engine_info(ref byte outPtr, nuint outLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern double rcb_parallel_envelope_checksum(ref float valuesPtr, nuint valuesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int blood_last_trap_code();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr blood_last_trap_msg();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int blood_cdylib_last_trap();

    // RamSegmentStore
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong rcb_store_create(long budgetBytes, int blockSize, int maxFreeBlocks);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_destroy(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_stats(ulong handle, ref long outI64Ptr, nuint outI64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_next_sequence(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_commit_staged(ulong handle, long seq, double retentionS);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_discard_staged(ulong handle, long seq);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_shrink_budget(ulong handle, long newBudget);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_set_staging_budget(ulong handle, long stagingBytes);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_trim_pool(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_drop_older_than(ulong handle, long maxSeq);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_window_summary(ulong handle, ref double outF64Ptr, nuint outF64Len, ref long outI64Ptr, nuint outI64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_pin_selected(
        ulong handle, int bufferS, [MarshalAs(UnmanagedType.I1)] bool hasReq, int reqS,
        ref long outPinIdPtr, nuint outPinIdLen, ref long outSeqsPtr, nuint outSeqsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_pin_all(
        ulong handle, ref long outPinIdPtr, nuint outPinIdLen, ref long outSeqsPtr, nuint outSeqsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_pin_by_seq(ulong handle, long seq, ref long outPinIdPtr, nuint outPinIdLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_unpin(ulong handle, long pinId);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_store_segment_meta(
        ulong handle, long seq, ref long outI64Ptr, nuint outI64Len, ref double outF64Ptr, nuint outF64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_segment_psi(ulong handle, long seq, ref byte outPsiPtr, nuint outPsiLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_read_chunk(ulong handle, long seq, int chunkIdx, ref byte outBufPtr, nuint outBufLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_copy_segment(
        ulong handle, long seq, [MarshalAs(UnmanagedType.I1)] bool includePsi, int maxBytes,
        ref byte outBufPtr, nuint outBufLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_store_write_segment_file(
        ulong handle, long seq, [MarshalAs(UnmanagedType.I1)] bool includePsi,
        ref byte pathBytesPtr, nuint pathBytesLen);

    // MpegTsSegmenter
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong rcb_seg_create(ulong storeHandle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_seg_destroy(ulong segHandle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_seg_discard_open(ulong segHandle, [MarshalAs(UnmanagedType.I1)] bool clearPendingPsi);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_seg_feed(
        ulong segHandle, ref byte dataPtr, nuint dataLen, long closedTs,
        ref long outSeqsPtr, nuint outSeqsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_seg_status(ulong segHandle, ref long outI64Ptr, nuint outI64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_ts_pts_delta_90k(long pts90k, long ref90k);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_ts_try_read_packet_pts_90k(
        ref byte packetPtr, nuint packetLen, ref long outPtsPtr, nuint outPtsLen);

    // AudioWaveform
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_waveform_envelope(
        ref short pcmPtr, nuint pcmLen, int bucketCount, ref float outPeaksPtr, nuint outPeaksLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_waveform_detect_spikes(
        ref float peaksPtr, nuint peaksLen, double durationS, double sensitivity, double minGapS,
        double startS, [MarshalAs(UnmanagedType.I1)] bool hasEnd, double endS, int maxMarkers,
        ref double outSpikesPtr, nuint outSpikesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong rcb_wave_acc_create();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_wave_acc_destroy(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_wave_acc_feed_s16le(ulong handle, ref byte bytesPtr, nuint bytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_wave_acc_feed_samples(ulong handle, ref short samplesPtr, nuint samplesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_wave_acc_finish(
        ulong handle, int bucketCount, ref float outPeaksPtr, nuint outPeaksLen,
        ref long outTotalPtr, nuint outTotalLen);

    // ReplayBufferPolicy, RecordingFormat & CapturePipeline
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_policy_safety_floor(long totalPhysBytes);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_policy_configured_budget(
        [MarshalAs(UnmanagedType.I1)] bool hasManual, int manualMb,
        [MarshalAs(UnmanagedType.I1)] bool hasMem, long totalPhys, long availPhys);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern double rcb_policy_estimated_bps(int videoMbps, int audioTracks);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_policy_estimate_ring_bytes(int retentionS, int videoMbps, int audioTracks, int blockSize);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_policy_plan(
        int mode, [MarshalAs(UnmanagedType.I1)] bool hasManual, int manualMb, int retentionS,
        int videoMbps, int audioTracks, [MarshalAs(UnmanagedType.I1)] bool hasMem, long totalPhys, long availPhys,
        int blockSize, ref long outI64Ptr, nuint outI64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_policy_eval_pressure(
        long totalPhys, long availPhys, long bytesInUse, long currentBudget, int blockSize,
        int pressureStreak, [MarshalAs(UnmanagedType.I1)] bool lastRentOom,
        ref long outI64Ptr, nuint outI64Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_format_auto_bitrate(int width, int height, int fps);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_format_resolve(
        int quality, int res, int customFps,
        [MarshalAs(UnmanagedType.I1)] bool hasManualMbps, int manualMbps,
        [MarshalAs(UnmanagedType.I1)] bool hasSrcSize, int srcW, int srcH,
        ref int outI32Ptr, nuint outI32Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_capture_is_device_unavailable(ref byte detailsBytesPtr, nuint detailsBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_capture_is_encoder_unavailable(
        ref byte encoderBytesPtr, nuint encoderBytesLen, ref byte detailsBytesPtr, nuint detailsBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_capture_build_attempts(
        int method, ref byte hwndBytesPtr, nuint hwndBytesLen, int w, int h, int fps, int mbps, int maxMbps,
        [MarshalAs(UnmanagedType.I1)] bool hasSrcSize, int srcW, int srcH,
        [MarshalAs(UnmanagedType.I1)] bool wgcUnavailable, int dxgiOutputIdx,
        ref byte outJsonPtr, nuint outJsonLen);

    // MP4 & FrameTiming
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_mp4_read_duration_s(
        ref byte pathBytesPtr, nuint pathBytesLen, ref double outSPtr, nuint outSLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_mp4_count_audio_tracks(ref byte pathBytesPtr, nuint pathBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_mp4_read_frame_timing(
        ref byte pathBytesPtr, nuint pathBytesLen, ref double outF64Ptr, nuint outF64Len,
        ref int outHasLastPtr, nuint outHasLastLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_mp4_is_recoverable_fmp4(ref byte pathBytesPtr, nuint pathBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_mp4_nearest_keyframe(
        double startS, [MarshalAs(UnmanagedType.I1)] bool hasEditList,
        [MarshalAs(UnmanagedType.I1)] bool hasFrameS, double frameS,
        ref double keyframesPtr, nuint keyframesLen, ref double outKfPtr, nuint outKfLen);

    // ClipTimeline, ClipExport & ClipMerge
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_timeline_normalize_cuts(
        double rangeStart, double rangeEnd,
        ref double startsPtr, nuint startsLen, ref double endsPtr, nuint endsLen,
        ref double outStartsPtr, nuint outStartsLen, ref double outEndsPtr, nuint outEndsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_timeline_kept_segments(
        double rangeStart, double rangeEnd,
        ref double startsPtr, nuint startsLen, ref double endsPtr, nuint endsLen,
        ref double outStartsPtr, nuint outStartsLen, ref double outEndsPtr, nuint outEndsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_timeline_map_timestamp(
        double originalTime, ref double keptStartsPtr, nuint keptStartsLen,
        ref double keptEndsPtr, nuint keptEndsLen, ref double outTimePtr, nuint outTimeLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_timeline_map_bookmarks(
        ref double bookmarksPtr, nuint bookmarksLen,
        ref double keptStartsPtr, nuint keptStartsLen, ref double keptEndsPtr, nuint keptEndsLen,
        ref double outMappedPtr, nuint outMappedLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_export_share_limit(
        long preset, [MarshalAs(UnmanagedType.I1)] bool webhook, ref long outValPtr, nuint outValLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_export_video_budget(
        double seconds, long bytes, [MarshalAs(UnmanagedType.I1)] bool mute);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_export_video_filter(
        int layout, int height, ref byte outUtf8Ptr, nuint outUtf8Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_export_audio_filter(
        int mainPct, int micPct, [MarshalAs(UnmanagedType.I1)] bool hasMic,
        ref byte outUtf8Ptr, nuint outUtf8Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_merge_resolve_target(
        ref int widthsPtr, nuint widthsLen, ref int heightsPtr, nuint heightsLen,
        ref double fpsPtr, nuint fpsLen, ref int outI32Ptr, nuint outI32Len);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_merge_can_stream_copy_json(ref byte specJsonPtr, nuint specJsonLen);

    // ClipStore & SessionRecorder & FFmpeg probe
    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_clipstore_atomic_write(
        ref byte pathBytesPtr, nuint pathBytesLen, ref byte dataPtr, nuint dataLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_clipstore_read_file(
        ref byte pathBytesPtr, nuint pathBytesLen, long maxBytes,
        ref byte outBufPtr, nuint outBufLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong rcb_clipstore_open(ref byte pathBytesPtr, nuint pathBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_clipstore_put(
        ulong handle, ref byte keyBytesPtr, nuint keyBytesLen,
        ref byte valBytesPtr, nuint valBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_clipstore_remove(ulong handle, ref byte keyBytesPtr, nuint keyBytesLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_clipstore_count(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_clipstore_close(ulong handle);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern double rcb_session_finalize_fraction(int stage, double fraction);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rcb_session_parse_progress_us(
        ref byte lineBytesPtr, nuint lineBytesLen, ref long outUsPtr, nuint outUsLen);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern long rcb_ffmpeg_probe_version(
        ref byte ffmpegBytesPtr, nuint ffmpegBytesLen, ref byte outUtf8Ptr, nuint outUtf8Len);
}
