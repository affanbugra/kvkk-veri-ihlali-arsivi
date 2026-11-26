using System.Text;
using Kvkk.Core;

namespace Kvkk.Scraper;

/// <summary>
/// data/metinler/{Id}.txt: duyurunun tam metni. Biçim sabittir ve okuyan kod buna güvenir:
/// önce boş satırsız bir başlık bloğu, bir boş satır, sonra duyuru metni
/// (bkz. <see cref="LlmKarsilastirma.Metin"/> ve yeniden-ayristir).
/// </summary>
public static class MetinDosyasi
{
    public static void Yaz(string veriKlasoru, Ihlal i, string tamMetin, string? ozgunAdres = null)
    {
        var klasor = Path.Combine(veriKlasoru, "metinler");
        Directory.CreateDirectory(klasor);
        var sb = new StringBuilder();
        sb.Append(i.Baslik).Append('\n');
        sb.Append($"Yayınlanma Tarihi: {i.DuyuruTarihi:dd.MM.yyyy}\n");
        sb.Append($"Kaynak: {i.KaynakUrl}\n");
        if (ozgunAdres is not null) sb.Append($"Özgün adres: {ozgunAdres}\n");
        sb.Append($"Arşivlenme: {DateTime.UtcNow:dd.MM.yyyy HH:mm} UTC\n");
        sb.Append('\n').Append(tamMetin).Append('\n');
        File.WriteAllText(Path.Combine(klasor, $"{i.Id}.txt"), sb.ToString(), new UTF8Encoding(false));
    }
}
