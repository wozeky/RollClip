# Design reference / critique
Primary Apple references:
- Meet Liquid Glass, dynamics, shape/press/lens: https://developer.apple.com/videos/play/wwdc2025/219/?time=89
- Adaptivity: https://developer.apple.com/videos/play/wwdc2025/219/?time=360
- Usage and layering: https://developer.apple.com/videos/play/wwdc2025/219/?time=631
- Design system: https://developer.apple.com/videos/play/wwdc2025/356/
- AppKit: https://developer.apple.com/videos/play/wwdc2025/310/
- Materials: https://developer.apple.com/design/human-interface-guidelines/materials
- Controls, grouping and morph: https://developer.apple.com/documentation/SwiftUI/Applying-Liquid-Glass-to-custom-views
- Native control states reference: https://github.com/microsoft/WinUI-Gallery
- WPF implementation patterns: https://github.com/lepoco/wpfui ; https://github.com/dotnet/wpf ; https://github.com/Kinnara/ModernWpf
- Icon grammar: https://github.com/microsoft/fluentui-system-icons or https://github.com/lucide-icons/lucide

## Product-specific surfaces
Home: one dominant Record action and clear replay status/hotkey. Capture source and state visible without looking at numerous cards. Record, Save Replay, Share distinguish purpose; not every action must be glass.
Library: media thumbnails, list/grid, selection, search, sort and contextual actions. Retain video focus; avoid refracting entire text lists. Inspect Files and ScreenToGif. Empty library, missing media, folder load and sorting need equally good states.
Editor: keep timeline, thumbnail strip, playhead and trim handles legible/focusable; consistent scrub progress, keyboard frame moves, destructive actions distinguishable. Use ScreenToGif and LosslessCut for mental models; don't import GPL code.
Settings: progressively reveal resolution/FPS/bitrate/custom, native readable inputs, clear validation; preserve hardware warnings and no upscale constraints.

## 0–3 critique scale
0 missing/broken, 1 partial/inconsistent, 2 good with visible gaps, 3 matches explicitly chosen reference/intended functionality. Compare each of optical fidelity, hierarchy, typography, motion, accessibility, function and performance. A high total cannot outweigh recorder loss or an inaccessible control.

Use Apple material placement and behavior, not Apple logos, proprietary fonts or internal code. Use direct visual evidence for comparisons. Windows native behavior should remain intact.
