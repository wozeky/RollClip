# Glass · 22 saniyelik dikey film

[Telefon adımları ve kurulum](../README.md) · [Remotion ve shader kaynakları](../SKILLS-3D.md) · [Kamera, Blender ve ses](../SKILLS-CRAFT.md)

## Düzenleme

- `copy.json` metinleri İngilizce ve Inter Bold Latin alt kümesiyle dizilir. Anahtarları koru. Kısa başlıklar kullan. Sürüm değişince `one` ile `release` alanlarını birlikte güncelle. `seconds` ve `one` alanları en çok beş karakterlik kabartmalardır.
- `sequence.hpp` içindeki zamanlar 30 Hz referans karesi cinsindendir. Örneğin 83. kare 2,767. saniyeye ve tam çıktının 166. karesine denk gelir. Panel konumları ve odak uzunluğu ekran genişliği biriminde, dönüşler radyandır. Perspektif kamera ışınları panel düzlemleri ve yuvarlatılmış harf hacimleriyle kesişir.
- `landscape.hpp` tepe profillerini, paralaksı, güneşi, damlaları ve renk geçişlerini hesaplar. `material.hpp` cam kenarını, ekran uzayında kırılmayı, yansımayı ve SDF üzerinden yazı derinliğini hesaplar. Ana film C++17 ve OpenMP ile CPU üzerinde hesaplanır. FFmpeg çıkışa 48 kHz stereo ses ekler.
- `prepare.py` repodaki beş ekran görüntüsünü ve RollClip.ico dosyasını okur. Arayüz güncellenirse kırpım koordinatlarını ve editörün önizleme alanını kontrol et. Kütüphane test desenleri ve editörün boş alanı `track.hpp` içinde üretilen yarış sahnesiyle doldurulur. Yeşil F8, ilerleme ve yazılar reklam kompozitidir. Gerçek oyun performansını ölçmez.
- `score.py` özgün müzik, geçişler, mekanik tuş ve kayıt bildirimlerini sentezler. Dış müzik, API anahtarı veya ücretli render servisi gerekmez. Referans video ve sesi dağıtıma dahil değildir.
- `verify.py` videoyu çözüp tüm kareleri ve stereo sesi denetler. `../check-output.py` paketlemeden önce akış, süre ve kare hızını doğrular. Üretilen cache ve output klasörleri Git dışında kalır.

## F8 modelini değiştirme

`assets/keycap.webp` Blender Cycles çıktısıdır. Filmin tamamını yeniden üretmek için Blender gerekmez. Tuşu düzenlemek için Blender 4.3 ve ImageMagick ile bu klasörde çalıştır.

```bash
mkdir -p cache
blender -b --factory-startup --python-exit-code 1 -P keycap.py
convert cache/keycap.png -resize 540 -quality 94 assets/keycap.webp
bash build.sh preview
```

`cache/keycap.blend` paketlenmiş yazı tipini, üç stüdyo ışığını, kamera ve tuş katmanlarını içerir. Bu dosyayı elle düzenlediysen Python betiğini tekrar çalıştırmadan önce farklı adla kaydet. Betik sahneyi baştan üretir.
