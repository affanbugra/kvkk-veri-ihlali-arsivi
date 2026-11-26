using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvkk.Core;

namespace Kvkk.Dashboard.Services;

/// <summary>
/// Arşiv verisi üzerinde konuşan sohbet asistanı.
/// LLM veriyi doğrudan görmez; "araç" çağırır (kayıt arama, istatistik, kayıt detayı).
/// Araçlar burada, tarayıcıdaki gerçek veri üzerinde çalışır; sayılar LLM'den değil koddan gelir.
/// LLM'e istekler sitenin kendi sunucu fonksiyonuna (api/llm) gider; API anahtarı tarayıcıya hiç gelmez.
/// </summary>
public class Asistan(HttpClient http, VeriServisi veri)
{
    const int EnFazlaTur = 6;
    static readonly CultureInfo Tr = VeriServisi.Tr;

    public List<SohbetMesaji> Mesajlar { get; } = [];

    /// <summary>Yanıt beklenirken bulunan kayıtlar: cevap yazılmadan önce kullanıcıya hemen gösterilir.</summary>
    public List<Ihlal> BulunanKayitlar { get; } = [];
    public int BulunanToplam { get; private set; }
    readonly JsonArray gecmis = [];   // LLM'e giden tam geçmiş (araç çağrıları dahil)

    public void Temizle() { Mesajlar.Clear(); gecmis.Clear(); }

    /// <summary>Soruyu yanıtlar. <paramref name="adim"/> ile "kayıtlar aranıyor…" gibi ara durumlar bildirilir.</summary>
    public async Task SorAsync(string soru, Func<string, Task> adim)
    {
        Mesajlar.Add(new(true, soru));
        BulunanKayitlar.Clear();
        BulunanToplam = 0;
        gecmis.Add(new JsonObject { ["role"] = "user", ["content"] = soru });

        try
        {
            for (var tur = 0; tur < EnFazlaTur; tur++)
            {
                var mesajlar = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = SistemMetni() } };
                foreach (var m in gecmis) mesajlar.Add(m!.DeepClone());

                using var yanit = await GonderAsync(new JsonObject { ["messages"] = mesajlar, ["tools"] = Araclar() }, adim);
                if (yanit.StatusCode == HttpStatusCode.Unauthorized)
                    throw new AsistanHatasi("Oturum süresi dolmuş. Sayfayı yenileyip tekrar giriş yapın.");
                if (!yanit.IsSuccessStatusCode)
                    throw new AsistanHatasi(yanit.StatusCode == HttpStatusCode.TooManyRequests
                        ? "Yapay zekâ servisi şu an yoğun. Birkaç saniye sonra tekrar deneyin."
                        : "Yapay zekâ servisine ulaşılamadı. Biraz sonra tekrar deneyin.");

                var kok = JsonNode.Parse(await yanit.Content.ReadAsStringAsync())!;
                var mesaj = kok["choices"]?[0]?["message"]?.AsObject() ?? throw new AsistanHatasi("Beklenmeyen bir yanıt alındı.");
                var cagrilar = mesaj["tool_calls"] as JsonArray;

                if (cagrilar is null || cagrilar.Count == 0)
                {
                    var metin = mesaj["content"]?.GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(metin)) metin = "Bu soruya bir yanıt üretemedim. Soruyu farklı şekilde sorabilir misiniz?";
                    gecmis.Add(new JsonObject { ["role"] = "assistant", ["content"] = metin });
                    Mesajlar.Add(new(false, metin));
                    return;
                }

