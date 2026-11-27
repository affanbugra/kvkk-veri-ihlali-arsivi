using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Kvkk.Core;

namespace Kvkk.Scraper;

public record ListeOgesi(string IcerikNo, string Url, string Baslik, string? TarihMetni);

public record DuyuruIcerigi(string Baslik, string? YayinTarihi, List<string> Maddeler, string TamMetin);

/// <summary>
/// KVKK sayfalarının HTML'ini okur (ağ erişimi yok, sadece ayrıştırma).
/// KVKK sitesi yıllar içinde üç farklı tasarım kullandı; archive.org'daki eski kopyalar için üçü de desteklenir:
///   2026– : .news__detail-article (bugünkü site)
///   2020–2025: .blog-post-inner (detay sayfasında yayın tarihi yok; tarih liste sayfasından alınır)
///   2018–2019: .columns.eight + #info-board ("Yayınlanma Tarihi")
/// </summary>
public static partial class KvkkSayfa
{
    static readonly HtmlParser Parser = new();

    /// <summary>Site, tarayıcı kontrolü (bot koruması) sayfası döndürdüyse true.</summary>
    public static bool KontrolSayfasiMi(string html) =>
        html.Length < 5000 && html.Contains("resend()");

    /// <summary>"Kamuoyu Duyurusu (Veri İhlali Bildirimi) – ..." ya da en eski biçim "(İhlal Bildirimi)".</summary>
    public static bool IhlalBasligiMi(string baslik) => IhlalBaslikRegex().IsMatch(baslik);

    /// <summary>Liste sayfasındaki ihlal duyuruları. Bugünkü ve 2020–2025 liste tasarımlarını okur.</summary>
    public static List<ListeOgesi> Liste(string html)
    {
        var doc = Parser.ParseDocument(html);
        var sonuc = new List<ListeOgesi>();

        // Bugünkü tasarım
        foreach (var kutu in doc.QuerySelectorAll(".news__box-meta"))
            Ekle(kutu.QuerySelector("a"), kutu.QuerySelector("a")?.TextContent, kutu.QuerySelector(".date")?.TextContent);

        // 2020–2025: öne çıkan ilk duyuru (.blog-post-container) ve ızgaradaki diğerleri (.blog-grid-item)
        foreach (var kutu in doc.QuerySelectorAll(".blog-post-container, .blog-grid-item"))
        {
            var a = kutu.QuerySelector("a[href*='/Icerik/']");
            var baslik = kutu.QuerySelector(".blog-post-title, .blog-grid-title")?.TextContent;
            var tarih = kutu.QuerySelector(".blog-grid-meta, p.small-text")?.TextContent;
            Ekle(a, baslik, tarih);
        }
        return sonuc.DistinctBy(x => x.IcerikNo).ToList();

        void Ekle(IElement? a, string? baslik, string? tarih)
        {
            var href = a?.GetAttribute("href");
            if (href is null || baslik is null) return;
            var m = IcerikNoRegex().Match(href);
            if (!m.Success) return;
            baslik = KvkkAyristirici.Temizle(baslik);
            if (!IhlalBasligiMi(baslik)) return;
            sonuc.Add(new(m.Groups[1].Value, href, baslik, tarih is null ? null : KvkkAyristirici.Temizle(tarih)));
        }
    }

    /// <summary>Son sayfa numarası (sayfalama yoksa 1).</summary>
    public static int SonSayfa(string html)
    {
        var doc = Parser.ParseDocument(html);
        return doc.QuerySelectorAll(".pagination a")
            .Select(a => Regex.Match(a.GetAttribute("href") ?? "", @"page=(\d+)"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .DefaultIfEmpty(1).Max();
    }

    public static DuyuruIcerigi? Detay(string html)
    {
        var doc = Parser.ParseDocument(html);

        // Bugünkü tasarım
        if (doc.QuerySelector(".news__detail-article") is { } makale)
        {
            string? tarih = null;
            foreach (var span in doc.QuerySelectorAll("span.title"))
                if (span.TextContent.Contains("Yayınlanma"))
                    tarih = span.NextElementSibling?.TextContent.Trim();
            return Icerik(makale, makale.QuerySelector("h2")?.TextContent ?? doc.Title ?? "", tarih);
        }

        // 2020–2025: tarih detay sayfasında yok (bazı kopyalarda başlığın üstünde küçük yazıyla olabilir)
        if (doc.QuerySelector(".blog-post-inner") is { } ic && ic.QuerySelector(".blog-post-title") is { } h3)
            return Icerik(ic, h3.TextContent, ic.QuerySelector("p.small-text")?.TextContent);

        // 2018–2019
        if (doc.QuerySelector(".columns.eight") is { } sutun && sutun.QuerySelector("h2") is { } h2)
        {
            var tarih = doc.QuerySelectorAll("#info-board p")
                .Select(p => p.TextContent).FirstOrDefault(t => t.Contains("Yayınlanma"))
                ?.Replace("Yayınlanma Tarihi:", "").Trim();
            return Icerik(sutun, h2.TextContent, tarih);
        }
        return null;
    }

    /// <summary>Başlık hariç paragraflar ve maddeler, okunur biçimde (tarih satırı metne katılmaz).</summary>
    static DuyuruIcerigi Icerik(IElement kap, string baslik, string? tarih)
    {
        var maddeler = kap.QuerySelectorAll("li").Select(li => KvkkAyristirici.Temizle(li.TextContent)).ToList();
        var satirlar = new List<string>();
        foreach (var el in kap.QuerySelectorAll("p, li"))
        {
            if (el.ClassList.Contains("small-text")) continue;
            var t = KvkkAyristirici.Temizle(el.TextContent);
            if (t.Length == 0) continue;
            satirlar.Add(el.LocalName == "li" ? "• " + t : t);
        }
        return new(KvkkAyristirici.Temizle(baslik), tarih is null ? null : KvkkAyristirici.Temizle(tarih), maddeler, string.Join("\n\n", satirlar));
    }

    [GeneratedRegex(@"/Icerik/(\d+)/")] private static partial Regex IcerikNoRegex();
    // Büyük/küçük harf elle verilir: Türkçe "İ" ile değişmez kültürün harf eşlemesi her ortamda aynı sonucu vermez.
    // Yalnız parantezli duyuru biçimi: "Kamuoyu Duyurusu (Veri İhlali Bildirimi) – Firma" ya da en eski "(İhlal Bildirimi)".
    // "Kişisel Veri İhlali Bildirim Usul ve Esasları..." gibi genel KVKK duyuruları ihlal kaydı sayılmaz.
    [GeneratedRegex(@"\(\s*(Veri\s+)?[İIiı]hlal\w*\s+[Bb]ildirimi\s*\)")] private static partial Regex IhlalBaslikRegex();
}
