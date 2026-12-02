using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Kvkk.Core;

namespace Kvkk.Scraper;

/// <summary>
/// archive.org'da bulunamayan duyuruları ikincil kaynaklardan ekler ve metinsiz ("liste") kayıtları tamamlar.
///
/// 1. GitHub'daki bağımsız KVKK ihlal listesi tarayıcısı (ramazansancar/Kvkk-Veri-Ihlal-Bildirimleri-Crawler-go, MIT):
///    KVKK duyurularının tam metnini 2018'den beri saklıyor. Okunan veri, o anki commit'e sabitlenmiş adresle kaynak gösterilir.
/// 2. webrecord.media KVKK ihlal izleyicisi: detay yazısı varsa içindeki KVKK metni ("…bildiriminde özetle;" →
///    "bilgilerine yer verilmiştir."; webrecord'un kendi giriş cümleleri alınmaz). Yazı yoksa yalnız izleyici satırındaki
///    bilgiler (firma, tarih, kişi sayısı, veri türleri) metinsiz kayıt olarak eklenir.
///
/// Yalnız arşivde olmayan (ya da metinsiz duran) ve günlük botun alanı dışındaki duyurular ele alınır.
/// Tekrar çalıştırmak güvenlidir; "--kuru" ile hiçbir şey yazmadan ne yapılacağını gösterir.
/// </summary>
public partial class EkKaynakAktarici(string veriKlasoru)
{
    public const string GitHubKaynak = "github.com";
    public const string WebrecordKaynak = "webrecord.media";
    const string GitHubDepo = "ramazansancar/Kvkk-Veri-Ihlal-Bildirimleri-Crawler-go";
    const string WebrecordListe = "https://webrecord.media/kvkk-veri-ihlalleri/";
    static readonly TimeSpan Bekleme = TimeSpan.FromSeconds(3);
    static readonly HtmlParser Parser = new();
    static readonly System.Globalization.CompareInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    readonly HttpClient http = YeniIstemci();
    DateTime sonIstek = DateTime.MinValue;
    Arsiv arsiv = null!;
    bool kuru;
    int eklenen, tamamlanan, guncellenen;

    string JsonYolu => Path.Combine(veriKlasoru, "ihlaller.json");

    public async Task<int> CalistirAsync(bool kuruCalisma)
    {
        kuru = kuruCalisma;
        arsiv = Arsiv.Yukle(JsonYolu);
        // Günlük botun alanı: KVKK sitesinden alınmış en eski kaydın numarası ve sonrası.
        var canliBaslangic = arsiv.Kayitlar.Where(x => x.Kaynak == "KVKK Sitesi")
            .Select(x => No(x.Id)).OfType<int>().DefaultIfEmpty(int.MaxValue).Min();
        if (kuru) Console.WriteLine("Kuru çalışma: arşive hiçbir şey yazılmayacak.");

        Console.WriteLine($"1/2 GitHub: {GitHubDepo}");
        await GitHubAsync(canliBaslangic);
        Console.WriteLine($"2/2 webrecord.media KVKK ihlal izleyicisi");
        await WebrecordAsync(canliBaslangic);

        if (!kuru && eklenen + tamamlanan + guncellenen > 0) arsiv.Kaydet(JsonYolu);
        Console.WriteLine();
        Console.WriteLine($"Eklenen: {eklenen}. Metni tamamlanan: {tamamlanan}. Webrecord satırından yenilenen: {guncellenen}.{(kuru ? " (kuru çalışma, yazılmadı)" : "")}");
        var metinsiz = arsiv.Kayitlar.Where(x => x.AyristirmaYontemi == "liste").Select(x => x.Id).Order().ToList();
        if (metinsiz.Count > 0) Console.WriteLine($"Hâlâ metni olmayan kayıtlar: {string.Join(", ", metinsiz)}");
        return 0;
    }

    // ---- 1. GitHub ------------------------------------------------------------

