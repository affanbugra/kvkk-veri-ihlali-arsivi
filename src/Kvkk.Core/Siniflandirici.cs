using System.Text.RegularExpressions;

namespace Kvkk.Core;

/// <summary>
/// Metinden anahtar kelimeyle kategori çıkarır. Kurallar sırayla denenir, ilk eşleşen kazanır.
/// Yeni bir kalıp görüldüğünde buraya bir satır eklemek yeterli.
/// </summary>
public static class Siniflandirici
{
    public const string Belirtilmemis = "Belirtilmemiş";

    static readonly (string Ad, Regex Kural)[] Turler =
    [
        ("Fidye Yazılımı", R(@"fidye|ransomware|verilerin şifrelen|şifrelenerek erişilemez|şifre ile kilitlen|sunucu.{0,40}şifrelen")),
        ("Oltalama / Sosyal Mühendislik", R(@"oltalama|sosyal mühendislik|phishing|vishing")),
        ("Kayıp / Çalıntı", R(@"çalın|çalıntı|kaybol|kaybedil|hırsızlık")),
        ("Hatalı Gönderim / Personel Hatası", R(@"sehven|yanlışlıkla|hatalı gönderi|yanlış kişi|yanlış adres|personel hatası|insan hatası")),
        ("Zafiyet İstismarı", R(@"güvenlik açığı|güvenlik zafiyet|zafiyetin istismar|zafiyet|sql enjeksiyon|injection|kimlik doğrulaması yapılamadı")),
        ("Siber Saldırı", R(@"siber saldırı|zararlı yazılım|siber güvenlik olay|kötü amaçlı|ddos|bilgi güvenliği olayı|veri güvenliği olayı")),
        ("Yetkisiz Erişim", R(@"yetkisiz|ele geçiril|ele geçirilmiş parola|hukuka aykırı yollarla|dışından erişim|izinsiz")),
    ];

    public static string IhlalTuru(string metin)
    {
        // "zafiyetinden ötürü değil, ele geçirilmiş parola ile" → olumsuzlanan ifade sayılmaz
        metin = Olumsuz.Replace(Hazirla(metin), " ");
        foreach (var (ad, kural) in Turler)
            if (kural.IsMatch(metin)) return ad;
        return "Diğer";
    }

    static readonly (string Ad, Regex Kural)[] Kategoriler =
    [
        ("Kimlik", R(@"kimlik|\bad\b|\badı\b|soyad|\bad[, \-]+soyad|isim|T\.C\.|pasaport|doğum tarihi|uyruk")),
        ("İletişim", R(@"iletişim|e-posta|telefon|\badres|gsm|\bcep\b")),
        ("Lokasyon", R(@"lokasyon|konum")),
        ("Özlük", R(@"özlük|performans|personel bilgi")),
        ("Hukuki İşlem", R(@"hukuki işlem")),
        ("Müşteri İşlem", R(@"müşteri işlem|sipariş|teslimat|rezervasyon|konaklama|işlem bilgi|talep ve şikâyet")),
        ("Finans", R(@"finans|banka|kart bilgi|kredi kart|fatura|ödeme|iban")),
        ("Fiziksel Mekan Güvenliği", R(@"fiziksel mek[aâ]n|kamera kayd")),
        ("İşlem Güvenliği", R(@"işlem güvenliği|parola|şifre değer|giriş bilgi|hash|log kayd")),
        ("Risk Yönetimi", R(@"risk yönetimi")),
        ("Mesleki Deneyim", R(@"mesleki deneyim|özgeçmiş|\bcv\b|diploma|eğitim \(|referans")),
        ("Pazarlama", R(@"pazarlama")),
        ("Görsel ve İşitsel Kayıtlar", R(@"görsel|işitsel|ses kayd|fotoğraf")),
        ("Sağlık (Özel Nitelikli)", R(@"sağlık|muayene|tahlil|teşhis|\btanı\b|reçete|engellilik|hasta")),
        ("Ceza Mahkûmiyeti (Özel Nitelikli)", R(@"ceza mahk|adli sicil")),
        ("Biyometrik (Özel Nitelikli)", R(@"biyometrik|parmak izi")),
        ("Irk ve Etnik Köken (Özel Nitelikli)", R(@"\bırk\b|\bırkı\b|etnik köken")),
        ("Siyasi Düşünce (Özel Nitelikli)", R(@"siyasi düşünce")),
        ("Din ve İnanç (Özel Nitelikli)", R(@"felsefi inanç|\bmezhep|dini inanç|\bdin,")),
        ("Kılık ve Kıyafet (Özel Nitelikli)", R(@"kılık[ \-]+(ve )?kıyafet")),
        ("Dernek, Vakıf, Sendika Üyeliği (Özel Nitelikli)", R(@"sendika üyeli|dernek üyeli|vakıf üyeli|sendika bilgi")),
        ("Cinsel Hayat (Özel Nitelikli)", R(@"cinsel hayat")),
        ("Genetik (Özel Nitelikli)", R(@"genetik veri")),
    ];

