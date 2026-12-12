# Product Comparison & Windows Validation Scope

*Reviewed November 29, 2026.* Product documentation reflects advertised features while community reports highlight real-world pain points; competitor resource usage was not benchmarked on identical hardware.

| Product | Reviewed User Workflow | RollClip Design Decision |
| --- | --- | --- |
| [Medal](https://support.medal.tv/support/solutions/articles/48000922091-my-clips-don-t-have-sound-) | Full-system or per-app audio capture and track editing | Keep process-tree game audio isolation; never silently fall back to full system audio. |
| [Segra](https://github.com/Segergren/Segra) | Per-game profiles, separate audio tracks, replay buffer, and storage quotas | Default blank profile labels to the process name; verify archive copies before deleting local clips. |
| [RePlays](https://github.com/lulzsun/RePlays) | Unified game recording and clip management | Expose original MP4 copy and size-targeted share exports directly in the library. |
| [Vice](https://github.com/voltek-laruelle/vice-dev) | Hotkey replay, editing, and sharing on Linux | Deliver the same low-friction workflow on Windows 11 with `F8` and native clipboard copy; Linux capture is out of scope. |
| [Outplayed](https://support.overwolf.com/support/solutions/articles/9000284664-what-is-outplayed-) | Event-based capture and automatic storage management | Protect favorites and unverified backups during quota cleanup; third-party game event hooks are intentionally omitted. |
| [SteelSeries Moments](https://support.steelseries.com/hc/en-us/articles/360060558211-How-does-Moments-Capture-Work) | Separate window vs. desktop capture scopes | Reuse the same target game and profile on auto-recovery; require explicit confirmation for full-desktop DXGI capture. |
| [NVIDIA App](https://www.nvidia.com/en-eu/geforce/news/nvidia-app-download-and-features/) | Hotkey recording, Instant Replay, and hardware encoding | Never re-encode on the `F8` replay save path; keep size-limited re-encoding opt-in at share/export time. |

Community reports of audio splitting failures in competing clippers (for example, [this Medal thread](https://www.reddit.com/r/MedalTV/comments/1rjuoc4/splitting_audio_lost_discord_audio_aswell/)) informed RollClip's audio test scenarios, though individual posts are not failure-rate measurements.

## Capture & Audio Boundaries

Windows WASAPI process loopback can target a specific process and its child process tree. RollClip's **Game audio** mode uses this inclusion mode (see the [Microsoft Application Loopback sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)). System-wide exclusion of only a voice app (such as excluding Discord while keeping everything else) would be a separate feature requiring dedicated multi-process tree and privacy validation.

The installer requires **Windows 11 x64 (build 22000+)**; Windows 10 is not claimed as supported. GitHub's hosted Windows Server 2025 runners provide partial desktop/WPF coverage, but real-world validation still requires physical Windows 11 hardware for Vanguard/anti-cheat games, resolution changes, fullscreen/windowed transitions, physical headset/mic hot-plugging, multi-monitor setups, and long-session A/V drift checks.
