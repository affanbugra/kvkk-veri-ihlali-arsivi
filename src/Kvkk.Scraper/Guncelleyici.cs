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
    const int AlarmEsigi = 4;   // günde 2 çalışma → yaklaşık 2 gün üst üste veri alınamazsa alarm
    static readonly TimeSpan Bekleme = TimeSpan.FromSeconds(1.5);

    readonly HttpClient http = YeniIstemci();

    string JsonYolu => Path.Combine(veriKlasoru, "ihlaller.json");
    string DurumYolu => Path.Combine(veriKlasoru, "durum.json");
    string MetinKlasoru => Path.Combine(veriKlasoru, "metinler");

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

        try
        {
            var liste = await ListeyiAlAsync();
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
                    MetniKaydet(ihlal, d.TamMetin);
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

        arsiv.Kaydet(JsonYolu);
        File.WriteAllText(DurumYolu, JsonSerializer.Serialize(durum, Arsiv.Json) + "\n", new UTF8Encoding(false));

        // Tek seferlik aksama normal; üst üste aksama olursa iş kırmızıya düşer ve GitHub e-posta gönderir.
        return durum.ArdisikHataSayisi >= AlarmEsigi ? 2 : 0;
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

    void MetniKaydet(Ihlal i, string tamMetin)
    {
        Directory.CreateDirectory(MetinKlasoru);
        var no = i.Id.Replace("kvkk-", "");
        var icerik = $"""
            {i.Baslik}
            Yayınlanma Tarihi: {i.DuyuruTarihi:dd.MM.yyyy}
            Kaynak: {i.KaynakUrl}
            Arşivlenme: {DateTime.UtcNow:dd.MM.yyyy HH:mm} UTC

            {tamMetin}

            """;
        File.WriteAllText(Path.Combine(MetinKlasoru, $"{i.Id}.txt"), icerik, new UTF8Encoding(false));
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
