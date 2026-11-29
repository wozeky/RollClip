# Ürün karşılaştırması ve Windows doğrulaması

29 Kasım 2026. Ürün belgeleri özellikleri, kullanıcı tartışmaları saha deneyimini gösterir. Rakiplerin aynı donanımda kaynak tüketimi ölçülmedi.

| Ürün | İncelenen kullanıcı akışı | RollClip kararı |
| --- | --- | --- |
| [Medal](https://support.medal.tv/support/solutions/articles/48000922091-my-clips-don-t-have-sound-) | Bütün sistem veya seçilen uygulamaları kaydetme, ses izlerini düzenleme | Oyunun süreç ağacını hedefleyen sesi koru. Sistem sesine sessizce geçme. |
| [Segra](https://github.com/Segergren/Segra) | Oyun başına profil, ayrı ses izleri, replay ve kota | Profil etiketi boşsa işlem adını kullan. Yedek doğrulamasını yerel silmeden önce yap. |
| [RePlays](https://github.com/lulzsun/RePlays) | Oyun kayıtlarını ve klipleri aynı yerde yönetme | Galeride orijinali kopyalama ve boyut sınırlı dosya hazırlamayı doğrudan erişilebilir yap. |
| [Vice](https://github.com/voltek-laruelle/vice-dev) | Linux’ta kısayolla replay, düzenleme ve paylaşma | Benzer kullanıcı akışını Windows’ta F8 ve yerel pano ile sun. Linux yakalama altyapısı bu sürümün dışında. |
| [Outplayed](https://support.overwolf.com/support/solutions/articles/9000284664-what-is-outplayed-) | Olay bazlı yakalama ve otomatik depolama yönetimi | Favorileri ve doğrulanmamış yedekleri koru. Oyun olayı algılama entegrasyonu eklenmedi. |
| [SteelSeries Moments](https://support.steelseries.com/hc/en-us/articles/360060558211-How-does-Moments-Capture-Work) | Oyun penceresi ve masaüstü kaydının farklı kapsamları | Otomatik toparlanmada aynı oyun ve profili kullan. Tam masaüstü yakalamayı açık onaya bağlı tut. |
| [NVIDIA App](https://www.nvidia.com/en-eu/geforce/news/nvidia-app-download-and-features/) | Kısayolla kayıt ve Instant Replay, donanım kodlama | F8 yolunda yeniden kodlama yapma. Paylaşım için yeniden kodlamayı ayrıca seçilebilir tut. |

Medal kullanıcılarının oyun ve Discord sesini ayırırken yaşadığı sorunlar test senaryosuna örnek oldu. Bir kullanıcının deneyimi hata sıklığı ölçümü değildir. [Kullanıcı tartışması](https://www.reddit.com/r/MedalTV/comments/1rjuoc4/splitting_audio_lost_discord_audio_as_well/)

## Kayıt ve ses sınırları

Windows süreç loopback'i seçilen süreci ve alt süreçlerini hedefleyebilir. RollClip'in oyun sesi seçeneği bu dahil etme modunu kullanır. Sistem genelinde yalnızca Discord’u dışlama ayrı bir özellik olur. Discord’un birden fazla süreç ağacı oluşturması, kaynak değişimleri ve gizlilik davranışı için ayrıca test gerekir. [Microsoft örneği](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)

Yükleyicinin destek tabanı Windows 11 x64, build 22000. Windows 10 istemci desteği beyan edilmez. Windows Server 2025 Actions çalıştırıcısı, kullanıcı masaüstü ve farklı sürücüler için kısmi kapsam sağlar. Saha testleri için Valorant/Vanguard, çözünürlük değişimi, tam ekran/pencere geçişleri, fiziksel mikrofon ve iki farklı biçimli kulaklık, ikincil monitör ve uzun oturumlarda A/V kayması bekliyor.
