# Teknik notlar

## Veri dosyaları (`data/`)

| Dosya | İçerik |
|---|---|
| `ihlaller.json` | Tüm kayıtlar |
| `metinler/{id}.txt` | Duyurunun tam metni (üstte kısa bilgi bloğu, boş satır, metin) |
| `llm-sonuclari.json` | Kayıt başına analiz sonucu |
| `elle-duzeltmeler.json` | Gerekçeli elle düzeltmeler; yeniden işlemede korunur |
| `durum.json` | Son kontrolün sonucu |

## Alanların önceliği

- **Sektör, tedarikçi kaynaklı mı:** elle düzeltme → yapay zekâ → kural. "Belli değil" cevabı alanı boş bırakır; cevap alınamazsa kural kalır (`AlanKurallari.cs`).
- **Diğer yorum alanları:** doğrulanan yapay zekâ değeri kuralın yerine geçer, yoksa kural kalır.
- **Özel nitelikli veri kategorileri:** kuralın bulduğu kategoriler korunur.
- **Analiz:** 427 kayıt Claude, 82 kayıt EVREN (DeepSeek) ile yapıldı; 3 kaydın tam metni olmadığı için analizi yok. Gönderilen metinler KVKK'nın herkese açık duyurularıdır. Kayıttaki ayrıştırma yöntemi hangi modelin kullanıldığını gösterir.

## Komutlar

`dotnet run --project src/Kvkk.Scraper -- <komut>`

| Komut | Ne yapar? |
|---|---|
| `guncelle` | KVKK sitesini kontrol eder, yeni duyuruyu ekler ve analiz eder |
| `yeniden-ayristir` | Metni olan kayıtları güncel kurallarla yeniden işler; kayıtlı analizleri korur, yeni istek atmaz |
| `wayback [en fazla]` | archive.org kopyalarından eksik eski duyuruları ekler |
| `ek-kaynak [--kuru]` | GitHub ve webrecord.media'dan eksikleri ekler; `--kuru` yalnız gösterir |
| `elle-uygula <klasör> [model]` | Dışarıda hazırlanmış analizleri doğrulayıp uygular |
| `sqlite <dosya>` | SQLite kopyası üretir |
| `llm-karsilastir [önbellek] [rapor]` | Kural ve yapay zekâ sonuçlarını karşılaştırır; arşive yazmaz |
| `test <html klasörü>` | Kayıtlı sayfalarda ayrıştırıcıyı dener |

`guncelle`, `yeniden-ayristir`, `wayback`, `ek-kaynak` ve `elle-uygula` arşivi değiştirir. Denemede `KVKK_VERI_KLASORU` ile bir veri kopyası kullanın.

## Ayarlar

| Ayar | Anlamı |
|---|---|
| `LLM_API_KEY`, `LLM_BASE_URL`, `LLM_MODEL`, `LLM_EKSTRA` | Bot için yapay zekâ bağlantısı. Anahtar repoda tutulmaz |
| `LLM_EN_FAZLA_KAYIT` (60), `LLM_SURE_DK` (25), `LLM_PARALEL` (2) | Çalışma başına analiz sınırları |
| `KVKK_ALARM_SAAT` (36) | Çekim bu süredir başarısızsa iş hata verir. Bot hiç başlamazsa alarm üretmez |
| `VeriKlasoru` | Web uygulamasının veri klasörü |
| `appsettings.json` → `Asistan` | Asistanın modelleri |

Yapay zekâ çalışmazsa toplama sürer; kayıtlar "analiz bekliyor" kalır ve sonraki çalışmada denenir. Bot, KVKK'nın tarayıcı kontrolünü aşmaya çalışmaz.

## Asistan

Model, arşivde yalnız okuma yapan üç araç kullanır: kayıt arama, istatistik, kayıt detayı. Sayıları kod hesaplar; model yine de soruyu yanlış yorumlayabilir. Sohbetler `App_Data/` altında tutulur, git'e girmez.

## Sistem sağlığı

`/sistem-sagligi` sayfası üç şeyi gösterir: KVKK sitesindeki güncel duyuruların kaçının arşivde olduğu, son başarılı kontrolün zamanı (36 saati geçerse uyarı) ve analiz bekleyen kayıt sayısı. Üçü de yolundaysa sol menüdeki nokta yeşil olur. Bilgiler `data/durum.json` dosyasından ve kayıtlardan okunur.

## Kaynaklar

- **archive.org:** KVKK sayfalarının geçmiş kopyaları; 2018'den beri kullanılan üç tasarım okunur.
- **GitHub:** [bağımsız KVKK tarayıcısı](https://github.com/ramazansancar/Kvkk-Veri-Ihlal-Bildirimleri-Crawler-go) (MIT). Adres okunan sürüme sabitlenir.
- **webrecord.media:** Bir kaydın KVKK metni alındı (kvkk-8780). kvkk-8766'nın özet ve bilgileri bu siteden, tam metni yok; ekranda ve Excel'de belirtilir.
- **Tam metni bulunamayan:** kvkk-8558, kvkk-8766, kvkk-8898.
- **kvkk-7453:** Firmanın bildirimi değil, ihbar üzerine KVKK'nın duyurduğu ihlal.

## Kuruma geçiş

- **İnternet:** Arayüz dışarıdan dosya yüklemez; yazı tipi (`wwwroot/fonts`, SIL OFL 1.1) ve stil değerleri uygulamanın içindedir, internetsiz ağda da aynı görünür. Botun yalnızca `kvkk.gov.tr` adresine çıkması gerekir.
- **Veritabanı:** SQL Server'a aktarımı kurumun kendi aracı yapacak. Veri şu an JSON ve metin dosyalarında.
- **Kalan işler:** kullanıcı girişi (Windows/Active Directory); GitHub Actions yerine zamanlanmış görev (`dotnet Kvkk.Scraper.dll guncelle`); kurum içi yapay zekâ modeli (OpenAI uyumluysa yalnızca ayar değişir).
- Kurum ağında henüz denenmedi.
