using System.Text.Json;
using Kvkk.Core;
using Kvkk.Scraper;

// Kullanım (depo kök klasöründen):
//   dotnet run --project src/Kvkk.Scraper -- guncelle            → KVKK sitesini kontrol eder, eksikleri data/ altına ekler
//   dotnet run --project src/Kvkk.Scraper -- sqlite <çıkış.db>     → data/ihlaller.json'dan SQLite veritabanı üretir
//   dotnet run --project src/Kvkk.Scraper -- test <html klasörü>   → kayıtlı HTML'ler üzerinde ayrıştırıcıyı dener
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
        // Ayrıştırma kuralları iyileşince arşivdeki KVKK kayıtlarını kayıtlı tam metinlerden yeniden üretir.
        var arsiv = Arsiv.Yukle(Path.Combine(veri, "ihlaller.json"));
        var n = 0;
        for (var k = 0; k < arsiv.Kayitlar.Count; k++)
        {
            var eski = arsiv.Kayitlar[k];
            var yol = Path.Combine(veri, "metinler", $"{eski.Id}.txt");
            if (eski.Kaynak != "KVKK Sitesi" || !File.Exists(yol)) continue;
            var satirlar = File.ReadAllLines(yol);
            var govde = string.Join("\n", satirlar.SkipWhile(s => s.Length > 0).Skip(1)).Trim();
            var maddeler = satirlar.Where(s => s.StartsWith("• ")).Select(s => s[2..]).ToList();
            var yeni = KvkkAyristirici.Ayristir(eski.Id.Replace("kvkk-", ""), eski.KaynakUrl ?? "", eski.Baslik, null, maddeler, govde);
            yeni.DuyuruTarihi = eski.DuyuruTarihi;
            yeni.EklenmeZamani = eski.EklenmeZamani;
            arsiv.Kayitlar[k] = yeni;
            n++;
        }
        arsiv.Kaydet(Path.Combine(veri, "ihlaller.json"));
        Console.WriteLine($"{n} kayıt yeniden ayrıştırıldı.");
        return 0;
    }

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
