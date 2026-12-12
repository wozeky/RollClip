# Performance Benchmarks

Run the synthetic benchmark suite against a local FFmpeg binary and a fresh output directory:

```powershell
dotnet run -c Release --project tools/RollClip.Bench -- perf <ffmpeg-path> <new-empty-output-dir>
```

Results are written to `performance.json`. The suite measures read, load, and favorite-toggle timings across synthetic libraries of **100 / 1,000 / 5,000** clips. The recording probe generates synthetic `720p30` H.264 video with two distinct audio tones, saves the rolling replay buffer five times, and exports three 5-second share clips. Windows CI publishes the output in the `RollClip-performance` workflow artifact.

## Same-Machine Core Comparison

Environment: Debian 13, .NET 10.0.15, 9 logical CPUs. Baseline commit `8036490` and the sorted-view caching change were measured with the same benchmark harness using 40 warm reads per library size (re-reading an unchanged library). The process-wide allocation counter also includes the benchmark harness itself.

| Clips | Previous p95 | Cached p95 | Previous bytes/read | Cached bytes/read |
| ---: | ---: | ---: | ---: | ---: |
| 100 | 0.0397 ms | 0.0002 ms | 3,966 | 62 |
| 1,000 | 0.1415 ms | 0.0001 ms | 36,366 | 62 |
| 5,000 | 1.1296 ms | 0.0006 ms | 180,366 | 62 |

Across those two synthetic runs (~10-second FFmpeg sampling window), single-core normalized CPU usage measured **62.87%** and **62.76%**, with peak working set at **325.85 MiB** and **323.17 MiB**. Median replay save latency across five saves was **300 ms** and **253 ms**; median 5-second trimmed share export across three exports was **2,165 ms** and **2,237 ms**.

Synthetic CPU numbers do not measure hardware encoder efficiency; GPU utilization, in-game FPS, and frametime impact must be measured on the same physical Windows 11 machine with capture armed vs. disarmed.
