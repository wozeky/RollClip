# RollClip

[![Windows CI](https://github.com/wozeky/RollClip/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/windows.yml)
[![GitHub Release](https://img.shields.io/github/v/release/wozeky/RollClip?include_prereleases&color=111318)](https://github.com/wozeky/RollClip/releases)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-F04444.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-050507)
![Stack](https://img.shields.io/badge/.NET%2010-WPF%20%C2%B7%20FFmpeg-1c1f26)

**Anı yakala. Klibi kırp. Tek tıkla paylaş.**

**RollClip**, Windows 11 x64 için geliştirilmiş, **Obsidian Liquid Glass** arayüzlü, ücretsiz ve **GNU GPLv3** lisanslı açık kaynak oyun klipçisidir. Hesap açma, abonelik veya Electron yükü olmadan **F8** ile son oyun anlarını yerel MP4 olarak kaydeder; düzenler ve saniyeler içinde panoya ya da paylaşım bağlantısına hazırlar.

**[Canlı Web Sitesi](https://wozeky.github.io/RollClip/)** · **[v0.5.0 İndir](https://github.com/wozeky/RollClip/releases/tag/v0.5.0)** · **[Sürüm Geçmişi](CHANGELOG.md)** · **[Kayıt Mimarisi](docs/recording.md)** · **[Performans Ölçümleri](docs/performance.md)** · **[Güvenlik](SECURITY.md)**

---

![RollClip Obsidian Liquid Glass Ana Ekranı](docs/screenshots/home.png)

| Klip Arşivi | Klip Düzenleyici |
| :---: | :---: |
| ![RollClip Klip Arşivi](docs/screenshots/library.png) | ![RollClip Klip Düzenleyici](docs/screenshots/editor.png) |
| **Ayarlar** | **Yedekleme ve Depolama** |
| ![RollClip Ayarlar](docs/screenshots/settings.png) | ![RollClip Arşiv ve Depolama](docs/screenshots/archive.png) |

---

## Öne Çıkan Özellikler

- **Anlık Replay Tamponu (`F8` + 8 Ek Kısayol)**
  `15 / 30 / 60 / 120 / 180 sn` halka tamponu ile yalnızca kaydetmek istediğiniz anlar diske yazılır. Her biri `Ctrl` / `Shift` kombinasyonlu, bağımsız klip süreli en fazla 8 ek kısayol tanımlanabilir (`F6–F11` veya tuş kombinasyonu).
- **OBS Olmadan Donanım Hızlandırmalı Yakalama**
  Windows Graphics Capture (`WGC`), `GDI` ve tam ekran `DXGI` (`ddagrab`) destekler. **NVIDIA NVENC**, **AMD AMF** ve **Intel QSV** donanım kodlamalarını otomatik önceliklendirir; donanım kodlama açılamazsa yazılımsal Media Foundation (`720p30`) yedeğine geçer. Kalite profilleri: **Yüksek (`1080p60`)**, **Dengeli (`1080p30`)**, **Hafif (`720p30`)**.
- **Süreç Bazlı Oyun Sesi ve Ayrı Mikrofon İzi**
  Windows WASAPI *process loopback* ile yalnızca seçili oyunun ve alt süreçlerinin sesini yakalar; dilerseniz mikrofonu ayrı bir ikinci AAC ses izi olarak kaydedip dışa aktarım sırasında dahil edebilir veya kapatabilirsiniz.
- **Dahili Klip Düzenleyici ve Esnek Paylaşım**
  Zaman çizelgesi yer imleri, kare hassasiyetinde başlangıç/bitiş kırpma ve hedef boyut sınırları (**10 / 19 / 50 / 100 / 500 MB**). Tek tıkla panoya MP4 kopyalayın (`Ctrl+V`), Windows DPAPI ile şifrelenmiş sunucu kanal webhook'una gönderin ya da hesapsız **Litterbox**, **Gofile** veya **Catbox** bağlantısı üretin.
- **Native .NET 10 WPF · Obsidian Liquid Glass Arayüz**
  Sıfır tarayıcı çekirdeği, özel optik kırılma gölgelendiricisi (`LiquidGlassEffect`), metaball kontrol kümesi, kayıt ve arka planda otomatik duraklayan hareketli krom arka plan, isteğe bağlı arayüz sesleri ve Türkçe/İngilizce dil desteği.
- **Oyun Profilleri, Klasör İzleme ve Yerel Yedekleme**
  İşlem adına bağlı otomatik kayıt profilleri, harici kayıt klasörlerini (ör. ShadowPlay) otomatik izleme ve Google Drive ile eşitlenen klasöre içerik doğrulamalı arka plan yedekleme.

---

## Kurulum ve Hızlı Başlangıç

**Gereksinimler:** Windows 11 x64 (build 22000+). Yükleyici ve taşınabilir paket, sabitlenmiş ve SHA-256 ile doğrulanmış FFmpeg ile birlikte self-contained olarak gelir.

### 1. İndirin

- **[Windows Yükleyicisi (`RollClip-Setup-win-x64.exe`)](https://github.com/wozeky/RollClip/releases/download/v0.5.0/RollClip-Setup-win-x64.exe)** — Kullanıcı hesabına kurulum, Başlat menüsü kısayolu ve Türkçe/İngilizce sihirbaz.
- **[Taşınabilir Paket (`RollClip-win-x64.zip`)](https://github.com/wozeky/RollClip/releases/download/v0.5.0/RollClip-win-x64.zip)** — Arşivi çıkarıp doğrudan `RollClip.exe` dosyasını çalıştırın.

Bütünlük doğrulaması için sürüm sayfasındaki `.sha256` dosyalarıyla karşılaştırın:

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

### 2. İlk Klibinizi Alın

1. Oyunu açın ve üstteki kapsülden pencere listesini yenileyip oyun penceresini seçin.
2. Soldan replay süresini (`15–180 sn`) belirleyin ve **Kayıt** anahtarını açın.
3. Unutulmaz an yaşandığında **`F8`** tuşuna basın — klip yerel `Videolar\RollClip` klasörüne kaydedilir.
4. **Arşiv** sekmesinden veya düzenleyiciden tek tıkla **19 MB paylaşım dosyası** hazırlayıp sohbetlere `Ctrl+V` ile yapıştırın.

> **ClipBridge'den geçiş:** Eski uygulamayı sistem tepsisinden kapatıp RollClip'i çalıştırdığınızda mevcut arşiv yolları, ayarlar ve klipler otomatik olarak korunur.

---

## Kaynak Koddan Derleme

Geliştirme ve yerel derleme için **.NET 10 SDK** gerekir. Çekirdek kütüphane ve birim testleri Linux üzerinde de çalışır; masaüstü uygulaması Windows 11 hedefler.

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test RollClip.slnx -c Release --no-build
```

Canlı kayıt testi için paketlenmiş FFmpeg ikilisi `tools/Install-CaptureEngine.ps1` betiğiyle uygulama çıktısının altındaki `ffmpeg/` dizinine kurulur. Sentetik performans ve aktarım ölçümleri `tools/RollClip.Bench` ile çalıştırılır.

### Proje Yapısı

| Dizin | Açıklama |
| --- | --- |
| [`src/RollClip.App`](src/RollClip.App) | .NET 10 WPF masaüstü arayüzü, WASAPI/WGC/DXGI yakalama ve `LiquidGlassEffect` gölgelendiricisi |
| [`src/RollClip.Core`](src/RollClip.Core) | Replay tampon yönetimi, FFmpeg MP4 dışa aktarma, arşivleme, webhook ve yükleme kuyruğu |
| [`tests/RollClip.Tests`](tests/RollClip.Tests) | Çekirdek mantık, MP4 ayrıştırma, profil ve yükleme birim testleri |
| [`tools/`](tools) | FFmpeg kurulum betiği, sentetik benchmark (`RollClip.Bench`) ve krom arka plan üreticisi |
| [`packaging/`](packaging) | Inno Setup kullanıcı yükleyici betiği (`RollClip.iss`) |
| [`docs/`](docs) | Mimari belgeler, performans raporları, ekran görüntüleri ve [GitHub Pages](https://wozeky.github.io/RollClip/) kaynağı |
| [`promo-video/`](promo-video) | Remotion tabanlı 60 FPS dikey/yatay tanıtım videosu projesi |

---

## Katkıda Bulunma

Hata bildirimleri, arayüz iyileştirmeleri, donanım kodlama testleri ve yeni özellik katkıları her zaman memnuniyetle karşılanır!

1. Depoyu fork'layın ve yeni bir dal oluşturun (`git checkout -b feat/yeni-ozellik`).
2. Değişikliklerinizi yapıp `dotnet test RollClip.slnx` ile testlerin geçtiğini doğrulayın.
3. Görsel veya donanıma bağlı değişikliklerde Windows doğrulama notlarınızı ekleyin (ayrıntılar için [CONTRIBUTING.md](CONTRIBUTING.md) ve [doğrulama listesi](docs/release-validation.md)).
4. Açıklayıcı bir Pull Request gönderin.

---

## Lisans

Bu proje **GNU General Public License v3.0 (GPL-3.0)** ile lisanslanmıştır. Tam lisans metni için [LICENSE](LICENSE) dosyasına bakın.

Üçüncü taraf bileşen ve yazı tipi bildirimleri [`docs/licenses/`](docs/licenses/) dizininde korunmaktadır; paketle gelen FFmpeg ayrı bir yürütülebilir dosya olarak LGPL koşulları altında sunulur.
