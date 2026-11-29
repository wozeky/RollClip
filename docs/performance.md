# Performans ölçümü

```powershell
dotnet run -c Release --project tools/RollClip.Bench -- perf <ffmpeg-yolu> <yeni-boş-çıktı-klasörü>
```

Rapor performance.json dosyasına yazılır. Deney, 100 / 1.000 / 5.000 öğeli sentetik arşivlerde okuma, yükleme ve favori değişikliği ölçer. Kayıt deneyi yazılım H.264 ile 720p30 video ve iki farklı ses sinyali üretir. Beş kez tamponu kaydeder, ardından üç adet beş saniyelik paylaşım kopyası hazırlar. Windows CI raporu RollClip-performance artefaktındadır.

## Aynı makinede çekirdek karşılaştırması

Debian 13, .NET 10.0.15, 9 mantıksal işlemci. 8036490 ve sıralama önbelleğini ekleyen değişiklik aynı ölçüm koduyla, ısınma sonrası her boyutta 40 okuma yapılarak karşılaştırıldı. Ölçülen işlem aynı arşivin değişiklik olmadan yeniden okunmasıdır. Süreç genelindeki tahsis sayacı ölçüm aracının kendi maliyetini de içerir.

| Klip | Önceki p95 | Önbellekli p95 | Önceki bayt/okuma | Önbellekli bayt/okuma |
| ---: | ---: | ---: | ---: | ---: |
| 100 | 0,0397 ms | 0,0002 ms | 3.966 | 62 |
| 1.000 | 0,1415 ms | 0,0001 ms | 36.366 | 62 |
| 5.000 | 1,1296 ms | 0,0006 ms | 180.366 | 62 |

Aynı iki sentetik koşuda FFmpeg'in yaklaşık 10 saniyelik örneklemesinde tek çekirdeğe göre CPU %62,87 ve %62,76, tepe çalışma kümesi 325,85 ve 323,17 MiB çıktı. Beş kaydın ortanca süresi 300 ve 253 ms, üç kesit dışa aktarımının ortancası 2.165 ve 2.237 ms idi. Tek çift koşudan kodlayıcı hızlanması çıkarılamaz. GPU kullanımı, oyun FPS’si ve frametime için aynı fiziksel bilgisayarda oyun açık/kapalı karşılaştırması gerekir.
