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
    private readonly List<AudioFeed> _audio = [];
    public string Encoder { get; private set; } = "";
    public string Source { get; private set; } = "";
    public string FallbackDetails { get; private set; } = "";
    public (int Width, int Height, int Fps) VideoFormat { get; private set; }
    public string FormatLabel => FormattableString.Invariant(
        $"{VideoFormat.Width}x{VideoFormat.Height} @ {VideoFormat.Fps} FPS");
    private string? _audioWarning;
    public string AudioStatus => string.Join(" · ", new[] { _audioWarning }.Concat(_audio.Select(feed => feed.Status)).OfType<string>());
    public bool SeparateMicrophone { get; private set; }
    public Task Completion => _recorder is { } recorder
        ? WatchCompletionAsync(recorder.Completion, _audio.Select(feed => feed.Failure).ToArray())
        : Task.CompletedTask;

    private static async Task WatchCompletionAsync(Task recorder, Task[] failures)
    {
        await await Task.WhenAny(failures.Prepend(recorder));
    }
    public void SetRoundBuffer(bool enabled) => _recorder?.SetRoundBuffer(enabled);
    public ReplayRecorder.ReplaySample? LatestSample => _recorder?.LatestSample;
    public TimeSpan? LatestSegmentAge => _recorder?.LatestSegmentAge;
    public TimeSpan? BufferedDuration => _recorder?.BufferedDuration;

    public async Task StartAsync(nint window, string cache, int seconds, bool desktopAudio, bool microphone,
        CancellationToken cancellationToken, RecordingQuality quality = RecordingQuality.High, bool gameOnlyAudio = false,
        CaptureMethod method = CaptureMethod.Auto, CaptureAudio? audio = null)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
        if (!File.Exists(executable))
            throw new CaptureException("FFmpeg not found. Use the full RollClip package from GitHub Releases.");
        if (!IsWindow(window) || IsIconic(window))
            throw new CaptureException("Select an open, non-minimized window.");

        audio ??= new CaptureAudio();
        var errors = new List<string>();
        var handle = unchecked((ulong)(nuint)window).ToString(CultureInfo.InvariantCulture);
        if (CaptureTargets.IsExcluded(ProcessName(window)))
            throw new CaptureException("Launcher or anti-cheat windows cannot be captured.");
        var wgcUnavailable = false;
        var methods = method == CaptureMethod.Auto ? new[] { CaptureMethod.Wgc, CaptureMethod.Gdi } : [method];
        var hardwareEncoders = new[] { "h264_nvenc", "h264_amf", "h264_qsv", "h264_mf" };
        var attempts = methods.SelectMany(source => (source == CaptureMethod.Gdi ? ["h264_mf"] : hardwareEncoders)
            .Select(encoder => (source, encoder)));
        foreach (var (source, encoder) in attempts)
        {
            var wgc = source == CaptureMethod.Wgc;
            var dxgi = source == CaptureMethod.Dxgi;
            if (wgc && wgcUnavailable)
                continue;
            var software = encoder == "h264_mf";
            var (width, height, fps, mbps, maxMbps) = RecordingFormat.Select(quality, software);
            var bitrate = FormattableString.Invariant($"{mbps}M");
            var maxRate = FormattableString.Invariant($"{maxMbps}M");
            var fpsArg = fps.ToString(CultureInfo.InvariantCulture);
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
                        }, audio.MicrophonePercent, "Microphone");
                    }
                    else
                        TryAddAudio(() => new WasapiCapture(), audio.MicrophonePercent, "Microphone", DataFlow.Capture);
                }

                // Video packets can own raw frames. Keep this queue short independently of audio buffering.
                var inputs = new List<string> { "-thread_queue_size", "8" };
                if (wgc)
                    inputs.AddRange(["-f", "lavfi", "-i",
                        FormattableString.Invariant(
                            $"gfxcapture=hwnd={handle}:max_framerate={fps}:width={width}:height={height}:resize_mode=scale_aspect:display_border=1")]);
                else if (dxgi)
                    inputs.AddRange(["-f", "lavfi", "-i", $"ddagrab=output_idx=0:framerate={fpsArg}:draw_mouse=0"]);
                else
                    inputs.AddRange(["-f", "gdigrab", "-framerate", fpsArg, "-draw_mouse", "0", "-i", $"hwnd={handle}"]);
                foreach (var feed in _audio)
                    inputs.AddRange(feed.Arguments);

                var args = new List<string> { "-map", "0:v:0" };
                var scale = FormattableString.Invariant(
                    $"scale={width}:{height}:flags=bilinear:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2");
                if (dxgi)
                    args.AddRange(["-vf", $"hwdownload,format=bgra,{scale},format=nv12"]);
                if (encoder == "h264_nvenc")
                    args.AddRange(["-c:v", encoder, "-preset", "p4", "-tune", "ll", "-rc", "cbr"]);
                else if (encoder == "h264_amf")
                    args.AddRange(["-c:v", encoder, "-usage", "lowlatency", "-quality", "speed", "-rc", "cbr"]);
                else
                {
                    if (!dxgi)
                        args.AddRange(["-vf", wgc ? "hwdownload,format=bgra,format=nv12" : $"{scale},format=nv12"]);
                    args.AddRange(["-c:v", encoder]);
                    if (software)
                        args.AddRange(["-hw_encoding", "0"]);
                }
                args.AddRange(["-r", fpsArg, "-fps_mode", "cfr", "-b:v", bitrate, "-maxrate", maxRate, "-bufsize", maxRate,
                    "-g", fpsArg, "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)"]);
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

                _recorder = new ReplayRecorder(executable, cache, seconds, inputs, args);
                await _recorder.WaitUntilReadyAsync(startup.Token);
                Source = wgc ? "Windows Graphics Capture" : dxgi ? "DXGI · Output 0" : "Windows GDI";
                VideoFormat = (width, height, fps);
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
                if (wgc && details.Contains("Failed to create D3D11VA device", StringComparison.Ordinal))
                    wgcUnavailable = true;
                errors.Add($"{source}/{encoder} · {details}");
                FallbackDetails = string.Join(Environment.NewLine, errors);
            }
            catch
            {
                await DisposeAsync();
                throw;
            }
        }
        throw new CaptureException("Could not start Windows capture.\n" + string.Join("\n", errors));
    }

    private void TryAddAudio(Func<IWaveIn> create, int gain, string label, DataFlow? defaultFlow = null, bool canReopen = true)
    {
        try { _audio.Add(new AudioFeed(create(), gain, label, canReopen ? create : null, defaultFlow)); }
        catch (Exception error) when (error is COMException or CaptureException or InvalidOperationException or ArgumentException)
        {
            _audioWarning = string.Join(" · ", new[] { _audioWarning, label + " unavailable." }.OfType<string>());
            Trace.WriteLine(error.Message);
        }
    }

    public (TimeSpan CpuTime, long WorkingSetBytes) SampleRecorderUsage() =>
        _recorder is { } recorder ? recorder.SampleProcessUsage() : (TimeSpan.Zero, 0);

    public Task<string> SaveAsync(string destination, CancellationToken cancellationToken, int? requestedSeconds = null) =>
        _recorder!.SaveAsync(destination, cancellationToken, requestedSeconds);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_recorder is { } recorder)
            {
                _recorder = null;
                await recorder.DisposeAsync();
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

    internal sealed record CaptureWindow(nint Handle, string Title);

    internal static uint ProcessId(nint window) =>
        GetWindowThreadProcessId(window, out var processId) == 0 ? 0u : processId;

    public static nint ForegroundWindow => GetForegroundWindow();

    public static bool WindowExists(nint window) => window != 0 && IsWindow(window);

    public static string? ProcessName(nint window)
    {
        var processId = window == 0 ? 0 : ProcessId(window);
        if (processId == 0)
            return null;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, [Out] char[] text, int capacity);
}
