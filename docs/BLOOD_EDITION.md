# RollClip Blood Edition (`experimental/blood-edition`)

Bu dal, RollClip'in çekirdek iş mantığını mümkün olan en geniş kapsamda **Blood `0.0.28`** native C11 paylaşımlı kütüphanesine (`rollclip_blood.dll` / `librollclip_blood.so`) taşır. WPF arayüzü ve Windows COM/WASAPI/D3D yüzeyi şimdilik C# tarafında kalır; ancak kayıt motoru kuralları, RAM replay tamponu, MPEG-TS ayrıştırma, ses dalga formu, klip zaman çizelgesi/dışa aktarma/birleştirme kuralları, MP4 ayrıştırıcı, oturum kurtarma tarayıcısı ve atomik metadata yönetimi **varsayılan olarak doğrudan Blood üzerinden çalışır**.

> [!WARNING]
> **Blood `0.0.28` pre-alpha durumundadır** (`x86_64-pc-windows-msvc` deneysel hedeftir). Bu nedenle C# yedek (fallback) yolu `BloodEngine.IsActive` kontrolüyle bilinçli olarak korunmuştur (`ROLLCLIP_DISABLE_BLOOD=1` veya native kütüphane yoksa devreye girer). Gerçek çalışma zamanı durumu `ReplayDiagnostics` raporunda `Core engine: Blood Native Core (ABI v1)` veya `C# Managed Fallback` olarak görünür.

## Mimari Genel Bakış

```text
RollClip.App (C# / WPF / Windows 11 x64)
  ├── UI, Tray, Hotkey, LiquidGlassEffect (D3D HLSL), RecycleBin (COM), NAudio/WASAPI (COM)
  └── RollClip.Core (C# köprüsü)
        ├── BloodEngine.cs  ── ABI v1 doğrulaması, trap durumu, PoolTasks & FFmpeg probe
        ├── BloodNative.cs  ── Zero-copy safe P/Invoke (ref T + nuint, <AllowUnsafeBlocks> yok)
        └── [Varsayılan: Blood] ── rollclip_blood.dll (win-x64) / librollclip_blood.so (linux-x64)
              ├── ram_store.blood            (PooledBlockAllocator + RefCounted Pin + Atomik Flush)
              ├── mpegts.blood               (PAT/PMT, RAI, H.264/HEVC/MPEG-2 NAL, 33-bit PTS)
              ├── waveform.blood             (ComputeEnvelope, DetectSpikes, StreamingAccumulator)
              ├── policy_recording.blood     (ReplayBufferPlanner, Basınç Analizi, RecordingFormat, CapturePipeline)
              ├── mp4.blood                  (ISO-BMFF süre/ses/frame timing/fMP4 kurtarma/keyframe)
              ├── timeline_export_merge.blood(ClipTimeline, ClipExport, ClipMerge)
              ├── store_session.blood        (Atomik JSON, KV store, SessionRecorder progress, FFmpeg probe)
              └── handles.blood              (ABI v1, strict UTF-8, PoolTasks paralel checksum)
```

## Taşınan vs C# Kalan Bileşenler

| Bileşen | Çalışma Yeri | C# Fallback Durumu | Notlar |
| --- | --- | --- | --- |
| `RamSegmentStore` & `PooledBlockAllocator` | **Blood** (`ram_store.blood`) | `BloodEngine.IsActive == false` ise C# | `std.hot` + `std.sync.Shared<Mutex<RamStoreState>>`, zero-unsafe, ref-counted pinler, budget shrink, `std.sys.Fs.write_atomic` |
| `MpegTsSegmenter` | **Blood** (`mpegts.blood`) | `BloodEngine.IsActive == false` ise C# | `RamSegmentStore`'a paylaşılan mutex ile doğrudan bağlı; PAT/PMT önbelleği, 33-bit PTS unwrap, H.264/HEVC/MPEG-2 |
| `AudioWaveform` | **Blood** (`waveform.blood`) | `BloodEngine.IsActive == false` ise C# | `ComputeEnvelope`, `DetectSpikes` (median + MAD), `StreamingAccumulator` (4096 slot + odd-byte s16le carry) |
| `ReplayBufferPlanner` & bellek basıncı | **Blood** (`policy_recording.blood`) | `BloodEngine.IsActive == false` ise C# | `ReplayRecorder.EvaluateMemoryPressure` dahil `rcb_policy_eval_pressure` kullanır |
| `RecordingFormat` & `CapturePipeline` | **Blood** (`policy_recording.blood`) | `BloodEngine.IsActive == false` ise C# | Çözünürlük/bitrate çözümleme, WGC/DXGI/GDI attempt JSON üretimi, GPU/encoder hata sınıflandırması |
| `ClipTimeline`, `ClipExport`, `ClipMerge` | **Blood** (`timeline_export_merge.blood`) | `BloodEngine.IsActive == false` ise C# | Çoklu kesim aralık cebiri, bookmark eşleme, paylaşım/bitrate bütçesi, FFmpeg filtreleri, stream-copy uyumluluk kontrolü |
| `Mp4` & `Mp4FrameTiming` & fMP4 kurtarma | **Blood** (`mp4.blood`) | `BloodEngine.IsActive == false` ise C# | `ReadDuration`, `CountAudioTracks`, `Mp4FrameTiming.Read`, `IsRecoverableFragmentedMp4`, `NearestAlignedKeyframe`. (`ReadVideoInfo` / `ReadMediaProfile` şimdilik C#) |
| `ClipStore` (`AtomicJson.Write`) & KV | **Blood** (`store_session.blood`) | `BloodEngine.IsActive == false` ise C# | `std.sys.Fs.write_atomic`, `read_regular_bounded_nofollow`, thread-safe KV store (`rcb_clipstore_*`) |
| `SessionRecorder` ilerleme ve fMP4 kontrolü | **Blood** (`store_session.blood`) | `BloodEngine.IsActive == false` ise C# | `OverallFraction`, `rcb_session_parse_progress_us` ve fMP4 tarayıcı |
| Çok iş parçacıklı işlemler & FFmpeg probe | **Blood** (`handles.blood`, `store_session.blood`) | Yok (opsiyonel API) | `std.tasks.PoolTasks` paralel `par_map`, `std.sys.Process.run` ile native FFmpeg sürüm kontrolü |
| `ReplayRecorder` orkestrasyon & FFmpeg süreç yönetimi | **C#** (Blood çekirdeklerini çağırır) | N/A | Async stdin/stdout pipe, `SemaphoreSlim`, disk fallback koordinasyonu, `WriteSegmentFileAsync` içinde Blood atomik flush |
| `ProcessLoopbackCapture`, `RawAudioClient`, `RecycleBin`, `LiquidGlassEffect` | **C#** | N/A | Doğrudan Windows COM/WASAPI/Shell/Direct3D HLSL API'lerine bağımlı |
| WPF arayüzü (`RollClip.App`) | **C#** | N/A | Kullanıcı isteği doğrultusunda korundu |

