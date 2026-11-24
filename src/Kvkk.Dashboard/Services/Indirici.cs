using Microsoft.JSInterop;

namespace Kvkk.Dashboard.Services;

/// <summary>Tarayıcıda üretilen dosyayı (Excel raporu) kullanıcıya indirtir.</summary>
public static class Indirici
{
    public static async Task IndirAsync(IJSRuntime js, string dosyaAdi, byte[] icerik)
    {
        using var akis = new DotNetStreamReference(new MemoryStream(icerik));
        await js.InvokeVoidAsync("dosyaIndir", dosyaAdi, akis);
    }
}
