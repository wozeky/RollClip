using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using RollClip.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RollClip.App;

internal sealed partial class WindowsCapture : IAsyncDisposable
{
    private ReplayRecorder? _recorder;
    private SessionRecorder? _sessionRecorder;
    private readonly List<AudioFeed> _audio = [];
    public string Encoder { get; private set; } = "";
    public string Source { get; private set; } = "";
    public string FallbackDetails { get; private set; } = "";
    public (int Width, int Height, int Fps) VideoFormat { get; private set; }
    public int BitrateMbps { get; private set; }
    public string FormatLabel => FormattableString.Invariant(
        $"{VideoFormat.Width}x{VideoFormat.Height} @ {VideoFormat.Fps} FPS · {BitrateMbps} Mbps");
    private string? _audioWarning;
    public string AudioStatus => string.Join(" · ", new[] { _audioWarning }.Concat(_audio.Select(feed => feed.Status)).OfType<string>());
    public bool SeparateMicrophone { get; private set; }
    internal static string FfmpegExecutable => Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
    public bool IsSessionRecording => _sessionRecorder is not null;
    public string? SessionPartialPath => _sessionRecorder?.PartialPath;
    public long SessionStartedAtTimestamp => _sessionRecorder?.StartedAtTimestamp ?? 0;
    public TimeSpan SessionElapsed => _sessionRecorder?.Elapsed ?? TimeSpan.Zero;
    public TimeSpan SessionRecordedDuration => _sessionRecorder?.RecordedDuration ?? TimeSpan.Zero;
    public void SaveSessionMetadata(SessionMetadata metadata) => _sessionRecorder?.SaveMetadata(metadata);
    public Task Completion => _recorder is { } recorder
        ? WatchCompletionAsync(recorder.Completion, _audio.Select(feed => feed.Failure).ToArray())
        : _sessionRecorder is { } session
            ? WatchCompletionAsync(session.Completion, _audio.Select(feed => feed.Failure).ToArray())
            : Task.CompletedTask;

    private static async Task WatchCompletionAsync(Task recorder, Task[] failures)
    {
        await await Task.WhenAny(failures.Prepend(recorder));
    }
    public void SetRoundBuffer(bool enabled) => _recorder?.SetRoundBuffer(enabled);
    public bool IsHistoryFilled => _recorder?.IsHistoryFilled ?? false;
    public int TargetSeconds => _recorder?.TargetSeconds ?? 0;
    public bool TryUpdateDuration(int newSeconds, long? newRamBudgetBytes = null) =>
        _recorder?.TryUpdateDuration(newSeconds, newRamBudgetBytes) ?? false;
    public bool HasMicrophoneFeed => _audio.Any(feed => feed.Label == "Microphone");
    public AudioInputState MicrophoneState =>
        _audio.FirstOrDefault(feed => feed.Label == "Microphone")?.InputState ?? AudioInputState.PendingNextRecording;
    public float MicrophonePeakLevel =>
        _audio.FirstOrDefault(feed => feed.Label == "Microphone")?.CurrentPeakLevel ?? 0f;
    public bool SetMicrophoneMuted(bool muted)
    {
        var mic = _audio.FirstOrDefault(feed => feed.Label == "Microphone");
        if (mic is null)
            return false;
        mic.SetMuted(muted);
        return true;
    }
    public ReplayRecorder.ReplaySample? LatestSample => _recorder?.LatestSample;
    public RamSegmentPin? TryPinSample(ReplayRecorder.ReplaySample sample) => _recorder?.TryPinSample(sample);
    public TimeSpan? LatestSegmentAge => _recorder?.LatestSegmentAge;
    public TimeSpan? BufferedDuration => _recorder?.BufferedDuration;
    public ReplayBufferStorage BufferStorage => _recorder?.ActiveStorage ?? ReplayBufferStorage.Disk;
    public ReplayBufferReason BufferReason => _recorder?.StorageReason ?? ReplayBufferReason.DiskChosen;
    public long RamBytesInUse => _recorder?.RamBytesInUse ?? 0;
    public long RamBudgetBytes => _recorder?.RamBudgetBytes ?? 0;

