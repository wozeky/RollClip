using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using RollClip.Core;

namespace RollClip.App;

internal sealed partial class WindowsCapture
{
    private sealed class AudioFeed : IAsyncDisposable, IMMNotificationClient
    {
        private volatile IWaveIn _capture;
        private readonly Func<IWaveIn>? _reopen;
        private readonly DataFlow? _defaultFlow;
        private readonly MMDeviceEnumerator? _endpoints;
        private readonly bool _endpointsRegistered;
        private readonly string _label;
        private int _needsDevice;
        private readonly NamedPipeServerStream _pipe;
        private readonly BufferedWaveProvider _buffer;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _pump;
        private string _status;
        private volatile bool _muted;
        private float _peakLevel;
        private volatile AudioInputState _inputState = AudioInputState.Active;

        private readonly TaskCompletionSource _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AudioFeed(IWaveIn capture, int gain, string label, Func<IWaveIn>? reopen, DataFlow? defaultFlow, bool startMuted = false)
        {
            _capture = capture;
            _reopen = reopen;
            _defaultFlow = defaultFlow;
            _label = label;
            _muted = startMuted;
            _inputState = startMuted ? AudioInputState.Muted : AudioInputState.Active;
            Gain = Math.Clamp(gain, 0, 200);
            _status = label + (startMuted ? " muted" : " ready");
            try
            {
                var format = capture.WaveFormat;
                var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                    || format is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
                var input = (isFloat, format.BitsPerSample) switch
                {
                    (true, 32) => "f32le", (false, 16) => "s16le", (false, 24) => "s24le", (false, 32) => "s32le",
                    _ => throw new CaptureException("Unsupported Windows audio device PCM format.")
                };
                var name = "rollclip-audio-" + Guid.NewGuid().ToString("N");
                _buffer = new BufferedWaveProvider(format)
                {
                    BufferDuration = TimeSpan.FromMilliseconds(400), DiscardOnBufferOverflow = true, ReadFully = true
                };
                _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                Arguments = ["-thread_queue_size", "64", "-analyzeduration", "1", "-probesize", "32", "-f", input, "-ar",
                    format.SampleRate.ToString(CultureInfo.InvariantCulture), "-ac",
                    format.Channels.ToString(CultureInfo.InvariantCulture), "-i", @"\\.\pipe\" + name];
                capture.DataAvailable += OnData;
                capture.RecordingStopped += OnRecordingStopped;
                if (defaultFlow.HasValue)
                {
                    _endpoints = new MMDeviceEnumerator();
                    Marshal.ThrowExceptionForHR(_endpoints.RegisterEndpointNotificationCallback(this));
                    _endpointsRegistered = true;
                }
                _pump = Task.Run(PumpAsync);
            }
            catch
            {
                capture.DataAvailable -= OnData;
                capture.RecordingStopped -= OnRecordingStopped;
                if (_endpoints is not null)
                {
                    if (_endpointsRegistered)
                        try { _endpoints.UnregisterEndpointNotificationCallback(this); }
                        catch (Exception unregisterError) when (unregisterError is COMException or InvalidOperationException) { }
                    _endpoints.Dispose();
                }
                _pipe?.Dispose();
                _stop.Dispose();
                capture.Dispose();
                throw;
            }
        }

        public string[] Arguments { get; }
        public int Gain { get; }
        public string Label => _label;
        public string Status => Volatile.Read(ref _status);
        public bool IsMuted => _muted;
        public AudioInputState InputState => _inputState;
        public float CurrentPeakLevel => _muted || _inputState != AudioInputState.Active ? 0f : Volatile.Read(ref _peakLevel);
        public Task Failure => _failure.Task;

        public void SetMuted(bool muted)
        {
            _muted = muted;
            if (muted)
            {
                Volatile.Write(ref _peakLevel, 0f);
                _buffer.ClearBuffer();
                if (_inputState == AudioInputState.Active)
                    _inputState = AudioInputState.Muted;
                Volatile.Write(ref _status, _label + " muted");
            }
            else if (_inputState == AudioInputState.Muted)
            {
                _inputState = AudioInputState.Active;
                Volatile.Write(ref _status, _label + " ready");
            }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs args)
        {
            if (!_stop.IsCancellationRequested && ReferenceEquals(sender, _capture))
            {
                Interlocked.Exchange(ref _needsDevice, 1);
                _inputState = IsAccessDeniedError(args.Exception) ? AudioInputState.AccessDenied : AudioInputState.Disconnected;
                Volatile.Write(ref _peakLevel, 0f);
                Volatile.Write(ref _status, _inputState == AudioInputState.AccessDenied
                    ? "Microphone permission denied · recording muted"
                    : "Audio device disconnected · recording muted");
                if (args.Exception is { } error)
                    Trace.WriteLine(error.Message);
            }
        }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string deviceId)
        {
            if (flow == _defaultFlow && role == (flow == DataFlow.Render ? Role.Multimedia : Role.Console))
                Interlocked.Exchange(ref _needsDevice, 1);
        }
        public void OnDeviceAdded(string id) { }
        public void OnDeviceRemoved(string id) { }
        public void OnDeviceStateChanged(string id, DeviceState state) { }
        public void OnPropertyValueChanged(string id, PropertyKey key) { }

