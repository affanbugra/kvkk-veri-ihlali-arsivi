using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Kvkk.Web.Services;

/// <summary>
/// Asistanın LLM'e (OpenAI uyumlu) gönderdiği istekleri yapar. Anahtar sunucuda kalır, tarayıcıya hiç gitmez.
/// Ayarlar: LLM_API_KEY, LLM_BASE_URL, LLM_MODEL, LLM_EKSTRA (isteğe bağlı JSON).
/// Model, sıcaklık ve en fazla yanıt uzunluğu burada sabittir.
/// </summary>
public class LlmIstemcisi(IHttpClientFactory fabrika, IConfiguration ayarlar)
{
    const int EnFazlaYanitToken = 2500;

    string? Anahtar => ayarlar["LLM_API_KEY"];
    string? Adres => ayarlar["LLM_BASE_URL"];
    string? Model => ayarlar["LLM_MODEL"];

    public bool Hazir => !string.IsNullOrWhiteSpace(Anahtar) && !string.IsNullOrWhiteSpace(Adres) && !string.IsNullOrWhiteSpace(Model);

    /// <summary>messages ve tools içeren gövdeyi gönderir; model ve sabit ayarlar burada eklenir.</summary>
    public async Task<HttpResponseMessage> GonderAsync(JsonObject govde, CancellationToken iptal = default)
    {
        if (!Hazir) throw new AsistanHatasi("Asistan yapılandırılmamış: LLM ayarları (LLM_API_KEY, LLM_BASE_URL, LLM_MODEL) eksik.");

        var istek = new JsonObject();
        if (!string.IsNullOrWhiteSpace(ayarlar["LLM_EKSTRA"]))
        {
            try
            {
                foreach (var (ad, deger) in JsonNode.Parse(ayarlar["LLM_EKSTRA"]!)!.AsObject()) istek[ad] = deger?.DeepClone();
            }
            catch (Exception) { /* hatalı ek ayar yok sayılır */ }
        }
        foreach (var (ad, deger) in govde) istek[ad] = deger?.DeepClone();
        istek["model"] = Model;
        istek["temperature"] = 0;
        istek["max_tokens"] = EnFazlaYanitToken;

        var http = fabrika.CreateClient("llm");
        using var mesaj = new HttpRequestMessage(HttpMethod.Post, Adres!.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(istek.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        mesaj.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Anahtar);
        return await http.SendAsync(mesaj, iptal);
    }
}
