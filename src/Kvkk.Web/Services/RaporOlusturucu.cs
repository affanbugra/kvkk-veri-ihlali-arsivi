using ClosedXML.Excel;
using Kvkk.Core;

namespace Kvkk.Web.Services;

/// <summary>
/// Standart rapor şablonu. Sütun sırası ve başlıkları burada sabitlenir;
/// her indirme (tek kayıt, seçilenler, filtredekiler) aynı formatta çıkar.
/// </summary>
public static class RaporOlusturucu
{
    const string Yok = Siniflandirici.Belirtilmemis;

    record Sutun(string Baslik, double Genislik, Func<Ihlal, string, object?> Deger, string Aciklama, bool Tarih = false, bool Sayi = false);

    static readonly Sutun[] Sutunlar =
    [
        new("KVKK Duyuru Tarihi", 13, (i, _) => i.DuyuruTarihi, "KVKK'nın kamuoyu duyurusunu yayımladığı tarih.", Tarih: true),
        new("Veri Sorumlusu", 34, (i, _) => i.VeriSorumlusu, "İhlali bildiren kurum / firma."),
        new("Sektör", 18, (i, _) => i.Sektor, "Yapay zekâ belirler; analiz yoksa firma adından tahmin edilir."),
        new("İhlal Türü", 20, (i, _) => i.IhlalTuru, "Duyuru metninden otomatik sınıflandırılır."),
        new("İhlal Özeti", 60, (i, _) => i.IhlalOzeti is not null && i.AnalizDurumu == Ihlal.AnalizMetinYok ? $"{i.IhlalOzeti} (Özet {i.Kaynak} sitesinden alınmıştır; tam metin bulunamadığı için doğrulanmamıştır.)" : i.IhlalOzeti, "İhlalin nasıl gerçekleştiğini anlatan cümle."),
        new("İhlal Başlangıç Tarihi", 13, (i, _) => i.IhlalBaslangicTarihi, "Duyuruda belirtilen başlangıç tarihi.", Tarih: true),
        new("İhlal Bitiş Tarihi", 13, (i, _) => i.IhlalBitisTarihi, "Duyuruda belirtilen sona erme tarihi.", Tarih: true),
        new("Tespit Tarihi", 13, (i, _) => i.TespitTarihi, "İhlalin tespit edildiği tarih.", Tarih: true),
        new("Etkilenen Kişi Sayısı", 14, (i, _) => i.EtkilenenKisiSayisi, "Duyuruda verilen sayı (tahmini olabilir; açıklama sütununa bakınız).", Sayi: true),
        new("Etkilenen Kişi Açıklaması", 40, (i, _) => i.EtkilenenKisiAciklama, "Kişi sayısına ilişkin duyurudaki ifade."),
        new("Etkilenen Kişi Grubu", 26, (i, _) => i.EtkilenenKisiGrubu, "Müşteriler, çalışanlar vb."),
        new("Etkilenen Veri Kategorileri", 34, (i, _) => i.VeriKategorileri.Count > 0 ? string.Join(", ", i.VeriKategorileri) : null, "Standart kategoriler: Kimlik, İletişim, Finans, Sağlık..."),
        new("Etkilenen Veri Detayı", 50, (i, _) => i.VeriDetayi, "Duyuruda yazdığı haliyle etkilenen veriler."),
        new("Veri İşleyen / Tedarikçi Kaynaklı", 14, (i, _) => i.VeriIsleyenKaynakli switch { true => "Evet", false => "Hayır", _ => null }, "İhlal bir hizmet sağlayıcı veya veri işleyen üzerinden mi gerçekleşti?"),
        new("Analiz Durumu", 14, (i, _) => i.AnalizDurumu, "Tamamlandı: tam metin analiz edildi. Analiz bekliyor: yalnız kurallarla çıkarıldı, tür/kategori/kişi alanları bir sonraki otomatik çalışmada (en geç ~3 saat) dolar. Metin yok: yalnız liste bilgisi."),
        new("Kurul Karar No", 13, (i, _) => i.KurulKararNo, "İlan kararının tarih ve sayısı."),
        new("Kaynak", 14, (i, _) => i.Kaynak, "Kaydın alındığı yer."),
        new("Kaynak URL", 40, (i, _) => i.KaynakUrl, "Orijinal duyuru adresi (KVKK duyuruları 60 gün sonra kaldırılabilir)."),
        new("Kaynak İç Erişim Linki", 40, (i, site) => $"{site}ihlal/{i.Id}", "Arşivdeki kalıcı kopya (tam metin dahil)."),
    ];

    public static byte[] Olustur(IReadOnlyList<Ihlal> kayitlar, string kapsam, string siteAdresi)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Rapor");
        var koyu = XLColor.FromHtml("#1F2A37");

