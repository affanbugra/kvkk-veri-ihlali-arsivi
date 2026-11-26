using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvkk.Core;
using Microsoft.Extensions.AI;

namespace Kvkk.Web.Services.Asistan;

/// <summary>
/// Asistanın kullandığı araçlar: kayıt arama, istatistik ve kayıt detayı.
/// LLM veriyi doğrudan görmez; bu araçları çağırır. Araçlar sunucuda, gerçek arşiv verisi üzerinde çalışır;
/// sayılar LLM'den değil buradan gelir.
/// </summary>
public class AsistanAraclari(ArsivDeposu depo)
{
    static readonly CultureInfo Tr = VeriServisi.Tr;

    // ---- Sistem talimatı -----------------------------------------------------

    public string SistemMetni()
    {
        depo.GerekirseYenile();
        var tumu = depo.Kayitlar;
        var tarihler = tumu.Where(x => x.DuyuruTarihi is not null).Select(x => x.DuyuruTarihi!.Value).ToList();
        var canli = tumu.Where(x => x.Kaynak == "KVKK Sitesi" && x.DuyuruTarihi is not null).Select(x => x.DuyuruTarihi!.Value).DefaultIfEmpty().Min();
        return $"""
            Sen "KVKK İhlal Arşivi" asistanısın. Kullanıcılar bir bankanın çalışanları; KVKK'nın kamuoyuna duyurduğu veri ihlali bildirimlerini araştırıyorlar.
            Bugünün tarihi: {DateTime.Today.ToString("dd.MM.yyyy", Tr)}.
            Arşivde {tumu.Count} kayıt var; duyuru tarihleri {Tarih(tarihler.DefaultIfEmpty().Min())} – {Tarih(tarihler.DefaultIfEmpty().Max())} arası.
            KVKK sitesi {Tarih(canli)} tarihinden beri eksiksiz takip ediliyor; öncesi sadece arşive eklenen eski kayıtlar kadardır.

            Kurallar:
            - Her zaman Türkçe yaz. Araç çağırmadan önce "arıyorum" gibi bir açıklama yazma; doğrudan aracı çağır.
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

    /// <summary>
    /// Araçları Microsoft.Extensions.AI fonksiyonları olarak verir (her yanıt için yeni örnek).
    /// <paramref name="cagrildi"/> araç çalışmadan hemen önce ekrandaki adımı göstermek için,
    /// <paramref name="bulunanlar"/> aramada bulunan kayıtları cevap yazılmadan önce göstermek içindir.
    /// </summary>
    public IList<AITool> Fonksiyonlar(Action<string> cagrildi, List<string> bulunanlar) =>
        Tanimlar().Select(t => (AITool)new AracFonksiyonu(
            t!["function"]!["name"]!.GetValue<string>(),
            t["function"]!["description"]!.GetValue<string>(),
            JsonSerializer.SerializeToElement(t["function"]!["parameters"]),
            arg =>
            {
                var ad = t["function"]!["name"]!.GetValue<string>();
                cagrildi(AdimMetni(ad, arg));
                lock (bulunanlar) return Calistir(ad, arg, bulunanlar);
            })).ToList();

    /// <summary>Mevcut JSON şemalı aracı standart <see cref="AIFunction"/> olarak sarar (şema ve davranış aynen korunur).</summary>
    sealed class AracFonksiyonu(string ad, string aciklama, JsonElement sema, Func<JsonObject, JsonNode> calistir) : AIFunction
    {
        public override string Name => ad;
        public override string Description => aciklama;
        public override JsonElement JsonSchema => sema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments argumanlar, CancellationToken iptal)
        {
            var json = JsonSerializer.SerializeToNode(argumanlar.ToDictionary(k => k.Key, k => k.Value))?.AsObject() ?? [];
            return ValueTask.FromResult<object?>(calistir(json).ToJsonString(Arsiv.Json));
        }
    }

    public static JsonArray Tanimlar()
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

    /// <param name="bulunanlar">Aramada bulunan kayıt kimlikleri buraya eklenir (cevap yazılmadan önce gösterilir).</param>
    public JsonNode Calistir(string ad, JsonObject a, List<string> bulunanlar)
    {
        try
        {
            return ad switch
            {
                "kayit_ara" => KayitAra(a, bulunanlar),
                "istatistik" => Istatistik(a),
                "kayit_detay" => KayitDetay(a),
                _ => new JsonObject { ["hata"] = $"Bilinmeyen araç: {ad}" },
            };
        }
        catch (Exception ex) { return new JsonObject { ["hata"] = ex.Message }; }
    }

    IEnumerable<Ihlal> Filtrele(JsonObject a)
    {
        IEnumerable<Ihlal> q = depo.Kayitlar;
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

    JsonNode KayitAra(JsonObject a, List<string> bulunanlar)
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

        foreach (var k in secilen) if (!bulunanlar.Contains(k.Id) && bulunanlar.Count < 12) bulunanlar.Add(k.Id);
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

    JsonNode KayitDetay(JsonObject a)
    {
        var id = Metin(a, "id");
        var kayit = id is null ? null : depo.Kayitlar.FirstOrDefault(x => x.Id == id);
        if (kayit is null) return new JsonObject { ["hata"] = $"'{id}' kimlikli kayıt bulunamadı." };
        var dugum = JsonSerializer.SerializeToNode(kayit, Arsiv.Json)!.AsObject();
        var metin = depo.Metin(kayit.Id);
        dugum["duyuru_metni"] = metin is null ? null : Kisalt(metin, 6000);
        return dugum;
    }

    // ---- Yardımcılar ---------------------------------------------------------

    public static JsonObject ArgumanOku(string? s)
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
    public static string AdimMetni(string ad, JsonObject a)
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

public class AsistanHatasi(string mesaj) : Exception(mesaj);
