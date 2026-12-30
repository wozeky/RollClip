using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

/// <summary>
/// Read-only Xbox / XInput controller combo poller (zero input injection, anti-cheat safe).
/// Runs only when enabled and while replay or session capture is active.
/// </summary>
internal sealed class XInputMonitor : IDisposable
{
    private const uint ErrorSuccess = 0;
    private readonly DispatcherTimer _timer;
    private readonly GamepadComboDetector[] _detectors = new GamepadComboDetector[4];
    private readonly Action<GamepadAction> _onAction;
    private GamepadComboPreset? _preset;
    private bool _useFallbackDll;
    private bool _unavailable;
    private bool _running;

    public XInputMonitor(GamepadComboPreset preset, Action<GamepadAction> onAction)
    {
        _onAction = onAction;
        Configure(preset);
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _timer.Tick += OnTick;
    }

    public void Configure(GamepadComboPreset preset)
    {
        if (_preset == preset)
            return;
        _preset = preset;
        for (var i = 0; i < _detectors.Length; i++)
            _detectors[i] = new GamepadComboDetector(preset);
    }

    public void SetActive(bool active)
    {
        if (active == _running)
            return;
        _running = active;
        if (active && !_unavailable)
        {
            foreach (var detector in _detectors)
                detector.Reset();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            foreach (var detector in _detectors)
                detector.Reset();
        }
    }

    private void OnTick(object? sender, EventArgs args)
    {
        if (!_running || _unavailable)
            return;

        var nowMs = Environment.TickCount64;
        for (uint user = 0; user < 4; user++)
        {
            if (!TryGetState(user, out var state))
            {
                _detectors[user].Reset();
                continue;
            }

            var action = _detectors[user].Update((GamepadButtons)state.Gamepad.wButtons, nowMs);
            if (action != GamepadAction.None)
            {
                _onAction(action);
                return;
            }
        }
    }

    private bool TryGetState(uint userIndex, out XInputState state)
    {
        state = default;
        try
        {
            var status = _useFallbackDll
                ? XInputGetState910(userIndex, out state)
                : XInputGetState14(userIndex, out state);
            return status == ErrorSuccess;
        }
        catch (DllNotFoundException) when (!_useFallbackDll)
        {
            _useFallbackDll = true;
            try
            {
                return XInputGetState910(userIndex, out state) == ErrorSuccess;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                _unavailable = true;
                _timer.Stop();
                Trace.WriteLine("XInput unavailable: " + error.Message);
                return false;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            _unavailable = true;
            _timer.Stop();
            Trace.WriteLine("XInput unavailable: " + error.Message);
            return false;
        }
    }

    public void Dispose()
    {
        SetActive(false);
        _timer.Tick -= OnTick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);
}