    public static List<string> VeriKategorileri(string metin)
    {
        metin = Hazirla(metin);
        return Kategoriler.Where(k => k.Kural.IsMatch(metin)).Select(k => k.Ad).ToList();
    }

    static readonly (string Ad, Regex Kural)[] Sektorler =
    [
        ("Kamu", R(@"belediye|bakanlığı|valiliği|müdürlüğü|başkanlığı|ticaret ve sanayi odası|\bodası\b|kaymakamlı|kamu")),
        ("Sağlık", R(@"sağlık|tıbbi|hastane|tıp merkez|medikal|klinik|ilaç|eczane|renal|therapeutics|pharma|laboratuvar")),
        ("Eğitim", R(@"üniversite|okul|kolej|eğitim|akademi|kurs|dershane")),
        ("Finans ve Sigorta", R(@"sigorta|bank|menkul değer|portföy|finans|ödeme hizmet|elektronik para|faktoring|leasing|kredi|papara|mali müşavir|muhasebe|bağımsız denetim|yardım sandığı|biriktirme")),
        ("Perakende ve E-Ticaret", R(@"tekstil\s+turizm")),   // "… Tekstil Turizm …" adlı giyim firmaları turizm sayılmasın
        ("Turizm ve Konaklama", R(@"otel|hotel|turizm|resort|tatil|cruise|\bncl\b")),
        ("Ulaşım ve Lojistik", R(@"hava taşımacılı|havayol|airlines|\bair\b|taşımacılık|lojistik|kargo|\bdhl\b|filo|liman|denizcilik")),
        ("Gıda ve Restoran", R(@"pizza|gıda|restoran|yemek|kahve|cafe")),
        ("Bahis ve Şans Oyunları", R(@"şans oyun|bahis|yarış")),
        ("Telekom ve Teknoloji", R(@"telekom|yazılım|teknoloji|bilişim|bilgisayar")),
        ("Perakende ve E-Ticaret", R(@"mağaza|giyim|tekstil|ayakkabı|butik|e-ticaret|kozmetik|optik|mücevher|kuyum|tüketim mal|spor ürün|oyuncak|çanta|market")),
        ("Sanayi ve İnşaat", R(@"inşaat|yapı|sanayi|otomotiv|automotive|motorlu araç|toyota|suzuki|araç muayene|ekspertiz|enerji|elektrik|holding|imalat|fabrika|pencere|arıtma|makina|makine|mühendislik")),
        ("Vakıf ve Dernek", R(@"vakf|derne|federasyon")),
        ("Perakende ve E-Ticaret", R(@"\.com")),   // web sitesi olan ama başka ipucu olmayanlar
    ];

    public static string Sektor(string metin)
    {
        metin = Hazirla(metin);
        foreach (var (ad, kural) in Sektorler)
            if (kural.IsMatch(metin)) return ad;
        return "Diğer";
    }

    static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
    static readonly Regex Olumsuz = new(@"[^\s,;]+\s+(?:ötürü|kaynaklı|nedeniyle|dolayı)\s+değil", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Türkçe büyük/küçük harf sorunu: "İnşaat".ToLowerInvariant() "i̇nşaat" olur, Türkçe kültürde "AIR" "aır" olur.
    /// İki biçim de eklenir ki desenler her durumda eşleşsin.
    /// </summary>
    static string Hazirla(string metin) => metin.ToLower(Tr) + "\n" + metin.ToLowerInvariant();

    static Regex R(string desen) => new(desen, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
}
