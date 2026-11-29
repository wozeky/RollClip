# v0.5.0 sürüm doğrulaması

29 Kasım 2026 · Windows 11 x64 ön sürümü.

## Tamamlanan otomatik kontroller

Kaynak: [main Windows CI ve yayın çalıştırması #46305317469](https://github.com/wozeky/RollClip/actions/runs/46305317469).

- [x] Release derlemesi ve 48 birim testi.
- [x] NuGet doğrudan/geçişli bağımlılık taraması (çalıştırma anındaki bilinen açıklar).
- [x] Sentetik replay, MP4 video/ses çözme ve boyut sınırlı dışa aktarma.
- [x] Barındırılan Windows üzerinde WPF, pano, animasyon ve yerel pencere yakalama.
- [x] Kurulum/kaldırma, ZIP/EXE paketleme ve SHA-256 dosyalarının oluşturulması.
- [x] [v0.5.0 ön sürüm varlıkları](https://github.com/wozeky/RollClip/releases/tag/v0.5.0) listelendi.
- [x] [Ürün sitesi](https://wozeky.github.io/RollClip/) ve sürüm bağlantıları erişilebilir.

İmzalama adımları sertifika bulunmadığında başarılı biçimde çıkabilir. Bu çalıştırmanın loglarında sertifika girdisi boştu ve imza başarı çıktısı yoktu. Bu nedenle yayın Authenticode imzalı olarak tanıtılmamalıdır. SHA-256 bütünlük doğrulaması dijital imza yerine geçmez.

## Fiziksel Windows testleri (bekliyor)

Her testte Windows derlemesi, GPU/sürücü, oyun, kayıt profili ve sonuç kaydedilmeli. Gerçek donanımda uygulanmadan maddeleri tamamlandı olarak işaretlemeyin.

- [ ] F8 ile arka arkaya iki klip: iki oynatılabilir MP4 ve doğru pano davranışı.
- [ ] Orijinal MP4 pano modunda dosyanın baytları değişmemeli; 19 MB kopya ayrı kalmalı ve 19.000.000 baytı aşmamalı.
- [ ] Alt+Tab, pencere/tam ekran geçişi ve çözünürlük değişimi: siyah görüntü, kilitlenme veya sessiz klip olmamalı; tampon yeniden dolarsa açıkça bildirilmesi kontrol edilmeli.
- [ ] Kulaklık ve mikrofon çıkarma/takma: doğru aygıt veya aynı ses türü yeniden bağlanmalı; oyun sesi kendiliğinden sistem sesine dönüşmemeli.
- [ ] NVIDIA NVENC, AMD AMF, Intel QSV ve yazılım yedeği: kullanılan kodlayıcı, görüntü ve ses doğrulanmalı.
- [ ] İkincil monitör: pencere yakalama doğru hedefte kalmalı; DXGI tam ekran seçeneği açık kullanıcı onayı gerektirmeli.
- [ ] Uzun oturum: A/V kayması, kaynak tüketimi, geçici dosyalar ve kapanış davranışı incelenmeli.
- [ ] Valorant/Vanguard: normal istemci ile kayıt testi; anti-cheat atlatma veya değiştirme yapılmamalı.
- [ ] Farklı DPI ve Windows 11 kurulumlarında arayüz, güncelleme bildirimi ve kaldırma doğrulanmalı.
- [ ] Geçerli kod imzalama sertifikası mevcut olduğunda EXE ve yükleyicinin Authenticode imzası doğrulanmalı.

Performans motoru sırf daha fazla optimizasyon yapmak için değiştirilmemelidir. Ölçüm sonuçları [performans raporunda](performance.md) tutulur. Oyun içi performans ölçümleri sentetik arşiv sonuçlarıyla karıştırılmamalıdır.
