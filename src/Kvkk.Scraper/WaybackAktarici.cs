using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kvkk.Core;

namespace Kvkk.Scraper;

/// <summary>
/// KVKK'nın sitesinden kaldırdığı eski ihlal duyurularını archive.org (Wayback Machine) kopyalarından arşive ekler.
///
/// 1. CDX API ile kvkk.gov.tr/Icerik/... altındaki ihlal duyurusu kopyaları listelenir.
/// 2. Arşivlenmiş liste sayfalarından (veri-ihlali-bildirimi?page=N) bir dizin çıkarılır: İçerik No → başlık, yayın tarihi.
///    2020–2025 tasarımında detay sayfası yayın tarihini göstermediği için tarih buradan gelir; ayrıca detay sayfası
///    hiç arşivlenmemiş duyurular da bu dizinden bulunur.
/// 3. Arşivde olmayan her duyuru için okunabilir ilk kopya indirilir, güncel kayıtlarla aynı kurallarla ayrıştırılır
///    ve "kvkk-{no}" kimliğiyle eklenir (Kaynak = "archive.org"). Yorum gerektiren alanları botun LLM adımı sonradan doldurur.
///
/// İstekler arasında beklenir (archive.org dakikada ~15 isteğe izin veriyor); her yanıt diske önbelleklenir,
/// yarıda kesilen ya da tekrar çalıştırılan aktarım archive.org'a aynı isteği ikinci kez göndermez.
/// Bugün KVKK sitesinde duran duyurulara dokunulmaz: onları günlük bot ekler.
/// </summary>
public partial class WaybackAktarici(string veriKlasoru, string onbellekKlasoru)
{
    public const string KaynakAdi = "archive.org";
    const string Cdx = "https://web.archive.org/cdx/search/cdx";
    static readonly TimeSpan Bekleme = TimeSpan.FromSeconds(4.5);
    static readonly TimeSpan CdxGecerlilik = TimeSpan.FromHours(24);
    /// <summary>CDX "length" (sıkıştırılmış boyut). KVKK'nın bot kontrol sayfası ~1 KB'ın altında; gerçek duyurular 5 KB üstü.</summary>
    const int EnKucukBoyut = 1500;
    const int DenenecekKopya = 3;

    readonly HttpClient http = YeniIstemci();
    DateTime sonIstek = DateTime.MinValue;

    string JsonYolu => Path.Combine(veriKlasoru, "ihlaller.json");

    record Kopya(string Zaman, string Adres, int Boyut)
    {
        public string HamAdres => $"https://web.archive.org/web/{Zaman}id_/{Adres}";
        public string GosterimAdresi => $"https://web.archive.org/web/{Zaman}/{Adres}";
    }

    record DizinOgesi(ListeOgesi Oge, DateOnly? Tarih, string ListeAdresi);

