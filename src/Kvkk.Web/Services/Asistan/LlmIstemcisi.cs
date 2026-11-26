using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Kvkk.Core;
using Microsoft.Extensions.AI;

namespace Kvkk.Web.Services.Asistan;

/// <summary>Seçilebilir bir model: hangi sağlayıcı, hangi model ve o modele özel istek ayarları.</summary>
public record ModelProfili(string Kimlik, string Ad, string? Aciklama, string Adres, string Model, string? AnahtarAyari, JsonObject? Ekstra);

/// <summary>
/// Asistanın kullanabileceği modeller ve her biri için standart <see cref="IChatClient"/>.
/// Modeller "Asistan:Modeller" ayarından okunur; her profilin kendi ek ayarları vardır (ör. EVREN DeepSeek'te düşünmeyi kapatma).
/// Hiç profil tanımlı değilse LLM_BASE_URL / LLM_MODEL / LLM_EKSTRA ortam değişkenlerinden tek profil oluşturulur.
/// Bağlantı <see cref="LlmBaglantisi"/> (Kvkk.Core) ile kurulur; araç döngüsü Microsoft.Extensions.AI'nin
/// <c>UseFunctionInvocation</c> ara katmanıyla otomatik yürür. Anahtar sunucuda kalır.
/// </summary>
public class LlmIstemcisi(IConfiguration ayarlar)
{
    /// <summary>Bir yanıtta en fazla kaç araç turu yapılabilir (sonsuz döngüye karşı).</summary>
    const int EnFazlaAracTuru = 6;

    readonly ConcurrentDictionary<string, IChatClient> istemciler = new();

    public IReadOnlyList<ModelProfili> Modeller { get; } = ProfilleriOku(ayarlar);

    public ModelProfili? Varsayilan => Modeller.FirstOrDefault();

    public ModelProfili? Bul(string? kimlik) => Modeller.FirstOrDefault(m => m.Kimlik == kimlik) ?? Varsayilan;

    string? Anahtar(ModelProfili p) => ayarlar[p.AnahtarAyari ?? "LLM_API_KEY"];

    public bool Hazir(ModelProfili? p) => p is not null && !string.IsNullOrWhiteSpace(Anahtar(p));

    /// <summary>Profilin (araç döngüsü etkin) istemcisi; profil başına bir kez oluşturulur.</summary>
    public IChatClient Istemci(ModelProfili p) => istemciler.GetOrAdd(p.Kimlik, _ =>
        LlmBaglantisi.Olustur(p.Adres, Anahtar(p)!, p.Model, p.Ekstra, TimeSpan.FromMinutes(3))
            .AsBuilder()
            .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = EnFazlaAracTuru)
            .Build());

    static List<ModelProfili> ProfilleriOku(IConfiguration a)
    {
        var liste = new List<ModelProfili>();
        foreach (var m in a.GetSection("Asistan:Modeller").GetChildren())
        {
            var saglayici = a.GetSection($"Asistan:Saglayicilar:{m["Saglayici"]}");
            var adres = saglayici["Adres"] ?? a["LLM_BASE_URL"];
            if (string.IsNullOrWhiteSpace(m["Model"]) || string.IsNullOrWhiteSpace(adres)) continue;
            liste.Add(new(m["Kimlik"] ?? m["Model"]!, m["Ad"] ?? m["Model"]!, m["Aciklama"], adres, m["Model"]!,
                saglayici["AnahtarAyari"], BolumuJsonYap(m.GetSection("Ekstra"))));
        }
        if (liste.Count == 0 && !string.IsNullOrWhiteSpace(a["LLM_BASE_URL"]) && !string.IsNullOrWhiteSpace(a["LLM_MODEL"]))
            liste.Add(new("varsayilan", a["LLM_MODEL"]!, null, a["LLM_BASE_URL"]!, a["LLM_MODEL"]!, "LLM_API_KEY",
                LlmBaglantisi.EkAlanlariOku(a["LLM_EKSTRA"])));
        return liste;
    }

    /// <summary>appsettings'teki iç içe "Ekstra" bölümünü JSON nesnesine çevirir ("true"/"false"/sayılar doğru tipe dönüşür).</summary>
    static JsonObject? BolumuJsonYap(IConfigurationSection b)
    {
        if (!b.GetChildren().Any()) return null;
        var o = new JsonObject();
        foreach (var c in b.GetChildren())
        {
            if (c.GetChildren().Any()) o[c.Key] = BolumuJsonYap(c);
            else if (bool.TryParse(c.Value, out var bl)) o[c.Key] = bl;
            else if (double.TryParse(c.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) o[c.Key] = d;
            else o[c.Key] = c.Value;
        }
        return o;
    }
}
