using System.ClientModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Kvkk.Web.Services.Asistan;

/// <summary>
/// Cevapları arka planda üretir: ekrandan bağımsızdır, kullanıcı sayfa değiştirse ya da bağlantısı kopsa da devam eder.
/// LLM ile konuşma ve araç döngüsü Microsoft.Extensions.AI'ye aittir (<see cref="LlmIstemcisi.Istemci"/>):
/// model aracı çağırır, kütüphane aracı çalıştırıp sonucu modele verir, model cevabı yazar.
/// Bu sınıf yalnızca ekrana yansıyan durumu (araç adımları, bulunan kayıtlar, cevap) ve durdurmayı yönetir.
/// Bir sohbette aynı anda tek cevap üretilir.
/// </summary>
public class AsistanMotoru(SohbetDeposu depo, LlmIstemcisi llm, AsistanAraclari araclar, ILogger<AsistanMotoru> log)
{
    static readonly TimeSpan EkranYenilemeAraligi = TimeSpan.FromMilliseconds(70);

    readonly ConcurrentDictionary<string, CancellationTokenSource> calisanlar = new();
    readonly ConcurrentDictionary<string, string> durumlar = new();

    public bool Calisiyor(string sohbetId) => calisanlar.ContainsKey(sohbetId);

    /// <summary>Ekranda gösterilen ara durum: "Kayıtlar aranıyor…", "Yanıt hazırlanıyor…"</summary>
    public string? Durum(string sohbetId) => durumlar.GetValueOrDefault(sohbetId);

    /// <summary>Kullanıcının mesajını hemen ekler ve cevabı arka planda üretmeye başlar. Zaten çalışıyorsa false.</summary>
    public bool Gonder(string kullanici, Sohbet sohbet, string soru)
    {
        soru = soru.Trim();
        if (soru.Length == 0 || Calisiyor(sohbet.Id)) return false;

        if (sohbet.Mesajlar.Count == 0) sohbet.Baslik = soru.Length > 60 ? soru[..60].TrimEnd() + "…" : soru;
        sohbet.Mesajlar.Add(new SohbetMesaji { Kullanici = true, Metin = soru });
        sohbet.Gecmis.Add(new ChatMessage(ChatRole.User, soru));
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
        // LLM geçmişini de son kullanıcı mesajına kadar geri al (araç çağrıları ve yarım cevaplar dahil)
        var gecmisSon = sohbet.Gecmis.FindLastIndex(m => m.Role == ChatRole.User);
        if (gecmisSon >= 0) sohbet.Gecmis.RemoveRange(gecmisSon + 1, sohbet.Gecmis.Count - gecmisSon - 1);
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

        var guncellemeler = new List<ChatResponseUpdate>();
        try
        {
            var profil = llm.Bul(sohbet.ModelKimligi);
            if (!llm.Hazir(profil)) throw new AsistanHatasi("Asistan yapılandırılmamış: model ya da API anahtarı tanımlı değil.");

            var bulunanlar = new List<string>();
            var secenekler = new ChatOptions
            {
                Temperature = 0,
                MaxOutputTokens = 3000,
                Tools = araclar.Fonksiyonlar(
                    cagrildi: adim =>
                    {
                        durumlar[sohbet.Id] = adim;
                        cevap.Adimlar = [.. cevap.Adimlar, adim];   // ekran okurken liste değişmesin diye yeni liste
                        Bildir(true);
                    },
                    bulunanlar: bulunanlar),
            };

            List<ChatMessage> mesajlar = [new(ChatRole.System, araclar.SistemMetni()), .. sohbet.Gecmis];
            var metin = "";
            await foreach (var g in llm.Istemci(profil!).GetStreamingResponseAsync(mesajlar, secenekler, iptal.Token))
            {
                guncellemeler.Add(g);
                foreach (var icerik in g.Contents)
                {
                    switch (icerik)
                    {
                        case TextContent t when !string.IsNullOrEmpty(t.Text):
                            metin += t.Text;
                            durumlar[sohbet.Id] = "Yanıt hazırlanıyor…";
                            break;
                        case FunctionResultContent:
                            lock (bulunanlar) cevap.Bulunanlar = [.. bulunanlar];
                            durumlar[sohbet.Id] = "Yanıt hazırlanıyor…";
                            Bildir(true);
                            break;
                    }
                }
                Bildir();
            }

            // Cevap metni ekranda üretim bitince tek seferde gösterilir.
            cevap.Metin = metin.Trim().Length > 0 ? metin.Trim() : "Bu soruya bir yanıt üretemedim. Soruyu farklı şekilde sorabilir misiniz?";
            sohbet.Gecmis.AddRange(guncellemeler.ToChatResponse().Messages);
        }
        catch (OperationCanceledException)
        {
            // Kullanıcı durdurdu ya da 6 dakikalık üst sınır doldu: o ana kadar yazılan kısım korunur.
            cevap.Durduruldu = true;
            var yarim = guncellemeler.ToChatResponse().Text.Trim();
            if (yarim.Length > 0)
            {
                cevap.Metin = yarim;
                sohbet.Gecmis.Add(new ChatMessage(ChatRole.Assistant, yarim));
            }
        }
        catch (AsistanHatasi ex)
        {
            cevap.Hata = true;
            cevap.Metin = ex.Message;
        }
        catch (ClientResultException ex)
        {
            log.LogWarning("LLM {Durum}: {Mesaj}", ex.Status, ex.Message);
            cevap.Hata = true;
            cevap.Metin = ex.Status switch
            {
                401 or 402 or 403 => "Yapay zekâ servisi anahtarı kabul etmedi. LLM ayarlarını kontrol edin.",
                429 => "Yapay zekâ servisi şu an yoğun. Birkaç saniye sonra tekrar deneyin.",
                _ => "Yapay zekâ servisine ulaşılamadı. Biraz sonra tekrar deneyin.",
            };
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
