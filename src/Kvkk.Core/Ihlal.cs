namespace Kvkk.Core;

/// <summary>
/// Veritabanındaki tek bir veri ihlali kaydı.
/// Boş (null) alanlar arayüzde ve raporlarda "Belirtilmemiş" olarak gösterilir.
/// Hangi kaynaktan gelirse gelsin bütün kayıtlar bu modeli kullanır.
/// </summary>
public class Ihlal
{
    /// <summary>Benzersiz anahtar. KVKK kayıtları için "kvkk-{İçerikNo}", diğer kaynaklar için "{kaynak}-{kendi no}".</summary>
    public string Id { get; set; } = "";

    public DateOnly? DuyuruTarihi { get; set; }
    public string VeriSorumlusu { get; set; } = "";
    public string? WebSitesi { get; set; }
    public string? Sektor { get; set; }

    public string? IhlalTuru { get; set; }
    public string? IhlalOzeti { get; set; }
    /// <summary>İhlal veri işleyen / tedarikçi / hizmet sağlayıcı üzerinden mi gerçekleşti?</summary>
    public bool? VeriIsleyenKaynakli { get; set; }

    public DateOnly? IhlalBaslangicTarihi { get; set; }
    public DateOnly? IhlalBitisTarihi { get; set; }
    public DateOnly? TespitTarihi { get; set; }

    public long? EtkilenenKisiSayisi { get; set; }
    /// <summary>Duyurudaki ilgili cümle (ör. "tahmini 1.690 kişi", "henüz tespit edilemediği").</summary>
    public string? EtkilenenKisiAciklama { get; set; }
    public string? EtkilenenKisiGrubu { get; set; }

    /// <summary>Standart kategoriler (Kimlik, İletişim, Finans...). Filtreleme için.</summary>
    public List<string> VeriKategorileri { get; set; } = [];
    /// <summary>Duyuruda yazan haliyle etkilenen veriler.</summary>
    public string? VeriDetayi { get; set; }

    public string? KurulKararNo { get; set; }
    public DateOnly? KurulKararTarihi { get; set; }

    public string Baslik { get; set; } = "";
    /// <summary>"KVKK Sitesi", "webrecord.media", "archive.org" ...</summary>
    public string Kaynak { get; set; } = "";
    public string? KaynakUrl { get; set; }

    public DateTime EklenmeZamani { get; set; }

    /// <summary>
    /// Yorum gerektiren alanların nasıl çıkarıldığı: "kural" (yalnız kurallar; tam metin analizi bekliyor),
    /// "kural+llm (model adı)" / "llm (model adı)" (tam metin analiz edildi) ya da "liste" (tam metni yok, yalnız liste bilgisi).
    /// </summary>
    public string? AyristirmaYontemi { get; set; }

    public const string AnalizTamam = "Tamamlandı", AnalizBekliyor = "Analiz bekliyor", AnalizMetinYok = "Metin yok";

    /// <summary>Tam metin analizinin durumu. Analiz bekleyen kayıtta yorum gerektiren alanlar sonraki çalışmada dolar.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AnalizDurumu => AyristirmaYontemi switch
    {
        "liste" => AnalizMetinYok,
        "kural" or null => AnalizBekliyor,
        _ => AnalizTamam,
    };
}

/// <summary>Son çekim çalışmasının durumu (Sistem sağlığı sayfası ve bot alarmı bunu kullanır).</summary>
public class CekimDurumu
{
    /// <summary>Son başarılı kontrolden bu kadar saat geçerse sistem sağlıksız sayılır ve bot alarm verir (KVKK_ALARM_SAAT, varsayılan 36).</summary>
    public static double AlarmSaati { get; } =
        double.TryParse(Environment.GetEnvironmentVariable("KVKK_ALARM_SAAT"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 36;

    public DateTime SonKontrol { get; set; }
    public bool Basarili { get; set; }
    public string? Hata { get; set; }
    public int ArdisikHataSayisi { get; set; }
    public DateTime? SonBasariliKontrol { get; set; }
    public int SitedekiDuyuruSayisi { get; set; }
    public int ArsivdeOlanSayisi { get; set; }
    public int BuCalismadaEklenen { get; set; }
    public DateOnly? SitedekiEnYeniDuyuru { get; set; }
    public DateOnly? SitedekiEnEskiDuyuru { get; set; }
}
