using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class BloodEditionTests
{
    private static byte[] MakePatPacket(int pmtPid = 0x100)
    {
        var pkt = new byte[MpegTsSegmenter.PacketSize];
        Array.Fill(pkt, (byte)0xFF);
        pkt[0] = 0x47;
        pkt[1] = 0x40; // PUSI=1, PID=0
        pkt[2] = 0x00;
        pkt[3] = 0x10; // payload only
        pkt[4] = 0x00; // pointer field
        pkt[5] = 0x00; // PAT table_id
        pkt[6] = 0xB0;
        pkt[7] = 0x0D; // section_length = 13
        pkt[8] = 0x00;
        pkt[9] = 0x01; // TSID
        pkt[10] = 0xC1;
        pkt[11] = 0x00;
        pkt[12] = 0x00;
        pkt[13] = 0x00;
        pkt[14] = 0x01; // program 1
        pkt[15] = (byte)(0xE0 | ((pmtPid >> 8) & 0x1F));
        pkt[16] = (byte)(pmtPid & 0xFF);
        return pkt;
    }

    private static byte[] MakePmtPacket(int pmtPid = 0x100, int videoPid = 0x101, byte streamType = 0x1B)
    {
        var pkt = new byte[MpegTsSegmenter.PacketSize];
        Array.Fill(pkt, (byte)0xFF);
        pkt[0] = 0x47;
        pkt[1] = (byte)(0x40 | ((pmtPid >> 8) & 0x1F));
        pkt[2] = (byte)(pmtPid & 0xFF);
        pkt[3] = 0x10;
        pkt[4] = 0x00; // pointer field
        pkt[5] = 0x02; // PMT table_id
        pkt[6] = 0xB0;
        pkt[7] = 0x12; // section_length = 18
        pkt[8] = 0x00;
        pkt[9] = 0x01; // program_number
        pkt[10] = 0xC1;
        pkt[11] = 0x00;
        pkt[12] = 0x00;
        pkt[13] = (byte)(0xE0 | ((videoPid >> 8) & 0x1F));
        pkt[14] = (byte)(videoPid & 0xFF); // PCR PID
        pkt[15] = 0xF0;
        pkt[16] = 0x00; // program_info_length = 0
        pkt[17] = streamType; // H.264 = 0x1B
        pkt[18] = (byte)(0xE0 | ((videoPid >> 8) & 0x1F));
        pkt[19] = (byte)(videoPid & 0xFF);
        pkt[20] = 0xF0;
        pkt[21] = 0x00; // ES_info_length = 0
        return pkt;
    }

    private static byte[] MakeVideoPesPacket(int videoPid, long pts90k, bool keyframe, byte nalType = 5)
    {
        var pkt = new byte[MpegTsSegmenter.PacketSize];
        Array.Fill(pkt, (byte)0x00);
        pkt[0] = 0x47;
        pkt[1] = (byte)(0x40 | ((videoPid >> 8) & 0x1F));
        pkt[2] = (byte)(videoPid & 0xFF);
        var pos = 4;
        if (keyframe)
        {
            pkt[3] = 0x30; // adaptation + payload
            pkt[4] = 0x01; // adaptation length = 1
            pkt[5] = 0x40; // random_access_indicator = 1
            pos = 6;
        }
        else
        {
            pkt[3] = 0x10; // payload only
        }

        // PES header with 33-bit PTS
        pkt[pos + 0] = 0x00;
        pkt[pos + 1] = 0x00;
        pkt[pos + 2] = 0x01;
        pkt[pos + 3] = 0xE0; // video stream id
        pkt[pos + 4] = 0x00;
        pkt[pos + 5] = 0x00;
        pkt[pos + 6] = 0x80;
        pkt[pos + 7] = 0x80; // PTS flag
        pkt[pos + 8] = 0x05; // PES header data length

        var p = pts90k & ((1L << 33) - 1);
        pkt[pos + 9] = (byte)(0x21 | (((p >> 30) & 0x07) << 1));
        pkt[pos + 10] = (byte)((p >> 22) & 0xFF);
        pkt[pos + 11] = (byte)(0x01 | (((p >> 15) & 0x7F) << 1));
        pkt[pos + 12] = (byte)((p >> 7) & 0xFF);
        pkt[pos + 13] = (byte)(0x01 | ((p & 0x7F) << 1));

        // Annex-B start code + NAL header
        var es = pos + 14;
        pkt[es + 0] = 0x00;
        pkt[es + 1] = 0x00;
        pkt[es + 2] = 0x00;
        pkt[es + 3] = 0x01;
        pkt[es + 4] = nalType;
        return pkt;
    }

    private static byte[] Concat(params byte[][] chunks)
    {
        var total = chunks.Sum(c => c.Length);
        var buf = new byte[total];
        var offset = 0;
        foreach (var c in chunks)
        {
            c.CopyTo(buf, offset);
            offset += c.Length;
        }
        return buf;
    }

    private static string? FindFfmpeg()
    {
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    [Fact]
    public void BloodEngine_IsActive_AbiV1_AndReportedInDiagnostics()
    {
        Assert.True(BloodEngine.IsActive, $"Blood native core must be active. FallbackReason={BloodEngine.FallbackReason}");
        Assert.Equal(BloodEngine.ExpectedAbiVersion, BloodNative.rcb_abi_version());
        Assert.Equal(0, BloodEngine.LastTrapCode());
        Assert.NotEmpty(BloodEngine.EngineInfo);
        Assert.NotEmpty(BloodEngine.LoadedLibraryPath);
        Assert.Contains("Blood", BloodEngine.RuntimeDescription, StringComparison.OrdinalIgnoreCase);
        Assert.True(BloodEngine.ActiveSubsystems.Count >= 8);

        var report = new ReplayDiagnostics().BuildReport(new Version(2, 3, 0), hotkeyRegistered: true);
        Assert.Contains("Core engine: Blood Native Core (ABI v1)", report);

        using (BloodEngine.ForceFallbackForTesting())
        {
            Assert.False(BloodEngine.IsActive);
            var fallbackReport = new ReplayDiagnostics().BuildReport(new Version(2, 3, 0), hotkeyRegistered: true);
            Assert.Contains("Core engine: C# Managed Fallback", fallbackReport);
        }

        Assert.True(BloodEngine.IsActive);
    }

    [Fact]
    public void BloodEngine_ParallelPoolTasksChecksum_IsAccurate()
    {
        Assert.True(BloodEngine.IsActive);
        var values = new float[8192];
        double sumSq = 0;
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (i % 97) / 97.0f;
            sumSq += (double)values[i] * values[i];
        }
        var expected = Math.Sqrt(sumSq / values.Length);
        var got = BloodEngine.ParallelEnvelopeChecksum(values);
        Assert.InRange(Math.Abs(got - expected), 0, 1e-4);
        Assert.Equal(0, BloodEngine.LastTrapCode());
    }

    [Fact]
    public void BloodEngine_ProbeFfmpegVersion_SucceedsWhenAvailable()
    {
        Assert.True(BloodEngine.IsActive);
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
            return;
        var version = BloodEngine.ProbeFfmpegVersion(ffmpeg);
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.Contains("ffmpeg", version, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, BloodEngine.LastTrapCode());
    }

    [Fact]
    public void AudioWaveform_BloodAndFallback_MatchExactly()
    {
        Assert.True(BloodEngine.IsActive);
        var pcm = new short[16_000];
        for (var i = 0; i < pcm.Length; i++)
        {
            var baseAmp = (i >= 4000 && i < 4800) || (i >= 11000 && i < 11800) ? 28000 : 1200;
            pcm[i] = (short)(Math.Sin(i * 0.17) * baseAmp);
        }
        var pcmBytes = new byte[pcm.Length * 2];
        for (var i = 0; i < pcm.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(i * 2, 2), pcm[i]);

        var bloodEnv = AudioWaveform.ComputeEnvelope(pcm, 64);
        var bloodSpikes = AudioWaveform.DetectSpikes(bloodEnv, durationSeconds: 20.0, sensitivity: 2.0, minGapSeconds: 2.0);
        var bloodAcc = new AudioWaveform.StreamingAccumulator();
        bloodAcc.AddSamples(pcm.AsSpan(0, 501));
        bloodAcc.AddSample(pcm[501]);
        bloodAcc.AddSamples(pcm.AsSpan(502));
        var bloodAccPeaks = bloodAcc.Finish(64);

        // Verify odd-byte s16le carry in Blood's streaming accumulator directly.
        var oddAcc = BloodNative.rcb_wave_acc_create();
        Assert.NotEqual(0UL, oddAcc);
        var oddPeaks = new float[64];
        try
        {
            Assert.Equal(1, BloodNative.rcb_wave_acc_feed_s16le(oddAcc, ref pcmBytes[0], 1001));
            Assert.Equal(1, BloodNative.rcb_wave_acc_feed_s16le(oddAcc, ref pcmBytes[1001], (nuint)(pcmBytes.Length - 1001)));
            long total = 0;
            Assert.Equal(64, BloodNative.rcb_wave_acc_finish(oddAcc, 64, ref oddPeaks[0], 64, ref total, 1));
            Assert.Equal(pcm.Length, total);
        }
        finally
        {
            Assert.Equal(1, BloodNative.rcb_wave_acc_destroy(oddAcc));
        }

        float[] csEnv;
        double[] csSpikes;
        float[] csAcc;
        using (BloodEngine.ForceFallbackForTesting())
        {
            csEnv = AudioWaveform.ComputeEnvelope(pcm, 64);
            csSpikes = AudioWaveform.DetectSpikes(csEnv, durationSeconds: 20.0, sensitivity: 2.0, minGapSeconds: 2.0);
            var acc = new AudioWaveform.StreamingAccumulator();
            acc.AddSamples(pcm.AsSpan(0, 501));
            acc.AddSample(pcm[501]);
            acc.AddSamples(pcm.AsSpan(502));
            csAcc = acc.Finish(64);
        }

        Assert.Equal(csEnv.Length, bloodEnv.Length);
        for (var i = 0; i < csEnv.Length; i++)
        {
            Assert.InRange(Math.Abs(bloodEnv[i] - csEnv[i]), 0f, 1e-4f);
            Assert.InRange(Math.Abs(bloodAccPeaks[i] - csAcc[i]), 0f, 1e-4f);
            Assert.InRange(Math.Abs(oddPeaks[i] - csAcc[i]), 0f, 1e-4f);
        }
        Assert.Equal(csSpikes.Length, bloodSpikes.Length);
        for (var i = 0; i < csSpikes.Length; i++)
            Assert.InRange(Math.Abs(bloodSpikes[i] - csSpikes[i]), 0, 1e-3);
        Assert.Equal(0, BloodEngine.LastTrapCode());
    }

    [Fact]
    public void Policy_RecordingFormat_And_CapturePipeline_BloodAndFallback_Match()
    {
        Assert.True(BloodEngine.IsActive);
        var mem = new SystemMemorySnapshot(32L << 30, 18L << 30);
        var settings = new ReplayBufferSettings(ReplayBufferMode.Auto);
        var custom = new CustomRecordingSettings(RecordingResolution.P1440, 120, null);
        var format = new RecordingFormat(1920, 1080, 60, 12, 14);

        var bloodFloor = ReplayBufferPlanner.SafetyFloorBytes(mem.TotalPhysicalBytes);
        var bloodBudget = ReplayBufferPlanner.ConfiguredBudgetBytes(settings, mem);
        var bloodBps = ReplayBufferPlanner.EstimatedBytesPerSecond(12, 2);
        var bloodRing = ReplayBufferPlanner.EstimateRingBytes(60, 12, 2);
        var bloodPlan = ReplayBufferPlanner.Plan(settings, 60, 12, 2, mem);
        var bloodAutoBitrate = RecordingFormat.AutoBitrateMbps(2560, 1440, 120);
        var bloodResolved = RecordingFormat.Resolve(RecordingQuality.Custom, custom, (3840, 2160));
        var bloodAttempts = CapturePipeline.BuildAttempts(CaptureMethod.Auto, "0x1234", format, (1920, 1080));
        var bloodDevUnavail = CapturePipeline.IsDeviceUnavailable("Failed to create D3D11VA device");
        var bloodEncUnavail = CapturePipeline.IsEncoderUnavailable("h264_nvenc", "Cannot load nvcuda.dll");

        using (BloodEngine.ForceFallbackForTesting())
        {
            Assert.Equal(ReplayBufferPlanner.SafetyFloorBytes(mem.TotalPhysicalBytes), bloodFloor);
            Assert.Equal(ReplayBufferPlanner.ConfiguredBudgetBytes(settings, mem), bloodBudget);
            Assert.InRange(Math.Abs(ReplayBufferPlanner.EstimatedBytesPerSecond(12, 2) - bloodBps), 0, 1e-6);
            Assert.Equal(ReplayBufferPlanner.EstimateRingBytes(60, 12, 2), bloodRing);
            Assert.Equal(ReplayBufferPlanner.Plan(settings, 60, 12, 2, mem), bloodPlan);
            Assert.Equal(RecordingFormat.AutoBitrateMbps(2560, 1440, 120), bloodAutoBitrate);
            Assert.Equal(RecordingFormat.Resolve(RecordingQuality.Custom, custom, (3840, 2160)), bloodResolved);
            var csAttempts = CapturePipeline.BuildAttempts(CaptureMethod.Auto, "0x1234", format, (1920, 1080));
            Assert.Equal(csAttempts.Count, bloodAttempts.Count);
            for (var i = 0; i < csAttempts.Count; i++)
            {
                Assert.Equal(csAttempts[i].Source, bloodAttempts[i].Source);
                Assert.Equal(csAttempts[i].Encoder, bloodAttempts[i].Encoder);
                Assert.Equal(csAttempts[i].ZeroCopy, bloodAttempts[i].ZeroCopy);
                Assert.Equal(csAttempts[i].VideoInputs, bloodAttempts[i].VideoInputs);
                Assert.Equal(csAttempts[i].VideoArgs, bloodAttempts[i].VideoArgs);
            }
            Assert.Equal(CapturePipeline.IsDeviceUnavailable("Failed to create D3D11VA device"), bloodDevUnavail);
            Assert.Equal(CapturePipeline.IsEncoderUnavailable("h264_nvenc", "Cannot load nvcuda.dll"), bloodEncUnavail);
        }
        Assert.Equal(0, BloodEngine.LastTrapCode());
    }

    [Fact]
    public void Timeline_Export_Merge_Mp4_And_Session_BloodAndFallback_Match()
    {
        Assert.True(BloodEngine.IsActive);
        var cuts = new[] { new TimeSegment(2.0, 4.0), new TimeSegment(3.5, 5.0), new TimeSegment(8.0, 9.5) };
        var bookmarks = new[] { 1.0, 3.0, 6.5, 9.0, 11.0 };
        var mix = new ExportMix(VideoLayout.PortraitCrop, 80, 120);
        var audio = new Mp4AudioTrackInfo("mp4a", 48000, 48000, 2, "abc", false, "stereo");
        var p1 = new Mp4MediaProfile(TimeSpan.FromSeconds(5), 1920, 1080, "avc1", "vcfg", 60, 90000, "yuv420p", false, [audio]);
        var p2 = new Mp4MediaProfile(TimeSpan.FromSeconds(7), 1920, 1080, "avc1", "vcfg", 60, 90000, "yuv420p", false, [audio]);
        var p3 = new Mp4MediaProfile(TimeSpan.FromSeconds(4), 1280, 720, "avc1", "vcfg2", 30, 90000, "yuv420p", false, [audio]);
        var vInfo = new Mp4VideoInfo(TimeSpan.FromSeconds(10), 1920, 1080, false, 1.0 / 60, [0.0, 2.0, 4.0, 6.0]);

        var bNorm = ClipTimeline.NormalizeCuts(0, 12, cuts);
        var bKept = ClipTimeline.KeptSegments(0, 12, cuts);
        var bMap = ClipTimeline.MapTimestamp(6.5, bKept);
        var bMarks = ClipTimeline.MapBookmarks(bookmarks, bKept);
        var bShare = ClipExport.ShareLimit(0, webhook: true);
        var bBudget = ClipExport.VideoBudget(15.0, ClipExport.DiscordBytes, mute: false);
        var bVFilter = mix.VideoFilter(720);
        var bAFilter = mix.AudioFilter(mic: true);
        var bCopySame = ClipMerge.CanStreamCopy([p1, p2]);
        var bCopyDiff = ClipMerge.CanStreamCopy([p1, p3]);
        var bDims = ClipMerge.ResolveTargetDimensions([p1, p3]);
        var bFps = ClipMerge.ResolveTargetFps([p1, p3]);
        var bKf = vInfo.NearestAlignedKeyframe(4.002);
        var bFrac = new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, 0.5).OverallFraction;

        using (BloodEngine.ForceFallbackForTesting())
        {
            Assert.Equal(ClipTimeline.NormalizeCuts(0, 12, cuts), bNorm);
            Assert.Equal(ClipTimeline.KeptSegments(0, 12, cuts), bKept);
            Assert.Equal(ClipTimeline.MapTimestamp(6.5, bKept), bMap);
            Assert.Equal(ClipTimeline.MapBookmarks(bookmarks, bKept), bMarks);
            Assert.Equal(ClipExport.ShareLimit(0, webhook: true), bShare);
            Assert.Equal(ClipExport.VideoBudget(15.0, ClipExport.DiscordBytes, mute: false), bBudget);
            Assert.Equal(mix.VideoFilter(720), bVFilter);
            Assert.Equal(mix.AudioFilter(mic: true), bAFilter);
            Assert.Equal(ClipMerge.CanStreamCopy([p1, p2]), bCopySame);
            Assert.Equal(ClipMerge.CanStreamCopy([p1, p3]), bCopyDiff);
            Assert.Equal(ClipMerge.ResolveTargetDimensions([p1, p3]), bDims);
            Assert.Equal(ClipMerge.ResolveTargetFps([p1, p3]), bFps);
            Assert.Equal(vInfo.NearestAlignedKeyframe(4.002), bKf);
            Assert.InRange(Math.Abs(new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, 0.5).OverallFraction - bFrac), 0, 1e-9);
        }
        Assert.Equal(0, BloodEngine.LastTrapCode());
    }

    [Fact]
    public void MpegTsSegmenter_And_RamSegmentStore_BloodBacked_EndToEnd()
    {
        Assert.True(BloodEngine.IsActive);
        var stream = Concat(
            MakePatPacket(),
            MakePmtPacket(),
            MakeVideoPesPacket(0x101, 90_000 * 1, keyframe: true),
            MakeVideoPesPacket(0x101, 90_000 * 2, keyframe: false, nalType: 1),
            MakePatPacket(),
            MakePmtPacket(),
            MakeVideoPesPacket(0x101, 90_000 * 3, keyframe: true),
            MakeVideoPesPacket(0x101, 90_000 * 4, keyframe: false, nalType: 1),
            MakeVideoPesPacket(0x101, 90_000 * 5, keyframe: true));

        var tmpDir = Path.Combine(Path.GetTempPath(), "rollclip-blood-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            using var bStore = new RamSegmentStore(16L << 20);
            Assert.NotEqual(0UL, bStore.BloodHandle);
            using var bSeg = new MpegTsSegmenter(bStore);
            var bCount = 0;
            bSeg.Feed(stream, seg =>
            {
                Assert.True(seg.IsBloodBacked);
                bStore.CommitSegment(seg, retentionSeconds: 30);
                bCount++;
            });

            RamSegmentStore csStore;
            var csCount = 0;
            byte[] csData;
            int csPinCount;
            using (BloodEngine.ForceFallbackForTesting())
            {
                csStore = new RamSegmentStore(16L << 20);
                Assert.Equal(0UL, csStore.BloodHandle);
                using var csSeg = new MpegTsSegmenter(csStore);
                csSeg.Feed(stream, seg =>
                {
                    Assert.False(seg.IsBloodBacked);
                    csStore.CommitSegment(seg, retentionSeconds: 30);
                    csCount++;
                });
                using var csPin = csStore.PinSelected(bufferSeconds: 30, requestedSeconds: 2);
                Assert.NotNull(csPin);
                csPinCount = csPin.Segments.Count;
                var csBuf = new byte[1024];
                var csLen = csPin.Segments[0].CopyToBuffer(ref csBuf, includePsiPrefix: true);
                csData = csBuf.AsSpan(0, csLen).ToArray();
            }

            try
            {
                Assert.Equal(csCount, bCount);
                Assert.Equal(2, bStore.SegmentCount);
                Assert.Equal(csStore.SegmentCount, bStore.SegmentCount);

                using var bPin = bStore.PinSelected(bufferSeconds: 30, requestedSeconds: 2);
                Assert.NotNull(bPin);
                Assert.Equal(csPinCount, bPin.Segments.Count);
                Assert.True(bPin.Segments.Count > 0);

                var bBuf = new byte[1024];
                var bLen = bPin.Segments[0].CopyToBuffer(ref bBuf, includePsiPrefix: true);
                Assert.Equal(csData.Length, bLen);
                Assert.Equal(csData, bBuf.AsSpan(0, bLen).ToArray());

                var outFile = Path.Combine(tmpDir, "seg0.ts");
                Assert.True(bPin.Segments[0].TryWriteBloodToFile(outFile, includePsiPrefix: true, out var written));
                Assert.Equal(bLen, written);
                Assert.Equal(bBuf.AsSpan(0, bLen).ToArray(), File.ReadAllBytes(outFile));
            }
            finally
            {
                csStore.Dispose();
            }

            // Verify 33-bit PTS wraparound parity
            const long nearWrap = (1L << 33) - 90_000;
            const long afterWrap = 90_000;
            var bDelta = MpegTsSegmenter.PtsDelta90k(afterWrap, nearWrap);
            var pkt = MakeVideoPesPacket(0x101, 123_456, keyframe: true);
            var bOk = MpegTsSegmenter.TryReadPacketPts90k(pkt, out var bPts);
            using (BloodEngine.ForceFallbackForTesting())
            {
                Assert.Equal(MpegTsSegmenter.PtsDelta90k(afterWrap, nearWrap), bDelta);
                Assert.Equal(MpegTsSegmenter.TryReadPacketPts90k(pkt, out var csPts), bOk);
                Assert.Equal(csPts, bPts);
            }

            // AtomicJson write parity
            var jsonPath = Path.Combine(tmpDir, "clips.json");
            AtomicJson.Write(jsonPath, new { engine = "blood", count = bCount });
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            Assert.Equal("blood", doc.RootElement.GetProperty("engine").GetString());
            Assert.Equal(bCount, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(0, BloodEngine.LastTrapCode());
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public async Task EightThreadConcurrencyStress_BloodCore_ZeroTraps()
    {
        Assert.True(BloodEngine.IsActive);
        var stream = Concat(
            MakePatPacket(),
            MakePmtPacket(),
            MakeVideoPesPacket(0x101, 90_000 * 1, keyframe: true),
            MakeVideoPesPacket(0x101, 90_000 * 2, keyframe: true),
            MakeVideoPesPacket(0x101, 90_000 * 3, keyframe: true));
        var pcm = new short[2048];
        for (var i = 0; i < pcm.Length; i++)
            pcm[i] = (short)((i % 200 == 0 ? 28000 : 800) * (i % 2 == 0 ? 1 : -1));

        var tmpDir = Path.Combine(Path.GetTempPath(), "rollclip-blood-stress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var storePathBytes = Encoding.UTF8.GetBytes(Path.Combine(tmpDir, "kv.json"));
            var kvHandle = BloodNative.rcb_clipstore_open(ref storePathBytes[0], (nuint)storePathBytes.Length);
            Assert.NotEqual(0UL, kvHandle);
            try
            {
                using var store = new RamSegmentStore(8L << 20);
                var errors = new ConcurrentQueue<Exception>();
                var tasks = new Task[8];
                for (var t = 0; t < tasks.Length; t++)
                {
                    var tid = t;
                    tasks[t] = Task.Run(() =>
                    {
                        try
                        {
                            if (tid < 3)
                            {
                                using var seg = new MpegTsSegmenter(store);
                                for (var i = 0; i < 20; i++)
                                {
                                    seg.Feed(stream, s => store.CommitSegment(s, retentionSeconds: 10));
                                    using var pin = store.PinAllSnapshot();
                                    if (pin.Segments.Count > 0)
                                    {
                                        var copy = new byte[512];
                                        _ = pin.Segments[0].CopyToBuffer(ref copy, includePsiPrefix: true);
                                    }
                                    if (i % 5 == 0)
                                        store.ShrinkBudget(4L << 20);
                                }
                            }
                            else if (tid < 6)
                            {
                                for (var i = 0; i < 30; i++)
                                {
                                    var env = AudioWaveform.ComputeEnvelope(pcm, 32);
                                    _ = AudioWaveform.DetectSpikes(env, 10.0);
                                    var acc = new AudioWaveform.StreamingAccumulator();
                                    acc.AddSamples(pcm);
                                    _ = acc.Finish(32);
                                }
                            }
                            else
                            {
                                for (var i = 0; i < 30; i++)
                                {
                                    var k = Encoding.UTF8.GetBytes($"k-{tid}-{i}");
                                    var v = Encoding.UTF8.GetBytes($"{{\"t\":{tid},\"i\":{i}}}");
                                    Assert.Equal(1, BloodNative.rcb_clipstore_put(kvHandle, ref k[0], (nuint)k.Length, ref v[0], (nuint)v.Length));
                                    Assert.True(BloodNative.rcb_clipstore_count(kvHandle) > 0);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            errors.Enqueue(ex);
                        }
                    });
                }

                await Task.WhenAll(tasks);
                Assert.Empty(errors);
                Assert.Equal(60, BloodNative.rcb_clipstore_count(kvHandle));
                Assert.Equal(0, BloodEngine.LastTrapCode());
            }
            finally
            {
                Assert.Equal(1, BloodNative.rcb_clipstore_close(kvHandle));
            }
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }
}