    public async Task StartAsync(nint window, string cache, int seconds, bool desktopAudio, bool microphone,
        CancellationToken cancellationToken, RecordingQuality quality = RecordingQuality.High, bool gameOnlyAudio = false,
        CaptureMethod method = CaptureMethod.Auto, CaptureAudio? audio = null,
        CustomRecordingSettings? custom = null, bool english = true,
        ReplayBufferSettings? bufferSettings = null, Action<ReplayBufferNotice>? onBufferNotice = null,
        int dxgiOutputIndex = 0, bool microphoneMuted = false)
    {
        await StartCoreAsync(window, cache, seconds, sessionDestinationPath: null, sessionMetadata: null, desktopAudio, microphone,
            cancellationToken, quality, gameOnlyAudio, method, audio, custom, english,
            bufferSettings, onBufferNotice, dxgiOutputIndex, microphoneMuted);
    }

    public async Task StartSessionAsync(nint window, string destinationPath, bool desktopAudio, bool microphone,
        CancellationToken cancellationToken, RecordingQuality quality = RecordingQuality.High, bool gameOnlyAudio = false,
        CaptureMethod method = CaptureMethod.Auto, CaptureAudio? audio = null,
        CustomRecordingSettings? custom = null, bool english = true, int dxgiOutputIndex = 0,
        SessionMetadata? metadata = null, bool microphoneMuted = false)
    {
        await StartCoreAsync(window, cache: "", seconds: 0, sessionDestinationPath: destinationPath, sessionMetadata: metadata,
            desktopAudio, microphone, cancellationToken, quality, gameOnlyAudio, method, audio, custom, english,
            bufferSettings: null, onBufferNotice: null, dxgiOutputIndex, microphoneMuted);
    }

    public async Task<SessionRecordingResult> StopSessionAsync(
        CancellationToken cancellationToken = default,
        IProgress<SessionFinalizeProgress>? progress = null)
    {
        var session = _sessionRecorder ?? throw new InvalidOperationException("No active session recording.");
        try
        {
            return await session.StopAsync(cancellationToken, progress);
        }
        finally
        {
            await DisposeAsync();
        }
    }