                gecmis.Add(new JsonObject { ["role"] = "assistant", ["content"] = mesaj["content"]?.DeepClone(), ["tool_calls"] = cagrilar.DeepClone() });
                foreach (var c in cagrilar)
                {
                    var ad = c?["function"]?["name"]?.GetValue<string>() ?? "";
                    var arg = ArgumanOku(c?["function"]?["arguments"]?.GetValue<string>());
                    await adim(AdimMetni(ad, arg));
                    var sonuc = await AracCalistirAsync(ad, arg);
                    gecmis.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = c?["id"]?.GetValue<string>(),
                        ["content"] = sonuc.ToJsonString(Arsiv.Json),
                    });
                }
                await adim("Yanıt hazırlanıyor…");
            }
            throw new AsistanHatasi("Yanıt çok uzun sürdü. Soruyu daha dar sorabilir misiniz?");
        }
        catch (AsistanHatasi ex) { Mesajlar.Add(new(false, ex.Message, Hata: true)); }
        catch (TaskCanceledException) { Mesajlar.Add(new(false, "Yapay zekâ servisi şu an çok yavaş yanıt veriyor. Biraz sonra tekrar deneyin.", Hata: true)); }
        catch (Exception) { Mesajlar.Add(new(false, "Bir hata oluştu. Biraz sonra tekrar deneyin.", Hata: true)); }
    }

    /// <summary>Servis yoğun (429), geçici hata (502/503/504) ya da zaman aşımında bir kez daha dener.</summary>
    async Task<HttpResponseMessage> GonderAsync(JsonObject govde, Func<string, Task> adim)
    {
        for (var deneme = 1; ; deneme++)
        {
            try
            {
                var yanit = await http.PostAsJsonAsync("api/llm", govde);
                var gecici = (int)yanit.StatusCode is 429 or 502 or 503 or 504;
                if (!gecici || deneme == 2) return yanit;
                yanit.Dispose();
            }
            catch (TaskCanceledException) when (deneme == 1) { }
            await adim("Servis yoğun, tekrar deneniyor…");
            await Task.Delay(TimeSpan.FromSeconds(4));
        }
    }

    // ---- Sistem talimatı -----------------------------------------------------

    string SistemMetni()
    {
        var tumu = veri.Tumu;
        var tarihler = tumu.Where(x => x.DuyuruTarihi is not null).Select(x => x.DuyuruTarihi!.Value).ToList();
        var canli = tumu.Where(x => x.Kaynak == "KVKK Sitesi" && x.DuyuruTarihi is not null).Select(x => x.DuyuruTarihi!.Value).DefaultIfEmpty().Min();
        return $"""
            Sen "KVKK İhlal Arşivi" asistanısın. Kullanıcılar bir bankanın çalışanları; KVKK'nın kamuoyuna duyurduğu veri ihlali bildirimlerini araştırıyorlar.
            Bugünün tarihi: {DateTime.Today.ToString("dd.MM.yyyy", Tr)}.
            Arşivde {tumu.Count} kayıt var; duyuru tarihleri {Tarih(tarihler.DefaultIfEmpty().Min())} – {Tarih(tarihler.DefaultIfEmpty().Max())} arası.
            KVKK sitesi {Tarih(canli)} tarihinden beri eksiksiz takip ediliyor; öncesi sadece arşive eklenen eski kayıtlar kadardır.

            Kurallar:
            - Veriye SADECE araçlarla eriş. Sayı, firma, tarih asla uydurma; hepsi araç sonuçlarından gelmeli.
            - Gerekirse birden fazla araç çağır (ör. sektör filtresi + metin araması). Sektör ve ihlal türü otomatik çıkarıldığı için
              sektör sorularında metin aramasını da kullan (ör. bankacılık için sektor="Finans ve Sigorta" ve metin="bank").
            - Sorulan dönem arşivin kapsamını aşıyorsa bunu açıkça belirt.
            - Bir kayıttan bahsederken mutlaka bağlantı ver: [Firma adı](ihlal/KAYIT_ID).
            - Kısa ve net yaz (genelde ~200 kelimeyi aşma), ama doğruluktan ve önemli bilgiden asla ödün verme. Listelerde madde işareti kullan,
              her kayıt için tek satır yaz; 8'den fazla sonuç varsa en önemlilerini göster ve toplam sayıyı söyle.
            - Gerekli tüm araçları mümkünse TEK seferde (paralel) çağır; gereksiz ek araç çağrısı yapma.
            - Etkilenen kişi sayısı birçok duyuruda belirtilmemiştir; toplamları verirken "sayısı belirtilen kayıtların toplamı" de.
            - Duyuruda olmayan bir bilgi sorulursa "duyuruda belirtilmemiş" de. Hukuki tavsiye verme.
            - Arşivle ilgisiz sorulara kısaca bu asistanın KVKK ihlal arşivi için olduğunu söyle.
            """;
    }

    static string Tarih(DateOnly d) => d == default ? "—" : d.ToString("dd.MM.yyyy", Tr);

    // ---- Araç tanımları ------------------------------------------------------

    static JsonObject Filtreler() => new()
    {
        ["metin"] = Tip("string", "Firma adı, web sitesi, olay özeti, etkilenen veriler gibi alanlarda aranacak kelime(ler). Tüm kelimeler geçmeli."),
        ["sektor"] = Liste(LlmAyristirici.Sektorler, "Sektör filtresi"),
        ["ihlal_turu"] = Liste(LlmAyristirici.Turler, "İhlal türü filtresi"),
        ["veri_kategorisi"] = Liste(LlmAyristirici.Kategoriler, "Etkilenen veri kategorisi filtresi"),
        ["baslangic"] = Tip("string", "Duyuru tarihi en erken (YYYY-AA-GG)"),
        ["bitis"] = Tip("string", "Duyuru tarihi en geç (YYYY-AA-GG)"),
        ["en_az_kisi"] = Tip("integer", "Etkilenen kişi sayısı en az"),
        ["tedarikci_kaynakli"] = Tip("boolean", "Sadece veri işleyen / tedarikçi kaynaklı ihlaller (true) ya da olmayanlar (false)"),
    };

    static JsonArray Araclar()
    {
        var ara = Filtreler();
        ara["siralama"] = Liste(["yeni", "eski", "kisi"], "Sıralama: yeni (varsayılan), eski ya da kisi (en çok etkilenen önce)");
        ara["limit"] = Tip("integer", "Döndürülecek en fazla kayıt (varsayılan 20, en fazla 50)");

        var ist = Filtreler();
        ist["grupla"] = Liste(["sektor", "ihlal_turu", "veri_kategorisi", "ay", "yil", "kaynak", "tedarikci"], "Neye göre gruplanacak");

        return
        [
            Fonksiyon("kayit_ara", "Arşivde ihlal kayıtlarını filtreleyerek arar; eşleşen toplam sayıyı ve kayıtların özetini döndürür.", ara),
            Fonksiyon("istatistik", "Filtrelenen kayıtları gruplayıp her grup için bildirim sayısını ve bilinen etkilenen kişi toplamını verir.", ist, "grupla"),
            Fonksiyon("kayit_detay", "Tek bir kaydın tüm alanlarını ve KVKK duyurusunun tam metnini getirir.",
                new JsonObject { ["id"] = Tip("string", "Kayıt kimliği, ör. kvkk-9097") }, "id"),
        ];
    }

    static JsonObject Fonksiyon(string ad, string aciklama, JsonObject ozellikler, params string[] zorunlu) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = ad,
            ["description"] = aciklama,
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = ozellikler,
                ["required"] = new JsonArray(zorunlu.Select(z => (JsonNode)z).ToArray()),
            },
        },
    };

    static JsonObject Tip(string tip, string aciklama) => new() { ["type"] = tip, ["description"] = aciklama };

    static JsonObject Liste(IEnumerable<string> degerler, string aciklama) => new()
    {
        ["type"] = "string",
        ["description"] = aciklama,
        ["enum"] = new JsonArray(degerler.Select(d => (JsonNode)d).ToArray()),
    };

    // ---- Araçların çalıştırılması -------------------------------------------

    async Task<JsonNode> AracCalistirAsync(string ad, JsonObject a)
    {
        try
        {
            return ad switch
            {
                "kayit_ara" => KayitAra(a),
                "istatistik" => Istatistik(a),
                "kayit_detay" => await KayitDetayAsync(a),
                _ => new JsonObject { ["hata"] = $"Bilinmeyen araç: {ad}" },
            };
        }
        catch (Exception ex) { return new JsonObject { ["hata"] = ex.Message }; }
    }

    IEnumerable<Ihlal> Filtrele(JsonObject a)
    {
        IEnumerable<Ihlal> q = veri.Tumu;
        if (Metin(a, "sektor") is { } s) q = q.Where(x => string.Equals(x.Sektor, s, StringComparison.OrdinalIgnoreCase));
        if (Metin(a, "ihlal_turu") is { } t) q = q.Where(x => string.Equals(x.IhlalTuru, t, StringComparison.OrdinalIgnoreCase));
        if (Metin(a, "veri_kategorisi") is { } k) q = q.Where(x => x.VeriKategorileri.Contains(k, StringComparer.OrdinalIgnoreCase));
        if (TarihOku(a, "baslangic") is { } b) q = q.Where(x => x.DuyuruTarihi >= b);
        if (TarihOku(a, "bitis") is { } e) q = q.Where(x => x.DuyuruTarihi <= e);
        if (a["en_az_kisi"] is JsonValue v && v.TryGetValue<long>(out var n)) q = q.Where(x => x.EtkilenenKisiSayisi >= n);
        if (a["tedarikci_kaynakli"] is JsonValue tv && tv.TryGetValue<bool>(out var tk)) q = q.Where(x => x.VeriIsleyenKaynakli == tk);
        if (Metin(a, "metin") is { } m)
        {
            var kelimeler = VeriServisi.Sadelestir(m).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            q = q.Where(x =>
            {
                var alan = VeriServisi.Sadelestir($"{x.VeriSorumlusu} {x.WebSitesi} {x.Baslik} {x.IhlalOzeti} {x.VeriDetayi} {x.EtkilenenKisiGrubu} {x.Sektor} {x.IhlalTuru}");
                return kelimeler.All(alan.Contains);
            });
        }
        return q;
    }

    JsonNode KayitAra(JsonObject a)
    {
        var liste = Filtrele(a).ToList();
        IEnumerable<Ihlal> sirali = Metin(a, "siralama") switch
        {
            "eski" => liste.OrderBy(x => x.DuyuruTarihi),
            "kisi" => liste.OrderByDescending(x => x.EtkilenenKisiSayisi ?? -1),
            _ => liste.OrderByDescending(x => x.DuyuruTarihi),
        };
        var limit = a["limit"] is JsonValue lv && lv.TryGetValue<int>(out var l) ? Math.Clamp(l, 1, 50) : 12;
        var secilen = sirali.Take(limit).ToList();

        // Kullanıcıya hemen gösterilecek kayıtlar (yanıt yazılmayı beklemeden)
        BulunanToplam = Math.Max(BulunanToplam, liste.Count);
        foreach (var k in secilen.Where(k => BulunanKayitlar.All(b => b.Id != k.Id)).Take(12 - BulunanKayitlar.Count)) BulunanKayitlar.Add(k);
        return new JsonObject
        {
            ["toplam_eslesen"] = liste.Count,
            ["gosterilen"] = secilen.Count,
            ["kayitlar"] = new JsonArray(secilen.Select(x => (JsonNode)new JsonObject
            {
                ["id"] = x.Id,
                ["duyuru_tarihi"] = x.DuyuruTarihi?.ToString("dd.MM.yyyy"),
                ["veri_sorumlusu"] = x.VeriSorumlusu,
                ["sektor"] = x.Sektor,
                ["ihlal_turu"] = x.IhlalTuru,
                ["etkilenen_kisi"] = x.EtkilenenKisiSayisi,
                ["kisi_dokumu"] = x.EtkilenenKisiSayisi is null ? Kisalt(x.EtkilenenKisiAciklama, 80) : null,
                ["veri_kategorileri"] = string.Join(", ", x.VeriKategorileri),
                ["tedarikci"] = x.VeriIsleyenKaynakli,
                ["ozet"] = Kisalt(x.IhlalOzeti, 150),
            }).ToArray()),
        };
    }

    JsonNode Istatistik(JsonObject a)
    {
        var liste = Filtrele(a).ToList();
        IEnumerable<(string anahtar, Ihlal kayit)> ciftler = Metin(a, "grupla") switch
        {
            "ihlal_turu" => liste.Select(x => (x.IhlalTuru ?? "Belirtilmemiş", x)),
            "veri_kategorisi" => liste.SelectMany(x => (x.VeriKategorileri.Count == 0 ? ["Belirtilmemiş"] : x.VeriKategorileri).Select(k => (k, x))),
            "ay" => liste.Select(x => (x.DuyuruTarihi?.ToString("yyyy-MM") ?? "Belirtilmemiş", x)),
            "yil" => liste.Select(x => (x.DuyuruTarihi?.Year.ToString() ?? "Belirtilmemiş", x)),
            "kaynak" => liste.Select(x => (x.Kaynak, x)),
            "tedarikci" => liste.Select(x => (x.VeriIsleyenKaynakli switch { true => "Tedarikçi kaynaklı", false => "Doğrudan", _ => "Belirtilmemiş" }, x)),
            _ => liste.Select(x => (x.Sektor ?? "Belirtilmemiş", x)),
        };
        var gruplar = ciftler.GroupBy(c => c.anahtar).Select(g => new
        {
            g.Key,
            Sayi = g.Count(),
            Kisi = g.Sum(c => c.kayit.EtkilenenKisiSayisi ?? 0),
            SayiliKayit = g.Count(c => c.kayit.EtkilenenKisiSayisi is not null),
        }).OrderByDescending(g => g.Sayi).ToList();

        return new JsonObject
        {
            ["toplam_kayit"] = liste.Count,
            ["gruplar"] = new JsonArray(gruplar.Select(g => (JsonNode)new JsonObject
            {
                ["deger"] = g.Key,
                ["bildirim_sayisi"] = g.Sayi,
                ["bilinen_etkilenen_kisi_toplami"] = g.Kisi,
                ["kisi_sayisi_belirtilen_kayit"] = g.SayiliKayit,
            }).ToArray()),
        };
    }

    async Task<JsonNode> KayitDetayAsync(JsonObject a)
    {
        var id = Metin(a, "id");
        var kayit = id is null ? null : veri.Bul(id);
        if (kayit is null) return new JsonObject { ["hata"] = $"'{id}' kimlikli kayıt bulunamadı." };
        var dugum = JsonSerializer.SerializeToNode(kayit, Arsiv.Json)!.AsObject();
        var metin = await veri.MetinAsync(kayit.Id);
        dugum["duyuru_metni"] = metin is null ? null : Kisalt(metin, 6000);
        return dugum;
    }

    // ---- Yardımcılar ---------------------------------------------------------

    static JsonObject ArgumanOku(string? s)
    {
        try { return JsonNode.Parse(string.IsNullOrWhiteSpace(s) ? "{}" : s)?.AsObject() ?? []; }
        catch (JsonException) { return []; }
    }

    static string? Metin(JsonObject a, string ad)
    {
        var d = a[ad]?.ToString()?.Trim();
        return string.IsNullOrEmpty(d) ? null : d;
    }

    static DateOnly? TarihOku(JsonObject a, string ad) =>
        DateOnly.TryParse(Metin(a, ad), CultureInfo.InvariantCulture, out var d) ? d : null;

    static string? Kisalt(string? s, int n) => s is null || s.Length <= n ? s : s[..n] + "…";

    /// <summary>Kullanıcıya gösterilen ara adım: "Kayıtlar aranıyor · sektör: Finans ve Sigorta, metin: bank"</summary>
    static string AdimMetni(string ad, JsonObject a)
    {
        var parcalar = a.Where(p => p.Value is not null && p.Key is not "limit" and not "siralama")
            .Select(p => $"{p.Key.Replace('_', ' ')}: {p.Value}").ToList();
        var ek = parcalar.Count > 0 ? " · " + string.Join(", ", parcalar) : "";
        return ad switch
        {
            "kayit_ara" => "Kayıtlar aranıyor" + ek,
            "istatistik" => "İstatistik hesaplanıyor" + ek,
            "kayit_detay" => "Duyuru metni okunuyor" + ek,
            _ => "Çalışıyor…",
        };
    }
}

public record SohbetMesaji(bool Kullanici, string Metin, bool Hata = false);

public class AsistanHatasi(string mesaj) : Exception(mesaj);
