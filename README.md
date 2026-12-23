# KVKK Veri İhlali Arşivi

KVKK, veri ihlali duyurularını yaklaşık 60 gün sonra listesinden kaldırıyor. Bu proje duyuruları tam metinleriyle saklar; aranabilir bir arayüz, standart Excel raporu ve arşive Türkçe soru sorulabilen bir asistan sunar.

```
KVKK sitesi → Bot → Arşiv (data/) → Web uygulaması
```

Bot KVKK sitesini 3 saatte bir kontrol eder, yeni duyuruyu tam metniyle ekler ve yapay zekâyla analiz eder. Güncel kayıt sayısı ve son kontrol zamanı uygulamanın **Sistem sağlığı** sayfasındadır.

**Her şey için:** [Proje belgesi](docs/proje-belgesi.html): işleyiş, veri, ayarlar, komutlar, kuruma kurulum ve sorun giderme. GitHub'da kaynak kodu olarak görünür; tarayıcıda açmak için repoyu indirip dosyayı açın.

## Yerelde açmak

.NET 10 SDK gerekir.

```bash
scripts/yerel-calistir.sh
```

→ http://localhost:5080

## Teknoloji

C# / .NET 10, Blazor Web App (sunucu taraflı), AngleSharp, ClosedXML, Microsoft.Extensions.AI. Veri JSON ve metin dosyalarında.
