using System.Net;
using System.Text;
using System.Text.Json;
using Kvkk.Core;

namespace Kvkk.Scraper;

/// <summary>
/// Arşivdeki kayıtları LLM ile işler ve kural sonucuyla yan yana bir HTML rapor üretir.
/// Arşive (data/) yazmaz. LLM cevapları önbellek dosyasına kaydedilir; aynı kayıt için tekrar istek atılmaz.
/// </summary>
public static class LlmKarsilastirma
{
    public static async Task<int> CalistirAsync(string veriKlasoru, string onbellekYolu, string raporYolu)
    {
        using var llm = LlmAyristirici.OrtamdanOlustur();
        if (llm is null) { Console.Error.WriteLine("LLM_API_KEY / LLM_BASE_URL / LLM_MODEL tanımlı değil."); return 1; }

        var arsiv = Arsiv.Yukle(Path.Combine(veriKlasoru, "ihlaller.json"));
        var onbellek = Onbellek.Yukle(onbellekYolu);
        var satirlar = new List<(Ihlal kural, Ihlal llmli, LlmSonuc? sonuc)>();

        var kayitlar = arsiv.Kayitlar.Where(x => x.Kaynak == "KVKK Sitesi" && Metin(veriKlasoru, x.Id) is not null).ToList();
        var eksik = kayitlar.Where(x => !onbellek.ContainsKey(x.Id)).ToList();
        Console.WriteLine($"{kayitlar.Count} kayıt, {eksik.Count} tanesi LLM'e gönderilecek (diğerleri önbellekte).");

        // EVREN hesap başına 2 eşzamanlı isteğe izin veriyor (LLM_ESZAMANLI ile değiştirilebilir).
        // Her sonuç gelir gelmez önbelleğe yazılır; yarıda kesilirse kaldığı yerden devam eder.
        var eszamanli = int.TryParse(Environment.GetEnvironmentVariable("LLM_ESZAMANLI"), out var e) && e > 0 ? e : 2;
        var kilit = new object();
        await Parallel.ForEachAsync(eksik, new ParallelOptions { MaxDegreeOfParallelism = eszamanli }, async (kayit, iptal) =>
        {
            var sonuc = await llm.AyristirAsync(kayit.Baslik, Metin(veriKlasoru, kayit.Id)!, iptal);
            if (sonuc is not null) sonuc.Model = llm.Model;
            lock (kilit)
            {
                Console.WriteLine($"  {(sonuc is null ? "yanıt yok" : "tamam    ")}  {kayit.VeriSorumlusu}{(sonuc is null ? $" ({llm.SonHata})" : "")}");
                if (sonuc is not null) { onbellek[kayit.Id] = sonuc; Onbellek.Kaydet(onbellekYolu, onbellek); }
            }
        });

        foreach (var kayit in kayitlar)
        {
            onbellek.TryGetValue(kayit.Id, out var sonuc);
            var kopya = Kopyala(kayit);
            sonuc?.Uygula(kopya, llm.Model);
            satirlar.Add((kayit, kopya, sonuc));
        }

        File.WriteAllText(raporYolu, Rapor(satirlar, llm), new UTF8Encoding(false));
        Console.WriteLine($"\n{satirlar.Count} kayıt · girdi {llm.ToplamGirdiToken:N0} / çıktı {llm.ToplamCiktiToken:N0} token (bu çalışmada) · rapor: {raporYolu}");
        return 0;
    }

    /// <summary>Kayıtlı tam metnin gövdesi (üst bilgi satırları hariç).</summary>
    public static string? Metin(string veriKlasoru, string id)
    {
        var yol = Path.Combine(veriKlasoru, "metinler", $"{id}.txt");
        if (!File.Exists(yol)) return null;
        var satirlar = File.ReadAllLines(yol);
        return string.Join("\n", satirlar.SkipWhile(s => s.Length > 0).Skip(1)).Trim();
    }

    static Ihlal Kopyala(Ihlal i) => JsonSerializer.Deserialize<Ihlal>(JsonSerializer.Serialize(i, Arsiv.Json), Arsiv.Json)!;

