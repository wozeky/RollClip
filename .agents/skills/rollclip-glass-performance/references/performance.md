# Native rendering, interop and measurement
Official:
- https://learn.microsoft.com/en-us/dotnet/api/system.windows.interop.d3dimage
- https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/wpf-and-direct3d9-interoperation
- https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/performance-considerations-for-direct3d9-and-wpf-interoperability
- https://learn.microsoft.com/en-us/dotnet/api/system.windows.interop.d3dimage.lock
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11device-opensharedresource
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_resource_misc_flag
- https://learn.microsoft.com/en-us/windows/win32/directcomp/architecture-and-components
- https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/ui/using-the-visual-layer-with-wpf
- https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/visual-layer-in-desktop-apps
- https://learn.microsoft.com/en-us/windows/win32/directcomp/bitmap-surfaces
- https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api
- https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutputduplication-getframedirtyrects
- https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/graphics-rendering-tiers
- https://learn.microsoft.com/en-us/windows/win32/direct3darticles/directx-warp
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_query
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ns-d3d11-d3d11_query_data_timestamp_disjoint
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11devicecontext-getdata
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_async_getdata_flag
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11devicecontext-flush
- https://learn.microsoft.com/en-us/windows/win32/api/d3d11sdklayers/nf-d3d11sdklayers-id3d11debug-reportlivedeviceobjects
- https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/nf-dxgi1_4-idxgiadapter3-queryvideomemoryinfo
- https://learn.microsoft.com/en-us/windows-hardware/drivers/display/using-gpuview

Tools/samples: https://github.com/amerkoleci/Vortice.Windows (MIT), https://github.com/amerkoleci/Vortice.Windows.Samples/blob/main/src/Vortice.Framework/D3D11Application.cs, https://github.com/microsoft/WPFDXInterop (archived; inspect as reference only), https://github.com/microsoft/Windows.UI.Composition-Win32-Samples, https://github.com/GameTechDev/PresentMon, https://github.com/baldurk/renderdoc (offline shader inspection; not protected multiplayer).

## Lifecycle details
D3DImage is D3D9-backed; bridge via supported D3D9Ex shared texture with matching adapter and supported resource format. Legacy sharing and keyed mutex are distinct contracts. Check sample count, mip levels, usage and lifetime; only flush/sync as required. TryLock and coalesce dirty rects, don't hold UI lock waiting for GPU. Handle IsFrontBufferAvailableChanged; detach surface and recover device/resources in correct order. Rendering subscription removed after settling, not simply early-returning each vsync. DirectComposition may help composition but does not magically provide arbitrary WPF pixels for sampling. Do not add independent desktop duplication just for backdrop. On capture API lost, reinitialize existing pipeline, preserving recording/replay behavior.

Timestamp queries: begin disjoint, begin/end timestamps with no synchronous read waiting; poll later with DONOTFLUSH, reject disjoint samples, convert using frequency. Keep shader duration, CPU scheduling, UI present cadence, video FPS separate. Log debug object counts before/after 100 resize/preset cycles, record VM and physical GPU evidence distinctly.

## Benchmark report
Baseline experimental preset off vs on, same scene and recording workload. Warm 5 repeats each in paired order, track median and tail frametimes with raw CSV. Report game FPS, 1% lows, p95/p99 and variability, CPU/GPU engines, dropped capture frames/audio/video sync, UI cadence, clip-save latency and VRAM/RAM. Test no recording, replay armed, actual recording and export. Record 1080/1440/4k, 100/150/200% DPI, monitor mixed scaling, fullscreen/borderless, Alt+Tab, lock/unlock, minimize, resize/drag, high-motion backdrop, stress 1h. Any target threshold is proposed, not measured. Physical RTX 4060 + Ryzen 5600 remains unknown without data.
