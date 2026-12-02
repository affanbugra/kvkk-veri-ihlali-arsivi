using System.ClientModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Kvkk.Core;

/// <summary>
/// Yorum gerektiren alanları (ihlal türü, kişi sayısı dökümü, veri kategorileri...) bir LLM'e çıkarttırır.
/// Bağlantı <see cref="LlmBaglantisi"/> üzerinden kurulur (Microsoft.Extensions.AI, OpenAI uyumlu servisler).
/// Ayarlar ortam değişkenlerinden okunur: LLM_API_KEY, LLM_BASE_URL, LLM_MODEL, LLM_EKSTRA (isteğe bağlı).
/// Ayar yoksa, servis yanıt vermezse ya da kota biterse null döner ve sistem kurallarla devam eder.
/// LLM'in verdiği her değer doğrulanır: tarih ve sayılar metinde geçmeli, kategoriler sabit listeden olmalı.
/// </summary>
public sealed partial class LlmAyristirici : IDisposable
{
    public string Model { get; }
    readonly IChatClient istemci;
    public int ToplamGirdiToken { get; private set; }
    public string? SonHata { get; private set; }
    public int ToplamCiktiToken { get; private set; }

    LlmAyristirici(IChatClient istemci, string model)
    {
        this.istemci = istemci;
        Model = model;
    }

    /// <summary>Ortam değişkenleri tanımlı değilse null (LLM kapalı).</summary>
    public static LlmAyristirici? OrtamdanOlustur()
    {
        var istemci = LlmBaglantisi.OrtamdanOlustur(TimeSpan.FromSeconds(120), out var model);
        return istemci is null ? null : new LlmAyristirici(istemci, model!);
    }

    public void Dispose() => istemci.Dispose();

    // ---- Sabit listeler (sınıflandırıcıyla aynı) ---------------------------

    public static readonly string[] Turler =
        ["Fidye Yazılımı", "Oltalama / Sosyal Mühendislik", "Kayıp / Çalıntı", "Hatalı Gönderim / Personel Hatası",
         "Zafiyet İstismarı", "Siber Saldırı", "Yetkisiz Erişim", "Diğer"];

    public static readonly string[] Kategoriler =
        ["Kimlik", "İletişim", "Lokasyon", "Özlük", "Hukuki İşlem", "Müşteri İşlem", "Finans", "Fiziksel Mekan Güvenliği",
         "İşlem Güvenliği", "Risk Yönetimi", "Mesleki Deneyim", "Pazarlama", "Görsel ve İşitsel Kayıtlar",
         "Sağlık (Özel Nitelikli)", "Ceza Mahkûmiyeti (Özel Nitelikli)", "Biyometrik (Özel Nitelikli)",
         // KVKK m.6'daki diğer özel nitelikli veriler
         "Irk ve Etnik Köken (Özel Nitelikli)", "Siyasi Düşünce (Özel Nitelikli)", "Din ve İnanç (Özel Nitelikli)",
         "Kılık ve Kıyafet (Özel Nitelikli)", "Dernek, Vakıf, Sendika Üyeliği (Özel Nitelikli)", "Cinsel Hayat (Özel Nitelikli)",
         "Genetik (Özel Nitelikli)"];

