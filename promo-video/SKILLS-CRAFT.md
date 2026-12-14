# RollClip için kamera, malzeme, hareket ve ses

Bu dört beceri depoya özeldir. Proje kökünde çalışan Codex, ilgili `SKILL.md` dosyasını göreve göre okuyabilir. Sadece bu dosyaları değiştirmek videoya efekt eklemez. Render için [proje talimatlarını](README.md) izleyin.

| Beceri | Örnek görev |
| --- | --- |
| [rollclip-blender](../.agents/skills/rollclip-blender/SKILL.md) | Sürüm numarasını cam yüz ve krom kenarla modelle, düşük çözünürlükte yansımayı denetle. |
| [rollclip-cinematography](../.agents/skills/rollclip-cinematography/SKILL.md) | Logonun kameraya uzaklığını referanstaki kadraja uyarla. |
| [rollclip-motion-design](../.agents/skills/rollclip-motion-design/SKILL.md) | Dört pencereyi kademeli birleştir ve son karede metni okunur tut. |
| [rollclip-sound-design](../.agents/skills/rollclip-sound-design/SKILL.md) | F8 tuşunu kaydetme sesiyle eşleştir ve kodlanmış dosyanın sesini ölç. |

## Seçim kaydı

İncelemede uygulama ekranlarına uygunluk, çevrimdışı çalışma, araca bağımlılık, depo lisansı ve talimatların denetlenebilirliği esas alındı. Bağlantılar incelenen sürümlere sabitlenmiştir. Yalnızca seçilen metinler, tablolar ve lisanslar incelendi. Aday depoların tamamı için güvenlik denetimi yapılmadı. Hiçbir adayın betiği, çalıştırılabilir dosyası veya kurulum komutu bu dört beceriye taşınmadı.

| Kaynak | Kök lisans | Karar |
| --- | --- | --- |
| [EL4CTEO render](https://github.com/EL4CTEO/blender-skills/blob/ab56338e2c785a959d99fbaf31424e3dbae301fd/skills/blender-rendering/SKILL.md) ve [PBR tablosu](https://github.com/EL4CTEO/blender-skills/blob/ab56338e2c785a959d99fbaf31424e3dbae301fd/skills/blender-pbr-materials/references/pbr-values.md) | MIT | Krom ve cam parametreleri uyarlandı. Blender komut satırı için yerel örnek yazıldı. |
| [mattjamo](https://github.com/mattjamo/bpy_skill/blob/3be7e5fafb9aca1e308c9f7152c5a01887ae3ef8/SKILL.md) | Apache-2.0 | Geometri doğrulaması incelendi. Ek canlı oturum araçları alınmadı. |
| [fal.ai](https://github.com/fal-ai-community/skills/blob/e3419a0ee8942cdd178dcb3aebee9b24e5f34a3f/skills/cinematography/SKILL.md), [lens](https://github.com/fal-ai-community/skills/blob/e3419a0ee8942cdd178dcb3aebee9b24e5f34a3f/skills/cinematography/references/lighting-lens-color.md) ve [planlar](https://github.com/fal-ai-community/skills/blob/e3419a0ee8942cdd178dcb3aebee9b24e5f34a3f/skills/cinematography/references/shot-language.md) | MIT | Lens ve kamera hareketi tablosu ürüne uyarlandı. Sağlayıcı çağrısı veya referans yükleme gerekmiyor. |
| [iuliacodau](https://github.com/iuliacodau/video-editing-skills/blob/97e3a97928c05e21f0f243fc105b7530bd6f864d/skills/cinematography/SKILL.md) | Kök lisans dosyası bulunamadı | Telefonla çekim odaklı. İçerik alınmadı. |
| [LottieFiles](https://github.com/LottieFiles/motion-design-skill/blob/d77a9fc8cb371cab1ba5420df5bfd232cd14c9bb/skills/motion-design/SKILL.md) | MIT | Arayüz zamanlaması incelendi. Lottie dışa aktarımı gerekmiyor. |
| [iart.ai](https://github.com/iart-ai/motion-skills/blob/eaa73411fc299ef205c89ada88f0d74f018378d1/skills/animation-principles/SKILL.md) ve [eğriler](https://github.com/iart-ai/motion-skills/blob/eaa73411fc299ef205c89ada88f0d74f018378d1/skills/animation-principles/references/easing-curves.md) | MIT | Dört Bézier eğrisi seçildi, RollClip pencereleri için zaman hesabı eklendi. |
| [kajisho5](https://github.com/kajisho5/sound-design-skill/blob/67a5c18f490244279e2da8d26e7a9d1e86d6d3ad/SKILL.md) | MIT | Ses kaynaklarının kaydı değerlendirildi. Ek model kurulumları alınmadı. |
| [LangChain](https://github.com/langchain-ai/design-agent/blob/41a6651a1aa37d2b6b40c40c9db18a1e8bb224e3/skills/sound/SKILL.md) | Apache-2.0 | Miks ve ses seviyesi yaklaşımı değerlendirildi. Sağlayıcıya bağlı üretim araçları alınmadı. |
| [Cecil-IA Labs](https://github.com/cecil-ia-labs/ffmpeg-dev/blob/e82abbea0c6c48f931ce42b500e64f98be79e841/skills/ffmpeg-audio/SKILL.md) | MIT | Ses ön kontrolleri incelendi. Ek npm paketi yerine doğrudan FFmpeg ile çalışan özgün ses yönergeleri yazıldı. |

Uyarlanan üç tablonun MIT metinleri ilgili klasörlerde `LICENSE.upstream` adıyla yer alır. Müzik, yazı tipi, oyun klibi ve ekran görüntülerinin kullanım koşulları ayrıca değerlendirilir.
