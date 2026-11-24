# KVKK Veri İhlali Arşivi

KVKK, veri ihlali bildirimlerini 60 gün sonra sitesinden kaldırıyor. Bu proje o duyuruları kalıcı olarak saklar, aranabilir bir arayüzde sunar ve standart bir Excel rapor şablonuyla dışa aktarır.

## Nasıl çalışır

```
GitHub Actions (günde 2 kez: 09:17 ve 18:17 TR)
  └─ Kvkk.Scraper: KVKK listesini tarar, arşivde olmayan her duyuruyu indirir ve ayrıştırır
       ├─ data/ihlaller.json      ← veritabanı (tek kaynak)
       ├─ data/metinler/*.txt     ← her duyurunun tam metni
       └─ data/durum.json         ← son kontrolün sonucu (sitedeki "Arşiv güncel" satırı)
  └─ Kvkk.Dashboard (Blazor WebAssembly) derlenir, ihlaller.db (SQLite) üretilir, GitHub Pages'e yayınlanır
```

- **Hiçbir duyuru kaçmaz:** Her çalışma sitedeki tüm listeyi arşivle karşılaştırır. Bir çalışma aksarsa (site yanıt vermez, bot kontrolü döner) bir sonraki çalışma eksikleri tamamlar. Duyurular sitede 60 gün kaldığı için bu süre bol bol yeterli.
- **Alarm:** Üst üste 4 çalışma (yaklaşık 2 gün) başarısız olursa iş kırmızıya düşer ve GitHub e-posta gönderir.
- **Bot kontrolü aşılmaz:** KVKK sitesi tarayıcı kontrolü döndürürse çekici o çalışmayı atlar, kontrolü aşmaya çalışmaz.

## LLM ile zenginleştirme (isteğe bağlı)

Kurallar kesin alanları (tarih, karar no, firma) çıkarır. Yorum gerektiren alanlar (ihlal türü, etkilenen kişi dökümü ve toplamı, kişi grubu, veri kategorileri, sektör) ayrıca OpenAI uyumlu bir LLM'e sorulur. Şu an EVREN (`deepseek-v4.1-flash`) kullanılıyor.

- Ayarlar GitHub'da: **Secrets** → `LLM_API_KEY`; **Variables** → `LLM_BASE_URL`, `LLM_MODEL`, `LLM_EKSTRA` (isteğe bağlı, servis-özel parametreler). Anahtar değişirse sadece bunlar güncellenir; kod değişmez.
- LLM'in verdiği her değer doğrulanır (sayı ve tarihler metinde geçmeli, kategoriler sabit listeden olmalı); tutmayan alan kural sonucuyla kalır.
- Sonuçlar `data/llm-sonuclari.json` dosyasında saklanır; her kayıt LLM'e bir kez gönderilir.
- LLM ayarı yoksa, servis yanıt vermezse ya da kota biterse sistem kurallarla devam eder; LLM'den geçemeyen kayıtlar sonraki çalışmalarda tekrar denenir. LLM adımı en fazla 10 dakika sürer ve çekim/yayını geciktirmez.
- Yerelde denemek için: `LLM_API_KEY`, `LLM_BASE_URL`, `LLM_MODEL` ortam değişkenlerini tanımlayıp `dotnet run --project src/Kvkk.Scraper -- llm-karsilastir onbellek.json rapor.html` (arşive yazmaz, kural ↔ LLM karşılaştırma raporu üretir).

## Proje yapısı

| Klasör | İçerik |
|---|---|
| `src/Kvkk.Core` | Veri modeli (`Ihlal`), KVKK metin ayrıştırıcı, sınıflandırıcı, `Arsiv` (kayıt ekleme / tekrar kontrolü) |
| `src/Kvkk.Scraper` | Komut satırı aracı: `guncelle`, `sqlite`, `yeniden-ayristir`, `test` |
| `src/Kvkk.Dashboard` | Blazor WebAssembly arayüz: arama, filtreler, grafikler, Excel raporu, kayıt detay sayfası |
| `data/` | Arşiv verisi (botun güncellediği tek klasör) |
| `scripts/` | Yerel çalıştırma betikleri |

## Yerelde çalıştırma

.NET 10 SDK gerekir.

```bash
scripts/yerel-calistir.sh                              # siteyi http://localhost:5080 adresinde açar
dotnet run --project src/Kvkk.Scraper -- guncelle      # KVKK sitesini şimdi kontrol et
dotnet run --project src/Kvkk.Scraper -- yeniden-ayristir   # ayrıştırma kuralları değişince tüm arşivi yeniden işle
```

## Alanlar

Boş alanlar arayüzde ve raporlarda **"Belirtilmemiş"** olarak gösterilir.

| Alan | Kaynak |
|---|---|
| KVKK duyuru tarihi, veri sorumlusu, web sitesi, Kurul karar no/tarihi | Duyurudan, kesin |
| İhlal başlangıç / bitiş / tespit tarihi, etkilenen kişi sayısı ve açıklaması | Duyurudaki kalıp cümlelerden |
| Etkilenen kişi grubu, veri kategorileri, veri detayı, ihlal özeti | Duyurudan, kural tabanlı çıkarım |
| İhlal türü, veri işleyen/tedarikçi kaynaklı mı | Metindeki anahtar kelimelerden (`Siniflandirici.cs`) |
| Sektör | Firma adından tahmin (`Siniflandirici.cs`) |
| Kaynak, kaynak URL, iç erişim linki | Kayıt bilgisi; iç erişim linki = sitedeki `/ihlal/{id}` sayfası |

Yeni bir yazım kalıbı ya da yanlış sınıflandırma görülürse `src/Kvkk.Core/Siniflandirici.cs` dosyasına bir satır eklemek ve `yeniden-ayristir` çalıştırmak yeterli.

## 2. aşama: eski kayıtları ekleme

Siteden silinmiş eski duyurular (webrecord.media, archive.org vb.) aynı `data/ihlaller.json` dosyasına eklenir. **`Kvkk.Core` içindeki `Arsiv` sınıfını kullanın**: aynı kayıt (aynı Id veya aynı firma + aynı duyuru tarihi) ikinci kez eklenmez.

```csharp
using Kvkk.Core;

var arsiv = Arsiv.Yukle("data/ihlaller.json");

var kayit = new Ihlal
{
    Id = "webrecord-12345",                 // "{kaynak}-{kaynaktaki no}"; KVKK içerik no'su biliniyorsa "kvkk-{no}" kullanın
    DuyuruTarihi = new DateOnly(2025, 3, 12),
    VeriSorumlusu = "Örnek AŞ",
    IhlalTuru = "Yetkisiz Erişim",          // Siniflandirici.IhlalTuru(metin) ile de üretilebilir
    EtkilenenKisiSayisi = 12000,
    Kaynak = "webrecord.media",             // "KVKK Sitesi", "webrecord.media", "archive.org" ...
    KaynakUrl = "https://...",
};
kayit.Sektor = Siniflandirici.Sektor(kayit.VeriSorumlusu);

var (eklendi, _) = arsiv.Ekle(kayit);
arsiv.Kaydet("data/ihlaller.json");
```

- Duyurunun tam metni bulunabiliyorsa `data/metinler/{Id}.txt` olarak kaydedin; detay sayfasında gösterilir.
- archive.org'da KVKK'nın orijinal sayfası bulunursa HTML'i `KvkkSayfa.Detay(...)` + `KvkkAyristirici.Ayristir(...)` ile, güncel kayıtlarla birebir aynı şekilde işlenebilir.
- Bilinmeyen alanları boş (null) bırakın; uydurma değer girmeyin.
