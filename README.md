# KVKK Veri İhlali Arşivi

KVKK, veri ihlali duyurularını yaklaşık 60 gün sonra listesinden kaldırıyor. Bu proje duyuruları tam metinleriyle saklar; aranabilir bir arayüz, standart Excel raporu ve arşive Türkçe soru sorulabilen bir asistan sunar.

**Durum:** Çalışan prototip. Kurum içi kullanım için tasarlandı, henüz canlıda değil.

## Arşiv (16 Aralık 2026)

| | |
|---|---|
| Bildirim | 512 (Mayıs 2018 – Aralık 2026) |
| Tam metni olan | 509 |
| Kaynak | 420 archive.org, 82 KVKK sitesi, 8 GitHub, 2 webrecord.media |

Bot yeni duyuru ekledikçe sayılar artar; güncel sayılar uygulamada görünür.

2018'den bugüne **ulaşılabilen** duyuruları içerir; geçmişin eksiksiz olduğu garanti edilmez. Yıllar arasındaki sayı farkı gerçek artışı yansıtmayabilir.

## Nasıl çalışır?

```
KVKK sitesi → Bot → Arşiv (data/) → Web uygulaması
```

1. **Toplama:** Bot KVKK listesinin tamamını arşivle karşılaştırır, eksik duyuruyu indirip tam metnini saklar. Aksayan çalışmanın eksiğini sonraki tamamlar.
2. **Ayrıştırma:** Kurallar ilk değerleri çıkarır; yapay zekâ ihlal türü, özet, kişi grubu, veri kategorileri, sektör gibi alanları doldurur. Tarih ve kişi sayıları metinle, tür ve kategoriler sabit listeyle denetlenir. Özet gibi serbest metinler ve sınıf seçimi otomatik denetlenmez; tam metin kayıtta durur.
3. **Kullanım:** Arama, filtre, grafik, kayıt detayı, Excel, JSON/SQLite indirme, asistan ve sistem sağlığı sayfası (kapsama, son kontrol, bekleyen analiz).

Boş alanlar ekranda "—", Excel'de "Belirtilmemiş" görünür. Analizi bitmemiş ya da metni olmayan kayıtlar ayrıca işaretlenir.

## Teknoloji

C# / .NET 10, Blazor Web App (sunucu taraflı), AngleSharp, ClosedXML, Microsoft.Extensions.AI. Veri şu an JSON ve metin dosyalarında.

| Klasör | İçerik |
|---|---|
| `src/Kvkk.Core` | Veri modeli, ayrıştırma kuralları, yapay zekâ bağlantısı |
| `src/Kvkk.Scraper` | Bot ve bakım komutları |
| `src/Kvkk.Web` | Web uygulaması ve asistan |
| `data/` | Kayıtlar, tam metinler, analiz sonuçları |
| `docs/` | [Teknik notlar](docs/teknik-notlar.md), [yapılacaklar](docs/yapilacaklar.md) |
| `scripts/` | Yerel çalıştırma betiği |

Yerelde açmak için (.NET 10 SDK): `scripts/yerel-calistir.sh` → http://localhost:5080

## Bilinen sınırlar

- **Zamanlama:** Bot 3 saatte bir kontrole ayarlı; GitHub zamanlayıcısı çalışmaları geciktirebilir ya da atlayabilir.
- **Giriş:** Kullanıcı girişi ve yetkilendirme henüz yok; resmî güvenlik testi yapılmadı.
- **Yapay zekâ:** Eski 427 kaydın analizi Claude ile, sonrakiler dış servis EVREN (DeepSeek) ile yapıldı. Gönderilen metinler KVKK'nın herkese açık duyurularıdır. Asistana yazılan sorular da EVREN'e gider; asistana gizli bilgi yazılmamalı.
- **Doğruluk:** Ölçülmüş bir doğruluk oranı yok; önemli bilgi tam metinden teyit edilmeli.
