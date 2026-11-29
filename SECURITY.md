# Güvenlik

Güvenlik açığını bildirirken etkilenen sürümü, Windows derlemesini, etkilenen bileşeni ve etkisini yazın. GitHub’ın özel güvenlik bildirim ekranı açıksa [özel bildirim gönderin](https://github.com/wozeky/RollClip/security/advisories/new). Bu seçenek görünmüyorsa bir issue açıp yalnızca özel bir iletişim kanalı isteyin. Webhook, paylaşım adresi, kişisel klip veya kullanıcı adı içeren tam dosya yolunu herkese açık kayda eklemeyin.

Windows paketleri sürüm sayfasında SHA-256 dosyalarıyla yayımlanır. Authenticode imzası için dosya özelliklerindeki Dijital İmzalar sekmesi veya PowerShell'de Get-AuthenticodeSignature kullanılabilir. İmzalama, yayın ortamında geçerli bir sertifika tanımlanmasına bağlıdır. SHA-256 karşılaştırması indirilen dosyanın yayımlanmış dosyayla eşleşmesini kontrol eder.

Kayıt ve düzenleme yerelde çalışır. Webhook adresleri Windows DPAPI CurrentUser ile korunur. Klipleri uzak hizmetlere gönderme, kullanıcı tarafından seçilen paylaşım ayarlarına bağlıdır. Otomatik güncelleme kontrolü GitHub'daki sürümleri listeler ve kullanıcıyı seçtiği sürüm sayfasına götürür.
