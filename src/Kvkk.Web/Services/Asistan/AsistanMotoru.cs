using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Kvkk.Core;

namespace Kvkk.Web.Services.Asistan;

/// <summary>
/// Cevapları arka planda üretir: ekrandan bağımsızdır, kullanıcı sayfa değiştirse ya da bağlantısı kopsa da devam eder.
/// Cevap LLM'den akış (streaming) olarak gelir ve parça parça sohbete yazılır; ekranlar <see cref="SohbetDeposu.Degisti"/> ile güncellenir.
/// Bir sohbette aynı anda tek cevap üretilir; "Durdur" ile kesilebilir.
/// </summary>
public class AsistanMotoru(SohbetDeposu depo, LlmIstemcisi llm, AsistanAraclari araclar, ILogger<AsistanMotoru> log)
{
    const int EnFazlaTur = 6;
    static readonly TimeSpan EkranYenilemeAraligi = TimeSpan.FromMilliseconds(70);

    readonly ConcurrentDictionary<string, CancellationTokenSource> calisanlar = new();
    readonly ConcurrentDictionary<string, string> durumlar = new();

    public bool Calisiyor(string sohbetId) => calisanlar.ContainsKey(sohbetId);

    /// <summary>Ekranda gösterilen ara durum: "Kayıtlar aranıyor…", "Yanıt yazılıyor…"</summary>
    public string? Durum(string sohbetId) => durumlar.GetValueOrDefault(sohbetId);

    /// <summary>Kullanıcının mesajını hemen ekler ve cevabı arka planda üretmeye başlar. Zaten çalışıyorsa false.</summary>
    public bool Gonder(string kullanici, Sohbet sohbet, string soru)
    {
        soru = soru.Trim();
        if (soru.Length == 0 || Calisiyor(sohbet.Id)) return false;

        if (sohbet.Mesajlar.Count == 0) sohbet.Baslik = soru.Length > 60 ? soru[..60].TrimEnd() + "…" : soru;
        sohbet.Mesajlar.Add(new SohbetMesaji { Kullanici = true, Metin = soru });
        sohbet.Gecmis.Add(new JsonObject { ["role"] = "user", ["content"] = soru });
        Baslat(kullanici, sohbet);
        return true;
    }

    /// <summary>Son cevabı siler ve son soruyu yeniden yanıtlar.</summary>
    public bool YenidenOlustur(string kullanici, Sohbet sohbet)
    {
        if (Calisiyor(sohbet.Id)) return false;
        var sonSoru = sohbet.Mesajlar.FindLastIndex(m => m.Kullanici);
        if (sonSoru < 0) return false;
        sohbet.Mesajlar.RemoveRange(sonSoru + 1, sohbet.Mesajlar.Count - sonSoru - 1);
        // LLM geçmişini de son kullanıcı mesajına kadar geri al
        var gecmisSon = -1;
        for (var i = sohbet.Gecmis.Count - 1; i >= 0; i--)
            if (sohbet.Gecmis[i]?["role"]?.GetValue<string>() == "user") { gecmisSon = i; break; }
        while (sohbet.Gecmis.Count > gecmisSon + 1) sohbet.Gecmis.RemoveAt(sohbet.Gecmis.Count - 1);
        Baslat(kullanici, sohbet);
        return true;
    }

    public void Durdur(string sohbetId)
    {
        if (calisanlar.TryGetValue(sohbetId, out var c)) c.Cancel();
    }

    void Baslat(string kullanici, Sohbet sohbet)
    {
        var cevap = new SohbetMesaji { Kullanici = false };
        sohbet.Mesajlar.Add(cevap);
        sohbet.Guncelleme = DateTime.UtcNow;
        var iptal = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        calisanlar[sohbet.Id] = iptal;
        durumlar[sohbet.Id] = "Düşünüyor…";
        depo.Kaydet(kullanici);
        depo.Bildir(kullanici, sohbet.Id);
        _ = Task.Run(() => UretAsync(kullanici, sohbet, cevap, iptal));
    }

