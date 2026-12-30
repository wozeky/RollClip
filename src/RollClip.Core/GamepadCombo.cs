namespace RollClip.Core;

[Flags]
public enum GamepadButtons : ushort
{
    None = 0,
    DpadUp = 0x0001,
    DpadDown = 0x0002,
    DpadLeft = 0x0004,
    DpadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000
}

public enum GamepadAction
{
    None,
    SaveClip,
    DropMarker,
    TakeScreenshot
}

public enum GamepadComboPreset
{
    /// <summary>Hold View + Menu (Back + Start) for 450 ms to save clip; LB + RB + Back for marker.</summary>
    ViewAndMenu = 0,
    /// <summary>Hold LB + RB + Start for 450 ms to save clip; LB + RB + Back for marker.</summary>
    BumpersAndMenu = 1,
    /// <summary>Hold L3 + R3 (both stick clicks) for 500 ms to save clip; LB + RB + Back for marker.</summary>
    BothSticks = 2
}

/// <summary>
/// Pure, deterministic hold-timer state machine for read-only XInput controller combos.
/// Triggers each action at most once per hold and requires release before re-arming.
/// </summary>
public sealed class GamepadComboDetector
{
    private readonly GamepadButtons _saveMask;
    private readonly GamepadButtons _markerMask;
    private readonly GamepadButtons _screenshotMask;
    private readonly long _holdMs;
    private GamepadAction _pendingAction;
    private long _holdStartMs;
    private bool _latched;

    public GamepadComboDetector(GamepadComboPreset preset = GamepadComboPreset.ViewAndMenu, long holdMs = 450)
    {
        _holdMs = Math.Clamp(holdMs, 150, 2000);
        (_saveMask, _markerMask, _screenshotMask) = preset switch
        {
            GamepadComboPreset.BumpersAndMenu => (
                GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Start,
                GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Back,
                GamepadButtons.LeftThumb | GamepadButtons.RightThumb),
            GamepadComboPreset.BothSticks => (
                GamepadButtons.LeftThumb | GamepadButtons.RightThumb,
                GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Back,
                GamepadButtons.Back | GamepadButtons.Start),
            _ => (
                GamepadButtons.Back | GamepadButtons.Start,
                GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Back,
                GamepadButtons.LeftThumb | GamepadButtons.RightThumb)
        };
    }

    public GamepadAction Update(GamepadButtons buttons, long nowMs)
    {
        var matched = Match(buttons);
        if (matched == GamepadAction.None)
        {
            _pendingAction = GamepadAction.None;
            _latched = false;
            return GamepadAction.None;
        }

        if (_latched)
            return GamepadAction.None;

        if (_pendingAction != matched)
        {
            _pendingAction = matched;
            _holdStartMs = nowMs;
            return GamepadAction.None;
        }

        if (nowMs < _holdStartMs)
        {
            _holdStartMs = nowMs;
            return GamepadAction.None;
        }

        if (nowMs - _holdStartMs >= _holdMs)
        {
            _latched = true;
            return matched;
        }

        return GamepadAction.None;
    }

    public void Reset()
    {
        _pendingAction = GamepadAction.None;
        _holdStartMs = 0;
        _latched = false;
    }

    private GamepadAction Match(GamepadButtons buttons)
    {
        // Evaluate more specific (3-button) combos before 2-button combos so subsets don't shadow supersets.
        if (HasAll(buttons, _markerMask))
            return GamepadAction.DropMarker;
        if (HasAll(buttons, _saveMask))
            return GamepadAction.SaveClip;
        if (HasAll(buttons, _screenshotMask))
            return GamepadAction.TakeScreenshot;
        return GamepadAction.None;
    }

    private static bool HasAll(GamepadButtons pressed, GamepadButtons required) =>
        required != GamepadButtons.None && (pressed & required) == required;

    public static string DescribePreset(GamepadComboPreset preset, bool english) => preset switch
    {
        GamepadComboPreset.BumpersAndMenu => english
            ? "LB + RB + Menu (clip) · LB + RB + View (marker)"
            : "LB + RB + Menü (klip) · LB + RB + Görünüm (işaret)",
        GamepadComboPreset.BothSticks => english
            ? "L3 + R3 (clip) · LB + RB + View (marker)"
            : "L3 + R3 (klip) · LB + RB + Görünüm (işaret)",
        _ => english
            ? "View + Menu (clip) · LB + RB + View (marker)"
            : "Görünüm + Menü (klip) · LB + RB + Görünüm (işaret)"
    };
}