    /// <summary>Tek kaynak: <see cref="AlanKurallari"/>.</summary>
    public static string[] Sektorler => AlanKurallari.Sektorler;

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
          "veri_isleyen_kaynakli": ihlal, veri sorumlusunun hizmet aldığı bir veri işleyen / tedarikçi / hizmet sağlayıcının sistemi ya da hesabı üzerinden mi oldu: true; veri sorumlusunun kendi sisteminde mi: false; metinden anlaşılmıyorsa null,
          "sektor": veri sorumlusunun ana faaliyet sektörü, şu listeden: {{string.Join(" | ", Sektorler)}}; belirlenemiyorsa null
        }

        Kurallar:
        - İhlal türünde olumsuzlamalara dikkat et ("zafiyetten kaynaklı DEĞİL, parola ile" → Yetkisiz Erişim).
        - Fidye yazılımı / verilerin şifrelenmesi → "Fidye Yazılımı". Oltalama, sosyal mühendislik → "Oltalama / Sosyal Mühendislik".
        - Sadece "hizmet sağlayıcının / veri işleyenin sistemlerinde bir veri (bilgi) güvenliği olayı" gibi genel bir ifade varsa → "Siber Saldırı".
        - Kategoriler: ad, soyad, T.C. kimlik no → Kimlik; e-posta, telefon, adres → İletişim; parola, giriş bilgileri, log → İşlem Güvenliği;
          sipariş, rezervasyon, işlem bilgisi → Müşteri İşlem; banka, kart, fatura → Finans; sağlık, tahlil, reçete → Sağlık (Özel Nitelikli);
          ırk, etnik köken, din, mezhep, sendika/dernek üyeliği, kılık-kıyafet, cinsel hayat, genetik → ilgili "(Özel Nitelikli)" kategori.
        - Sektör, "sadece metin" kuralının TEK istisnasıdır: firmayı tanıyorsan genel bilgini kullan (ör. Martı → Ulaşım ve Lojistik).
          Unvandaki tek bir kelimeye değil gerçek ana faaliyete bak ("Tekstil Turizm" adlı giyim markası → Perakende ve E-Ticaret).
          Tanımlar: {{AlanKurallari.SektorTalimati}}. Faaliyeti ne firmadan ne metinden anlaşılıyorsa null; emin değilken "Diğer" deme.
        - veri_isleyen_kaynakli: "tedarikçi" kelimesinin geçmesi yetmez (etkilenen kişi grubu ya da haber veren olabilir).
          Grup şirketi / ana merkez tedarikçi sayılmaz; yalnız oradaki bir olaydan söz ediliyorsa null.
        - sektor ve veri_isleyen_kaynakli anahtarlarını her zaman yaz; bilinmiyorsa açıkça null ver.
        - Tarihler ve sayılar metindekiyle birebir aynı olmalı.
        """;

    // ---- Çağrı --------------------------------------------------------------

    public async Task<LlmSonuc?> AyristirAsync(string baslik, string metin, CancellationToken iptal = default)
    {
        List<ChatMessage> mesajlar =
        [
            new(ChatRole.System, Talimat),
            new(ChatRole.User, $"Başlık: {baslik}\n\nMetin:\n{metin}"),
        ];
        var secenekler = new ChatOptions { Temperature = 0, ResponseFormat = ChatResponseFormat.Json };

        for (var deneme = 1; deneme <= 3; deneme++)
        {
            try
            {
                var yanit = await istemci.GetResponseAsync(mesajlar, secenekler, iptal);
                ToplamGirdiToken += (int)(yanit.Usage?.InputTokenCount ?? 0);
                ToplamCiktiToken += (int)(yanit.Usage?.OutputTokenCount ?? 0);
                return Dogrula(JsonNode.Parse(JsonBlogu(yanit.Text))!.AsObject(), metin);
            }
            catch (Exception ex) when (LlmBaglantisi.KaliciHataMi(ex))
            {
                // Anahtar geçersiz / şartlar onaylanmamış / kota bitti: tekrar denemenin anlamı yok.
                throw new LlmKullanilamazException($"LLM servisi {((ClientResultException)ex).Status} döndürdü: {Kisalt(ex.Message)}");
            }
            catch (Exception ex) when (!iptal.IsCancellationRequested)
            {
                SonHata = ex.Message;
                // 429 (servis yoğun / eşzamanlı istek sınırı) için daha uzun bekle.
                if (deneme < 3) await Task.Delay(TimeSpan.FromSeconds((ex is ClientResultException { Status: 429 } ? 15 : 3) * deneme), iptal);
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

        // "Belli değil" (anahtar var, değeri null) ile "cevap alınamadı" (anahtar yok / liste dışı değer) ayrılır.
        var belliDegil = new List<string>();
        if (AcikNull(j, "sektor")) belliDegil.Add(AlanKurallari.SektorAlani);
        if (AcikNull(j, "veri_isleyen_kaynakli")) belliDegil.Add(AlanKurallari.TedarikciAlani);
        if (belliDegil.Count > 0) s.BelliDegil = belliDegil;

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

    static bool AcikNull(JsonObject j, string ad) =>
        j.TryGetPropertyValue(ad, out var d) && (d is null || d.ToString().Trim().Equals("null", StringComparison.OrdinalIgnoreCase));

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
        return MetindeTarihVar(t, metin) ? t : null;
    }

    static readonly string[] Aylar = ["Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık"];

    /// <summary>
    /// Tarih metinde şu yazımlardan biriyle geçiyor mu: 07.06.2020, 7.6.2020, 07/06/2020, 07-06-2020, "7 Haziran 2020",
    /// ya da bir aralığın ucu olarak "22-29 Aralık 2018" / "22 Kasım - 3 Aralık 2018".
    /// </summary>
    public static bool MetindeTarihVar(DateOnly t, string metin)
    {
        var inv = CultureInfo.InvariantCulture;
        foreach (var ayrac in new[] { ".", "/", "-" })
            if (metin.Contains(t.ToString($"dd{ayrac}MM{ayrac}yyyy", inv)) || Regex.IsMatch(metin, $@"(?<!\d){t.Day}{Regex.Escape(ayrac)}0?{t.Month}{Regex.Escape(ayrac)}{t.Year}(?!\d)"))
                return true;
        var ay = Aylar[t.Month - 1];
        // "7 Haziran 2020", "07 Haziran 2020", "22-29 Haziran 2020" (her iki uç), "7 Haziran - 3 Temmuz 2020" (ilk uç)
        return Regex.IsMatch(metin, $@"(?<!\d)0?{t.Day}\s+{ay}\w*\s+{t.Year}", RegexOptions.IgnoreCase)
            || Regex.IsMatch(metin, $@"(?<!\d)0?{t.Day}\s*[-–]\s*\d{{1,2}}\s+{ay}\w*\s+{t.Year}", RegexOptions.IgnoreCase)
            || Regex.IsMatch(metin, $@"(?<!\d)\d{{1,2}}\s*[-–]\s*0?{t.Day}\s+{ay}\w*\s+{t.Year}", RegexOptions.IgnoreCase)
            || Regex.IsMatch(metin, $@"(?<!\d)0?{t.Day}\s+{ay}\w*\s*[-–]\s*\d{{1,2}}\s+\w+\s+{t.Year}", RegexOptions.IgnoreCase);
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

    /// <summary>Yapay zekânın okuyup "belli değil" dediği alanlar (bkz. <see cref="AlanKurallari"/>). Eski sonuçlarda yoktur: cevap alınamadı sayılır.</summary>
    public List<string>? BelliDegil { get; set; }

    /// <summary>Sektör ve tedarikçi alanları sonradan başka bir modelle değerlendirildiyse o model.</summary>
    public string? AlanModeli { get; set; }

    /// <summary>Hangi modelle üretildiği (arşivde saklanan sonuçlar için).</summary>
    public string? Model { get; set; }

    /// <summary>
    /// Metni okuyan değerlendirme, metindeki sayının etkilenen kişi sayısı olmadığına karar verdi
    /// (kayıt sayısı, üst sınır, "belirlenemedi"...). true ise kuralın yakaladığı sayı da kaldırılır.
    /// </summary>
    public bool? KisiSayisiYok { get; set; }

    /// <summary>
    /// Kural sonucunun üzerine, doğrulanmış LLM alanlarını yazar. Firma, karar no gibi kesin alanlara dokunmaz.
    /// İstisna (karşılaştırma raporundan): türde LLM "Diğer" derken kural somut bir tür bulduysa kural kalır.
    /// Sektör ve tedarikçi önceliği <see cref="AlanKurallari"/> içindedir.
    /// </summary>
    public void Uygula(Ihlal i, string model)
    {
        if (IhlalTuru is not null && !(IhlalTuru == "Diğer" && i.IhlalTuru is not null && i.IhlalTuru != "Diğer")) i.IhlalTuru = IhlalTuru;
        if (IhlalOzeti is not null) i.IhlalOzeti = IhlalOzeti;
        if (IhlalBaslangicTarihi is not null) i.IhlalBaslangicTarihi = IhlalBaslangicTarihi;
        if (IhlalBitisTarihi is not null) i.IhlalBitisTarihi = IhlalBitisTarihi;
        if (TespitTarihi is not null) i.TespitTarihi = TespitTarihi;
        if (EtkilenenKisiSayisi is not null) i.EtkilenenKisiSayisi = EtkilenenKisiSayisi;
        else if (KisiSayisiYok == true) i.EtkilenenKisiSayisi = null;
        if (EtkilenenKisiDokum is not null) i.EtkilenenKisiAciklama = EtkilenenKisiDokum;
        if (EtkilenenKisiGrubu is not null) i.EtkilenenKisiGrubu = EtkilenenKisiGrubu;
        // Kuralın bulduğu özel nitelikli kategoriler korunur: KVKK bunları sabit kalıpla yazar ("özel nitelikli kişisel
        // verilerin ırk ve etnik köken…"), kural güvenilirdir; LLM listesi bunları atlamış olabilir.
        if (VeriKategorileri.Count > 0)
            i.VeriKategorileri = VeriKategorileri.Union(i.VeriKategorileri.Where(k => k.EndsWith("(Özel Nitelikli)")))
                .OrderBy(k => Array.IndexOf(LlmAyristirici.Kategoriler, k)).ToList();
        if (VeriDetayi is not null) i.VeriDetayi = VeriDetayi;
        AlanKurallari.YapayZekaUygula(this, i);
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