    static readonly (string ad, Func<Ihlal, string?> deger)[] Alanlar =
    [
        ("İhlal türü", i => i.IhlalTuru),
        ("Etkilenen kişi", i => i.EtkilenenKisiSayisi?.ToString("N0", new System.Globalization.CultureInfo("tr-TR"))),
        ("Kişi açıklaması", i => i.EtkilenenKisiAciklama),
        ("Kişi grubu", i => i.EtkilenenKisiGrubu),
        ("Veri kategorileri", i => i.VeriKategorileri.Count == 0 ? null : string.Join(", ", i.VeriKategorileri)),
        ("Veri detayı", i => i.VeriDetayi),
        ("Başlangıç", i => i.IhlalBaslangicTarihi?.ToString("dd.MM.yyyy")),
        ("Bitiş", i => i.IhlalBitisTarihi?.ToString("dd.MM.yyyy")),
        ("Tespit", i => i.TespitTarihi?.ToString("dd.MM.yyyy")),
        ("Tedarikçi kaynaklı", i => i.VeriIsleyenKaynakli switch { true => "Evet", false => "Hayır", _ => null }),
        ("Sektör", i => i.Sektor),
        ("Özet", i => i.IhlalOzeti),
    ];

    static string Rapor(List<(Ihlal kural, Ihlal llmli, LlmSonuc? sonuc)> satirlar, LlmAyristirici llm)
    {
        static string E(string? s) => s is null ? "<span class=yok>—</span>" : WebUtility.HtmlEncode(s);
        var farkSayisi = Alanlar.ToDictionary(a => a.ad, _ => 0);
        var govde = new StringBuilder();

        foreach (var (kural, llmli, sonuc) in satirlar)
        {
            var farklar = Alanlar.Where(a => a.deger(kural) != a.deger(llmli)).ToList();
            foreach (var f in farklar) farkSayisi[f.ad]++;
            govde.Append($"<section><h2>{E(kural.VeriSorumlusu)} <small>{kural.DuyuruTarihi:dd.MM.yyyy} · {kural.Id}");
            govde.Append(farklar.Count == 0 ? " · fark yok" : $" · {farklar.Count} alan değişti");
            govde.Append(sonuc is null ? " · <b class=uyari>LLM yanıt vermedi</b>" : "");
            govde.Append("</small></h2><table><tr><th>Alan</th><th>Kural (şu an sitede)</th><th>Kural + LLM</th></tr>");
            foreach (var (ad, deger) in Alanlar)
            {
                var k = deger(kural); var l = deger(llmli);
                govde.Append($"<tr class=\"{(k != l ? "fark" : "")}\"><td>{ad}</td><td>{E(k)}</td><td>{E(l)}</td></tr>");
            }
            govde.Append("</table>");
            if (sonuc?.Reddedilenler.Count > 0)
                govde.Append($"<p class=uyari>Doğrulamada reddedilen: {E(string.Join("; ", sonuc.Reddedilenler))}</p>");
            govde.Append("</section>");
        }

        var ozet = string.Join("", farkSayisi.Select(f => $"<li><b>{f.Value}</b> kayıtta {f.Key}</li>"));
        return $$"""
            <!doctype html><html lang="tr"><meta charset="utf-8"><title>LLM karşılaştırma raporu</title>
            <style>
              body{font:14px/1.5 system-ui,sans-serif;max-width:1100px;margin:32px auto;padding:0 20px;color:#1c1414;background:#faf8f8}
              h1{font-size:22px;margin:0 0 4px} h2{font-size:16px;margin:28px 0 8px} small{color:#8f8585;font-weight:400}
              table{width:100%;border-collapse:collapse;background:#fff;border:1px solid #ebe7e7;border-radius:10px;overflow:hidden}
              th,td{text-align:left;padding:7px 10px;border-bottom:1px solid #f2efef;vertical-align:top} th{background:#f6f3f3;font-weight:600;color:#5c5454}
              td:first-child{width:140px;color:#5c5454;white-space:nowrap} td:nth-child(2),td:nth-child(3){width:45%}
              tr.fark td:nth-child(3){background:#ecfdf3} tr.fark td:nth-child(2){background:#fef2f2}
              .yok{color:#b5abab} .uyari{color:#b45309} ul{columns:2}
            </style>
            <h1>Kural ↔ Kural + LLM karşılaştırması</h1>
            <p>Model: {{llm.Model}} · {{satirlar.Count}} KVKK kaydı · Kırmızı: şu an sitedeki değer, yeşil: LLM ile önerilen değer. Arşive henüz hiçbir şey yazılmadı.</p>
            <h2>Kaç kayıtta hangi alan değişti</h2><ul>{{ozet}}</ul>
            {{govde}}
            </html>
            """;
    }
}

/// <summary>Karşılaştırma komutu Core'daki kalıcı depoyu kullanır.</summary>
public static class Onbellek
{
    public static Dictionary<string, LlmSonuc> Yukle(string yol) => LlmSonuclari.Yukle(yol);
    public static void Kaydet(string yol, Dictionary<string, LlmSonuc> d) => LlmSonuclari.Kaydet(yol, d);
}
