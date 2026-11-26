using System.Globalization;
using Kvkk.Core;

namespace Kvkk.Web.Services;

/// <summary>
/// Kullanıcı oturumu başına (Blazor devresi) veri erişimi ve filtre durumu.
/// Veri <see cref="ArsivDeposu"/>'ndan gelir; filtreler ve seçimler sayfalar arasında korunur.
/// </summary>
public class VeriServisi(ArsivDeposu depo)
{
    public static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public List<Ihlal> Tumu => depo.Kayitlar;
    public CekimDurumu? Durum => depo.Durum;
    public bool Yuklendi => true;
    public string? Hata => depo.Hata;

    public Filtre Filtre { get; } = new();
    public HashSet<string> Secili { get; } = [];

    /// <summary>Veri dosyası değiştiyse (ör. bot yeni duyuru ekledi) yeniden okur.</summary>
    public Task YukleAsync()
    {
        depo.GerekirseYenile();
        return Task.CompletedTask;
    }

    public Ihlal? Bul(string id) => Tumu.FirstOrDefault(x => x.Id == id);

    public Task<string?> MetinAsync(string id) => Task.FromResult(depo.Metin(id));

    public IEnumerable<Ihlal> Uygula(IEnumerable<Ihlal> kaynak)
    {
        var f = Filtre;
        var q = kaynak;
        if (f.Baslangic is DateOnly b) q = q.Where(x => x.DuyuruTarihi >= b);
        if (f.Bitis is DateOnly e) q = q.Where(x => x.DuyuruTarihi <= e);
        if (!string.IsNullOrEmpty(f.Tur)) q = q.Where(x => (x.IhlalTuru ?? "Diğer") == f.Tur);
        if (!string.IsNullOrEmpty(f.Sektor)) q = q.Where(x => (x.Sektor ?? "Diğer") == f.Sektor);
        if (!string.IsNullOrEmpty(f.Kategori)) q = q.Where(x => x.VeriKategorileri.Contains(f.Kategori));
        if (!string.IsNullOrEmpty(f.Kaynak)) q = q.Where(x => x.Kaynak == f.Kaynak);
        if (!string.IsNullOrWhiteSpace(f.Arama))
        {
            var kelimeler = Sadelestir(f.Arama).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            q = q.Where(x =>
            {
                var metin = Sadelestir($"{x.VeriSorumlusu} {x.WebSitesi} {x.IhlalOzeti} {x.VeriDetayi} {x.EtkilenenKisiGrubu} {x.KurulKararNo}");
                return kelimeler.All(metin.Contains);
            });
        }

        q = f.Siralama switch
        {
            Siralama.EskiOnce => q.OrderBy(x => x.DuyuruTarihi).ThenBy(x => x.VeriSorumlusu, StringComparer.Create(Tr, true)),
            Siralama.EnCokEtkilenen => q.OrderByDescending(x => x.EtkilenenKisiSayisi ?? -1).ThenByDescending(x => x.DuyuruTarihi),
            Siralama.FirmaAdi => q.OrderBy(x => x.VeriSorumlusu, StringComparer.Create(Tr, true)),
            _ => q.OrderByDescending(x => x.DuyuruTarihi).ThenBy(x => x.VeriSorumlusu, StringComparer.Create(Tr, true)),
        };
        return q;
    }

    /// <summary>Türkçe karakter ve büyük/küçük harf duyarsız arama: "SİGORTA" = "sigorta" = "sıgorta"</summary>
    public static string Sadelestir(string s) => s.ToLower(Tr)
        .Replace('ı', 'i').Replace('ğ', 'g').Replace('ü', 'u').Replace('ş', 's').Replace('ö', 'o').Replace('ç', 'c')
        .Replace("̇", "");
}

public enum Siralama { YeniOnce, EskiOnce, EnCokEtkilenen, FirmaAdi }

public class Filtre
{
    public string Arama { get; set; } = "";
    public DateOnly? Baslangic { get; set; }
    public DateOnly? Bitis { get; set; }
    public string Tur { get; set; } = "";
    public string Sektor { get; set; } = "";
    public string Kategori { get; set; } = "";
    public string Kaynak { get; set; } = "";
    public Siralama Siralama { get; set; } = Siralama.YeniOnce;
    /// <summary>Seçili hızlı dönem düğmesi ("Son 30 gün" ...). Tarihler elle girilince boşalır.</summary>
    public string? Donem { get; set; } = "Tümü";

    public bool BosMu => string.IsNullOrWhiteSpace(Arama) && Baslangic is null && Bitis is null
        && Tur == "" && Sektor == "" && Kategori == "" && Kaynak == "";

    public void Temizle()
    {
        Arama = Tur = Sektor = Kategori = Kaynak = "";
        Baslangic = Bitis = null;
    }

    /// <summary>Raporun başına yazılan "kapsam" açıklaması.</summary>
    public string Aciklama()
    {
        var p = new List<string>();
        if (Baslangic is not null || Bitis is not null)
            p.Add($"Duyuru tarihi: {Baslangic?.ToString("dd.MM.yyyy") ?? "başlangıç"} – {Bitis?.ToString("dd.MM.yyyy") ?? "bugün"}");
        if (Tur != "") p.Add($"İhlal türü: {Tur}");
        if (Sektor != "") p.Add($"Sektör: {Sektor}");
        if (Kategori != "") p.Add($"Veri kategorisi: {Kategori}");
        if (Kaynak != "") p.Add($"Kaynak: {Kaynak}");
        if (!string.IsNullOrWhiteSpace(Arama)) p.Add($"Arama: \"{Arama.Trim()}\"");
        return p.Count == 0 ? "Tüm kayıtlar" : string.Join(" · ", p);
    }
}
