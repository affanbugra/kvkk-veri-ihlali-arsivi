namespace Kvkk.Core;

/// <summary>
/// Veritabanındaki tek bir veri ihlali kaydı.
/// Boş (null) alanlar arayüzde ve raporlarda "Belirtilmemiş" olarak gösterilir.
/// 2. aşamada (eski kayıtlar) da aynı model kullanılır.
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

    /// <summary>"kural", "kural+llm (model adı)" ya da "llm (model adı)" (kural adımından geçmemiş eski arşiv kayıtları): yorum gerektiren alanların nasıl çıkarıldığı.</summary>
    public string? AyristirmaYontemi { get; set; }
}

/// <summary>Son çekim çalışmasının durumu (dashboard'daki "güncel" satırı bunu gösterir).</summary>
public class CekimDurumu
{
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