    async Task UretAsync(string kullanici, Sohbet sohbet, SohbetMesaji cevap, CancellationTokenSource iptal)
    {
        var sonBildirim = Stopwatch.StartNew();
        void Bildir(bool zorla = false)
        {
            if (!zorla && sonBildirim.Elapsed < EkranYenilemeAraligi) return;
            sonBildirim.Restart();
            depo.Bildir(kullanici, sohbet.Id);
        }

        try
        {
            var profil = llm.Bul(sohbet.ModelKimligi);
            if (!llm.Hazir(profil)) throw new AsistanHatasi("Asistan yapılandırılmamış: model ya da API anahtarı tanımlı değil.");

            for (var tur = 0; tur < EnFazlaTur; tur++)
            {
                var mesajlar = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = araclar.SistemMetni() } };
                foreach (var m in sohbet.Gecmis) mesajlar.Add(m!.DeepClone());

                var turMetni = "";
                var cagrilar = new List<AkisParcasi.AracCagrisi>();
                await foreach (var parca in llm.AkisAsync(profil!, mesajlar, AsistanAraclari.Tanimlar(), iptal.Token))
                {
                    switch (parca)
                    {
                        case AkisParcasi.Metin m:
                            if (turMetni.Length == 0) durumlar[sohbet.Id] = "Yanıt yazılıyor…";
                            turMetni += m.Parca;
                            cevap.Metin += m.Parca;
                            Bildir();
                            break;
                        case AkisParcasi.AracCagrisi c:
                            cagrilar.Add(c);
                            break;
                        case AkisParcasi.Bilgi b:
                            durumlar[sohbet.Id] = b.Mesaj;
                            Bildir(true);
                            break;
                    }
                }

                if (cagrilar.Count == 0)
                {
                    if (cevap.Metin.Trim().Length == 0) cevap.Metin = "Bu soruya bir yanıt üretemedim. Soruyu farklı şekilde sorabilir misiniz?";
                    sohbet.Gecmis.Add(new JsonObject { ["role"] = "assistant", ["content"] = turMetni });
                    return;
                }

                // Araç çağrıları: geçmişe ekle, çalıştır, sonuçları geçmişe yaz, sonra modele tekrar sor.
                sohbet.Gecmis.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = turMetni,
                    ["tool_calls"] = new JsonArray(cagrilar.Select(c => (JsonNode)new JsonObject
                    {
                        ["id"] = c.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = c.Ad, ["arguments"] = c.Argumanlar },
                    }).ToArray()),
                });
                if (turMetni.Length > 0) cevap.Metin += "\n\n";

                foreach (var c in cagrilar)
                {
                    var arg = AsistanAraclari.ArgumanOku(c.Argumanlar);
                    var adim = AsistanAraclari.AdimMetni(c.Ad, arg);
                    durumlar[sohbet.Id] = adim;
                    cevap.Adimlar = [.. cevap.Adimlar, adim];   // ekran okurken liste değişmesin diye yeni liste
                    var bulunanlar = new List<string>(cevap.Bulunanlar);
                    var sonuc = araclar.Calistir(c.Ad, arg, bulunanlar);
                    cevap.Bulunanlar = bulunanlar;
                    sohbet.Gecmis.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = c.Id, ["content"] = sonuc.ToJsonString(Arsiv.Json) });
                    Bildir(true);
                }
                durumlar[sohbet.Id] = "Yanıt hazırlanıyor…";
                Bildir(true);
            }
            throw new AsistanHatasi("Yanıt çok uzun sürdü. Soruyu daha dar sorabilir misiniz?");
        }
        catch (OperationCanceledException)
        {
            // Kullanıcı durdurdu ya da 6 dakikalık üst sınır doldu: yazılan kısım korunur.
            cevap.Durduruldu = true;
            if (cevap.Metin.Trim().Length > 0) sohbet.Gecmis.Add(new JsonObject { ["role"] = "assistant", ["content"] = cevap.Metin });
        }
        catch (AsistanHatasi ex)
        {
            cevap.Hata = true;
            cevap.Metin = ex.Message;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Asistan yanıtı üretilemedi");
            cevap.Hata = true;
            cevap.Metin = "Bir hata oluştu. Tekrar deneyebilirsiniz.";
        }
        finally
        {
            calisanlar.TryRemove(sohbet.Id, out _);
            durumlar.TryRemove(sohbet.Id, out _);
            iptal.Dispose();
            sohbet.Guncelleme = DateTime.UtcNow;
            depo.Kaydet(kullanici);
            Bildir(true);
        }
    }
}
