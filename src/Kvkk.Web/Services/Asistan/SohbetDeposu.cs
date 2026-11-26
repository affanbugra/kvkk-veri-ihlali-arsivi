using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvkk.Core;
using Microsoft.Extensions.AI;
using System.Text.Json.Serialization;

namespace Kvkk.Web.Services.Asistan;

public class Sohbet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Baslik { get; set; } = "Yeni sohbet";
    public string? ModelKimligi { get; set; }
    public DateTime Olusturma { get; set; } = DateTime.UtcNow;
    public DateTime Guncelleme { get; set; } = DateTime.UtcNow;
    public List<SohbetMesaji> Mesajlar { get; set; } = [];
    /// <summary>LLM'e giden tam geçmiş (araç çağrıları ve sonuçları dahil), standart Microsoft.Extensions.AI mesajları.</summary>
    [JsonIgnore] public List<ChatMessage> Gecmis { get; set; } = [];

    /// <summary>Diskte saklanan biçim: <see cref="Gecmis"/>'in kütüphanenin kendi JSON biçimiyle serileştirilmiş hâli.</summary>
    public string? GecmisJson
    {
        get => Gecmis.Count == 0 ? null : JsonSerializer.Serialize(Gecmis, AIJsonUtilities.DefaultOptions);
        set => Gecmis = string.IsNullOrEmpty(value) ? [] : JsonSerializer.Deserialize<List<ChatMessage>>(value, AIJsonUtilities.DefaultOptions) ?? [];
    }
}

public class SohbetMesaji
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public bool Kullanici { get; set; }
    public string Metin { get; set; } = "";
    public bool Hata { get; set; }
    public bool Durduruldu { get; set; }
    public DateTime Zaman { get; set; } = DateTime.UtcNow;
    /// <summary>Kullanılan araçlar ("Kayıtlar aranıyor · sektör: …").</summary>
    public List<string> Adimlar { get; set; } = [];
    /// <summary>Araçların bulduğu kayıt kimlikleri (cevap yazılmadan önce gösterilir).</summary>
    public List<string> Bulunanlar { get; set; } = [];
}

/// <summary>
/// Kullanıcı başına sohbetler. Bellekte tutulur, her değişiklikte kısa bir gecikmeyle diske yazılır
/// (App_Data/sohbetler/{kullanıcı}.json). Sayfa yenilense, bağlantı kopsa ya da uygulama yeniden başlasa da kaybolmaz.
/// Kurumda kullanıcı anahtarı Windows/AD kullanıcı adı olur.
/// </summary>
public partial class SohbetDeposu(IConfiguration ayarlar, IHostEnvironment ortam, ILogger<SohbetDeposu> log)
{
    readonly ConcurrentDictionary<string, List<Sohbet>> kullanicilar = new();
    readonly ConcurrentDictionary<string, CancellationTokenSource> bekleyenYazmalar = new();

    string Klasor { get; } = Path.GetFullPath(ayarlar["SohbetKlasoru"] ?? Path.Combine(ortam.ContentRootPath, "App_Data", "sohbetler"));

    /// <summary>Bir sohbet değiştiğinde (yeni parça, yeni mesaj, silme) tetiklenir; ekranlar buna abone olur.</summary>
    public event Action<string, string>? Degisti;   // (kullanıcı, sohbet id)

    public void Bildir(string kullanici, string sohbetId) => Degisti?.Invoke(kullanici, sohbetId);

    List<Sohbet> Liste(string kullanici) => kullanicilar.GetOrAdd(Guvenli(kullanici), k => Oku(k));

    public IReadOnlyList<Sohbet> Listele(string kullanici)
    {
        var l = Liste(kullanici);
        lock (l) return l.OrderByDescending(s => s.Guncelleme).ToList();
    }

    public Sohbet? Getir(string kullanici, string? id)
    {
        if (id is null) return null;
        var l = Liste(kullanici);
        lock (l) return l.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>Kullanıcının tek ve güncel sohbeti; yoksa oluşturulur. Kendiliğinden sıfırlanmaz.</summary>
    public Sohbet Guncel(string kullanici, string? modelKimligi)
    {
        var l = Liste(kullanici);
        lock (l)
        {
            var s = l.OrderByDescending(x => x.Guncelleme).FirstOrDefault();
            if (s is not null) return s;
        }
        return Olustur(kullanici, modelKimligi);
    }

    /// <summary>"Yeni sohbet": kullanıcının sohbetini temizler ve aynı model ayarıyla boş bir sohbet açar.</summary>
    public Sohbet Temizle(string kullanici, string? modelKimligi)
    {
        var l = Liste(kullanici);
        lock (l) l.Clear();
        var yeni = Olustur(kullanici, modelKimligi);
        Bildir(kullanici, yeni.Id);
        return yeni;
    }

    public Sohbet Olustur(string kullanici, string? modelKimligi)
    {
        var s = new Sohbet { ModelKimligi = modelKimligi };
        var l = Liste(kullanici);
        lock (l) l.Add(s);
        Kaydet(kullanici);
        return s;
    }

    public void Sil(string kullanici, string id)
    {
        var l = Liste(kullanici);
        lock (l) l.RemoveAll(s => s.Id == id);
        Kaydet(kullanici);
        Bildir(kullanici, id);
    }

    /// <summary>Diske yazmayı 1 sn geciktirerek toplar (akış sırasında her parçada yazılmaz).</summary>
    public void Kaydet(string kullanici)
    {
        var k = Guvenli(kullanici);
        var yeni = new CancellationTokenSource();
        if (bekleyenYazmalar.TryRemove(k, out var eski)) eski.Cancel();
        bekleyenYazmalar[k] = yeni;
        _ = Task.Delay(1000, yeni.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            try
            {
                var l = Liste(k);
                string json;
                lock (l) json = JsonSerializer.Serialize(l, Arsiv.Json);
                Directory.CreateDirectory(Klasor);
                var gecici = Path.Combine(Klasor, $"{k}.json.tmp");
                File.WriteAllText(gecici, json, new UTF8Encoding(false));
                File.Move(gecici, Path.Combine(Klasor, $"{k}.json"), overwrite: true);
            }
            catch (Exception ex) { log.LogError(ex, "Sohbetler kaydedilemedi"); }
        }, TaskScheduler.Default);
    }

    List<Sohbet> Oku(string k)
    {
        var yol = Path.Combine(Klasor, $"{k}.json");
        try
        {
            return File.Exists(yol) ? JsonSerializer.Deserialize<List<Sohbet>>(File.ReadAllText(yol), Arsiv.Json) ?? [] : [];
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Sohbet dosyası okunamadı: {Yol}", yol);
            return [];
        }
    }

    /// <summary>Dosya adı olarak güvenli kullanıcı anahtarı (yalnızca harf, rakam, - ve _).</summary>
    static string Guvenli(string kullanici)
    {
        var s = GuvenliRegex().Replace(kullanici, "_");
        return string.IsNullOrEmpty(s) ? "anonim" : s[..Math.Min(s.Length, 80)];
    }

    [GeneratedRegex(@"[^A-Za-z0-9_\-]")] private static partial Regex GuvenliRegex();
}