    async Task GitHubAsync(int canliBaslangic)
    {
        var sha = JsonNode.Parse(await IndirAsync($"https://api.github.com/repos/{GitHubDepo}/commits?path=data.json&per_page=1"))!
            .AsArray()[0]!["sha"]!.GetValue<string>();
        var kaynakUrl = $"https://github.com/{GitHubDepo}/blob/{sha}/data.json";
        var veri = JsonNode.Parse(await IndirAsync($"https://raw.githubusercontent.com/{GitHubDepo}/{sha}/data.json"))!.AsArray();
        Console.WriteLine($"    {veri.Count} kayıt (commit {sha[..7]})");

        foreach (var x in veri.OfType<JsonObject>())
        {
            var url = x["url"]?.GetValue<string>() ?? "";
            if (No(url) is not int no || no >= canliBaslangic) continue;
            var mevcut = arsiv.Kayitlar.FirstOrDefault(k => k.Id == $"kvkk-{no}");
            if (mevcut is not null && mevcut.AyristirmaYontemi != "liste") continue;

            var baslik = KvkkAyristirici.Temizle(x["title"]?.GetValue<string>() ?? "");
            var icerik = x["content"]?.GetValue<string>() ?? "";
            if (!IhlalDuyurusuMu(baslik, icerik))
            {
                if (mevcut is null) Console.WriteLine($"  - {no}: ihlal duyurusu değil, atlandı ({baslik})");
                continue;
            }
            var (maddeler, tamMetin) = DuzMetin(icerik);
            if (tamMetin.Length < 200) continue;
            var kayit = KvkkAyristirici.Ayristir(no.ToString(), url, baslik, x["date"]?.GetValue<string>(), maddeler, tamMetin);
            kayit.Kaynak = GitHubKaynak;
            kayit.KaynakUrl = kaynakUrl;
            Kaydet(kayit, tamMetin, url, mevcut);
        }
    }

    /// <summary>
    /// "(Veri İhlali Bildirimi)" başlıklılar ve başlığı farklı olsa da Kanun'un 12/5 maddesine dayanan ihlal duyuruları
    /// (ör. "Kamuoyu Duyurusu (İlgili Kişi Şikayeti Üzerine) – Flo…"). Kurul kararı ve genel duyurular dışarıda kalır.
    /// </summary>
    static bool IhlalDuyurusuMu(string baslik, string metin) =>
        KvkkSayfa.IhlalBasligiMi(baslik)
        || (baslik.StartsWith("Kamuoyu Duyurusu", StringComparison.OrdinalIgnoreCase)
            && Madde12Bes().IsMatch(metin) && metin.Contains("ihlal", StringComparison.OrdinalIgnoreCase));

    /// <summary>GitHub verisindeki düz metin: paragraflar boş satırla, maddeler "- " ile ayrılmış.</summary>
    static (List<string> maddeler, string tamMetin) DuzMetin(string icerik)
    {
        var maddeler = new List<string>();
        var satirlar = new List<string>();
        foreach (var ham in icerik.Split('\n'))
        {
            var t = KvkkAyristirici.Temizle(ham);
            if (t.Length == 0) continue;
            if (t.StartsWith("- ") || t.StartsWith("• ")) { t = t[2..].Trim(); maddeler.Add(t); satirlar.Add("• " + t); }
            else satirlar.Add(t);
        }
        return (maddeler, string.Join("\n\n", satirlar));
    }

    // ---- 2. webrecord.media ---------------------------------------------------