## Blood `0.0.28` Teknik Araştırma Bulguları (Windows, FFI, D3D/DXGI/COM, FFmpeg)

- **Windows x64 (`x86_64-pc-windows-msvc`)**: Deneysel ancak native `lld-link.exe` + UCRT kullanır (MinGW veya POSIX katmanı yoktur). Clang 16+, VS Build Tools ve Windows SDK gerekir.
- **CDylib & C11 ABI**: `blood build rollclip_blood --emit cdylib --emit-header ... --release` komutu `.dll`/`.so`, `.lib` ve C11 başlık dosyası üretir. Çok iş parçacıklı Win32 `CreateThread` çağrıları ve thread-başına trap izolasyonu (`blood_last_trap_code`, `blood_last_trap_msg`, `blood_cdylib_last_trap`) desteklenir; trap durumunda süreç çökmez, export `0` döndürür.
- **Thread-Safe Handle Modeli**: Blood'un kendi `pkg/watch/cabi/ffi.blood` kalıbı kullanıldı: `std.sync.Shared<std.sync.Mutex<T>>` değerleri `std.hot.try_box_new_shared_with_key` içinde saklanır; kapatırken `try_box_into_inner` ile lineer kaynak tüketilir.
- **Direct3D / DXGI / COM / WPF Sınırları**: RollClip zaten video yakalama için FFmpeg (`gfxcapture` WGC, `ddagrab` DXGI, `gdigrab`, `h264_nvenc`/`amf`/`qsv`/`mf`, `scale_d3d11`, `scale_qsv`) sürüyor. Bu yüzden Blood tarafında ek bir COM/Direct3D sarmalayıcı yazmak yerine yakalama hattı planlaması ve MPEG-TS/RAM/ses/MP4/export mantığını Blood'a taşımak hem daha güvenli hem daha hızlıdır. Blood'un `pkg/ui/win/` (Direct3D 12 / DirectWrite) katmanı pre-alpha olduğu için WPF arayüzü korunmuştur.
- **Pre-alpha Engelleri & Çözümleri**:
  - `std.hot.try_box_drop` lineer `Shared<Mutex<T>>` kabul etmiyor → `try_box_into_inner` kullanıldı.
  - `Shared.with_mutex` dışarıdaki `mut` yerel değişkenleri yakalamaya izin vermiyor → kilitten sahip olunan kopya döndürülüp dışarıda kopyalandı.
  - `std.json.Cursor.array_len()` mevcut değil → `next_elem()` üzerinden `json_array_len` yazıldı.
  - `Mp4.ReadVideoInfo` / `Mp4.ReadMediaProfile` içindeki SHA-256 codec config hash hesaplaması ve tam `avcC`/`hvcC`/`esds` ayrıştırıcısı şimdilik C# tarafında bırakıldı.
  - Windows `std.sys.Fs.write_atomic` bir hedef dosya başka bir işlem tarafından okunurken yeniden adlandırma hatası verirse `WriteSegmentFileAsync` otomatik olarak yönetilen `FileStream` yoluna düşer.

## Derleme ve Doğrulama

### Linux
```bash
./tools/build-blood-core.sh
dotnet build RollClip.slnx -c Release
VSTEST_DISABLE_ARTIFACTS_DIRECTORY_VERIFICATION=1 dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build
```

### Windows x64 (PowerShell 7)
```powershell
pwsh -File ./tools/Build-BloodCore.ps1
dotnet build RollClip.slnx -c Release
dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build
```

### Blood'u Devre Dışı Bırakma (Teşhis / Fallback Testi)
```bash
ROLLCLIP_DISABLE_BLOOD=1 RollClip.exe
```
