using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Kvkk.Core;

/// <summary>
/// LLM bağlantısının tek tanımlandığı yer. Microsoft.Extensions.AI'nin standart <see cref="IChatClient"/> arayüzünü üretir;
/// veri çekici (<see cref="LlmAyristirici"/>) ve asistan aynı bağlantıyı kullanır.
/// OpenAI uyumlu her servisle çalışır (EVREN, OpenAI, Azure OpenAI uyumlu uç noktalar, yerel modeller...).
/// Sağlayıcı değişirse yalnızca adres / anahtar / model ayarı değişir.
/// </summary>
public static class LlmBaglantisi
{
    /// <param name="ekstra">
    /// Sağlayıcıya ya da modele özel ek istek alanları (ör. EVREN DeepSeek'te düşünmeyi kapatan
    /// <c>{"chat_template_kwargs":{"thinking":false}}</c>). Standart kütüphane bilinmeyen alanları göndermediği için
    /// isteğe küçük bir ara katmanla eklenir.
    /// </param>
    public static IChatClient Olustur(string adres, string anahtar, string model, JsonObject? ekstra, TimeSpan zamanAsimi)
    {
        var http = new HttpClient(new EkAlanEkleyici(ekstra) { InnerHandler = new HttpClientHandler() }) { Timeout = zamanAsimi };
        var secenekler = new OpenAIClientOptions
        {
            Endpoint = new Uri(adres.TrimEnd('/')),
            Transport = new HttpClientPipelineTransport(http),
            NetworkTimeout = zamanAsimi,
            // Yoğunluk (429) ve geçici sunucu hatalarında kütüphanenin kendi yeniden deneme mekanizması çalışır.
            RetryPolicy = new ClientRetryPolicy(maxRetries: 4),
        };
        return new OpenAIClient(new ApiKeyCredential(anahtar), secenekler).GetChatClient(model).AsIChatClient();
    }

    /// <summary>LLM_API_KEY, LLM_BASE_URL, LLM_MODEL, LLM_EKSTRA ortam değişkenlerinden; eksikse null (LLM kapalı).</summary>
    public static IChatClient? OrtamdanOlustur(TimeSpan zamanAsimi, out string? model)
    {
        var anahtar = Environment.GetEnvironmentVariable("LLM_API_KEY");
        var adres = Environment.GetEnvironmentVariable("LLM_BASE_URL");
        model = Environment.GetEnvironmentVariable("LLM_MODEL");
        if (string.IsNullOrWhiteSpace(anahtar) || string.IsNullOrWhiteSpace(adres) || string.IsNullOrWhiteSpace(model)) return null;
        model = model.Trim();
        return Olustur(adres.Trim(), anahtar.Trim(), model, EkAlanlariOku(Environment.GetEnvironmentVariable("LLM_EKSTRA")), zamanAsimi);
    }

    /// <summary>LLM_EKSTRA gibi JSON metnini okur; hatalıysa yok sayar.</summary>
    public static JsonObject? EkAlanlariOku(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json)?.AsObject(); } catch (JsonException) { return null; }
    }

    /// <summary>Anahtar geçersiz, kullanım şartları onaylanmamış ya da kota bitmiş mi (tekrar denemenin anlamı yok)?</summary>
    public static bool KaliciHataMi(Exception ex) => ex is ClientResultException { Status: 401 or 402 or 403 };

    /// <summary>İstek gövdesine (JSON) ek alanları yerleştiren HTTP ara katmanı. Var olan alanların üzerine yazmaz.</summary>
    sealed class EkAlanEkleyici(JsonObject? ekstra) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage istek, CancellationToken iptal)
        {
            if (ekstra is { Count: > 0 } && istek.Content is not null
                && istek.Content.Headers.ContentType?.MediaType == "application/json")
            {
                var govde = await istek.Content.ReadAsStringAsync(iptal);
                if (JsonNode.Parse(govde) is JsonObject json)
                {
                    foreach (var (ad, deger) in ekstra)
                        if (!json.ContainsKey(ad)) json[ad] = deger?.DeepClone();
                    istek.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
                }
            }
            return await base.SendAsync(istek, iptal);
        }
    }
}
