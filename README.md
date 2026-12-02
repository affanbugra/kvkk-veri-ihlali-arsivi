# KVKK Veri İhlali Arşivi

KVKK, veri ihlali bildirimlerini 60 gün sonra sitesinden kaldırıyor. Bu proje o duyuruları kalıcı olarak saklar, aranabilir bir arayüzde sunar, standart bir Excel rapor şablonuyla dışa aktarır ve arşiv üzerinde soru cevaplayan bir asistan içerir.

Kurum içi kullanım için tasarlanmıştır; herkese açık yayınlanmaz.

## Nasıl çalışır

```
Veri toplama (GitHub Actions, 3 saatte bir: 00:17, 03:17 … 21:17 TR)
  └─ Kvkk.Scraper: KVKK listesini tarar, arşivde olmayan her duyuruyu indirir, kurallar + LLM ile ayrıştırır
       ├─ data/ihlaller.json      ← veritabanı (tek kaynak)
       ├─ data/metinler/*.txt     ← her duyurunun tam metni
       ├─ data/llm-sonuclari.json ← LLM sonuçları (kayıt başına bir kez)
       └─ data/durum.json         ← son kontrolün sonucu (arayüzdeki "Güncel" satırı)

Uygulama (Kvkk.Web, Blazor Web App, sunucu taraflı)
  └─ data/ klasörünü diskten okur (dosya değişince kendiliğinden yeniden yükler)
       ├─ Bildirimler: arama, filtreler, grafikler, Excel raporu, kayıt detay sayfası
       ├─ Asistan: arşiv üzerinde soru-cevap (LLM sunucudan çağrılır, anahtar tarayıcıya gitmez)
       └─ /indir/ihlaller.json, /indir/ihlaller.db (SQLite, istek anında üretilir)
```

- **Hiçbir duyuru kaçmaz:** Her çalışma sitedeki tüm listeyi arşivle karşılaştırır. Bir çalışma aksarsa (site yanıt vermez, bot kontrolü döner) bir sonraki çalışma eksikleri tamamlar. Duyurular sitede 60 gün kaldığı için bu süre bol bol yeterli.
- **Alarm:** 36 saattir veri alınamıyorsa (`KVKK_ALARM_SAAT`) iş kırmızıya düşer ve GitHub e-posta gönderir. Süreye bağlı olduğu için çalışma sıklığı değişse de aynı kalır.
- **Analiz durumu:** Yeni duyurular aynı çalışmada LLM ile analiz edilir. Analizi henüz bitmemiş kayıt sitede "analiz bekliyor" etiketiyle, Excel'de "Analiz Durumu" sütunu ve üstte bir notla görünür; böylece eksik alanın "bilgi yok" mu "henüz işlenmedi" mi olduğu ayırt edilir.
- **Bot kontrolü aşılmaz:** KVKK sitesi tarayıcı kontrolü döndürürse çekici o çalışmayı atlar, kontrolü aşmaya çalışmaz.

## LLM ile zenginleştirme (isteğe bağlı)

Kurallar kesin alanları (tarih, karar no, firma) çıkarır. Yorum gerektiren alanlar (ihlal türü, etkilenen kişi dökümü ve toplamı, kişi grubu, veri kategorileri, sektör) ayrıca OpenAI uyumlu bir LLM'e sorulur. Şu an EVREN (`deepseek-v4.1-flash`) kullanılıyor.

LLM bağlantısı standart **Microsoft.Extensions.AI** (`IChatClient`) kütüphanesiyle kurulur ve tek bir yerde tanımlıdır: `src/Kvkk.Core/LlmBaglantisi.cs`. Veri çekici ve asistan aynı bağlantıyı kullanır; yoğunlukta (429) ve geçici hatalarda kütüphanenin kendi yeniden deneme mekanizması çalışır. OpenAI uyumlu her servisle (EVREN, kurum içi model sunucuları, Azure OpenAI uyumlu uç noktalar, yerel modeller) çalışır; sağlayıcı değişirse yalnızca ayar değişir.