    private async Task StartCoreAsync(nint window, string cache, int seconds, string? sessionDestinationPath,
        SessionMetadata? sessionMetadata, bool desktopAudio, bool microphone, CancellationToken cancellationToken,
        RecordingQuality quality, bool gameOnlyAudio, CaptureMethod method, CaptureAudio? audio,
        CustomRecordingSettings? custom, bool english, ReplayBufferSettings? bufferSettings,
        Action<ReplayBufferNotice>? onBufferNotice, int dxgiOutputIndex, bool microphoneMuted)
    {
        var executable = FfmpegExecutable;
        if (!File.Exists(executable))
            throw new CaptureException("FFmpeg not found. Use the full RollClip package from GitHub Releases.");
        if (!IsWindow(window) || IsIconic(window))
            throw new CaptureException("Select an open, non-minimized window.");

        audio ??= new CaptureAudio();
        var errors = new List<string>();
        var handle = unchecked((ulong)(nuint)window).ToString(CultureInfo.InvariantCulture);
        if (CaptureTargets.IsExcluded(ProcessName(window)))
            throw new CaptureException("Launcher or anti-cheat windows cannot be captured.");

        var displays = method == CaptureMethod.Dxgi ? EnumerateDisplays() : [];
        var clampedOutput = DisplayTopology.ClampOutputIndex(dxgiOutputIndex, displays.Count);
        var sourceSize = method == CaptureMethod.Dxgi
            ? DisplayTopology.ResolveSize(displays, clampedOutput) ?? PrimaryDisplaySize()
            : WindowPixelSize(window);
        var format = RecordingFormat.Resolve(quality, custom, sourceSize);
        var attempts = CapturePipeline.BuildAttempts(method, handle, format, sourceSize, dxgiOutputIndex: clampedOutput);
        var wgcUnavailable = false;
        var dxgiUnavailable = false;
        var gdiSoftwareOnly = false;
        var unavailableEncoders = new HashSet<string>(StringComparer.Ordinal);

        foreach (var attempt in attempts)
        {
            var source = attempt.Source;
            var encoder = attempt.Encoder;
            var wgc = source == CaptureMethod.Wgc;
            var dxgi = source == CaptureMethod.Dxgi;
            var gdi = source == CaptureMethod.Gdi;
            if ((wgc && wgcUnavailable) || (dxgi && dxgiUnavailable))
                continue;
            if (unavailableEncoders.Contains(encoder))
                continue;
            if (method == CaptureMethod.Auto && gdi && gdiSoftwareOnly && encoder != "h264_mf")
                continue;

            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                _audioWarning = null;
                if (gameOnlyAudio)
                {
                    var game = new ProcessLoopbackCapture(ProcessId(window));
                    var started = false;
                    try
                    {
                        await Task.Run(game.StartRecording, startup.Token);
                        started = true;
                    }
                    catch (Exception error) when (error is COMException or CaptureException or InvalidOperationException
                        or TimeoutException or OperationCanceledException or NotSupportedException)
                    {
                        game.Dispose();
                        startup.Token.ThrowIfCancellationRequested();
                        _audioWarning = "Game audio unavailable. Did not fall back to system audio.";
                        Trace.WriteLine(error.Message);
                    }
                    if (started)
                        TryAddAudio(() => game, audio.SystemPercent, "Game audio", canReopen: false);
                }
                else if (desktopAudio)
                    TryAddAudio(() => new WasapiLoopbackCapture(), audio.SystemPercent, "System audio", DataFlow.Render);
                if (microphone)
                {
                    if (audio.MicrophoneId is { } deviceId)
                    {
                        TryAddAudio(() =>
                        {
                            using var enumerator = new MMDeviceEnumerator();
                            using var device = enumerator.GetDevice(deviceId);
                            if (device.State != DeviceState.Active)
                                throw new InvalidOperationException("Selected microphone is disconnected.");
                            return new WasapiCapture(device);
                        }, audio.MicrophonePercent, "Microphone", startMuted: microphoneMuted);
                    }
                    else
                        TryAddAudio(() => new WasapiCapture(), audio.MicrophonePercent, "Microphone", DataFlow.Capture, startMuted: microphoneMuted);
                }

                // Video packets can own raw frames. Keep this queue short independently of audio buffering.
                var inputs = new List<string> { "-thread_queue_size", "8" };
                inputs.AddRange(attempt.VideoInputs);
                foreach (var feed in _audio)
                    inputs.AddRange(feed.Arguments);

                var args = new List<string> { "-map", "0:v:0" };
                args.AddRange(attempt.VideoArgs);
                for (var index = 0; index < _audio.Count; index++)
                {
                    args.AddRange(["-map", FormattableString.Invariant($"{index + 1}:a:0")]);
                    if (_audio[index].Gain != 100)
                        args.AddRange([FormattableString.Invariant($"-filter:a:{index}"),
                            FormattableString.Invariant($"volume={_audio[index].Gain / 100d:F2}")]);
                }
                if (_audio.Count > 0)
                    args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ar", "48000"]);
                SeparateMicrophone = _audio.Count == 2;

                if (sessionDestinationPath is not null)
                {
                    var effectiveMeta = sessionMetadata is null
                        ? null
                        : sessionMetadata with { SeparateMicrophone = SeparateMicrophone };
                    _sessionRecorder = new SessionRecorder(executable, sessionDestinationPath, inputs, args, effectiveMeta);
                    await _sessionRecorder.WaitUntilReadyAsync(startup.Token);
                }
                else
                {
                    var bufferOptions = new ReplayBufferOptions(
                        (bufferSettings ?? ReplayBufferSettings.Default).Normalize(),
                        format.Mbps,
                        _audio.Count,
                        OnNotice: onBufferNotice);
                    _recorder = new ReplayRecorder(executable, cache, seconds, inputs, args, bufferOptions);
                    await _recorder.WaitUntilReadyAsync(startup.Token);
                }

                Source = wgc ? "Windows Graphics Capture" : dxgi ? DisplayTopology.SourceLabel(clampedOutput) : "Windows GDI";
                var actualWidth = format.Width > 0 ? format.Width : sourceSize?.Width ?? 0;
                var actualHeight = format.Height > 0 ? format.Height : sourceSize?.Height ?? 0;
                VideoFormat = (actualWidth, actualHeight, format.Fps);
                BitrateMbps = format.Mbps;
                Encoder = encoder switch
                {
                    "h264_nvenc" => "NVIDIA NVENC",
                    "h264_amf" => "AMD AMF",
                    "h264_qsv" => "Intel Quick Sync",
                    _ => "Media Foundation"
                };
                return;
            }
            catch (Exception error) when (error is CaptureException or OperationCanceledException)
            {
                await DisposeAsync();
                cancellationToken.ThrowIfCancellationRequested();
                var details = error is OperationCanceledException
                    ? "First frames did not arrive in time. Keep the selected window visible."
                    : error.Message;
                if (CapturePipeline.IsDeviceUnavailable(details))
                {
                    if (wgc)
                    {
                        wgcUnavailable = true;
                        gdiSoftwareOnly = true;
                    }
                    else if (dxgi)
                        dxgiUnavailable = true;
                }
                else if (CapturePipeline.IsEncoderUnavailable(encoder, details))
                    unavailableEncoders.Add(encoder);
                var modeLabel = attempt.ZeroCopy ? "gpu" : "cpu-transfer";
                errors.Add($"{source}/{encoder}/{modeLabel} · {details}");
                FallbackDetails = string.Join(Environment.NewLine, errors);
            }
            catch
            {
                await DisposeAsync();
                throw;
            }
        }

