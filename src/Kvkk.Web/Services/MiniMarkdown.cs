using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace Kvkk.Web.Services;

/// <summary>
/// Asistan yanıtları için küçük ve güvenli markdown dönüştürücü.
/// Önce tüm metin HTML'e karşı kaçışlanır; sonra sadece başlık, liste, kalın, kod ve bağlantı biçimleri eklenir.
/// Bağlantılar yalnızca site içi "ihlal/..." ya da http(s) adresleri olabilir.
/// </summary>
public static partial class MiniMarkdown
{
    public static MarkupString Donustur(string metin)
    {
        var sb = new StringBuilder();
        string? acikListe = null;

        void ListeyiKapat()
        {
            if (acikListe is not null) { sb.Append($"</{acikListe}>"); acikListe = null; }
        }

        var satirlar = metin.Replace("\r", "").Split('\n');
        for (var i = 0; i < satirlar.Length; i++)
        {
            var satir = satirlar[i].TrimEnd();
            if (satir.Trim().Length == 0) { ListeyiKapat(); continue; }

            // Tablo: "| a | b |" satırı + "|---|---|" ayırıcı satırı
            if (satir.TrimStart().StartsWith('|') && i + 1 < satirlar.Length && TabloAyiriciRegex().IsMatch(satirlar[i + 1]))
            {
                ListeyiKapat();
                sb.Append("<table><thead><tr>");
                foreach (var h in Hucreler(satir)) sb.Append("<th>").Append(SatirIci(h)).Append("</th>");
                sb.Append("</tr></thead><tbody>");
                i += 2;
                for (; i < satirlar.Length && satirlar[i].TrimStart().StartsWith('|'); i++)
                {
                    sb.Append("<tr>");
                    foreach (var h in Hucreler(satirlar[i])) sb.Append("<td>").Append(SatirIci(h)).Append("</td>");
                    sb.Append("</tr>");
                }
                i--;
                sb.Append("</tbody></table>");
                continue;
            }

            var madde = MaddeRegex().Match(satir);
            var sirali = SiraliRegex().Match(satir);
            var baslik = BaslikRegex().Match(satir);

            if (madde.Success || sirali.Success)
            {
                var tur = madde.Success ? "ul" : "ol";
                if (acikListe != tur) { ListeyiKapat(); sb.Append($"<{tur}>"); acikListe = tur; }
                sb.Append("<li>").Append(SatirIci(madde.Success ? madde.Groups[1].Value : sirali.Groups[1].Value)).Append("</li>");
            }
            else if (baslik.Success)
            {
                ListeyiKapat();
                sb.Append("<h4>").Append(SatirIci(baslik.Groups[1].Value)).Append("</h4>");
            }
            else
            {
                ListeyiKapat();
                sb.Append("<p>").Append(SatirIci(satir.Trim())).Append("</p>");
            }
        }
        ListeyiKapat();
        return new MarkupString(sb.ToString());
    }

    static IEnumerable<string> Hucreler(string satir) =>
        satir.Trim().Trim('|').Split('|').Select(h => h.Trim());

    static string SatirIci(string s)
    {
        s = WebUtility.HtmlEncode(s);
        s = BaglantiRegex().Replace(s, m =>
        {
            var yazi = m.Groups[1].Value;
            var adres = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
            if (adres.StartsWith('/')) adres = adres[1..];
            var dis = adres.StartsWith("http://") || adres.StartsWith("https://");
            if (!dis && !adres.StartsWith("ihlal/")) return yazi;   // izin verilmeyen bağlantı: sadece yazı
            var hedef = dis ? " target=\"_blank\" rel=\"noopener\"" : "";
            return $"<a href=\"{WebUtility.HtmlEncode(adres)}\"{hedef}>{yazi}</a>";
        });
        s = KalinRegex().Replace(s, "<strong>$1</strong>");
        s = KodRegex().Replace(s, "<code>$1</code>");
        return s;
    }

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$")] private static partial Regex TabloAyiriciRegex();
    [GeneratedRegex(@"^\s*[-*•]\s+(.*)$")] private static partial Regex MaddeRegex();
    [GeneratedRegex(@"^\s*\d+[.)]\s+(.*)$")] private static partial Regex SiraliRegex();
    [GeneratedRegex(@"^\s*#{1,4}\s+(.*)$")] private static partial Regex BaslikRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex BaglantiRegex();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex KalinRegex();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex KodRegex();
}
