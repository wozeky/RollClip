# RollClip Liquid Glass lab

Run `pwsh ./tools/RollClip.LiquidGlass/run.ps1` with Windows x64, .NET 10, the Windows SDK (fxc), and the repository FFmpeg build on PATH. The project is standalone and excluded from the application build.

Each scene uses a deterministic four-second timeline at 60 samples per second. One D3D11 WARP device dispatches a linear backdrop, three weighted downsampling levels, two independent luminance estimates with ping-pong history, and one combined distance-field and optics shader. The output is an opaque SDR test composite. Grid text is behind glass and UI labels are drawn after readback. The stylized wave is procedural. Neither scene captures the desktop.

The timings include dispatch, copy to staging and blocking map. They exclude host pixel conversion, labels and encoding. These are software measurements, not physical GPU timings or game FPS. The scripted timeline is independent of execution speed. Hardware presentation, WPF interop, live input, nested clipping and idle scheduling remain outside this prototype.
