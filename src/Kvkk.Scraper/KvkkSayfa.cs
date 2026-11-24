using AngleSharp.Html.Parser;
using Kvkk.Core;

namespace Kvkk.Scraper;

public record ListeOgesi(string IcerikNo, string Url, string Baslik, string? TarihMetni);

public record DuyuruIcerigi(string Baslik, string? YayinTarihi, List<string> Maddeler, string TamMetin);

/// <summary>KVKK sayfalarının HTML'ini okur (ağ erişimi yok, sadece ayrıştırma).</summary>
public static class KvkkSayfa
{
    static readonly HtmlParser Parser = new();

    /// <summary>Site, tarayıcı kontrolü (bot koruması) sayfası döndürdüyse true.</summary>
    public static bool KontrolSayfasiMi(string html) =>
        html.Length < 5000 && html.Contains("resend()");

    public static List<ListeOgesi> Liste(string html)
    {
        var doc = Parser.ParseDocument(html);
        var sonuc = new List<ListeOgesi>();
        foreach (var kutu in doc.QuerySelectorAll(".news__box-meta"))
        {
            var a = kutu.QuerySelector("a");
            var href = a?.GetAttribute("href");
            if (href is null) continue;
            var m = System.Text.RegularExpressions.Regex.Match(href, @"/Icerik/(\d+)/");
            if (!m.Success) continue;
            var baslik = KvkkAyristirici.Temizle(a!.TextContent);
            if (!baslik.Contains("İhlali Bildirimi", StringComparison.OrdinalIgnoreCase)) continue;
            sonuc.Add(new(m.Groups[1].Value, href, baslik, kutu.QuerySelector(".date")?.TextContent.Trim()));
        }
        return sonuc;
    }

    /// <summary>Son sayfa numarası (sayfalama yoksa 1).</summary>
    public static int SonSayfa(string html)
    {
        var doc = Parser.ParseDocument(html);
        return doc.QuerySelectorAll(".pagination a")
            .Select(a => System.Text.RegularExpressions.Regex.Match(a.GetAttribute("href") ?? "", @"page=(\d+)"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .DefaultIfEmpty(1).Max();
    }

    public static DuyuruIcerigi? Detay(string html)
    {
        var doc = Parser.ParseDocument(html);
        var makale = doc.QuerySelector(".news__detail-article");
        if (makale is null) return null;

        var baslik = makale.QuerySelector("h2")?.TextContent ?? doc.Title ?? "";
        string? tarih = null;
        foreach (var span in doc.QuerySelectorAll("span.title"))
            if (span.TextContent.Contains("Yayınlanma"))
                tarih = span.NextElementSibling?.TextContent.Trim();

        var maddeler = makale.QuerySelectorAll("li").Select(li => KvkkAyristirici.Temizle(li.TextContent)).ToList();

        // Tam metin: başlık hariç paragraflar ve maddeler, okunur biçimde.
        var satirlar = new List<string>();
        foreach (var el in makale.QuerySelectorAll("p, li"))
        {
            var t = KvkkAyristirici.Temizle(el.TextContent);
            if (t.Length == 0) continue;
            satirlar.Add(el.LocalName == "li" ? "• " + t : t);
        }
        return new(KvkkAyristirici.Temizle(baslik), tarih, maddeler, string.Join("\n\n", satirlar));
    }
}
