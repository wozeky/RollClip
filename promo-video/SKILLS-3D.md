# RollClip · Remotion, Three.js ve GLSL

Bu üç beceri depodaki üretim yönergeleridir. Kendiliğinden bir render motoru kurmazlar. Ajanın beceri desteği yoksa ilgili dosyanın yolunu mesajda verin. Örnek istekler aşağıda.

| Hedef | Kullanılacak dosya | İstek |
| --- | --- | --- |
| Kurgu | [rollclip-remotion](../.agents/skills/rollclip-remotion/SKILL.md) | F8 basışıyla sesin aynı kareye denk geldiğini kontrol et. |
| Işık ve kamera | [rollclip-threejs](../.agents/skills/rollclip-threejs/SKILL.md) | Cam logonun gündüz ve gece görünümünü karşılaştır. |
| Shader | [rollclip-glsl](../.agents/skills/rollclip-glsl/SKILL.md) | 9:16 kadrajda yansıma kenarlarını ayrı bir geçişte göster. |

## İncelenen sürümler

| Kaynak | Seçim ve kapsam |
| --- | --- |
| [remotion-dev/skills](https://github.com/remotion-dev/skills/tree/5aa7ec5dea3e3f8dcb97345393b05a4f43648e1a) | Resmî 4.0.550 rehberindeki zamanlama, 3D ve çıktı alma yaklaşımları incelendi. Bu revizyonda kök lisans dosyası ve paket lisans alanı bulunmadığından içerik kopyalanmadı. Yerel rehber RollClip için yazıldı. Kurulu sürümü package-lock.json belirler. |
| [CloudAI-X/threejs-skills](https://github.com/CloudAI-X/threejs-skills/tree/0e181866f095b5f06d005133876e926515390d95) | MIT. Cam, alan ışığı, Fresnel ve renk dönüşümü örnekleri uyarlandı. Gerçek zamanlı animasyon döngüleri yerine kareye bağlı konumlar seçildi. İki beceride de orijinal lisans var. |
| [mrdoob/three.js](https://github.com/mrdoob/three.js/tree/f5438f1ad4aa0ac8eb35f1358f0643dffa67faae) | MIT. MeshPhysicalMaterial, ShaderMaterial ve PerspectiveCamera belgeleri teknik çapraz kontrol için incelendi. Kod alınmadı. |
| [gokayfem/shader-skills](https://github.com/gokayfem/shader-skills/tree/6b5b79a60355a65126fede68501b22306bfc43be) | MIT. Hata ayıklama yaklaşımı RollClip için uyarlandı. Özgün lisans GLSL klasöründe. Shadertoy çalıştırıcısı ve harici örnek paketleri alınmadı. |
| [wolffe/three.js-skills](https://github.com/wolffe/three.js-skills/tree/ce0611bba33ca68d0967bb24682953a2df28eab3) | MIT. TSL malzeme rehberi WebGPU gerektiriyor. WebGL odaklı iş akışına eklenmedi. |

Bu seçimden yalnızca okunabilir Markdown yönergeleri, örnekler ve lisans metinleri alındı. Üçüncü taraf çalıştırıcıları, otomatik yükleyiciler veya haricî hesap bağlantıları eklenmedi. Yeni bir sürüme geçerken kaynak farkını ve lisansları yeniden kontrol edin. Remotion kullanım koşulları beceri dosyalarından bağımsızdır.
