using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Kvkk.Core;

/// <summary>
/// data/ihlaller.json dosyasını okur, yazar ve kayıt ekler.
/// 2. aşamada eski kayıtları ekleyen kod da bu sınıfı kullanmalı: aynı kayıt iki kez girmez.
/// </summary>
public class Arsiv
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public List<Ihlal> Kayitlar { get; }

    Arsiv(List<Ihlal> kayitlar) => Kayitlar = kayitlar;

    public static Arsiv Yukle(string yol) =>
        new(File.Exists(yol) ? JsonSerializer.Deserialize<List<Ihlal>>(File.ReadAllText(yol), Json) ?? [] : []);

    public void Kaydet(string yol)
    {
        // Sabit sıralama: git farkları küçük ve okunur kalsın.
        var sirali = Kayitlar.OrderByDescending(x => x.DuyuruTarihi).ThenByDescending(x => x.Id, StringComparer.Ordinal).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(yol))!);
        File.WriteAllText(yol, JsonSerializer.Serialize(sirali, Json) + "\n", new UTF8Encoding(false));
    }

    public bool VarMi(string id) => Kayitlar.Any(x => x.Id == id);

    /// <summary>
    /// Kaydı ekler. Aynı Id ya da aynı firma + aynı duyuru tarihi zaten varsa eklemez ve var olanı döndürür.
    /// </summary>
    public (bool eklendi, Ihlal kayit) Ekle(Ihlal yeni)
    {
        var mevcut = Kayitlar.FirstOrDefault(x => x.Id == yeni.Id)
                  ?? Kayitlar.FirstOrDefault(x => x.DuyuruTarihi == yeni.DuyuruTarihi
                                               && FirmaAnahtari(x.VeriSorumlusu) == FirmaAnahtari(yeni.VeriSorumlusu));
        if (mevcut is not null) return (false, mevcut);
        if (yeni.EklenmeZamani == default) yeni.EklenmeZamani = DateTime.UtcNow;
        Kayitlar.Add(yeni);
        return (true, yeni);
    }

    /// <summary>Firma adını karşılaştırma için sadeleştirir: "Ethica Sigorta A.Ş." ≈ "ETHICA SİGORTA AŞ"</summary>
    public static string FirmaAnahtari(string ad)
    {
        var s = ad.ToLower(CultureInfo.GetCultureInfo("tr-TR"))
            .Replace("ı", "i").Replace("ğ", "g").Replace("ü", "u").Replace("ş", "s").Replace("ö", "o").Replace("ç", "c");
        var sb = new StringBuilder();
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
        s = sb.ToString();
        foreach (var ek in new[] { "anonimsirketi", "limitedsirketi", "ltdsti", "as", "inc", "ltd", "llc", "gmbh", "ag" })
            if (s.EndsWith(ek) && s.Length > ek.Length + 3) { s = s[..^ek.Length]; break; }
        return s;
    }
}
