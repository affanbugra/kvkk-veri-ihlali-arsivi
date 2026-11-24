using System.Globalization;
using System.Net.Http.Json;
using Kvkk.Core;

namespace Kvkk.Dashboard.Services;

/// <summary>Veriyi bir kez yükler; filtre durumunu sayfalar arasında korur.</summary>
public class VeriServisi(HttpClient http)
{
    public static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public List<Ihlal> Tumu { get; private set; } = [];
    public CekimDurumu? Durum { get; private set; }
    public bool Yuklendi { get; private set; }
    public string? Hata { get; private set; }

    public Filtre Filtre { get; } = new();
    public HashSet<string> Secili { get; } = [];

    Task? yukleme;
    public Task YukleAsync() => yukleme ??= Yukle();

    async Task Yukle()
    {
        try
        {
            var surum = DateTime.UtcNow.Ticks;   // tarayıcı önbelleğini atla: veri günde iki kez değişir
            Tumu = await http.GetFromJsonAsync<List<Ihlal>>($"data/ihlaller.json?v={surum}", Arsiv.Json) ?? [];
            try { Durum = await http.GetFromJsonAsync<CekimDurumu>($"data/durum.json?v={surum}", Arsiv.Json); }
            catch { /* durum dosyası yoksa sadece durum satırı gösterilmez */ }
        }
        catch (Exception ex) { Hata = ex.Message; }
        Yuklendi = true;
    }

    public Ihlal? Bul(string id) => Tumu.FirstOrDefault(x => x.Id == id);

    public async Task<string?> MetinAsync(string id)
    {
        try { return await http.GetStringAsync($"data/metinler/{Uri.EscapeDataString(id)}.txt"); }
        catch { return null; }
    }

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