        private void Reconnect()
        {
            IWaveIn? replacement = null;
            try
            {
                replacement = _reopen!();
                if (!replacement.WaveFormat.Equals(_buffer.WaveFormat))
                    replacement.WaveFormat = _buffer.WaveFormat;
                replacement.DataAvailable += OnData;
                replacement.RecordingStopped += OnRecordingStopped;
                replacement.StartRecording();

                var previous = _capture;
                _capture = replacement;
                replacement = null;
                previous.DataAvailable -= OnData;
                previous.RecordingStopped -= OnRecordingStopped;
                try { previous.StopRecording(); }
                catch (Exception stopError) when (stopError is COMException or InvalidOperationException)
                { Trace.WriteLine(stopError.Message); }
                try { previous.Dispose(); }
                catch (Exception disposeError) when (disposeError is COMException or InvalidOperationException)
                { Trace.WriteLine(disposeError.Message); }

                _buffer.ClearBuffer();
                _inputState = _muted ? AudioInputState.Muted : AudioInputState.Active;
                Volatile.Write(ref _status, _muted ? _label + " muted" : _label + " ready");
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                if (replacement is not null)
                {
                    replacement.DataAvailable -= OnData;
                    replacement.RecordingStopped -= OnRecordingStopped;
                }
                _inputState = IsAccessDeniedError(error) ? AudioInputState.AccessDenied : AudioInputState.Disconnected;
                Volatile.Write(ref _peakLevel, 0f);
                Volatile.Write(ref _status, _inputState == AudioInputState.AccessDenied
                    ? "Microphone permission denied · recording muted"
                    : _label + " waiting to reconnect");
                Interlocked.Exchange(ref _needsDevice, 1);
                Trace.WriteLine(error.Message);
            }
            finally { replacement?.Dispose(); }
        }

        private void OnData(object? sender, WaveInEventArgs args)
        {
            if (!ReferenceEquals(sender, _capture))
                return;
            if (_muted)
            {
                Volatile.Write(ref _peakLevel, 0f);
                return;
            }
            var peak = ComputePeak(args.Buffer, args.BytesRecorded, _buffer.WaveFormat);
            var prev = Volatile.Read(ref _peakLevel);
            Volatile.Write(ref _peakLevel, peak > prev ? peak : prev * 0.72f);
            _buffer.AddSamples(args.Buffer, 0, args.BytesRecorded);
        }

        private static bool IsAccessDeniedError(Exception? error) =>
            error is UnauthorizedAccessException ||
            error is COMException com && (com.HResult == unchecked((int)0x80070005) || com.HResult == unchecked((int)0x8889000F));