    async Task WebrecordAsync(int canliBaslangic)
    {
        var doc = Parser.ParseDocument(await IndirAsync(WebrecordListe));
        var satirlar = doc.QuerySelectorAll("[data-year]").ToList();
        Console.WriteLine($"    {satirlar.Count} satır");
        foreach (var satir in satirlar)
        {
            var kvkkUrl = satir.QuerySelector("a[href*='kvkk.gov.tr/Icerik/']")?.GetAttribute("href");
            if (No(kvkkUrl ?? "") is not int no || no >= canliBaslangic) continue;   // KVKK numarası olmayan satır eşleştirilemez
            var mevcut = arsiv.Kayitlar.FirstOrDefault(k => k.Id == $"kvkk-{no}");
            if (mevcut is not null && mevcut.AyristirmaYontemi != "liste") continue;

            var parca = Parcalar(satir);
            var firma = parca.FirstOrDefault() ?? "";
            var tarih = Deger(parca, "KVKK duyurusu");
            var yazi = satir.QuerySelector("a[href^='/kvkk-veri-ihlali-duyurusu-']")?.GetAttribute("href");

            if (yazi is not null)
            {
                var yaziUrl = new Uri(new Uri(WebrecordListe), yazi).ToString();
                var (maddeler, metin) = YazidakiKvkkMetni(await IndirAsync(yaziUrl));
                if (metin is not null)
                {
                    var kayit = KvkkAyristirici.Ayristir(no.ToString(), kvkkUrl!, firma, null, maddeler, metin);
                    kayit.DuyuruTarihi = KvkkAyristirici.Tarih(tarih ?? "");
                    kayit.Kaynak = WebrecordKaynak;
                    kayit.KaynakUrl = yaziUrl;
                    Kaydet(kayit, metin, kvkkUrl, mevcut);
                    continue;
                }
            }
            var satirKaydi = SatirdanOlustur(no, firma, parca, tarih);
            if (mevcut is null) Kaydet(satirKaydi, null, null, null);
            else if (mevcut.Kaynak == WebrecordKaynak)
            {
                // Önceki çalıştırmada webrecord satırından eklenmiş metinsiz kayıt: satırdaki güncel bilgilerle yenilenir.
                satirKaydi.EklenmeZamani = mevcut.EklenmeZamani;
                arsiv.Kayitlar[arsiv.Kayitlar.IndexOf(mevcut)] = satirKaydi;
                guncellenen++;
            }
        }
    }

    /// <summary>Satırdaki görünen metin parçaları sırasıyla ("Udemy Inc.", "udemy.com", …, "KVKK duyurusu", "03.06.2026", …).</summary>
    static List<string> Parcalar(IElement satir) =>
        Regex.Replace(satir.InnerHtml, "<[^>]+>", "\n").Split('\n')
            .Select(t => KvkkAyristirici.Temizle(WebUtility.HtmlDecode(t))).Where(t => t.Length > 0).ToList();

    static string? Deger(List<string> p, string etiket)
    {
        var i = p.IndexOf(etiket);
        return i >= 0 && i + 1 < p.Count ? p[i + 1] : null;
    }

    /// <summary>Webrecord yazısındaki KVKK metni: "…bildiriminde özetle;" paragrafından "bilgilerine yer verilmiştir."e kadar.</summary>
    static (List<string> maddeler, string? metin) YazidakiKvkkMetni(string html)
    {
        var makale = Parser.ParseDocument(html).QuerySelector("article");
        if (makale is null) return ([], null);
        var maddeler = new List<string>();
        var satirlar = new List<string>();
        var basladi = false;
        foreach (var el in makale.QuerySelectorAll("p, li"))
        {
            var t = KvkkAyristirici.Temizle(el.TextContent);
            if (!basladi) { if (t.Contains("bildiriminde özetle")) basladi = true; else continue; }
            if (t.Length == 0) continue;
            if (el.LocalName == "li") { maddeler.Add(t); satirlar.Add("• " + t); } else satirlar.Add(t);
            if (t.StartsWith("bilgilerine yer veril")) break;
        }
        return maddeler.Count == 0 ? ([], null) : (maddeler, string.Join("\n\n", satirlar));
    }

