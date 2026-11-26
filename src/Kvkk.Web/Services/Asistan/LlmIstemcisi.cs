using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kvkk.Web.Services.Asistan;

/// <summary>Seçilebilir bir model: hangi sağlayıcı, hangi model ve o modele özel istek ayarları.</summary>
public record ModelProfili(string Kimlik, string Ad, string? Aciklama, string Adres, string Model, string? AnahtarAyari, JsonObject? Ekstra);

/// <summary>
/// LLM istemcisi (OpenAI uyumlu). Modeller "Asistan:Modeller" ayarından okunur; her profilin kendi ek ayarları vardır
/// (ör. EVREN DeepSeek'te düşünmeyi kapatan parametre). Hiç profil tanımlı değilse LLM_BASE_URL / LLM_MODEL / LLM_EKSTRA
/// ortam değişkenlerinden tek bir profil oluşturulur. Anahtar sunucuda kalır, tarayıcıya hiç gitmez.
/// </summary>
public class LlmIstemcisi(IHttpClientFactory fabrika, IConfiguration ayarlar, ILogger<LlmIstemcisi> log)
{
    const int EnFazlaYanitToken = 3000;

    public IReadOnlyList<ModelProfili> Modeller { get; } = ProfilleriOku(ayarlar);

    public ModelProfili? Varsayilan => Modeller.FirstOrDefault();

    public ModelProfili? Bul(string? kimlik) => Modeller.FirstOrDefault(m => m.Kimlik == kimlik) ?? Varsayilan;

    string? Anahtar(ModelProfili p) => ayarlar[p.AnahtarAyari ?? "LLM_API_KEY"];

    public bool Hazir(ModelProfili? p) => p is not null && !string.IsNullOrWhiteSpace(Anahtar(p));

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
        {
            JsonObject? ekstra = null;
            try { ekstra = string.IsNullOrWhiteSpace(a["LLM_EKSTRA"]) ? null : JsonNode.Parse(a["LLM_EKSTRA"]!)?.AsObject(); } catch (JsonException) { }
            liste.Add(new("varsayilan", a["LLM_MODEL"]!, null, a["LLM_BASE_URL"]!, a["LLM_MODEL"]!, "LLM_API_KEY", ekstra));
        }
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

    /// <summary>
    /// Akışlı (streaming) istek gönderir ve gelen parçaları sırayla döndürür: metin parçaları ve tamamlanan araç çağrıları.
    /// Servis yoğunsa (429) ya da geçici bir hata varsa bir kez daha dener.
    /// </summary>
    public async IAsyncEnumerable<AkisParcasi> AkisAsync(ModelProfili profil, JsonArray mesajlar, JsonArray araclar,
        [EnumeratorCancellation] CancellationToken iptal)
    {
        var istek = new JsonObject();
        if (profil.Ekstra is not null) foreach (var (ad, deger) in profil.Ekstra) istek[ad] = deger?.DeepClone();
        istek["model"] = profil.Model;
        istek["messages"] = mesajlar.DeepClone();
        istek["tools"] = araclar.DeepClone();
        istek["temperature"] = 0;
        istek["max_tokens"] = EnFazlaYanitToken;
        istek["stream"] = true;
        var govde = istek.ToJsonString();

        HttpResponseMessage? yanit = null;
        for (var deneme = 1; deneme <= 2; deneme++)
        {
            var http = fabrika.CreateClient("llm");
            var mesaj = new HttpRequestMessage(HttpMethod.Post, profil.Adres.TrimEnd('/') + "/chat/completions")
            {
                Content = new StringContent(govde, Encoding.UTF8, "application/json"),
            };
            mesaj.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Anahtar(profil));
            yanit = await http.SendAsync(mesaj, HttpCompletionOption.ResponseHeadersRead, iptal);
            if ((int)yanit.StatusCode is not (429 or 502 or 503 or 504) || deneme == 2) break;
            yanit.Dispose();
            yield return new AkisParcasi.Bilgi("Servis yoğun, tekrar deneniyor…");
            await Task.Delay(TimeSpan.FromSeconds(4), iptal);
        }

        using var _ = yanit!;
        if (!yanit!.IsSuccessStatusCode)
        {
            var hata = await yanit.Content.ReadAsStringAsync(iptal);
            log.LogWarning("LLM {Durum}: {Hata}", (int)yanit.StatusCode, hata.Length > 300 ? hata[..300] : hata);
            throw new AsistanHatasi((int)yanit.StatusCode switch
            {
                401 or 403 => "Yapay zekâ servisi anahtarı kabul etmedi. LLM ayarlarını kontrol edin.",
                429 => "Yapay zekâ servisi şu an yoğun. Birkaç saniye sonra tekrar deneyin.",
                _ => "Yapay zekâ servisine ulaşılamadı. Biraz sonra tekrar deneyin.",
            });
        }

        // Araç çağrıları parça parça gelir (ad, ardından argümanların parçaları); index'e göre birleştirilir.
        var cagrilar = new SortedDictionary<int, (string? id, string? ad, StringBuilder arg)>();
        using var okuyucu = new StreamReader(await yanit.Content.ReadAsStreamAsync(iptal));
        while (await okuyucu.ReadLineAsync(iptal) is { } satir)
        {
            if (!satir.StartsWith("data:")) continue;
            var veri = satir[5..].Trim();
            if (veri == "[DONE]") break;
            JsonNode? dugum;
            try { dugum = JsonNode.Parse(veri); } catch (JsonException) { continue; }
            // Son paket genelde yalnızca kullanım istatistiği taşır ("choices": []).
            if (dugum?["choices"] is not JsonArray { Count: > 0 } secimler) continue;
            var delta = secimler[0]?["delta"];
            if (delta is null) continue;

            if (delta["content"]?.GetValue<string>() is { Length: > 0 } metin) yield return new AkisParcasi.Metin(metin);

            if (delta["tool_calls"] is JsonArray parcalar)
                foreach (var p in parcalar)
                {
                    var i = p?["index"]?.GetValue<int>() ?? 0;
                    if (!cagrilar.TryGetValue(i, out var c)) c = (null, null, new StringBuilder());
                    c.id ??= p?["id"]?.GetValue<string>();
                    c.ad ??= p?["function"]?["name"]?.GetValue<string>();
                    c.arg.Append(p?["function"]?["arguments"]?.GetValue<string>());
                    cagrilar[i] = c;
                }
        }

        foreach (var (_, c) in cagrilar)
            if (c.ad is not null) yield return new AkisParcasi.AracCagrisi(c.id ?? Guid.NewGuid().ToString("N"), c.ad, c.arg.ToString());
    }
}

public abstract record AkisParcasi
{
    public record Metin(string Parca) : AkisParcasi;
    public record AracCagrisi(string Id, string Ad, string Argumanlar) : AkisParcasi;
    public record Bilgi(string Mesaj) : AkisParcasi;
}
