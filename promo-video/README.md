# RollClip tanıtım videoları

[Telefondan video oluştur](https://github.com/wozeky/RollClip/actions/workflows/render-promo.yml)

## Android’den çalıştırma

1. Bağlantıyı telefonunun tarayıcısında aç. Repoya yazma yetkisi olan GitHub hesabınla giriş yap.
2. **Run workflow** menüsünde güncel kodun bulunduğu dalı seç. İlk deneme için **Glass-preview** seçili kalsın. **Run workflow** düğmesine bas.
3. Çalışmayı aç. Yeşil onay gelince **Summary → RollClip · Videoyu indir (ZIP)** bağlantısına dokun. **Artifacts** bölümünden de indirebilirsin.
4. ZIP’i açıp MP4’ü sesli izle. Logo, F8 basışı ve son kartı kontrol et. Onayladığın aynı dalda **Glass-master** ile tam çözünürlüklü videoyu üret.

GitHub uygulamasında menü görünmezse tarayıcıdan masaüstü sitesini aç. Yeni seçeneklerin görünmesi için iş akışı dosyasının varsayılan dala eklenmiş olması gerekir. Render GitHub’ın Linux makinesinde gerçekleşir. Telefonunu açık tutman gerekmez. Özel repolarda Actions dakikalarını ve depolama kotasını kontrol et.

| Seçenek | Görüntü | Süre | ZIP içindeki film |
| --- | --- | --- | --- |
| `Glass-preview` | 432 × 768 · 30 fps | 22 sn | `preview.mp4` |
| `Glass-master` | 1080 × 1920 · 60 fps | 22 sn | `RollClip-Glass.mp4` |
| `RollClipVertical` | 1080 × 1920 · 60 fps | 15 sn | `rollclip-vertical.mp4` |
| `RollClipLandscape` | 1920 × 1080 · 60 fps | 15 sn | `rollclip-landscape.mp4` |
| `both` | İki Remotion formatı | 15 sn × 2 | Dikey ve yatay Remotion videoları |

Glass çıktılarında `frames.jpg` iki saniyede bir örneklenen kareleri, `quality.txt` doğrulanan video bilgilerini gösterir. İş akışı H.264, piksel biçimi, boyut, süre, kare sayısı ve kare hızını denetler. Glass filmlerinde ayrıca tam uzunlukta 48 kHz stereo AAC gerekir. Üretim betiği sessiz sesi, aşırı seviyeleri, siyah kareleri ve art arda yinelenen kareleri de tarar. Glass arşivleri 14 gün, `rollclip-promo-videos` arşivi 30 gün saklanır. Aynı dalda aynı seçeneği yeniden başlatırsan devam eden eşdeğer çalışma iptal olur.

## Düzenleme ve yerel render

Glass filminde planları ve kamera hareketlerini `glass/sequence.hpp`, yazıları [glass/copy.json](glass/copy.json), müziği ve efektleri `glass/score.py` üzerinden düzenle. Telefondan kaynak dosyayı GitHub’da açıp kalem simgesiyle değişiklik yapabilirsin. Metin değiştirirken JSON anahtarlarını koru. Örneğin `line` alanında sloganı güncelleyebilirsin. Yeni bir dalda çalışıp **Run workflow** menüsünden bu dalı seçerek değişikliği dene.

Linux veya WSL üzerinde Bash, g++, Python 3.12 ve FFmpeg gerekir. Aşağıdaki komutları `promo-video/` dizininde çalıştır.

```bash
python3 -m venv .venv
source .venv/bin/activate
python -m pip install -r glass/requirements.txt
npm run glass:preview
npm run glass:master
python check-output.py Glass-master glass/output/RollClip-Glass.mp4
```

Node kurulu değilse aynı işlemleri `bash glass/build.sh preview` ve `bash glass/build.sh` ile yapabilirsin.

## Remotion Studio

15 saniyelik Obsidian Liquid Glass filmlerinin metinleri, renkleri ve zamanlaması `src/config.ts` dosyasında, ekran görüntüleri `public/screenshots/` klasöründedir. Node.js 22 ile `promo-video/` içinde çalıştır.

```bash
npm ci
npm run typecheck
npm run dev
npm run render:vertical
npm run render:landscape
npm run render:all
```

Çıktılar `out/` klasörüne yazılır. Tanıtım projesini, uygulama ikonunu, dokümantasyondaki ekran görüntülerini veya render iş akışını değiştiren PR’larda Glass önizlemesi ve iki Remotion formatı otomatik sınanır.

### Glass kare inceleme

Önizlemeyi oluşturduktan sonra `npm run glass:review` ile Remotion Studio'da **GlassReview** kompozisyonunu aç. Kare sayacı 60 fps zaman tabanında çalışır. **guides** çerçeveyi ve plan adını kapatır. **master** seçeneğini tam render aldıktan sonra aç. Bu kontrol katmanları üretilen MP4'e basılmaz.

[Kaynak proje ve F8 modeli](glass/README.md) · [Üç boyutlu sahne ve shader incelemesi](SKILLS-3D.md) · [Kamera, hareket ve ses incelemesi](SKILLS-CRAFT.md)
