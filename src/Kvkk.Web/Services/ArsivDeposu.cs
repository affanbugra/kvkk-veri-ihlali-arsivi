using System.Text.Json;
using Kvkk.Core;

namespace Kvkk.Web.Services;

/// <summary>
/// Arşiv verisinin uygulama genelindeki tek kopyası (singleton).
/// data/ihlaller.json ve data/durum.json diskten okunur; dosya değişirse bir sonraki erişimde yeniden yüklenir.
/// Kuruma geçişte bu sınıf bir veritabanı (ör. SQL Server) okuyucusuyla değiştirilebilir; arayüz değişmez.
/// </summary>
public class ArsivDeposu(IConfiguration ayarlar, IHostEnvironment ortam, ILogger<ArsivDeposu> log)
{
    readonly Lock kilit = new();
    DateTime sonOkunan;

    /// <summary>Veri klasörü: "VeriKlasoru" ayarı ya da varsayılan olarak depo kökündeki data/.</summary>
    public string Klasor { get; } = Path.GetFullPath(
        ayarlar["VeriKlasoru"] ?? Path.Combine(ortam.ContentRootPath, "..", "..", "data"));

    public List<Ihlal> Kayitlar { get; private set; } = [];
    public CekimDurumu? Durum { get; private set; }
    public string? Hata { get; private set; }

    string JsonYolu => Path.Combine(Klasor, "ihlaller.json");

    public void GerekirseYenile()
    {
        var degisti = File.Exists(JsonYolu) ? File.GetLastWriteTimeUtc(JsonYolu) : DateTime.MinValue;
        if (degisti == sonOkunan && Hata is null) return;
        lock (kilit)
        {
            if (degisti == sonOkunan && Hata is null) return;
            try
            {
                Kayitlar = Arsiv.Yukle(JsonYolu).Kayitlar;
                var durumYolu = Path.Combine(Klasor, "durum.json");
                Durum = File.Exists(durumYolu) ? JsonSerializer.Deserialize<CekimDurumu>(File.ReadAllText(durumYolu), Arsiv.Json) : null;
                Hata = File.Exists(JsonYolu) ? null : $"Veri dosyası bulunamadı: {JsonYolu}";
                sonOkunan = degisti;
                log.LogInformation("Arşiv yüklendi: {Sayi} kayıt ({Klasor})", Kayitlar.Count, Klasor);
            }
            catch (Exception ex)
            {
                Hata = ex.Message;
                log.LogError(ex, "Arşiv okunamadı");
            }
        }
    }

    /// <summary>Duyurunun arşivlenmiş tam metni; dosya adı yalnızca bilinen kayıt kimliklerinden üretilir.</summary>
    public string? Metin(string id)
    {
        if (Kayitlar.All(x => x.Id != id)) return null;
        var yol = Path.Combine(Klasor, "metinler", $"{id}.txt");
        return File.Exists(yol) ? File.ReadAllText(yol) : null;
    }
}
