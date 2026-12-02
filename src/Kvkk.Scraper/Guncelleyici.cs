using System.Text;
using System.Text.Json;
using Kvkk.Core;

namespace Kvkk.Scraper;

/// <summary>
/// KVKK sitesindeki güncel duyuruları arşivle karşılaştırır ve eksikleri ekler.
/// Site tarayıcı kontrolü döndürürse bu çalışma atlanır; bir sonraki çalışma eksikleri tamamlar
/// (duyurular sitede 60 gün kaldığı için birkaç günlük aksama kayıp yaratmaz).
/// </summary>
public class Guncelleyici(string veriKlasoru)
{
    const string ListeUrl = "https://www.kvkk.gov.tr/veri-ihlali-bildirimi";
    static readonly TimeSpan Bekleme = TimeSpan.FromSeconds(1.5);

    // Çalışma sıklığından bağımsız ayarlar (ortam değişkeniyle değiştirilebilir; kurumda limitsiz modelle büyütülür):
    /// <summary>Son başarılı çekimden bu kadar saat geçmişse ve bu çalışma da başarısızsa alarm (iş kırmızıya düşer).</summary>
    static readonly double AlarmSaati = Ayar("KVKK_ALARM_SAAT", 36);
    /// <summary>Bir çalışmada LLM'e gönderilecek en fazla kayıt. Yeni KVKK kayıtları her zaman önce gelir.</summary>
    static readonly int LlmEnFazlaKayit = (int)Ayar("LLM_EN_FAZLA_KAYIT", 60);
    /// <summary>LLM adımının üst süre sınırı (dakika); kalanlar sonraki çalışmada işlenir.</summary>
    static readonly TimeSpan LlmSureSiniri = TimeSpan.FromMinutes(Ayar("LLM_SURE_DK", 25));
    /// <summary>LLM'e aynı anda gönderilen istek sayısı (EVREN hesap başına en fazla 2'ye izin veriyor).</summary>
    static readonly int LlmParalel = Math.Max(1, (int)Ayar("LLM_PARALEL", 2));

