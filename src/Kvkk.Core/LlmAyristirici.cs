using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kvkk.Core;

/// <summary>
/// Yorum gerektiren alanları (ihlal türü, kişi sayısı dökümü, veri kategorileri...) bir LLM'e çıkarttırır.
/// OpenAI uyumlu herhangi bir servisle çalışır; ayarlar ortam değişkenlerinden okunur:
///   LLM_API_KEY, LLM_BASE_URL, LLM_MODEL
///   LLM_EKSTRA (isteğe bağlı): isteğe eklenecek servis-özel JSON alanları,
///              ör. EVREN/DeepSeek'te düşünmeyi kapatmak için {"chat_template_kwargs":{"thinking":false}}
/// Ayar yoksa, servis yanıt vermezse ya da kota biterse null döner ve sistem kurallarla devam eder.
/// LLM'in verdiği her değer doğrulanır: tarih ve sayılar metinde geçmeli, kategoriler sabit listeden olmalı.
/// </summary>
public sealed partial class LlmAyristirici : IDisposable
{
    public string Model { get; }
    readonly HttpClient http;
    readonly JsonObject? ekstra;
    public int ToplamGirdiToken { get; private set; }
    public string? SonHata { get; private set; }
    public int ToplamCiktiToken { get; private set; }

    LlmAyristirici(string anahtar, string adres, string model, JsonObject? ekstra)
    {
        Model = model;
        this.ekstra = ekstra;
        http = new HttpClient { BaseAddress = new Uri(adres.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(120) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", anahtar);
    }

    /// <summary>Ortam değişkenleri tanımlı değilse null (LLM kapalı).</summary>
    public static LlmAyristirici? OrtamdanOlustur()
    {
        var anahtar = Environment.GetEnvironmentVariable("LLM_API_KEY");
        var adres = Environment.GetEnvironmentVariable("LLM_BASE_URL");
        var model = Environment.GetEnvironmentVariable("LLM_MODEL");
        if (string.IsNullOrWhiteSpace(anahtar) || string.IsNullOrWhiteSpace(adres) || string.IsNullOrWhiteSpace(model)) return null;
        JsonObject? ekstra = null;
        var ekstraMetin = Environment.GetEnvironmentVariable("LLM_EKSTRA");
        if (!string.IsNullOrWhiteSpace(ekstraMetin))
            try { ekstra = JsonNode.Parse(ekstraMetin)?.AsObject(); } catch (JsonException) { /* hatalı ayar yok sayılır */ }
        return new LlmAyristirici(anahtar.Trim(), adres.Trim(), model.Trim(), ekstra);
    }

    public void Dispose() => http.Dispose();

    // ---- Sabit listeler (sınıflandırıcıyla aynı) ---------------------------

    public static readonly string[] Turler =
        ["Fidye Yazılımı", "Oltalama / Sosyal Mühendislik", "Kayıp / Çalıntı", "Hatalı Gönderim / Personel Hatası",
         "Zafiyet İstismarı", "Siber Saldırı", "Yetkisiz Erişim", "Diğer"];

    public static readonly string[] Kategoriler =
        ["Kimlik", "İletişim", "Lokasyon", "Özlük", "Hukuki İşlem", "Müşteri İşlem", "Finans", "Fiziksel Mekan Güvenliği",
         "İşlem Güvenliği", "Risk Yönetimi", "Mesleki Deneyim", "Pazarlama", "Görsel ve İşitsel Kayıtlar",
         "Sağlık (Özel Nitelikli)", "Ceza Mahkûmiyeti (Özel Nitelikli)", "Biyometrik (Özel Nitelikli)"];

    public static readonly string[] Sektorler =
        ["Kamu", "Sağlık", "Eğitim", "Finans ve Sigorta", "Turizm ve Konaklama", "Ulaşım ve Lojistik", "Gıda ve Restoran",
         "Bahis ve Şans Oyunları", "Telekom ve Teknoloji", "Perakende ve E-Ticaret", "Sanayi ve İnşaat", "Vakıf ve Dernek", "Diğer"];

    static readonly string Talimat = $$"""
        Sen KVKK (Kişisel Verileri Koruma Kurumu) veri ihlali duyurularını yapılandırılmış veriye çeviren bir asistansın.
        Sana bir duyurunun başlığı ve metni verilecek. SADECE metinde açıkça yazan bilgileri kullan; tahmin etme, uydurma.
        Metinde olmayan bir bilgi için null (liste için []) ver.

        Yalnızca şu JSON nesnesini döndür:
        {
          "ihlal_turu": tek değer, şu listeden: {{string.Join(" | ", Turler)}},
          "ihlal_ozeti": ihlalin nasıl gerçekleştiğini anlatan 1-2 kısa Türkçe cümle (duyurudaki bilgiyle),
          "ihlal_baslangic_tarihi": "GG.AA.YYYY" ya da null,
          "ihlal_bitis_tarihi": "GG.AA.YYYY" ya da null,
          "tespit_tarihi": "GG.AA.YYYY" ya da null ("aynı gün tespit edildi" ise başlangıç tarihini yaz),
          "etkilenen_kisi_toplam": tamsayı ya da null (birden fazla grup sayısı verilmişse TOPLAMI; sayı verilmemişse null),
          "etkilenen_kisi_dokum": metindeki sayıların kısa dökümü, ör. "140.000 öğrenci, 4.500 personel; ziyaretçi sayısı belirlenemedi" ya da sayı yoksa durumun kısa açıklaması, ya da null,
          "etkilenen_kisi_grubu": etkilenen kişi grupları, kısa liste, ör. "Müşteriler, çalışanlar" ya da null,
          "veri_kategorileri": etkilenen veri kategorileri, sadece şu listeden: {{string.Join(" | ", Kategoriler)}},
          "veri_detayi": etkilenen verilerin duyurudaki ifadeye yakın kısa özeti ya da null,
          "veri_isleyen_kaynakli": ihlal bir veri işleyen / tedarikçi / hizmet sağlayıcı sistemlerinde mi oldu (true/false) ya da null,
          "sektor": veri sorumlusunun sektörü, şu listeden: {{string.Join(" | ", Sektorler)}}
        }

        Kurallar:
        - İhlal türünde olumsuzlamalara dikkat et ("zafiyetten kaynaklı DEĞİL, parola ile" → Yetkisiz Erişim).
        - Fidye yazılımı / verilerin şifrelenmesi → "Fidye Yazılımı". Oltalama, sosyal mühendislik → "Oltalama / Sosyal Mühendislik".
        - Sadece "hizmet sağlayıcının / veri işleyenin sistemlerinde bir veri (bilgi) güvenliği olayı" gibi genel bir ifade varsa → "Siber Saldırı".
        - Kategoriler: ad, soyad, T.C. kimlik no → Kimlik; e-posta, telefon, adres → İletişim; parola, giriş bilgileri, log → İşlem Güvenliği;
          sipariş, rezervasyon, işlem bilgisi → Müşteri İşlem; banka, kart, fatura → Finans; sağlık, tahlil, reçete → Sağlık (Özel Nitelikli).
        - Tarihler ve sayılar metindekiyle birebir aynı olmalı.
        """;

    // ---- Çağrı --------------------------------------------------------------

    public async Task<LlmSonuc?> AyristirAsync(string baslik, string metin, CancellationToken iptal = default)
    {
        var istek = new JsonObject
        {
            ["model"] = Model,
            ["temperature"] = 0,
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = Talimat },
                new JsonObject { ["role"] = "user", ["content"] = $"Başlık: {baslik}\n\nMetin:\n{metin}" },
            },
        };
        if (ekstra is not null)
            foreach (var (ad, deger) in ekstra) istek[ad] = deger?.DeepClone();

        for (var deneme = 1; deneme <= 3; deneme++)
        {
            try
            {
                using var icerik = new StringContent(istek.ToJsonString(), Encoding.UTF8, "application/json");
                using var yanit = await http.PostAsync("chat/completions", icerik, iptal);
                var govde = await yanit.Content.ReadAsStringAsync(iptal);
                if (!yanit.IsSuccessStatusCode)
                {
                    // Kota / yetki hataları tekrar denemeyle düzelmez.
                    if ((int)yanit.StatusCode is 401 or 402 or 403) throw new LlmKullanilamazException($"LLM servisi {(int)yanit.StatusCode} döndürdü: {Kisalt(govde)}");
                    throw new HttpRequestException($"HTTP {(int)yanit.StatusCode}: {Kisalt(govde)}");
                }

                var kok = JsonNode.Parse(govde)!;
                ToplamGirdiToken += kok["usage"]?["prompt_tokens"]?.GetValue<int>() ?? 0;
                ToplamCiktiToken += kok["usage"]?["completion_tokens"]?.GetValue<int>() ?? 0;
                var cevap = kok["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
                return Dogrula(JsonNode.Parse(JsonBlogu(cevap))!.AsObject(), metin);
            }
            catch (LlmKullanilamazException) { throw; }
            catch (Exception ex) when (!iptal.IsCancellationRequested)
            {
                SonHata = ex.Message;
                // 429 (servis yoğun / eşzamanlı istek sınırı) için daha uzun bekle.
                if (deneme < 3) await Task.Delay(TimeSpan.FromSeconds((ex.Message.Contains("HTTP 429") ? 15 : 3) * deneme), iptal);
            }
        }
        return null;   // üç denemede de olmadı: bu kayıt kural sonucuyla kalır
    }

    // ---- Doğrulama ----------------------------------------------------------

    /// <summary>LLM çıktısını metne karşı denetler; tutmayan alan boş bırakılır (kural sonucu korunur).</summary>
    public static LlmSonuc Dogrula(JsonObject j, string metin)
    {
        var sayilar = MetindekiSayilar(metin);
        var s = new LlmSonuc
        {
            IhlalTuru = ListedenSec(Metin(j, "ihlal_turu"), Turler),
            IhlalOzeti = Metin(j, "ihlal_ozeti"),
            IhlalBaslangicTarihi = MetindeGecenTarih(Metin(j, "ihlal_baslangic_tarihi"), metin),
            IhlalBitisTarihi = MetindeGecenTarih(Metin(j, "ihlal_bitis_tarihi"), metin),
            TespitTarihi = MetindeGecenTarih(Metin(j, "tespit_tarihi"), metin),
            EtkilenenKisiDokum = Metin(j, "etkilenen_kisi_dokum"),
            EtkilenenKisiGrubu = BilgiVarsa(Metin(j, "etkilenen_kisi_grubu")),
            VeriDetayi = BilgiVarsa(Metin(j, "veri_detayi")),
            VeriIsleyenKaynakli = j["veri_isleyen_kaynakli"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null,
            Sektor = ListedenSec(Metin(j, "sektor"), Sektorler),
        };

        if (j["veri_kategorileri"] is JsonArray kat)
            s.VeriKategorileri = kat.Select(x => ListedenSec(x?.ToString(), Kategoriler)).OfType<string>().Distinct()
                .OrderBy(x => Array.IndexOf(Kategoriler, x)).ToList();

        // Kişi sayısı: ya metinde birebir geçmeli ya da dökümdeki (metinde geçen) sayıların toplamı olmalı.
        if (j["etkilenen_kisi_toplam"] is JsonValue tv && UzunSayi(tv) is long toplam && toplam > 0)
        {
            var dokumSayilari = s.EtkilenenKisiDokum is null ? [] : MetindekiSayilar(s.EtkilenenKisiDokum).ToList();
            if (sayilar.Contains(toplam)) s.EtkilenenKisiSayisi = toplam;
            else if (dokumSayilari.Count > 1 && dokumSayilari.All(sayilar.Contains) && dokumSayilari.Sum() == toplam) s.EtkilenenKisiSayisi = toplam;
            else s.Reddedilenler.Add($"kişi sayısı {toplam:N0} metinle doğrulanamadı");
        }
        return s;
    }

    static string? Metin(JsonObject j, string ad)
    {
        // Model bazen metin yerine liste döndürüyor: ["Öğrenciler", "Personel"] → "Öğrenciler, personel"
        var d = j[ad] is JsonArray dizi
            ? string.Join(", ", dizi.Select(x => x?.ToString()?.Trim()).Where(x => !string.IsNullOrEmpty(x)))
            : j[ad]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(d) || d.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        return d;
    }

    /// <summary>"…belirlenemediği belirtilmiştir" gibi bilgi taşımayan dolgu cümleleri.</summary>
    static string? BilgiVarsa(string? s) =>
        s is null || (BilinmiyorRegex().IsMatch(s) && s.Length < 120 && !s.Contains(',')) ? null : s;

    static long? UzunSayi(JsonValue v)
    {
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        var s = v.ToString().Replace(".", "").Replace(",", "").Trim();
        return long.TryParse(s, out l) ? l : null;
    }

    static string? ListedenSec(string? deger, string[] liste) =>
        deger is null ? null : liste.FirstOrDefault(x => string.Equals(x, deger.Trim(), StringComparison.OrdinalIgnoreCase));

    static DateOnly? MetindeGecenTarih(string? deger, string metin)
    {
        if (deger is null || !DateOnly.TryParseExact(deger.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        return metin.Contains(t.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)) ? t : null;
    }

    /// <summary>"140.000 öğrenci ve 4.500 personel" → {140000, 4500}</summary>
    public static HashSet<long> MetindekiSayilar(string metin) =>
        SayiRegex().Matches(metin).Select(m => long.TryParse(m.Value.Replace(".", ""), out var n) ? n : -1).Where(n => n > 0).ToHashSet();

    static string JsonBlogu(string s)
    {
        var a = s.IndexOf('{'); var b = s.LastIndexOf('}');
        return a >= 0 && b > a ? s[a..(b + 1)] : "{}";
    }

    static string Kisalt(string s) => s.Length > 300 ? s[..300] + "…" : s;

    [GeneratedRegex(@"(belirlenemedi|bilinmedi|bilinmiyor|tespit edilemedi|tahmin edilemedi|belirtilmemiş|belirtilmedi)", RegexOptions.IgnoreCase)] private static partial Regex BilinmiyorRegex();
    [GeneratedRegex(@"(?<![\d.])\d{1,3}(?:\.\d{3})+(?![\d])|(?<![\d.])\d+(?![\d.])")] private static partial Regex SayiRegex();
}

public class LlmSonuc
{
    public string? IhlalTuru { get; set; }
    public string? IhlalOzeti { get; set; }
    public DateOnly? IhlalBaslangicTarihi { get; set; }
    public DateOnly? IhlalBitisTarihi { get; set; }
    public DateOnly? TespitTarihi { get; set; }
    public long? EtkilenenKisiSayisi { get; set; }
    public string? EtkilenenKisiDokum { get; set; }
    public string? EtkilenenKisiGrubu { get; set; }
    public List<string> VeriKategorileri { get; set; } = [];
    public string? VeriDetayi { get; set; }
    public bool? VeriIsleyenKaynakli { get; set; }
    public string? Sektor { get; set; }
    public List<string> Reddedilenler { get; set; } = [];

    /// <summary>Hangi modelle üretildiği (arşivde saklanan sonuçlar için).</summary>
    public string? Model { get; set; }

    /// <summary>
    /// Kural sonucunun üzerine, doğrulanmış LLM alanlarını yazar. Firma, karar no gibi kesin alanlara dokunmaz.
    /// İstisnalar (karşılaştırma raporundan): LLM "Diğer" derken kural somut bir tür bulduysa kural kalır;
    /// sektörde kural bir sektör bulduysa o kalır, LLM sadece "Diğer"in yerini doldurur.
    /// </summary>
    public void Uygula(Ihlal i, string model)
    {
        if (IhlalTuru is not null && !(IhlalTuru == "Diğer" && i.IhlalTuru is not null && i.IhlalTuru != "Diğer")) i.IhlalTuru = IhlalTuru;
        if (IhlalOzeti is not null) i.IhlalOzeti = IhlalOzeti;
        if (IhlalBaslangicTarihi is not null) i.IhlalBaslangicTarihi = IhlalBaslangicTarihi;
        if (IhlalBitisTarihi is not null) i.IhlalBitisTarihi = IhlalBitisTarihi;
        if (TespitTarihi is not null) i.TespitTarihi = TespitTarihi;
        if (EtkilenenKisiSayisi is not null) i.EtkilenenKisiSayisi = EtkilenenKisiSayisi;
        if (EtkilenenKisiDokum is not null) i.EtkilenenKisiAciklama = EtkilenenKisiDokum;
        if (EtkilenenKisiGrubu is not null) i.EtkilenenKisiGrubu = EtkilenenKisiGrubu;
        if (VeriKategorileri.Count > 0) i.VeriKategorileri = VeriKategorileri;
        if (VeriDetayi is not null) i.VeriDetayi = VeriDetayi;
        if (VeriIsleyenKaynakli is not null) i.VeriIsleyenKaynakli = VeriIsleyenKaynakli;
        if (Sektor is not null && (i.Sektor is null || i.Sektor == "Diğer")) i.Sektor = Sektor;
        // Kural adımından geçmemiş kayıtlar (eski arşiv aktarımları) sadece LLM ile doldurulmuş olur.
        var kuralVar = i.AyristirmaYontemi?.StartsWith("kural") == true;
        i.AyristirmaYontemi = $"{(kuralVar ? "kural+llm" : "llm")} ({Model ?? model})";
    }
}

/// <summary>Anahtar geçersiz, şartlar onaylanmamış ya da kota bitti: bu çalışmada LLM'i tamamen bırak.</summary>
public class LlmKullanilamazException(string mesaj) : Exception(mesaj);

/// <summary>
/// LLM sonuçlarının kalıcı deposu: data/llm-sonuclari.json (kayıt id → doğrulanmış sonuç).
/// Bir kayıt LLM'e bir kez gönderilir; kurallar yeniden çalıştırıldığında sonuçlar buradan tekrar uygulanır.
/// </summary>
public static class LlmSonuclari
{
    public static Dictionary<string, LlmSonuc> Yukle(string yol) =>
        File.Exists(yol) ? JsonSerializer.Deserialize<Dictionary<string, LlmSonuc>>(File.ReadAllText(yol), Arsiv.Json) ?? [] : [];

    public static void Kaydet(string yol, Dictionary<string, LlmSonuc> d)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(yol))!);
        var sirali = d.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value);
        File.WriteAllText(yol, JsonSerializer.Serialize(sirali, Arsiv.Json) + "\n", new UTF8Encoding(false));
    }
}
