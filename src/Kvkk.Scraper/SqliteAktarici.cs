using Kvkk.Core;
using Microsoft.Data.Sqlite;

namespace Kvkk.Scraper;

/// <summary>
/// ihlaller.json'dan indirilebilir bir SQLite veritabanı üretir (git'e konmaz, her yayında yeniden oluşturulur).
/// </summary>
public static class SqliteAktarici
{
    public static void Olustur(string veriKlasoru, string dbYolu)
    {
        var arsiv = Arsiv.Yukle(Path.Combine(veriKlasoru, "ihlaller.json"));
        if (File.Exists(dbYolu)) File.Delete(dbYolu);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbYolu))!);

        using var db = new SqliteConnection($"Data Source={dbYolu};Pooling=False");
        db.Open();
        Calistir(db, """
            CREATE TABLE ihlaller (
                id                      TEXT PRIMARY KEY,
                duyuru_tarihi           TEXT,
                veri_sorumlusu          TEXT NOT NULL,
                web_sitesi              TEXT,
                sektor                  TEXT,
                ihlal_turu              TEXT,
                ihlal_ozeti             TEXT,
                veri_isleyen_kaynakli   INTEGER,
                ihlal_baslangic_tarihi  TEXT,
                ihlal_bitis_tarihi      TEXT,
                tespit_tarihi           TEXT,
                etkilenen_kisi_sayisi   INTEGER,
                etkilenen_kisi_aciklama TEXT,
                etkilenen_kisi_grubu    TEXT,
                veri_kategorileri       TEXT,
                veri_detayi             TEXT,
                kurul_karar_no          TEXT,
                kurul_karar_tarihi      TEXT,
                baslik                  TEXT,
                kaynak                  TEXT,
                kaynak_url              TEXT,
                tam_metin               TEXT,
                eklenme_zamani          TEXT
            );
            CREATE INDEX ix_duyuru_tarihi ON ihlaller(duyuru_tarihi);
            """);

        using var tx = db.BeginTransaction();
        foreach (var i in arsiv.Kayitlar)
        {
            var metinYolu = Path.Combine(veriKlasoru, "metinler", $"{i.Id}.txt");
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO ihlaller VALUES ($id,$dt,$vs,$web,$sek,$tur,$oz,$vi,$bas,$bit,$tes,$sayi,$sayiA,$grup,$kat,$det,$kno,$kt,$bsl,$kay,$url,$metin,$ekl)
                """;
            cmd.Parameters.AddWithValue("$id", i.Id);
            cmd.Parameters.AddWithValue("$dt", D(i.DuyuruTarihi));
            cmd.Parameters.AddWithValue("$vs", i.VeriSorumlusu);
            cmd.Parameters.AddWithValue("$web", N(i.WebSitesi));
            cmd.Parameters.AddWithValue("$sek", N(i.Sektor));
            cmd.Parameters.AddWithValue("$tur", N(i.IhlalTuru));
            cmd.Parameters.AddWithValue("$oz", N(i.IhlalOzeti));
            cmd.Parameters.AddWithValue("$vi", i.VeriIsleyenKaynakli is bool b ? (b ? 1 : 0) : DBNull.Value);
            cmd.Parameters.AddWithValue("$bas", D(i.IhlalBaslangicTarihi));
            cmd.Parameters.AddWithValue("$bit", D(i.IhlalBitisTarihi));
            cmd.Parameters.AddWithValue("$tes", D(i.TespitTarihi));
            cmd.Parameters.AddWithValue("$sayi", i.EtkilenenKisiSayisi is long n ? n : DBNull.Value);
            cmd.Parameters.AddWithValue("$sayiA", N(i.EtkilenenKisiAciklama));
            cmd.Parameters.AddWithValue("$grup", N(i.EtkilenenKisiGrubu));
            cmd.Parameters.AddWithValue("$kat", i.VeriKategorileri.Count > 0 ? string.Join("; ", i.VeriKategorileri) : DBNull.Value);
            cmd.Parameters.AddWithValue("$det", N(i.VeriDetayi));
            cmd.Parameters.AddWithValue("$kno", N(i.KurulKararNo));
            cmd.Parameters.AddWithValue("$kt", D(i.KurulKararTarihi));
            cmd.Parameters.AddWithValue("$bsl", i.Baslik);
            cmd.Parameters.AddWithValue("$kay", i.Kaynak);
            cmd.Parameters.AddWithValue("$url", N(i.KaynakUrl));
            cmd.Parameters.AddWithValue("$metin", File.Exists(metinYolu) ? File.ReadAllText(metinYolu) : DBNull.Value);
            cmd.Parameters.AddWithValue("$ekl", i.EklenmeZamani.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        Console.WriteLine($"{arsiv.Kayitlar.Count} kayıt → {dbYolu}");
    }

    static object N(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s;
    static object D(DateOnly? d) => d is DateOnly x ? x.ToString("yyyy-MM-dd") : DBNull.Value;

    static void Calistir(SqliteConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }
}
