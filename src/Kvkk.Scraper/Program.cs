using System.Text.Json;
using Kvkk.Core;
using Kvkk.Scraper;

// Kullanım (depo kök klasöründen):
//   dotnet run --project src/Kvkk.Scraper -- guncelle            → KVKK sitesini kontrol eder, eksikleri data/ altına ekler
//   dotnet run --project src/Kvkk.Scraper -- sqlite <çıkış.db>     → data/ihlaller.json'dan SQLite veritabanı üretir
//   dotnet run --project src/Kvkk.Scraper -- test <html klasörü>   → kayıtlı HTML'ler üzerinde ayrıştırıcıyı dener
//   dotnet run --project src/Kvkk.Scraper -- wayback [en fazla]    → KVKK'nın kaldırdığı eski duyuruları archive.org'dan ekler
var komut = args.FirstOrDefault() ?? "guncelle";
var veri = Environment.GetEnvironmentVariable("KVKK_VERI_KLASORU") ?? "data";

switch (komut)
{
    case "guncelle":
        return await new Guncelleyici(veri).CalistirAsync();

    case "sqlite":
        SqliteAktarici.Olustur(veri, args.ElementAtOrDefault(1) ?? Path.Combine(veri, "ihlaller.db"));
        return 0;

    case "yeniden-ayristir":
    {
        // Ayrıştırma kuralları iyileşince KVKK metni olan kayıtları (KVKK sitesi ve archive.org kopyaları)
        // kayıtlı tam metinlerden yeniden üretir.
        var arsiv = Arsiv.Yukle(Path.Combine(veri, "ihlaller.json"));
        var llmSonuclari = LlmSonuclari.Yukle(Path.Combine(veri, "llm-sonuclari.json"));
        var n = 0;
        for (var k = 0; k < arsiv.Kayitlar.Count; k++)
        {
            var eski = arsiv.Kayitlar[k];
            var yol = Path.Combine(veri, "metinler", $"{eski.Id}.txt");
            if (eski.Kaynak is not ("KVKK Sitesi" or WaybackAktarici.KaynakAdi) || !File.Exists(yol)) continue;
            var satirlar = File.ReadAllLines(yol);
            var govde = string.Join("\n", satirlar.SkipWhile(s => s.Length > 0).Skip(1)).Trim();
            var maddeler = satirlar.Where(s => s.StartsWith("• ")).Select(s => s[2..]).ToList();
            var yeni = KvkkAyristirici.Ayristir(eski.Id.Replace("kvkk-", ""), eski.KaynakUrl ?? "", eski.Baslik, null, maddeler, govde);
            yeni.Kaynak = eski.Kaynak;
            yeni.KaynakUrl = eski.KaynakUrl;
            yeni.DuyuruTarihi = eski.DuyuruTarihi;
            yeni.EklenmeZamani = eski.EklenmeZamani;
            // Daha önce alınmış LLM sonucu varsa tekrar uygulanır (yeniden istek atılmaz).
            if (llmSonuclari.TryGetValue(yeni.Id, out var llmSonuc)) llmSonuc.Uygula(yeni, llmSonuc.Model ?? "llm");
            arsiv.Kayitlar[k] = yeni;
            n++;
        }
        arsiv.Kaydet(Path.Combine(veri, "ihlaller.json"));
        Console.WriteLine($"{n} kayıt yeniden ayrıştırıldı ({arsiv.Kayitlar.Count(x => llmSonuclari.ContainsKey(x.Id))} tanesine kayıtlı LLM sonucu uygulandı).");
        return 0;
    }

    case "wayback":
        return await new WaybackAktarici(veri, WaybackAktarici.VarsayilanOnbellek())
            .CalistirAsync(int.TryParse(args.ElementAtOrDefault(1), out var enFazla) ? enFazla : null);

    case "llm-karsilastir":
        // Arşive yazmaz: LLM sonuçlarını önbelleğe alır ve kural ile yan yana HTML rapor üretir.
        return await LlmKarsilastirma.CalistirAsync(veri,
            args.ElementAtOrDefault(1) ?? "llm-onbellek.json",
            args.ElementAtOrDefault(2) ?? "llm-rapor.html");

    case "test":
        foreach (var f in Directory.GetFiles(args[1], "*.html").Order())
        {
            var d = KvkkSayfa.Detay(File.ReadAllText(f));
            if (d is null) { Console.WriteLine($"{f}: duyuru bulunamadı"); continue; }
            var i = KvkkAyristirici.Ayristir(Path.GetFileNameWithoutExtension(f), "", d.Baslik, d.YayinTarihi, d.Maddeler, d.TamMetin);
            Console.WriteLine(JsonSerializer.Serialize(i, Arsiv.Json));
        }
        return 0;

    default:
        Console.Error.WriteLine($"Bilinmeyen komut: {komut}");
        return 1;
}