        private static float ComputePeak(byte[] buffer, int bytesRecorded, WaveFormat format)
        {
            if (bytesRecorded <= 0)
                return 0f;
            float max = 0f;
            var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                format is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
            if (isFloat && format.BitsPerSample == 32)
            {
                for (var i = 0; i + 4 <= bytesRecorded; i += 4)
                {
                    var sample = MathF.Abs(BitConverter.ToSingle(buffer, i));
                    if (sample > max && float.IsFinite(sample)) max = sample;
                }
            }
            else if (format.BitsPerSample == 16)
            {
                for (var i = 0; i + 2 <= bytesRecorded; i += 2)
                {
                    var sample = MathF.Abs(BitConverter.ToInt16(buffer, i) / 32768f);
                    if (sample > max) max = sample;
                }
            }
            return Math.Clamp(max, 0f, 1f);
        }

        private async Task PumpAsync()
        {
            try
            {
                await _pipe.WaitForConnectionAsync(_stop.Token);
                // Discard any audio captured before the video encoder connected to prevent A/V drift.
                _buffer.ClearBuffer();
                try { _capture.StartRecording(); }
                catch (Exception error) when (error is COMException or InvalidOperationException or CaptureException or UnauthorizedAccessException)
                {
                    Interlocked.Exchange(ref _needsDevice, 1);
                    _inputState = IsAccessDeniedError(error) ? AudioInputState.AccessDenied : AudioInputState.Disconnected;
                    Volatile.Write(ref _peakLevel, 0f);
                    Volatile.Write(ref _status, _inputState == AudioInputState.AccessDenied
                        ? "Microphone permission denied · recording muted"
                        : "Audio device unavailable · recording muted");
                    Trace.WriteLine(error.Message);
                }
                var format = _buffer.WaveFormat;
                var clock = Stopwatch.StartNew();
                var samples = new byte[(format.SampleRate / 50 + 1) * format.BlockAlign];
                var maxCatchupSamples = (long)format.SampleRate / 2; // Cap burst after OS sleep/stall to 500 ms
                long written = 0;
                long nextReconnect = 0;
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
                while (await timer.WaitForNextTickAsync(_stop.Token))
                {
                    if (_reopen is not null && clock.ElapsedMilliseconds >= nextReconnect &&
                        Interlocked.Exchange(ref _needsDevice, 0) != 0)
                    {
                        Reconnect();
                        nextReconnect = clock.ElapsedMilliseconds + 3000;
                    }
                    var target = (long)(clock.Elapsed.TotalSeconds * format.SampleRate);
                    var pending = target - written;
                    if (pending > maxCatchupSamples)
                    {
                        written = target - maxCatchupSamples;
                        pending = maxCatchupSamples;
                    }
                    while (pending > 0)
                    {
                        var count = (int)Math.Min(pending, samples.Length / format.BlockAlign);
                        var bytes = count * format.BlockAlign;
                        _buffer.Read(samples, 0, bytes);
                        await _pipe.WriteAsync(samples.AsMemory(0, bytes), _stop.Token);
                        written += count;
                        pending -= count;
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (IOException) when (!_pipe.IsConnected || _stop.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or COMException or InvalidOperationException or TimeoutException)
            {
                if (!_stop.IsCancellationRequested)
                    _failure.TrySetException(new CaptureException("Could not start audio source. " + error.Message));
            }
            finally { _pipe.Dispose(); }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await _pump; }
            catch (Exception error) when (error is IOException or COMException or InvalidOperationException) { }
            finally
            {
                if (_endpoints is not null)
                {
                    if (_endpointsRegistered)
                        try { _endpoints.UnregisterEndpointNotificationCallback(this); }
                        catch (Exception unregisterError) when (unregisterError is COMException or InvalidOperationException)
                        { Trace.WriteLine(unregisterError.Message); }
                    _endpoints.Dispose();
                }
                _capture.DataAvailable -= OnData;
                _capture.RecordingStopped -= OnRecordingStopped;
                try { _capture.Dispose(); }
                catch (Exception disposeError) when (disposeError is COMException or InvalidOperationException)
                { Trace.WriteLine(disposeError.Message); }
                _stop.Dispose();
            }
        }
    }
}