    public static string VarsayilanOnbellek() =>
        Environment.GetEnvironmentVariable("KVKK_ONBELLEK")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "kvkk-arsiv", "wayback");

    public async Task<int> CalistirAsync(int? enFazla = null)
    {
        var arsiv = Arsiv.Yukle(JsonYolu);
        // Günlük botun alanı: KVKK sitesinden alınmış en eski kaydın numarası ve sonrası.
        var canliBaslangic = arsiv.Kayitlar.Where(x => x.Kaynak == "KVKK Sitesi")
            .Select(x => No(x.Id)).OfType<int>().DefaultIfEmpty(int.MaxValue).Min();

        Console.WriteLine("1/3 archive.org'daki duyuru kopyaları listeleniyor…");
        var detaylar = await DetayKopyalariAsync();
        Console.WriteLine($"    {detaylar.Count} duyurunun en az bir okunabilir kopyası var.");

        Console.WriteLine("2/3 Arşivlenmiş liste sayfalarından dizin çıkarılıyor…");
        var dizin = await DizinAsync();
        Console.WriteLine($"    Dizinde {dizin.Count} duyuru ({dizin.Values.Count(x => x.Tarih is not null)} tanesi tarihli).");

        // Adresi yalnız firma adından oluşan duyuru sayfaları (ör. /Icerik/6829/Hanon-Automotive-...) 1. adımdaki
        // "ihlal" filtresine takılmaz. Liste sayfasında görülüp kopyası bulunamayanlar numarayla ayrıca sorulur;
        // sayfanın gerçekten ihlal duyurusu olduğunu yine başlık kontrolü belirler.
        var metinsiz = arsiv.Kayitlar.Where(x => x.AyristirmaYontemi == "liste").Select(x => No(x.Id)).OfType<int>().ToHashSet();
        var sorulacak = dizin.Keys
            .Where(no => no < canliBaslangic && !detaylar.ContainsKey(no) && (!arsiv.VarMi($"kvkk-{no}") || metinsiz.Contains(no)))
            .Order().ToList();
        if (sorulacak.Count > 0)
        {
            Console.WriteLine($"    Adresinde \"ihlal\" geçmeyen kopyalar için {sorulacak.Count} duyuru numarasıyla soruluyor…");
            foreach (var no in sorulacak)
            {
                try
                {
                    var kopyalar = (await CdxAsync($"cdx-icerik-{no}.txt",
                            $"{Cdx}?url=kvkk.gov.tr/Icerik/{no}/&matchType=prefix&filter=statuscode:200&fl=timestamp,original,length"))
                        .Where(k => k.Boyut >= EnKucukBoyut).ToList();
                    if (kopyalar.Count > 0) detaylar[no] = kopyalar;
                }
                catch (Exception ex) { Console.Error.WriteLine($"    ! {no}: {ex.Message}"); }
            }
        }

        var tumu = detaylar.Keys.Union(dizin.Keys).ToList();
        var adaylar = tumu.Where(no => no < canliBaslangic && !arsiv.VarMi($"kvkk-{no}")).Order().ToList();
        Console.WriteLine($"3/3 {tumu.Count} duyurudan {adaylar.Count} tanesi arşivde yok " +
                          $"({tumu.Count(no => no >= canliBaslangic)} tanesi günlük botun alanında, atlandı).");
        if (enFazla is int n && adaylar.Count > n) { adaylar = adaylar.Take(n).ToList(); Console.WriteLine($"    Bu çalışmada ilk {n} tanesi işlenecek."); }

        int detayli = 0, sadeceDizin = 0, mukerrer = 0;
        var basarisiz = new List<string>();
        foreach (var no in adaylar)
        {
            try
            {
                var dizinOgesi = dizin.GetValueOrDefault(no);
                var aday = detaylar.TryGetValue(no, out var kopyalar) ? await DetaydanAsync(no, kopyalar, dizinOgesi) : null;
                aday ??= dizinOgesi is null ? null : DizindenOlustur(no, dizinOgesi);
                if (aday is null) { basarisiz.Add($"{no}: okunabilir kopya bulunamadı"); continue; }

                var (eklendi, mevcut) = arsiv.Ekle(aday.Kayit);
                if (!eklendi) { mukerrer++; Console.WriteLine($"  = {no}: {mevcut.Id} ile aynı kayıt (firma + tarih), eklenmedi"); continue; }
                if (aday.Metin is not null) { MetinDosyasi.Yaz(veriKlasoru, aday.Kayit, aday.Metin, aday.OzgunAdres); detayli++; }
                else sadeceDizin++;
                arsiv.Kaydet(JsonYolu);   // her kayıttan sonra: yarıda kesilse de eklenenler kaybolmaz
                Console.WriteLine($"  + {aday.Kayit.DuyuruTarihi?.ToString("dd.MM.yyyy") ?? "tarihsiz  "}  {aday.Kayit.VeriSorumlusu}{(aday.Metin is null ? "  (yalnız dizin, metin yok)" : "")}");
            }
            catch (Exception ex)
            {
                basarisiz.Add($"{no}: {ex.Message}");
                Console.Error.WriteLine($"  ! {no}: {ex.Message}");
            }
        }

        // Arşivde metinsiz ("liste") duran kayıtlar: okunabilir kopya bulunduysa metin eklenir ve kayıt kurallarla yeniden ayrıştırılır.
        int tamamlanan = 0;
        foreach (var no in metinsiz.Where(detaylar.ContainsKey).Order())
        {
            try
            {
                var sira = arsiv.Kayitlar.FindIndex(x => x.Id == $"kvkk-{no}");
                var aday = await DetaydanAsync(no, detaylar[no], dizin.GetValueOrDefault(no));
                if (aday?.Metin is null) continue;
                var eski = arsiv.Kayitlar[sira];
                aday.Kayit.DuyuruTarihi ??= eski.DuyuruTarihi;
                aday.Kayit.EklenmeZamani = eski.EklenmeZamani;
                arsiv.Kayitlar[sira] = aday.Kayit;
                MetinDosyasi.Yaz(veriKlasoru, aday.Kayit, aday.Metin, aday.OzgunAdres);
                arsiv.Kaydet(JsonYolu);
                tamamlanan++;
                Console.WriteLine($"  ~ {aday.Kayit.DuyuruTarihi:dd.MM.yyyy}  {aday.Kayit.VeriSorumlusu}  (metni eklendi)");
            }
            catch (Exception ex)
            {
                basarisiz.Add($"{no}: {ex.Message}");
                Console.Error.WriteLine($"  ! {no}: {ex.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Eklendi: {detayli + sadeceDizin} ({detayli} tam metinli, {sadeceDizin} yalnız dizin bilgisiyle). " +
                          $"Metni tamamlanan: {tamamlanan}. Aynı kayıt olduğu için atlanan: {mukerrer}. Başarısız: {basarisiz.Count}.");
        foreach (var b in basarisiz) Console.WriteLine($"  ! {b}");
        if (basarisiz.Count > 0) Console.WriteLine("Başarısız olanlar sonraki çalıştırmada tekrar denenir.");
        return 0;
    }

    record Aday(Ihlal Kayit, string? Metin, string? OzgunAdres);

    async Task<Aday?> DetaydanAsync(int no, List<Kopya> kopyalar, DizinOgesi? dizinOgesi)
    {
        // Yayına en yakın (en eski) kopyalar önce denenir.
        foreach (var k in kopyalar.OrderBy(x => x.Zaman, StringComparer.Ordinal).Take(DenenecekKopya))
        {
            var html = await GetirAsync(k.HamAdres);
            if (KvkkSayfa.KontrolSayfasiMi(html)) continue;
            var d = KvkkSayfa.Detay(html);
            if (d is null || !KvkkSayfa.IhlalBasligiMi(d.Baslik) || d.TamMetin.Length < 200) continue;

            var kayit = KvkkAyristirici.Ayristir(no.ToString(), k.Adres, d.Baslik,
                d.YayinTarihi ?? dizinOgesi?.Oge.TarihMetni, d.Maddeler, d.TamMetin);
            kayit.Kaynak = KaynakAdi;
            kayit.KaynakUrl = k.GosterimAdresi;
            return new(kayit, d.TamMetin, k.Adres);
        }
        return null;
    }

    /// <summary>Detay sayfası okunamayan duyuru: sadece liste sayfasındaki bilgiler (başlık, tarih) kullanılır.</summary>
    static Aday DizindenOlustur(int no, DizinOgesi o)
    {
        var (firma, web) = KvkkAyristirici.FirmaVeWeb(o.Oge.Baslik);
        return new(new Ihlal
        {
            Id = $"kvkk-{no}",
            Baslik = o.Oge.Baslik,
            VeriSorumlusu = firma,
            WebSitesi = web,
            DuyuruTarihi = o.Tarih,
            Sektor = Siniflandirici.Sektor(firma + " " + web),
            Kaynak = KaynakAdi,
            KaynakUrl = o.ListeAdresi,
            AyristirmaYontemi = "liste",   // tam metin yok: analiz edilemez (bkz. Ihlal.AnalizDurumu)
        }, null, null);
    }

    // ---- 1. Detay kopyaları -------------------------------------------------

    async Task<Dictionary<int, List<Kopya>>> DetayKopyalariAsync()
    {
        var satirlar = await CdxAsync("cdx-detay.txt",
            $"{Cdx}?url=kvkk.gov.tr/Icerik/&matchType=prefix&filter=statuscode:200" +
            $"&filter=original:{Uri.EscapeDataString(".*[Ii]hlal.*")}&fl=timestamp,original,length");
        var sonuc = new Dictionary<int, List<Kopya>>();
        foreach (var k in satirlar)
        {
            var m = IcerikRegex().Match(k.Adres);
            if (!m.Success || k.Boyut < EnKucukBoyut) continue;
            // "Kamuoyu-Duyurusu-Veri-Ihlali-Bildirimi-..." (yazım hatalı "Kamuo-yu" dahil); seminer, karar özeti vb. dışarıda kalır.
            var slug = m.Groups[2].Value.ToLowerInvariant().Replace("-", "");
            if (!slug.Contains("kamuoyuduyurusu") || !slug.Contains("ihlal")) continue;
            var no = int.Parse(m.Groups[1].Value);
            (sonuc.TryGetValue(no, out var l) ? l : sonuc[no] = []).Add(k);
        }
        return sonuc;
    }

    // ---- 2. Liste sayfalarından dizin ---------------------------------------

    async Task<Dictionary<int, DizinOgesi>> DizinAsync()
    {
        var kopyalar = (await CdxAsync("cdx-liste.txt",
                $"{Cdx}?url=kvkk.gov.tr/veri-ihlali-bildirimi&matchType=prefix&filter=statuscode:200&collapse=digest&fl=timestamp,original,length"))
            .Where(k => k.Boyut >= EnKucukBoyut).OrderBy(k => k.Zaman, StringComparer.Ordinal).ToList();
        Console.WriteLine($"    {kopyalar.Count} liste sayfası kopyası taranacak (önbellekte olmayanlar indirilir).");

        var dizin = new Dictionary<int, DizinOgesi>();
        for (var i = 0; i < kopyalar.Count; i++)
        {
            var k = kopyalar[i];
            try
            {
                var html = await GetirAsync(k.HamAdres);
                if (KvkkSayfa.KontrolSayfasiMi(html)) continue;
                foreach (var oge in KvkkSayfa.Liste(html))
                {
                    var no = int.Parse(oge.IcerikNo);
                    var tarih = KvkkAyristirici.TurkceTarih(oge.TarihMetni);
                    // İlk görülen kalır; tarihsiz bir kayıt sonradan tarihli bir kopyayla iyileştirilir.
                    if (!dizin.TryGetValue(no, out var eski) || (eski.Tarih is null && tarih is not null))
                        dizin[no] = new(oge, tarih, k.GosterimAdresi);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"    ! liste kopyası {k.Zaman} okunamadı: {ex.Message}"); }
            if ((i + 1) % 25 == 0) Console.WriteLine($"    {i + 1}/{kopyalar.Count} liste sayfası, dizinde {dizin.Count} duyuru");
        }
        return dizin;
    }

    // ---- Ağ ve önbellek -----------------------------------------------------

    async Task<List<Kopya>> CdxAsync(string onbellekAdi, string url)
    {
        var yol = Path.Combine(onbellekKlasoru, onbellekAdi);
        string metin;
        if (File.Exists(yol) && DateTime.UtcNow - File.GetLastWriteTimeUtc(yol) < CdxGecerlilik)
            metin = await File.ReadAllTextAsync(yol);
        else
        {
            metin = await IndirAsync(url);
            // CDX yoğunken 200 ile bir HTML hata sayfası döndürebiliyor; bu önbelleğe yazılmamalı.
            if (metin.TrimStart().StartsWith('<')) throw new Exception("archive.org CDX servisi beklenmeyen bir yanıt döndürdü; biraz sonra tekrar deneyin.");
            Directory.CreateDirectory(onbellekKlasoru);
            await File.WriteAllTextAsync(yol, metin);
        }
        var sonuc = new List<Kopya>();
        foreach (var satir in metin.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = satir.Split(' ');
            if (p.Length == 3 && int.TryParse(p[2], out var boyut)) sonuc.Add(new(p[0], p[1], boyut));
        }
        return sonuc;
    }

    async Task<string> GetirAsync(string url)
    {
        var anahtar = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24].ToLowerInvariant();
        var yol = Path.Combine(onbellekKlasoru, "sayfalar", anahtar + ".html");
        if (File.Exists(yol)) return await File.ReadAllTextAsync(yol);
        var html = await IndirAsync(url);
        Directory.CreateDirectory(Path.GetDirectoryName(yol)!);
        await File.WriteAllTextAsync(yol, html);
        return html;
    }

    async Task<string> IndirAsync(string url)
    {
        for (var deneme = 1; ; deneme++)
        {
            var bekle = sonIstek + Bekleme - DateTime.UtcNow;
            if (bekle > TimeSpan.Zero) await Task.Delay(bekle);
            sonIstek = DateTime.UtcNow;
            try
            {
                using var yanit = await http.GetAsync(url);
                if (yanit.StatusCode == HttpStatusCode.TooManyRequests || (int)yanit.StatusCode >= 500)
                    throw new HttpRequestException($"HTTP {(int)yanit.StatusCode}");
                yanit.EnsureSuccessStatusCode();
                var bayt = await yanit.Content.ReadAsByteArrayAsync();
                // Bazı kopyalar sıkıştırılmış hâliyle saklanmış: içerik hâlâ gzip ise aç.
                if (bayt.Length > 2 && bayt[0] == 0x1f && bayt[1] == 0x8b)
                {
                    using var gz = new GZipStream(new MemoryStream(bayt), CompressionMode.Decompress);
                    using var acik = new MemoryStream();
                    await gz.CopyToAsync(acik);
                    bayt = acik.ToArray();
                }
                return Encoding.UTF8.GetString(bayt);
            }
            catch (Exception ex) when (deneme < 4 && ex is HttpRequestException or TaskCanceledException or IOException)
            {
                var sure = TimeSpan.FromSeconds(20 * deneme);
                Console.Error.WriteLine($"    … archive.org yanıt vermedi ({ex.Message}); {sure.TotalSeconds:0} sn sonra tekrar ({deneme}/3)");
                await Task.Delay(sure);
            }
        }
    }

    static int? No(string id) => id.StartsWith("kvkk-") && int.TryParse(id[5..], out var n) ? n : null;

    static HttpClient YeniIstemci()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(90),
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("KvkkIhlalArsivi/1.0 (kamuya acik duyuru arsivi; archive.org aktarimi)");
        return h;
    }

    [GeneratedRegex(@"/Icerik(?:%20)?/(\d+)/([^?#]*)", RegexOptions.IgnoreCase)] private static partial Regex IcerikRegex();
}
