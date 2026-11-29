# Katkıda bulunma

Windows 11 x64 üzerinde .NET 10 SDK ile çalışın. Çekirdek ve birim testleri Linux üzerinde de çalıştırılabilir.

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test tests/RollClip.Tests -c Release --no-build
```

Canlı kayıt için uygulama çıktısının altında ffmpeg/bin/ffmpeg.exe bulunmalıdır. Windows PowerShell 7 ile tools/Install-CaptureEngine.ps1 betiğine hedef ffmpeg klasörünü verin. CI kendine yeterli paketi oluşturur ve kurma/kaldırma işlemlerini geçici bir dizinde dener.

PR’da kullanıcıya etkisini, çalıştırdığınız testleri ve test edilmeyen donanımı yazın. Görsel değişikliklerde Windows smoke testinin ürettiği WPF görüntülerini kullanın. Performans değişikliklerinde aynı girdi ve profil ile tekrar ölçüm yapın. Lisans ve üçüncü taraf bildirimlerini koruyun. [Ölçüm yöntemi](docs/performance.md)