        ws.Cell(1, 1).Value = "KVKK Veri İhlali Bildirimleri Raporu";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14).Font.SetFontColor(koyu);
        ws.Cell(2, 1).Value = "Oluşturulma";
        ws.Cell(2, 2).Value = DateTime.Now.ToString("dd.MM.yyyy HH:mm", VeriServisi.Tr);
        ws.Cell(3, 1).Value = "Kapsam";
        ws.Cell(3, 2).Value = kapsam;
        ws.Cell(4, 1).Value = "Kayıt sayısı";
        ws.Cell(4, 2).Value = kayitlar.Count;
        ws.Cell(4, 2).Style.NumberFormat.Format = "#,##0";
        ws.Cell(4, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        ws.Range(2, 1, 4, 1).Style.Font.SetFontColor(XLColor.FromHtml("#6B7280"));
        var bekleyen = kayitlar.Count(x => x.AnalizDurumu == Ihlal.AnalizBekliyor);
        if (bekleyen > 0)
        {
            ws.Cell(5, 1).Value = "Not";
            ws.Cell(5, 2).Value = $"{bekleyen} kaydın tam metin analizi henüz tamamlanmadı (\"Analiz Durumu\" sütunu); bu kayıtlarda tür, kategori ve kişi alanları eksik olabilir. En geç ~3 saat sonra yeniden indirilebilir.";
            ws.Range(5, 1, 5, 2).Style.Font.SetFontColor(XLColor.FromHtml("#B42318")).Font.SetBold();
        }

        const int baslikSatiri = 6;
        ws.Cell(baslikSatiri, 1).Value = "Sıra";
        for (var c = 0; c < Sutunlar.Length; c++) ws.Cell(baslikSatiri, c + 2).Value = Sutunlar[c].Baslik;
        var baslik = ws.Range(baslikSatiri, 1, baslikSatiri, Sutunlar.Length + 1);
        baslik.Style.Font.SetBold().Font.SetFontColor(XLColor.White)
            .Fill.SetBackgroundColor(koyu)
            .Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        ws.Row(baslikSatiri).Height = 32;

        for (var r = 0; r < kayitlar.Count; r++)
        {
            var satir = baslikSatiri + 1 + r;
            ws.Cell(satir, 1).Value = r + 1;
            for (var c = 0; c < Sutunlar.Length; c++)
            {
                var s = Sutunlar[c];
                var hucre = ws.Cell(satir, c + 2);
                switch (s.Deger(kayitlar[r], siteAdresi))
                {
                    case DateOnly d:
                        hucre.Value = d.ToDateTime(TimeOnly.MinValue);
                        hucre.Style.NumberFormat.Format = "dd.mm.yyyy";
                        break;
                    case long n:
                        hucre.Value = n;
                        hucre.Style.NumberFormat.Format = "#,##0";
                        break;
                    case string t when !string.IsNullOrWhiteSpace(t):
                        hucre.Value = t;
                        if (t.StartsWith("http")) hucre.SetHyperlink(new XLHyperlink(t));
                        break;
                    default:
                        hucre.Value = Yok;
                        hucre.Style.Font.SetFontColor(XLColor.FromHtml("#9CA3AF"));
                        break;
                }
            }
        }

        ws.Column(1).Width = 6;
        for (var c = 0; c < Sutunlar.Length; c++) ws.Column(c + 2).Width = Sutunlar[c].Genislik;
        if (kayitlar.Count > 0)
        {
            var veri = ws.Range(baslikSatiri + 1, 1, baslikSatiri + kayitlar.Count, Sutunlar.Length + 1);
            veri.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top).Alignment.SetWrapText();
            veri.Style.Border.SetBottomBorder(XLBorderStyleValues.Hair).Border.SetBottomBorderColor(XLColor.FromHtml("#D1D5DB"));
        }
        ws.Range(baslikSatiri, 1, baslikSatiri + Math.Max(kayitlar.Count, 1), Sutunlar.Length + 1).SetAutoFilter();
        ws.SheetView.Freeze(baslikSatiri, 3);

        var a = wb.Worksheets.Add("Açıklamalar");
        a.Cell(1, 1).Value = "Sütun";
        a.Cell(1, 2).Value = "Açıklama";
        a.Range(1, 1, 1, 2).Style.Font.SetBold();
        for (var c = 0; c < Sutunlar.Length; c++)
        {
            a.Cell(c + 2, 1).Value = Sutunlar[c].Baslik;
            a.Cell(c + 2, 2).Value = Sutunlar[c].Aciklama;
        }
        var not = Sutunlar.Length + 3;
        a.Cell(not, 1).Value = "Not";
        a.Cell(not, 2).Value = $"Duyuruda yer almayan bilgiler \"{Yok}\" olarak gösterilir. Sektör, ihlal türü ve veri kategorileri duyuru metninden otomatik çıkarılır; kesin bilgi için tam metne bakınız.";
        a.Column(1).Width = 32;
        a.Column(2).Width = 90;
        a.Column(2).Style.Alignment.SetWrapText();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
