using System.Text.Json;

namespace Kvkk.Core;

/// <summary>
/// Sektör ve "tedarikçi kaynaklı" alanlarının tek yönetim yeri: sabit liste, tanımlar ve öncelik.
/// Öncelik: elle düzeltme → yapay zekâ → kural.
///   Yapay zekâ değer verdiyse o yazılır; "belli değil" dediyse alan boş kalır;
///   cevap alınamadıysa (anahtar yok, liste dışı değer, henüz analiz edilmedi) kuralın tahmini kalır.
/// Yeni bir firma için kelime kuralı eklemek gerekmez; kelime kuralları (<see cref="Siniflandirici"/>) yalnız yedektir.
/// </summary>
public static class AlanKurallari
{
    /// <summary>Sektör listesi ve yapay zekâya verilen tanımlar. Yeni sektör yalnız buraya eklenir.</summary>
    public static readonly (string Ad, string Tanim)[] SektorTanimlari =
    [
        ("Kamu", "kamu kurumları, belediyeler ve şirketleri, meslek odaları/birlikleri"),
        ("Sağlık", "hastane, klinik, ilaç, tıbbi ürün"),
        ("Eğitim", "okul, üniversite, kurs, çevrimiçi eğitim"),
        ("Finans ve Sigorta", "banka, sigorta, ödeme, yatırım, kripto borsası, mali müşavirlik"),
        ("Turizm ve Konaklama", "otel, seyahat acentesi, tur"),
        ("Ulaşım ve Lojistik", "havayolu, kargo, taşımacılık, araç kiralama/paylaşma, skuter"),
        ("Gıda ve Restoran", "gıda/tarım üreticisi, restoran, kafe"),
        ("Bahis ve Şans Oyunları", "bahis, şans oyunu, at yarışı"),
        ("Telekom ve Teknoloji", "operatör, yazılım, bilişim, barındırma, teknopark"),
        ("Perakende ve E-Ticaret", "mağaza, giyim, kozmetik, çevrimiçi satış ve pazar yeri, hızlı teslimat"),
        ("Sanayi ve İnşaat", "üretim, inşaat, enerji, otomotiv üretim/satış/servis, mühendislik"),
        ("Vakıf ve Dernek", "vakıf, dernek, federasyon, spor kulübü derneği"),
        ("Diğer", "faaliyeti biliniyor ama yukarıdakilerin hiçbirine uymuyor"),
    ];

    public static readonly string[] Sektorler = SektorTanimlari.Select(x => x.Ad).ToArray();

    public static string SektorTalimati => string.Join("; ", SektorTanimlari.Select(x => $"{x.Ad} = {x.Tanim}"));

    public const string SektorAlani = "sektor", TedarikciAlani = "veriIsleyenKaynakli";

    /// <summary>Yapay zekâ sonucunu bu iki alana uygular (kural değeri kayıtta hazır durur).</summary>
    public static void YapayZekaUygula(LlmSonuc s, Ihlal i)
    {
        if (s.Sektor is not null) i.Sektor = s.Sektor;
        else if (s.BelliDegil?.Contains(SektorAlani) == true) i.Sektor = null;

        if (s.VeriIsleyenKaynakli is not null) i.VeriIsleyenKaynakli = s.VeriIsleyenKaynakli;
        else if (s.BelliDegil?.Contains(TedarikciAlani) == true) i.VeriIsleyenKaynakli = null;
    }
}

public class ElleDuzeltme
{
    public string? Sektor { get; set; }
    public bool? VeriIsleyenKaynakli { get; set; }
    public string? Gerekce { get; set; }
}

/// <summary>data/elle-duzeltmeler.json (kayıt id → değer + gerekçe). En son uygulanır; hiçbir yeniden işlemede kaybolmaz.</summary>
public class ElleDuzeltmeler
{
    readonly Dictionary<string, ElleDuzeltme> d;
    ElleDuzeltmeler(Dictionary<string, ElleDuzeltme> d) => this.d = d;

    public static ElleDuzeltmeler Yukle(string veriKlasoru)
    {
        var yol = Path.Combine(veriKlasoru, "elle-duzeltmeler.json");
        var d = File.Exists(yol) ? JsonSerializer.Deserialize<Dictionary<string, ElleDuzeltme>>(File.ReadAllText(yol), Arsiv.Json) ?? [] : [];
        foreach (var (id, x) in d)
            if (x.Sektor is not null && !AlanKurallari.Sektorler.Contains(x.Sektor))
                throw new InvalidDataException($"elle-duzeltmeler.json: {id} için bilinmeyen sektör \"{x.Sektor}\"");
        return new(d);
    }

    public void Uygula(Ihlal i)
    {
        if (!d.TryGetValue(i.Id, out var x)) return;
        if (x.Sektor is not null) i.Sektor = x.Sektor;
        if (x.VeriIsleyenKaynakli is not null) i.VeriIsleyenKaynakli = x.VeriIsleyenKaynakli;
    }
}
