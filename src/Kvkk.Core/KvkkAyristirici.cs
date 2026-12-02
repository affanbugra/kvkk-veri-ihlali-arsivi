using System.Globalization;
using System.Text.RegularExpressions;

namespace Kvkk.Core;

/// <summary>
/// KVKK "Kamuoyu Duyurusu (Veri İhlali Bildirimi)" metinlerinden alanları çıkarır.
/// Duyurular kalıp cümlelerle yazıldığı için düzenli ifadeler yeterli; bulunamayan alan null kalır.
/// </summary>
public static partial class KvkkAyristirici
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <param name="maddeler">Duyurudaki madde işaretli satırlar (li).</param>
    /// <param name="tamMetin">Duyurunun tüm metni (paragraflar + maddeler).</param>
    public static Ihlal Ayristir(string icerikNo, string url, string baslik, string? yayinTarihi,
        IReadOnlyList<string> maddeler, string tamMetin)
    {
        var (firma, web) = FirmaVeWeb(baslik);
        var m = maddeler.Select(Temizle).Where(x => x.Length > 0).ToList();
        var olay = m.Where(x => !IletisimSatiri(x)).ToList();
        var olayMetni = string.Join("\n", olay);

        var ihlal = new Ihlal
        {
            Id = $"kvkk-{icerikNo}",
            Baslik = Temizle(baslik),
            VeriSorumlusu = firma,
            WebSitesi = web,
            DuyuruTarihi = TurkceTarih(yayinTarihi),
            Kaynak = "KVKK Sitesi",
            KaynakUrl = url,
            AyristirmaYontemi = "kural",
        };

        Tarihler(olayMetni, ihlal);
        KisiSayisi(olay, ihlal);
        ihlal.EtkilenenKisiGrubu = Grup(olay);
        var veriBolumu = VeriBolumu(olay);
        ihlal.VeriDetayi = VeriDetayi(veriBolumu);
        ihlal.VeriKategorileri = veriBolumu is null ? [] : Siniflandirici.VeriKategorileri(veriBolumu);
        ihlal.IhlalOzeti = Ozet(olay);
        ihlal.IhlalTuru = Siniflandirici.IhlalTuru(olayMetni);
        ihlal.VeriIsleyenKaynakli = VeriIsleyenRegex().IsMatch(olayMetni);
        ihlal.Sektor = Siniflandirici.Sektor(firma + " " + web);

        var karar = KararRegex().Match(tamMetin);
        if (karar.Success)
        {
            ihlal.KurulKararTarihi = Tarih(karar.Groups[1].Value);
            ihlal.KurulKararNo = karar.Groups[2].Value;
        }
        return ihlal;
    }

    // ---- Başlık -------------------------------------------------------------

    /// <summary>"Kamuoyu Duyurusu (Veri İhlali Bildirimi) – Firma AŞ (https://site.com)" → ("Firma AŞ", "site.com")</summary>
    public static (string firma, string? web) FirmaVeWeb(string baslik)
    {
        var s = Temizle(baslik);
        s = BaslikOnekRegex().Replace(s, "").Trim();
        string? web = null;
        var w = WebRegex().Match(s);
        if (w.Success)
        {
            web = w.Groups[1].Value.Replace("https://", "").Replace("http://", "").Replace("www.", "").TrimEnd('/');
            s = s.Remove(w.Index, w.Length).Trim();
        }
        return (s, web);
    }

    // ---- Tarihler -----------------------------------------------------------

    static void Tarihler(string metin, Ihlal i)
    {
        // Her tarihten sonra gelen ilk anahtar kelimeye bakılır:
        // "04.09.2026 tarihinde başladığı; 05.09.2026 tarihinde ... tespit edildiği; 06.09.2026 tarihinde sona erdiği"
        foreach (Match m in TarihOlayRegex().Matches(metin))
        {
            var t = Tarih(m.Groups[1].Value);
            var olay = m.Groups[2].Value.ToLower(Tr);
            if (olay.StartsWith("sona"))
                i.IhlalBitisTarihi ??= t;
            else if (olay.StartsWith("tespit"))
                i.TespitTarihi ??= t;
            else
            {
                i.IhlalBaslangicTarihi ??= t;
                // "... başladığı ve aynı gün tespit edildiği"
                var sonrasi = metin.Substring(m.Index + m.Length, Math.Min(40, metin.Length - m.Index - m.Length));
                if (sonrasi.Contains("aynı gün tespit")) i.TespitTarihi ??= t;
            }
        }
    }

    // ---- Etkilenen kişi -----------------------------------------------------

    static void KisiSayisi(List<string> maddeler, Ihlal i)
    {
        var satir = maddeler.FirstOrDefault(x => KisiSatirRegex().IsMatch(x));
        if (satir is null) return;
        i.EtkilenenKisiAciklama = satir.TrimEnd(',', '.', ';');

        var sayi = SayiRegex().Match(satir);
        if (sayi.Success && long.TryParse(sayi.Groups[1].Value.Replace(".", ""), out var n) && n > 0)
            i.EtkilenenKisiSayisi = n;
    }

    // ---- Grup ---------------------------------------------------------------

    static string? Grup(List<string> maddeler)
    {
        foreach (var x in maddeler)
        {
            var m = GrupRegex().Match(x);
            if (!m.Success) continue;
            var g = m.Groups[1].Value.Trim(' ', ';', ',', ':');
            if (g.Length < 3 || BilinmiyorRegex().IsMatch(g)) return null;
            return Ilk(g);
        }
        return null;
    }

    // ---- Veri kategorileri --------------------------------------------------

    static bool VeriSatiriMi(string x) =>
        VeriSatirRegex().IsMatch(x) && !KisiSatirRegex().IsMatch(x) && !GrupRegex().IsMatch(x)
        && !x.Contains("aktarıldığına") && !x.Contains("dışarı çıkarıl") && !x.Contains("dışarı aktarıl");

    /// <summary>
    /// Etkilenen verileri anlatan madde(ler). Güçlü ifade ("veri kategorileri", "kişisel verilerin") içeren tercih edilir.
    /// Liste birden fazla maddeye yayılmışsa ("...verilerin; Kimlik Verileri: ad," + sonraki maddeler) birleştirilir.
    /// </summary>
    static string? VeriBolumu(List<string> maddeler)
    {
        var adaylar = maddeler.Select((x, i) => (x, i)).Where(t => VeriSatiriMi(t.x)).ToList();
        if (adaylar.Count == 0) return null;
        // Öncelik: "İhlalden etkilenen kişisel veriler / veri kategorileri" > diğer güçlü ifadeler > zayıf ifadeler
        var (satir, idx) = adaylar.FirstOrDefault(t => EnGucluVeriRegex().IsMatch(t.x),
                           adaylar.FirstOrDefault(t => GucluVeriRegex().IsMatch(t.x), adaylar[0]));

        var parcalar = new List<string> { satir };
        var son = satir;
        bool DevamEdiyor(string x) => x.TrimEnd().EndsWith(':') || (x.TrimEnd().EndsWith(',') && !SonEkRegex().IsMatch(x));
        for (var j = idx + 1; j < maddeler.Count && DevamEdiyor(son); j++)
        {
            var n = maddeler[j];
            if (n.StartsWith("İhlal") || n.StartsWith("Olayın") || KisiSatirRegex().IsMatch(n)
                || GrupRegex().IsMatch(n) || TarihOlayRegex().IsMatch(n)) break;
            parcalar.Add(n);
            son = n;
        }
        return string.Join(" ", parcalar);
    }

    static string? VeriDetayi(string? bolum)
    {
        if (bolum is null) return null;
        // "kişisel veri kategorilerinin bilinmediği (bildirimde belirtilmemiştir)" → bilgi yok
        if (BilinmiyorRegex().IsMatch(bolum) && !bolum.Contains(';') && !bolum.Contains(':')) return null;
        var s = bolum;
        var on = OnEkRegex().Match(s);   // "...kategorilerinin; " / "...verilerin, "
        if (on.Success && on.Length < 110) s = s[on.Length..];
        else
        {
            var m = IhlaldenRegex().Match(s);   // "İhlalden ad, soyad ... etkilendiği"
            if (m.Success) s = m.Groups[1].Value;
        }
        s = SonEkRegex().Replace(s, "").Trim(' ', ',', ';', ':');
        if (s.Length < 3 || (BilinmiyorRegex().IsMatch(s) && s.Length < 60)) return null;
        return Ilk(s);
    }

    // ---- Özet ---------------------------------------------------------------

    static string? Ozet(List<string> maddeler)
    {
        // Tarih / sayı / grup / kategori satırı olmayan ilk anlamlı madde: "nasıl oldu"
        var aday = maddeler.FirstOrDefault(x =>
            !KisiSatirRegex().IsMatch(x) && !GrupRegex().IsMatch(x) && !VeriSatiriMi(x)
            && !SadeceTarihSatiri(x) && x.Length > 40);
        return aday?.TrimEnd(',', ';');
    }

    static bool SadeceTarihSatiri(string x) =>
        x.StartsWith("İhlalin") && TarihOlayRegex().IsMatch(x) && x.Length < 160;

    static bool IletisimSatiri(string x) =>
        x.StartsWith("İlgili kişilerin") || x.Contains("bilgi alabilece") || x.Contains("ulaşabilece")
        || x.Contains("başvurabilece") || x.Contains("aydınlatılacağı");

    // ---- Yardımcılar --------------------------------------------------------

    public static string Temizle(string s) => BoslukRegex().Replace(s.Replace(' ', ' '), " ").Trim();

    static string Ilk(string s) => s.Length > 0 ? char.ToUpper(s[0], Tr) + s[1..] : s;

    public static DateOnly? Tarih(string s) =>
        DateOnly.TryParseExact(s, "dd.MM.yyyy", Tr, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>"11 Kasım 2026, Çarşamba" → 2026-11-11</summary>
    public static DateOnly? TurkceTarih(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Split(',')[0].Trim();
        return DateOnly.TryParseExact(s, ["d MMMM yyyy", "dd MMMM yyyy"], Tr, DateTimeStyles.None, out var d) ? d : null;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex BoslukRegex();
    // Parantez içi her biçim: "(Veri İhlali Bildirimi)", eski "(İhlal Bildirimi)", "(İlgili Kişi Şikayeti Üzerine)"
    [GeneratedRegex(@"^Kamuoyu Duyurusu\s*\([^)]*\)\s*[–\-—:]*\s*", RegexOptions.IgnoreCase)] private static partial Regex BaslikOnekRegex();
    [GeneratedRegex(@"\s*\(\s*((?:https?://)?(?:www\.)?[a-z0-9\-\.]+\.[a-z]{2,}[^\s\)]*)\s*\)\s*$", RegexOptions.IgnoreCase)] private static partial Regex WebRegex();
    [GeneratedRegex(@"(\d{2}\.\d{2}\.\d{4})\s+tarihinde\s+(?:(?!\d{2}\.\d{2}\.\d{4})[^;])*?\b(başladığı|gerçekleştiği|meydana geldiği|sona erdiği|tespit)", RegexOptions.IgnoreCase)] private static partial Regex TarihOlayRegex();
    [GeneratedRegex(@"(kişi sayısı|kişi ve kayıt sayısı|müşteri.{0,30}sayısı|\d+\s+kişinin)", RegexOptions.IgnoreCase)] private static partial Regex KisiSatirRegex();
    [GeneratedRegex(@"(\d{1,3}(?:\.\d{3})+|\d+)\s*(?:kişi|olduğu|öğrenci|,|$)")] private static partial Regex SayiRegex();
    [GeneratedRegex(@"(?:kişi grubu\w*|kişi grupları\w*|^Etkilenen kişilerin)\s*[;:,]?\s*(.*?)(?:\s+olduğu\b|\s*\(|,?$)", RegexOptions.IgnoreCase)] private static partial Regex GrupRegex();
    [GeneratedRegex(@"(belirlenemedi|bilinmedi|tespit edilemedi|tahmin edilemedi|henüz|belirtilmemiş)", RegexOptions.IgnoreCase)] private static partial Regex BilinmiyorRegex();
    [GeneratedRegex(@"(veri kategori|etkilenen kişisel veri|etkilenen veriler)", RegexOptions.IgnoreCase)] private static partial Regex EnGucluVeriRegex();
    [GeneratedRegex(@"(veri kategori|kişisel verilerin|etkilenen veriler|etkilenen kişisel|veri setinde|etkilendiği|etkilendiğinin|Verileri:|bilgileri olduğu)", RegexOptions.IgnoreCase)] private static partial Regex VeriSatirRegex();
    [GeneratedRegex(@"(veri kategori|kişisel verilerin|etkilenen veriler|etkilenen kişisel|veri setinde|Verileri:)", RegexOptions.IgnoreCase)] private static partial Regex GucluVeriRegex();
    [GeneratedRegex(@"^.*?(?:kategorilerinin|kategorileri|verilerin|veriler|verileri)\s*[;,:]\s*", RegexOptions.IgnoreCase)] private static partial Regex OnEkRegex();
    [GeneratedRegex(@"^İhlalden\s+(.+?)\s+(?:kategorilerindeki kişisel verilerin\s+)?etkilen", RegexOptions.IgnoreCase)] private static partial Regex IhlaldenRegex();
    [GeneratedRegex(@"\s*(kategorilerindeki kişisel verilerin)?\s*(verileri|bilgileri|bilgilerinin|verilerinin)?\s*(olduğu|etkilendiğinin belirtildiği|etkilendiği|yer aldığı)\b.*$", RegexOptions.IgnoreCase)] private static partial Regex SonEkRegex();
    [GeneratedRegex(@"(veri işleyen|hizmet sağlayıcı|hizmet aldığı|tedarikçi|üçüncü parti uygulama|e-ticaret altyapı)", RegexOptions.IgnoreCase)] private static partial Regex VeriIsleyenRegex();
    [GeneratedRegex(@"Kurulunun\s+(\d{2}\.\d{2}\.\d{4})\s+tarih\s+ve\s+(\d{4}/\d+)\s+sayılı")] private static partial Regex KararRegex();
}