        throw new CaptureException(RecordingFormat.DescribeUnsupported(quality, custom, format, method, english));
    }

    public static IReadOnlyList<DisplayOutput> EnumerateDisplays()
    {
        var results = new List<DisplayOutput>();
        try
        {
            var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            for (uint devNum = 0; EnumDisplayDevicesW(null, devNum, ref device, 0); devNum++)
            {
                const uint attachedToDesktop = 0x00000001;
                const uint primaryDevice = 0x00000004;
                const uint mirroringDriver = 0x00000008;
                if ((device.StateFlags & attachedToDesktop) == 0 || (device.StateFlags & mirroringDriver) != 0)
                {
                    device.cb = Marshal.SizeOf<DisplayDevice>();
                    continue;
                }

                var isPrimary = (device.StateFlags & primaryDevice) != 0;
                var friendly = device.DeviceString?.Trim() ?? "";
                var monitor = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (EnumDisplayDevicesW(device.DeviceName, 0, ref monitor, 0) &&
                    !string.IsNullOrWhiteSpace(monitor.DeviceString))
                {
                    friendly = monitor.DeviceString.Trim();
                }

                var mode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
                int width = 0, height = 0, hz = 0;
                if (EnumDisplaySettingsW(device.DeviceName, -1, ref mode))
                {
                    width = (int)mode.dmPelsWidth;
                    height = (int)mode.dmPelsHeight;
                    hz = (int)mode.dmDisplayFrequency;
                }

                results.Add(new DisplayOutput(results.Count, device.DeviceName ?? "", friendly, width, height, hz, isPrimary));
                device.cb = Marshal.SizeOf<DisplayDevice>();
            }
        }
        catch (Exception error) when (error is ExternalException or Win32Exception)
        {
            Trace.WriteLine("EnumerateDisplays failed: " + error.Message);
        }

        if (results.Count == 0 && PrimaryDisplaySize() is { } primarySize)
            results.Add(new DisplayOutput(0, @"\\.\DISPLAY1", "Primary", primarySize.Width, primarySize.Height, 0, true));

        return results;
    }

    private static (int Width, int Height)? WindowPixelSize(nint window)
    {
        if (GetClientRect(window, out var client) && client.Right - client.Left >= 2 && client.Bottom - client.Top >= 2)
            return (client.Right - client.Left, client.Bottom - client.Top);
        if (GetWindowRect(window, out var rect) && rect.Right - rect.Left >= 2 && rect.Bottom - rect.Top >= 2)
            return (rect.Right - rect.Left, rect.Bottom - rect.Top);
        return null;
    }

    private static (int Width, int Height)? PrimaryDisplaySize()
    {
        var mode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
        if (EnumDisplaySettingsW(null, -1, ref mode) && mode.dmPelsWidth >= 2 && mode.dmPelsHeight >= 2)
            return ((int)mode.dmPelsWidth, (int)mode.dmPelsHeight);
        return null;
    }

    private void TryAddAudio(Func<IWaveIn> create, int gain, string label, DataFlow? defaultFlow = null, bool canReopen = true, bool startMuted = false)
    {
        try { _audio.Add(new AudioFeed(create(), gain, label, canReopen ? create : null, defaultFlow, startMuted)); }
        catch (Exception error) when (error is COMException or CaptureException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            _audioWarning = string.Join(" · ", new[] { _audioWarning, label + " unavailable." }.OfType<string>());
            Trace.WriteLine(error.Message);
        }
    }

    public (TimeSpan CpuTime, long WorkingSetBytes) SampleRecorderUsage() =>
        _recorder is { } recorder ? recorder.SampleProcessUsage() : (TimeSpan.Zero, 0);

    public Task<string> SaveAsync(string destination, CancellationToken cancellationToken, int? requestedSeconds = null) =>
        _recorder!.SaveAsync(destination, cancellationToken, requestedSeconds);

    public Task<string> CaptureScreenshotAsync(string destinationPng, CancellationToken cancellationToken) =>
        _recorder is not null
            ? _recorder.CaptureScreenshotAsync(destinationPng, cancellationToken)
            : throw new CaptureException("Instant replay buffer must be active to take a screenshot.");

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_recorder is { } recorder)
            {
                _recorder = null;
                await recorder.DisposeAsync();
            }
            if (_sessionRecorder is { } session)
            {
                _sessionRecorder = null;
                await session.DisposeAsync();
            }
        }
        finally
        {
            foreach (var feed in _audio)
                await feed.DisposeAsync();
            _audio.Clear();
        }
    }

    public static IReadOnlyList<CaptureWindow> Windows(nint excluded)
    {
        var windows = new List<CaptureWindow>();
        var buffer = new char[512];
        EnumWindows((handle, _) =>
        {
            if (handle == excluded || !IsWindowVisible(handle) || IsIconic(handle))
                return true;
            var length = GetWindowText(handle, buffer, buffer.Length);
            if (length > 0 && !CaptureTargets.IsExcluded(ProcessName(handle)))
                windows.Add(new CaptureWindow(handle, new string(buffer, 0, length)));
            return true;
        }, 0);
        return windows.OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static IReadOnlyList<CaptureCandidate> EnumerateCandidates(
        nint excluded,
        Func<string, bool> isKnownGame,
        Func<string, bool> isRememberedGame,
        Func<string, bool> hasAutoStartProfile,
        Func<string, bool> isMethodAllowed)
    {
        var candidates = new List<CaptureCandidate>();
        var foreground = GetForegroundWindow();
        var primarySize = PrimaryDisplaySize();
        var buffer = new char[512];
        EnumWindows((handle, _) =>
        {
            if (handle == excluded || !IsWindowVisible(handle) || IsIconic(handle))
                return true;
            var length = GetWindowText(handle, buffer, buffer.Length);
            if (length <= 0)
                return true;
            var title = new string(buffer, 0, length);
            var pid = ProcessId(handle);
            var (procName, elevated) = ProcessNameWithAccess(pid);
            var size = WindowPixelSize(handle) ?? (0, 0);
            var isFullscreen = primarySize is { } screen &&
                               size.Width >= screen.Width - 2 && size.Height >= screen.Height - 2;
            var known = !string.IsNullOrEmpty(procName) && isKnownGame(procName);
            var remembered = !string.IsNullOrEmpty(procName) && isRememberedGame(procName);
            var autoProfile = !string.IsNullOrEmpty(procName) && hasAutoStartProfile(procName);
            var methodOk = string.IsNullOrEmpty(procName) || isMethodAllowed(procName);
            candidates.Add(new CaptureCandidate(
                handle, pid, procName, title, size.Width, size.Height,
                handle == foreground, elevated, isFullscreen,
                known, remembered, autoProfile, methodOk));
            return true;
        }, 0);
        return candidates;
    }

    internal sealed record CaptureWindow(nint Handle, string Title, string? ProcessName = null, uint ProcessId = 0);

    internal static uint ProcessId(nint window) =>
        GetWindowThreadProcessId(window, out var processId) == 0 ? 0u : processId;

    public static nint ForegroundWindow => GetForegroundWindow();

    public static bool WindowExists(nint window) => window != 0 && IsWindow(window);

    private static (string? Name, bool AccessDenied) ProcessNameWithAccess(uint processId)
    {
        if (processId == 0)
            return (null, false);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return (process.ProcessName, false);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 5)
        {
            return (null, true);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return (null, false);
        }
    }

    public static string? ProcessName(nint window) =>
        ProcessNameWithAccess(window == 0 ? 0 : ProcessId(window)).Name;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DevMode devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, [Out] char[] text, int capacity);
}