    static double Ayar(string ad, double varsayilan) =>
        double.TryParse(Environment.GetEnvironmentVariable(ad), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 ? d : varsayilan;

    readonly HttpClient http = YeniIstemci();

    string JsonYolu => Path.Combine(veriKlasoru, "ihlaller.json");
    string DurumYolu => Path.Combine(veriKlasoru, "durum.json");
    string LlmYolu => Path.Combine(veriKlasoru, "llm-sonuclari.json");

    public async Task<int> CalistirAsync()
    {
        var arsiv = Arsiv.Yukle(JsonYolu);
        var oncekiDurum = File.Exists(DurumYolu)
            ? JsonSerializer.Deserialize<CekimDurumu>(File.ReadAllText(DurumYolu), Arsiv.Json) : null;
        var durum = new CekimDurumu
        {
            SonKontrol = DateTime.UtcNow,
            SonBasariliKontrol = oncekiDurum?.SonBasariliKontrol,
        };

        var saat = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var liste = await ListeyiAlAsync();
            Console.WriteLine($"Liste alındı ({saat.Elapsed.TotalSeconds:0} sn).");
            durum.SitedekiDuyuruSayisi = liste.Count;
            var tarihler = liste.Select(x => KvkkAyristirici.TurkceTarih(x.TarihMetni)).Where(x => x is not null).ToList();
            durum.SitedekiEnYeniDuyuru = tarihler.Max();
            durum.SitedekiEnEskiDuyuru = tarihler.Min();

            var eksikler = liste.Where(x => !arsiv.VarMi($"kvkk-{x.IcerikNo}")).ToList();
            Console.WriteLine($"Sitede {liste.Count} duyuru var, {eksikler.Count} tanesi arşivde yok.");

            var alinamayan = new List<string>();
            foreach (var oge in eksikler)
            {
                await Task.Delay(Bekleme);
                try
                {
                    var html = await GetAsync(oge.Url);
                    var d = KvkkSayfa.Detay(html) ?? throw new Exception("duyuru içeriği okunamadı");
                    var ihlal = KvkkAyristirici.Ayristir(oge.IcerikNo, oge.Url, d.Baslik, d.YayinTarihi ?? oge.TarihMetni, d.Maddeler, d.TamMetin);
                    MetinDosyasi.Yaz(veriKlasoru, ihlal, d.TamMetin);
                    if (arsiv.Ekle(ihlal).eklendi)
                    {
                        durum.BuCalismadaEklenen++;
                        Console.WriteLine($"  + {ihlal.DuyuruTarihi:dd.MM.yyyy}  {ihlal.VeriSorumlusu}");
                    }
                    arsiv.Kaydet(JsonYolu);   // her kayıttan sonra: yarıda kesilse de eklenenler kaybolmaz
                }
                catch (KontrolSayfasiException) { throw; }   // site engelliyorsa devam etmenin anlamı yok
                catch (Exception ex)
                {
                    alinamayan.Add(oge.IcerikNo);
                    Console.Error.WriteLine($"  ! {oge.Baslik}: {ex.Message} (sonraki çalışmada tekrar denenecek)");
                }
            }

            durum.ArsivdeOlanSayisi = liste.Count(x => arsiv.VarMi($"kvkk-{x.IcerikNo}"));
            if (alinamayan.Count > 0)
                throw new Exception($"{alinamayan.Count} duyuru alınamadı ({string.Join(", ", alinamayan)}); sonraki çalışmada tamamlanacak.");
            durum.Basarili = true;
            durum.SonBasariliKontrol = durum.SonKontrol;
        }
        catch (Exception ex)
        {
            durum.Basarili = false;
            durum.Hata = ex.Message;
            durum.ArdisikHataSayisi = (oncekiDurum?.ArdisikHataSayisi ?? 0) + 1;
            Console.Error.WriteLine($"Çekim başarısız ({durum.ArdisikHataSayisi}. kez üst üste): {ex.Message}");
        }

        Console.WriteLine($"Çekim adımı bitti ({saat.Elapsed.TotalSeconds:0} sn).");
        // LLM adımı çekimden bağımsız: başarısız olsa da arşiv ve durum etkilenmez.
        var llmSaati = System.Diagnostics.Stopwatch.StartNew();
        await LlmIleZenginlestirAsync(arsiv);
        Console.WriteLine($"LLM adımı bitti ({llmSaati.Elapsed.TotalMinutes:0.0} dk).");

        arsiv.Kaydet(JsonYolu);
        File.WriteAllText(DurumYolu, JsonSerializer.Serialize(durum, Arsiv.Json) + "\n", new UTF8Encoding(false));

        // Tek seferlik aksama normal; uzun süre (varsayılan 36 saat) veri alınamazsa iş kırmızıya düşer ve GitHub e-posta gönderir.
        // Süreye bağlı olduğu için çalışma sıklığı değişse de (3 saatte bir, kurumda saatte bir) alarm aynı kalır.
        var alarm = !durum.Basarili && (durum.SonBasariliKontrol is { } son
            ? DateTime.UtcNow - son > TimeSpan.FromHours(AlarmSaati)
            : durum.ArdisikHataSayisi >= 12);
        return alarm ? 2 : 0;
    }