- Ayarlar: `LLM_API_KEY`, `LLM_BASE_URL`, `LLM_MODEL`, `LLM_EKSTRA` (isteğe bağlı, servis-özel parametreler). Veri toplama için GitHub'da (**Secrets** → `LLM_API_KEY`, **Variables** → diğerleri), uygulama için ortam değişkeni olarak ya da geliştirme bilgisayarında repo dışındaki `~/.config/kvkk-arsiv/llm.env` dosyasında. Anahtar değişirse sadece bunlar güncellenir; kod değişmez.
- LLM'in verdiği her değer doğrulanır (sayı ve tarihler metinde geçmeli, kategoriler sabit listeden olmalı); tutmayan alan kural sonucuyla kalır.
- Sonuçlar `data/llm-sonuclari.json` dosyasında saklanır; her kayıt LLM'e bir kez gönderilir.
- LLM ayarı yoksa, servis yanıt vermezse ya da kota biterse sistem kurallarla devam eder; LLM'den geçemeyen kayıtlar sonraki çalışmalarda tekrar denenir. LLM adımı veri çekiminden sonra çalışır ve çekimi geciktirmez.
- LLM adımının sınırları ortam değişkenleriyle ayarlanır (kod değişmez): `LLM_EN_FAZLA_KAYIT` (bir çalışmada en fazla kayıt, varsayılan 60; yeni KVKK kayıtları önce), `LLM_SURE_DK` (üst süre, varsayılan 25 dk), `LLM_PARALEL` (aynı anda istek, varsayılan 2: EVREN hesap başına 2'ye izin veriyor). Kurumda limitsiz bir modelle bu değerler büyütülür.
- Yerelde denemek için: `LLM_API_KEY`, `LLM_BASE_URL`, `LLM_MODEL` ortam değişkenlerini tanımlayıp `dotnet run --project src/Kvkk.Scraper -- llm-karsilastir onbellek.json rapor.html` (arşive yazmaz, kural ↔ LLM karşılaştırma raporu üretir).

## Asistan

Asistan sayfası (`/asistan`) arşiv üzerinde soru cevaplar. Sayılar ve kayıtlar modelin tahmini değildir: model sunucudaki araçları (`kayit_ara`, `istatistik`, `kayit_detay`) çağırır, araçlar gerçek veride çalışır, model cevabı bu sonuçlardan yazar ve kaynak kayıtlara bağlantı verir.

- Araç döngüsü Microsoft.Extensions.AI'nin `UseFunctionInvocation` ara katmanıyla yürür (yanıt başına en fazla 6 tur). Araçlar `AsistanAraclari.cs`, cevap üretimi `AsistanMotoru.cs` içindedir.
- Her kullanıcının tek, kalıcı bir sohbeti vardır (`App_Data/sohbetler/{kullanıcı}.json`, git'e girmez). Sayfa değişse, yenilense ya da uygulama yeniden başlasa da kaybolmaz; "Yeni sohbet" onayla temizler. Kullanıcı yerelde tarayıcı çerezinden, kurumda Windows/AD kullanıcı adından tanınır.
- Cevap arka planda üretilir; ekrandan çıkılsa da devam eder. Araç adımları ve bulunan kayıtlar canlı gösterilir, metin bitince tek seferde görünür.
- **Model seçimi:** Ekrandaki modeller `src/Kvkk.Web/appsettings.json` → `Asistan` bölümünden okunur. Yeni bir model (ör. kurum içi model) eklemek için kod gerekmez:

```json
"Saglayicilar": { "KURUM": { "Adres": "https://llm.kurum.local/v1", "AnahtarAyari": "KURUM_LLM_KEY" } },
"Modeller": [ { "Kimlik": "kurum-model", "Ad": "Kurum modeli", "Saglayici": "KURUM", "Model": "model-adi" } ]
```

  Anahtar `AnahtarAyari`'nda yazan adla ortam değişkenine konur. `Ekstra` alanı modele özel istek parametreleri içindir (ör. EVREN DeepSeek'te düşünmeyi kapatmak için `chat_template_kwargs.thinking: false`). Hiç model tanımlı değilse `LLM_*` ayarlarından tek model kullanılır.
- EVREN hesap başına aynı anda en fazla 2 isteğe izin verir; yoğunlukta asistan kısa bir uyarı gösterir. Kurum içi bir sunucuda bu sınır genellikle olmaz.

## Proje yapısı

| Klasör | İçerik |
|---|---|
| `src/Kvkk.Core` | Veri modeli (`Ihlal`), KVKK metin ayrıştırıcı, sınıflandırıcı, `Arsiv` (kayıt ekleme / tekrar kontrolü) |
| `src/Kvkk.Scraper` | Komut satırı aracı: `guncelle`, `wayback`, `ek-kaynak`, `elle-uygula`, `sqlite`, `yeniden-ayristir`, `llm-karsilastir`, `test` |
| `src/Kvkk.Web` | Blazor Web App (sunucu taraflı): bildirimler, grafikler, Excel raporu, kayıt detayı, asistan |
| `data/` | Arşiv verisi (botun güncellediği tek klasör) |
| `scripts/` | Yerel çalıştırma betiği |
| `docs/` | Ekip rehberi |

## Yerelde çalıştırma

.NET 10 SDK gerekir.

```bash
scripts/yerel-calistir.sh                              # uygulamayı http://localhost:5080 adresinde açar
dotnet run --project src/Kvkk.Scraper -- guncelle      # KVKK sitesini şimdi kontrol et
dotnet run --project src/Kvkk.Scraper -- yeniden-ayristir   # kurallar değişince arşivi yeniden işle (kayıtlı LLM sonuçları korunur)
```

## Alanlar

Boş alanlar arayüzde "—", Excel raporunda **"Belirtilmemiş"** olarak gösterilir. "LLM" yazan alanlar önce kurallarla çıkarılır, LLM ayarlıysa doğrulanmış LLM sonucuyla iyileştirilir (bkz. yukarıdaki LLM bölümü).

| Alan | Kaynak |
|---|---|
| KVKK duyuru tarihi, veri sorumlusu, web sitesi, Kurul karar no/tarihi | Duyurudan, kesin |
| İhlal başlangıç / bitiş / tespit tarihi | Duyurudaki kalıp cümlelerden + LLM (metinde geçmeli) |
| Etkilenen kişi sayısı ve dökümü | Kural + LLM (ör. "140.000 öğrenci, 4.500 personel" → 144.500; sayılar metinde geçmeli) |
| Etkilenen kişi grubu, veri kategorileri, veri detayı, ihlal özeti | Kural + LLM |
| İhlal türü | Anahtar kelimeler (`Siniflandirici.cs`) + LLM |
| Sektör, tedarikçi kaynaklı mı | Öncelik: elle düzeltme (`data/elle-duzeltmeler.json`) → yapay zekâ (firma bilgisi + metin) → kural. "Belli değil" cevabı alanı boş bırakır; cevap alınamazsa kural kalır. Liste ve öncelik `AlanKurallari.cs` içinde. |
| Ayrıştırma yöntemi | `kural` (analiz bekliyor), `kural+llm (model)` / `llm (model)` (analiz edildi) ya da `liste` (tam metin yok, yalnız liste bilgisi) |
| Analiz durumu | Ayrıştırma yönteminden: Tamamlandı / Analiz bekliyor / Metin yok (sitede etiket, Excel'de sütun) |
| Kaynak, kaynak URL, iç erişim linki | Kayıt bilgisi; iç erişim linki = uygulamadaki `/ihlal/{id}` sayfası |

Veri kategorileri KVKK'nın kategorileridir; özel nitelikli olanlar (sağlık, ceza mahkûmiyeti, biyometrik, ırk ve etnik köken, siyasi düşünce, din ve inanç, kılık ve kıyafet, dernek/vakıf/sendika üyeliği, cinsel hayat, genetik) "(Özel Nitelikli)" ekiyle yazılır. KVKK bunları duyurularda sabit kalıpla belirttiği için kuralın bulduğu özel nitelikli kategoriler LLM sonucu uygulandığında da korunur.

Yeni bir yazım kalıbı ya da yanlış sınıflandırma görülürse `src/Kvkk.Core/Siniflandirici.cs` dosyasına bir satır eklemek ve `yeniden-ayristir` çalıştırmak yeterli.

## Kuruma geçiş notları

- Uygulama standart bir ASP.NET Core uygulamasıdır: `dotnet publish src/Kvkk.Web -c Release` çıktısı IIS'e ya da bir iç sunucuya kurulur.
- **Giriş:** Kurumda Windows / Active Directory kimlik doğrulaması eklenir (`AddAuthentication(NegotiateDefaults...)` + yetkili grup kontrolü); uygulama kodunda başka değişiklik gerekmez.
- **LLM:** Kurum içi model sunucusu OpenAI uyumluysa veri çekici için `LLM_*` ayarları, asistan için `appsettings.json` → `Asistan` bölümü değiştirilir (bkz. Asistan bölümü); kod değişmez.
- **Ayarlar:** `LLM_*` değerleri ve gerekirse `VeriKlasoru` (varsayılan: depo kökündeki `data/`) sunucunun ortam değişkenlerine yazılır.
- **Veri toplama:** GitHub Actions'taki kontrol, kurumda zamanlanmış bir görev (`dotnet Kvkk.Scraper.dll guncelle`, ör. saatte bir) ile değiştirilir. Kurum modeli limitsizse `LLM_PARALEL` ve `LLM_EN_FAZLA_KAYIT` büyütülür; her duyuru aynı çalışmada analiz edilir.
- **Veritabanı:** Veri şu an JSON dosyasında. İstenirse `ArsivDeposu` sınıfı SQL Server okuyacak şekilde değiştirilir; arayüz değişmez.

## 2. aşama: eski kayıtları ekleme

Siteden silinmiş eski duyurular (archive.org, webrecord.media vb.) aynı `data/ihlaller.json` dosyasına eklenir.

### archive.org aktarımı (`wayback` komutu)

```bash
dotnet run --project src/Kvkk.Scraper -- wayback        # arşivde olmayan tüm eski duyuruları ekler
dotnet run --project src/Kvkk.Scraper -- wayback 20     # en fazla 20 kayıt (deneme için)
```

- archive.org'daki KVKK duyuru kopyalarını (`kvkk.gov.tr/Icerik/...`) ve arşivlenmiş liste sayfalarını (`veri-ihlali-bildirimi?page=N`) tarar; arşivde olmayan duyuruları KVKK'nın özgün metniyle, güncel kayıtlarla aynı kurallarla ekler. Kimlik `kvkk-{İçerik No}`, `Kaynak` = `archive.org`, `KaynakUrl` = Wayback kopyası.
- KVKK sitesinin üç tasarımı da okunur (2018–2019, 2020–2025, 2026–). 2020–2025 detay sayfalarında yayın tarihi olmadığı için tarih arşivlenmiş liste sayfalarından alınır; bulunamazsa boş kalır.
- Detay sayfası hiç arşivlenmemiş ama liste sayfasında görünen duyurular yalnız başlık, firma ve tarihle eklenir (metin yok).
- Adresi yalnız firma adından oluşan duyuru sayfaları (ör. `/Icerik/6829/Hanon-Automotive-...`) ilk sorguya takılmaz; liste sayfasında görülüp kopyası bulunamayan duyurular numarasıyla ayrıca sorulur. Arşivde metinsiz duran kayıtlar için okunabilir kopya bulunursa metni eklenir ve kayıt kurallarla yeniden ayrıştırılır.
- Bugün KVKK sitesinde duran duyurulara dokunmaz (onları günlük bot ekler). Tekrar çalıştırmak güvenlidir: arşivde olanlar atlanır.
- archive.org'u yormamak için istekler arasında 4,5 sn beklenir; ilk çalıştırma yaklaşık bir saat sürer. Yanıtlar `~/.cache/kvkk-arsiv/wayback` klasörüne önbelleklenir (`KVKK_ONBELLEK` ile değiştirilebilir); tekrar çalıştırmada aynı sayfa ikinci kez indirilmez.
- KVKK'nın bot kontrolü sayfasını kaydetmiş kopyalar boyutundan tanınır ve atlanır.

**İlk aktarım (Kasım 2026):** archive.org'dan 423 eski duyuru eklendi (2018–2026; 418'i tam metinli, 5'i yalnız liste bilgisiyle). Kopyası otomatik açılamayan bir duyurunun (kvkk-8910) metni kopyadan elle alındı. Tam metinli 418 kaydın yorum gerektiren alanları EVREN'e gönderilmeden, metinler tek tek okunarak (Claude) dolduruldu ve `elle-uygula` ile eklendi; bu kayıtlarda ayrıştırma yöntemi `kural+llm (claude-opus-5-5)` yazar.

### Ek kaynaklar (`ek-kaynak` komutu)

```bash
dotnet run --project src/Kvkk.Scraper -- ek-kaynak --kuru   # yazmadan ne yapılacağını gösterir
dotnet run --project src/Kvkk.Scraper -- ek-kaynak
```

archive.org'da bulunamayan duyuruları iki ikincil kaynaktan ekler ve metinsiz (`liste`) kayıtların metnini tamamlar. Günlük botun alanındaki duyurulara dokunmaz; tekrar çalıştırmak güvenlidir.

- **GitHub:** [ramazansancar/Kvkk-Veri-Ihlal-Bildirimleri-Crawler-go](https://github.com/ramazansancar/Kvkk-Veri-Ihlal-Bildirimleri-Crawler-go) (MIT), KVKK ihlal listesini 2018'den beri tam metinle saklayan bağımsız bir tarayıcı. Metin güncel kayıtlarla aynı kurallarla ayrıştırılır; `Kaynak` = `github.com`, `KaynakUrl` = okunan commit'e sabitlenmiş `data.json` adresi, metin dosyasında KVKK'daki özgün adres.
- **webrecord.media:** Detay yazısı varsa içindeki KVKK metni alınır ("…bildiriminde özetle;" → "bilgilerine yer verilmiştir."; webrecord'un kendi cümleleri alınmaz, Kurul kararı paragrafı bu kopyalarda yoktur). Yazı yoksa yalnız izleyici satırındaki bilgilerle (firma, tarih, kişi sayısı, veri türleri) metinsiz kayıt eklenir.
- Başlığı "(Veri İhlali Bildirimi)" olmasa da Kanun'un 12/5 maddesine dayanan ihlal duyuruları da alınır (ör. "Kamuoyu Duyurusu (İlgili Kişi Şikayeti Üzerine) – Flo…").

**Aralık 2026 tamlık kontrolü:** Bu komutla 8 duyuru eklendi (GitHub'dan 6: kvkk-7453 Flo, 8788, 8965, 8977, 8986, 8987; webrecord'dan 2: kvkk-8780 Makel, kvkk-8766 Udemy metinsiz) ve 2 kaydın metni tamamlandı (kvkk-6829, 8385). 2018–2025 için arşivlenmiş liste sayfaları, KVKK faaliyet raporları ve akademik sayımlar arşivle örtüşüyor. Metni bulunamayan: kvkk-8558, 8766, 8898.

### Dışarıda hazırlanmış ayrıştırma sonuçları (`elle-uygula` komutu)

```bash
dotnet run --project src/Kvkk.Scraper -- elle-uygula <klasör> [model adı]
```

- Klasördeki her `*.json` dosyası `{ "kayıt id": { LLM ile aynı alanlar: ihlal_turu, veri_kategorileri, etkilenen_kisi_toplam... } }` biçimindedir.
- Her değer LLM cevaplarıyla aynı doğrulamadan geçer (sayı ve tarihler metinde geçmeli, kategoriler sabit listeden olmalı); düşen alanlar listelenir.
- Sonuçlar `data/llm-sonuclari.json`'a yazılır; günlük bot bu kayıtları LLM'e bir daha göndermez, `yeniden-ayristir` de onları tekrar uygular.
- `etkilenen_kisi_toplam` bilerek `null` verilip döküm yazılmışsa (kayıt sayısı, üst sınır, "belirlenemedi") kuralın yakaladığı sayı da kaldırılır.

### Başka kaynaklardan ekleme

**`Kvkk.Core` içindeki `Arsiv` sınıfını kullanın**: aynı kayıt (aynı Id veya aynı firma + aynı duyuru tarihi) ikinci kez eklenmez.

**İş bölümü:** Aktarımın görevi veriyi toplayıp eklemektir; kaynakta olan alanları doldurun, gerisini boş bırakın. Metni olan kayıtların yorum gerektiren alanları (ihlal türü, veri kategorileri, sektör, kişi dökümü) sonradan doldurulur: ya botun LLM adımı her gün azar azar (önce yeni KVKK kayıtları), ya da toplu aktarımlarda metinler okunarak hazırlanıp `elle-uygula` ile. Projenin LLM anahtarı paylaşılmaz; aktarım için LLM gerekmez.

```csharp
using Kvkk.Core;

var arsiv = Arsiv.Yukle("data/ihlaller.json");

var kayit = new Ihlal
{
    Id = "webrecord-12345",                 // "{kaynak}-{kaynaktaki no}"; KVKK içerik no'su biliniyorsa "kvkk-{no}" kullanın
    DuyuruTarihi = new DateOnly(2025, 3, 12),
    VeriSorumlusu = "Örnek AŞ",
    EtkilenenKisiSayisi = 12000,            // kaynakta varsa; yoksa boş bırakın
    Kaynak = "webrecord.media",             // "KVKK Sitesi", "webrecord.media", "archive.org" ...
    KaynakUrl = "https://...",
};
// Tür, kategori, sektör vb. yazmaya gerek yok: botun LLM adımı sonradan doldurur.

var (eklendi, _) = arsiv.Ekle(kayit);
arsiv.Kaydet("data/ihlaller.json");
```

- Kaynakta duyuruya ait ne kadar metin varsa `data/metinler/{Id}.txt` olarak kaydedin; detay sayfasında gösterilir ve LLM bu metinden çalışır. Metni olmayan kayıt LLM'e gönderilmez.
- Metin dosyası KVKK kayıtlarıyla aynı biçimde olmalı: önce boş satırsız bir başlık bloğu (başlık, yayınlanma tarihi, kaynak, arşivlenme), **bir boş satır**, sonra duyuru metni. LLM ilk boş satıra kadarki kısmı başlık sayıp atlar; başlıksız yazılan dosyada ilk paragraf kaybolur.
- Metin dosyasını `Kvkk.Scraper` içindeki `MetinDosyasi.Yaz(...)` ile yazmak bu biçimi garanti eder.
- KVKK'nın orijinal sayfası başka bir yerde bulunursa HTML'i `KvkkSayfa.Detay(...)` + `KvkkAyristirici.Ayristir(...)` ile, güncel kayıtlarla birebir aynı şekilde işlenebilir.
- Bilinmeyen alanları boş (null) bırakın; uydurma değer girmeyin.