    /// <summary>Webrecord'da yalnız izleyici satırı olan duyuru: satırdaki bilgilerle, metinsiz ("liste") kayıt.</summary>
    static Ihlal SatirdanOlustur(int no, string firma, List<string> p, string? tarih)
    {
        var web = p.Count > 1 && Regex.IsMatch(p[1], @"^[a-z0-9\-\.]+\.[a-z]{2,}$") ? p[1] : null;
        var kisi = Deger(p, "Etkilenen") is { } e && Regex.Match(e, @"^([\d\.]+)\s*kişi") is { Success: true } m
            && long.TryParse(m.Groups[1].Value.Replace(".", ""), out var n) ? n : (long?)null;
        // "Veri türleri" etiketinden sonraki kısa küçük harfli öğeler: kimlik, iletişim…
        var kategoriler = new List<string>();
        var vi = p.IndexOf("Veri türleri");
        string? ozet = null;
        if (vi >= 0)
            foreach (var t in p.Skip(vi + 1))
            {
                if (t.Length >= 25) { if (t.Length > 40) ozet = t; break; }   // türlerden sonraki ilk uzun cümle: webrecord'un özeti
                var k = LlmAyristirici.Kategoriler.FirstOrDefault(x => Tr.IsPrefix(x, t.Split('-')[0], System.Globalization.CompareOptions.IgnoreCase));
                if (k is not null && !kategoriler.Contains(k)) kategoriler.Add(k);
            }
        return new Ihlal
        {
            Id = $"kvkk-{no}",
            Baslik = firma,
            VeriSorumlusu = firma,
            WebSitesi = web,
            DuyuruTarihi = KvkkAyristirici.Tarih(tarih ?? ""),
            IhlalBaslangicTarihi = KvkkAyristirici.Tarih(Deger(p, "İhlal tarihi") ?? ""),
            EtkilenenKisiSayisi = kisi,
            EtkilenenKisiAciklama = Deger(p, "Etkilenen"),
            VeriKategorileri = kategoriler,
            IhlalOzeti = ozet,
            // Webrecord'un sektörü ("Eğitim Teknolojileri", "Finans/Sigorta"…) listemizle ilk kelimesinden eşleşirse o kullanılır.
            Sektor = Deger(p, "Sektör") is { } ws && LlmAyristirici.Sektorler.FirstOrDefault(x => x != "Diğer"
                         && Tr.IsPrefix(x, Regex.Split(ws, @"[\s/]")[0], System.Globalization.CompareOptions.IgnoreCase)) is { } eslesen
                ? eslesen : Siniflandirici.Sektor(firma + " " + web),
            Kaynak = WebrecordKaynak,
            KaynakUrl = WebrecordListe,
            AyristirmaYontemi = "liste",   // tam metin yok: analiz edilemez (bkz. Ihlal.AnalizDurumu)
        };
    }

    // ---- Ortak ------------------------------------------------------------------

    void Kaydet(Ihlal kayit, string? metin, string? ozgunAdres, Ihlal? mevcut)
    {
        var tarih = (kayit.DuyuruTarihi ?? mevcut?.DuyuruTarihi)?.ToString("dd.MM.yyyy") ?? "tarihsiz  ";
        if (mevcut is null)
        {
            // Kuru çalışmada da arşiv bellekte güncellenir (sonraki adım aynı kaydı tekrar eklemesin); diske yazılmaz.
            var (eklendi, ayni) = arsiv.Ekle(kayit);
            if (!eklendi) { Console.WriteLine($"  = {kayit.Id}: {ayni.Id} ile aynı kayıt (firma + tarih), eklenmedi"); return; }
            if (!kuru && metin is not null) MetinDosyasi.Yaz(veriKlasoru, kayit, metin, ozgunAdres);
            eklenen++;
            Console.WriteLine($"  + {tarih}  {kayit.VeriSorumlusu}  [{kayit.Kaynak}{(metin is null ? ", metin yok" : "")}]");
        }
        else
        {
            if (metin is null) return;
            kayit.DuyuruTarihi ??= mevcut.DuyuruTarihi;
            kayit.EklenmeZamani = mevcut.EklenmeZamani;
            arsiv.Kayitlar[arsiv.Kayitlar.IndexOf(mevcut)] = kayit;
            if (!kuru) MetinDosyasi.Yaz(veriKlasoru, kayit, metin, ozgunAdres);
            tamamlanan++;
            Console.WriteLine($"  ~ {tarih}  {kayit.VeriSorumlusu}  [metni eklendi: {kayit.Kaynak}]");
        }
    }

    async Task<string> IndirAsync(string url)
    {
        var bekle = sonIstek + Bekleme - DateTime.UtcNow;
        if (bekle > TimeSpan.Zero) await Task.Delay(bekle);
        sonIstek = DateTime.UtcNow;
        return await http.GetStringAsync(url);
    }

    static int? No(string s) =>
        IcerikNo().Match(s) is { Success: true } m ? int.Parse(m.Groups[1].Value)
        : s.StartsWith("kvkk-") && int.TryParse(s[5..], out var n) ? n : null;

    static HttpClient YeniIstemci()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(90) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("KvkkIhlalArsivi/1.0 (kamuya acik duyuru arsivi; ek kaynak aktarimi)");
        return h;
    }

    [GeneratedRegex(@"/Icerik/(\d+)/")] private static partial Regex IcerikNo();
    [GeneratedRegex(@"12\s*['’]?\s*n?c?i\s+maddesinin\s*\(5\)")] private static partial Regex Madde12Bes();
}