    /// <summary>
    /// Henüz LLM'den geçmemiş ve tam metni olan kayıtları LLM ile zenginleştirir.
    /// Sıra: önce KVKK sitesinden gelen yeni kayıtlar, sonra eski arşiv kayıtları (webrecord.media, archive.org...);
    /// her grup içinde en yeniler önce. Böylece eski kayıt yığını yeni duyuruların işlenmesini geciktirmez.
    /// LLM ayarı yoksa, servis yanıt vermezse ya da kota bittiyse sessizce atlanır; kayıtlar olduğu gibi kalır
    /// ve sonraki çalışmalarda tekrar denenir.
    /// </summary>
    async Task LlmIleZenginlestirAsync(Arsiv arsiv)
    {
        using var llm = LlmAyristirici.OrtamdanOlustur();
        if (llm is null) { Console.WriteLine("LLM ayarı yok; kayıtlar sadece kurallarla işlendi."); return; }

        var sonuclar = LlmSonuclari.Yukle(LlmYolu);
        var elle = ElleDuzeltmeler.Yukle(veriKlasoru);
        var adaylar = arsiv.Kayitlar
            .Where(x => !sonuclar.ContainsKey(x.Id) && !string.IsNullOrWhiteSpace(LlmKarsilastirma.Metin(veriKlasoru, x.Id)))
            .OrderByDescending(x => x.Kaynak == "KVKK Sitesi")
            .ThenByDescending(x => x.DuyuruTarihi)
            .Take(LlmEnFazlaKayit)
            .ToList();
        var eskiSayisi = adaylar.Count(x => x.Kaynak != "KVKK Sitesi");
        if (adaylar.Count == 0) return;
        Console.WriteLine($"LLM ({llm.Model}): {adaylar.Count} kayıt işlenecek ({adaylar.Count - eskiSayisi} KVKK, {eskiSayisi} eski arşiv), " +
                          $"aynı anda {LlmParalel} istek, en fazla {LlmSureSiniri.TotalMinutes:0} dk.");

        using var sure = new CancellationTokenSource(LlmSureSiniri);
        var kilit = new object();
        try
        {
            // Sıra korunur (yeni KVKK kayıtları önce); istekler LlmParalel kadar aynı anda gider.
            await Parallel.ForEachAsync(adaylar, new ParallelOptions { MaxDegreeOfParallelism = LlmParalel, CancellationToken = sure.Token },
                async (kayit, iptal) =>
                {
                    var metin = LlmKarsilastirma.Metin(veriKlasoru, kayit.Id)!;
                    var sonuc = await llm.AyristirAsync(kayit.Baslik, metin, iptal);
                    lock (kilit)
                    {
                        if (sonuc is null) { Console.WriteLine($"  LLM yanıt vermedi, sonra denenecek: {kayit.VeriSorumlusu} ({llm.SonHata})"); return; }
                        sonuc.Model = llm.Model;
                        sonuc.Uygula(kayit, llm.Model);
                        elle.Uygula(kayit);
                        sonuclar[kayit.Id] = sonuc;
                        // Her kayıttan sonra yazılır: süre dolsa ya da iş kesilse de işlenenler kaybolmaz.
                        LlmSonuclari.Kaydet(LlmYolu, sonuclar);
                        arsiv.Kaydet(JsonYolu);
                        Console.WriteLine($"  LLM ✓ {DateTime.Now:HH:mm:ss} {kayit.VeriSorumlusu}");
                    }
                });
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine($"LLM süre sınırı ({LlmSureSiniri.TotalMinutes} dk) doldu; kalan kayıtlar sonraki çalışmada işlenecek.");
        }
        catch (LlmKullanilamazException ex)
        {
            Console.WriteLine($"LLM kullanılamıyor, bu çalışmada atlandı: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"LLM adımında beklenmeyen hata, atlandı: {ex.Message}");
        }
    }

    async Task<List<ListeOgesi>> ListeyiAlAsync()
    {
        var ilk = await GetAsync(ListeUrl);
        var sonSayfa = KvkkSayfa.SonSayfa(ilk);
        var liste = KvkkSayfa.Liste(ilk);
        if (liste.Count == 0) throw new Exception("Liste sayfasında duyuru bulunamadı (sayfa yapısı değişmiş olabilir).");

        for (var p = 2; p <= sonSayfa; p++)
        {
            await Task.Delay(Bekleme);
            liste.AddRange(KvkkSayfa.Liste(await GetAsync($"{ListeUrl}?page={p}")));
        }
        return liste.DistinctBy(x => x.IcerikNo).ToList();
    }

    async Task<string> GetAsync(string url)
    {
        for (var deneme = 1; ; deneme++)
        {
            try
            {
                var html = await http.GetStringAsync(url);
                if (KvkkSayfa.KontrolSayfasiMi(html)) throw new KontrolSayfasiException();
                return html;
            }
            catch (Exception ex) when (deneme < 3 && ex is TaskCanceledException or HttpRequestException)
            {
                Console.Error.WriteLine($"  … {url} yanıt vermedi ({deneme}. deneme), tekrar deneniyor");
                await Task.Delay(TimeSpan.FromSeconds(5 * deneme));
            }
        }
    }

    static HttpClient YeniIstemci()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("KvkkIhlalArsivi/1.0 (kamuya acik duyuru arsivi; gunde 2 kontrol)");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("tr-TR");
        return h;
    }
}

public class KontrolSayfasiException()
    : Exception("KVKK sitesi tarayıcı kontrolü döndürdü; bu çalışma atlandı, sonraki çalışmada tekrar denenecek.");
