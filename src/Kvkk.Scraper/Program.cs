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
        // Ayrıştırma kuralları iyileşince KVKK metni olan bütün kayıtları (kaynağı ne olursa olsun)
        // kayıtlı tam metinlerden yeniden üretir.
        var arsiv = Arsiv.Yukle(Path.Combine(veri, "ihlaller.json"));
        var llmSonuclari = LlmSonuclari.Yukle(Path.Combine(veri, "llm-sonuclari.json"));
        var elle = ElleDuzeltmeler.Yukle(veri);
        var n = 0;
        for (var k = 0; k < arsiv.Kayitlar.Count; k++)
        {
            var eski = arsiv.Kayitlar[k];
            var yol = Path.Combine(veri, "metinler", $"{eski.Id}.txt");
            // Kaynağı ne olursa olsun (KVKK, archive.org, GitHub, webrecord) KVKK numarası ve metni olan her kayıt aynı işlenir.
            if (!eski.Id.StartsWith("kvkk-") || !File.Exists(yol)) continue;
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
            elle.Uygula(yeni);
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

    case "ek-kaynak":
        // archive.org'da bulunamayan duyuruları GitHub'daki KVKK tarayıcısından ve webrecord.media'dan ekler,
        // metinsiz kayıtları tamamlar. "--kuru": yazmadan ne yapılacağını gösterir.
        return await new EkKaynakAktarici(veri).CalistirAsync(args.Contains("--kuru"));

    case "elle-uygula":
    {
        // Dışarıda (ör. Claude ile) hazırlanmış ayrıştırma sonuçlarını arşive uygular. Girdi: klasördeki *.json dosyaları,
        // her biri { "kayıt id": { LLM ile aynı alanlar (ihlal_turu, veri_kategorileri...) } }.
        // Her değer LLM sonuçlarıyla aynı doğrulamadan geçer (sayı/tarih metinde geçmeli, kategoriler sabit listeden);
        // sonuçlar llm-sonuclari.json'a yazılır, böylece günlük bot bu kayıtları LLM'e tekrar göndermez.
        var klasor = args.ElementAtOrDefault(1) ?? throw new ArgumentException("kullanım: elle-uygula <json klasörü> [model adı]");
        var modelAdi = args.ElementAtOrDefault(2) ?? "claude-opus-5-5";
        var arsiv = Arsiv.Yukle(Path.Combine(veri, "ihlaller.json"));
        var llmYolu = Path.Combine(veri, "llm-sonuclari.json");
        var sonuclar = LlmSonuclari.Yukle(llmYolu);
        var elle = ElleDuzeltmeler.Yukle(veri);
        int uygulanan = 0, atlanan = 0, reddedilenAlan = 0;
        foreach (var dosya in Directory.GetFiles(klasor, "*.json").Order())
        {
            var girdi = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(dosya))!.AsObject();
            foreach (var (id, deger) in girdi)
            {
                var kayit = arsiv.Kayitlar.FirstOrDefault(x => x.Id == id);
                var metin = LlmKarsilastirma.Metin(veri, id);
                if (kayit is null || string.IsNullOrWhiteSpace(metin) || deger is not System.Text.Json.Nodes.JsonObject j)
                {
                    atlanan++; Console.WriteLine($"  - {id}: arşivde ya da metni yok, atlandı"); continue;
                }
                var sonuc = LlmAyristirici.Dogrula(j, metin);
                // Doğrulamada düşen tarihler de raporlansın (Dogrula sessizce boş bırakır)
                foreach (var (alan, ad) in new[] { ("ihlal_baslangic_tarihi", "başlangıç"), ("ihlal_bitis_tarihi", "bitiş"), ("tespit_tarihi", "tespit") })
                    if (j[alan] is System.Text.Json.Nodes.JsonValue v && v.ToString() is { Length: > 0 } t && t != "null"
                        && (ad switch { "başlangıç" => sonuc.IhlalBaslangicTarihi, "bitiş" => sonuc.IhlalBitisTarihi, _ => sonuc.TespitTarihi }) is null)
                        sonuc.Reddedilenler.Add($"{ad} tarihi {t} metinde yok");
                sonuc.Model = modelAdi;
                // Metni okuyan değerlendirme kişi sayısını bilerek boş bıraktıysa (kayıt sayısı, üst sınır, "belirlenemedi")
                // kuralın yakaladığı sayı da kaldırılır; açıklama dökümde kalır. Karar sonuçta saklanır, yeniden-ayristir'de de geçerli.
                if (j.ContainsKey("etkilenen_kisi_toplam") && j["etkilenen_kisi_toplam"] is null && sonuc.EtkilenenKisiDokum is not null)
                {
                    sonuc.KisiSayisiYok = true;
                    if (kayit.EtkilenenKisiSayisi is not null)
                        Console.WriteLine($"  ~ {id}: kural kişi sayısı {kayit.EtkilenenKisiSayisi:N0} kaldırıldı ({sonuc.EtkilenenKisiDokum})");
                }
                sonuc.Uygula(kayit, modelAdi);
                elle.Uygula(kayit);
                sonuclar[id] = sonuc;
                uygulanan++;
                reddedilenAlan += sonuc.Reddedilenler.Count;
                foreach (var r in sonuc.Reddedilenler) Console.WriteLine($"  ! {id}: {r}");
            }
        }
        LlmSonuclari.Kaydet(llmYolu, sonuclar);
        arsiv.Kaydet(Path.Combine(veri, "ihlaller.json"));
        Console.WriteLine($"Uygulanan: {uygulanan}, atlanan: {atlanan}, doğrulamada düşen alan: {reddedilenAlan}.");
        return 0;
    }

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
