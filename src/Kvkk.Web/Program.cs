using System.Globalization;
using Kvkk.Scraper;
using Kvkk.Web.Components;
using Kvkk.Web.Services;
using Kvkk.Web.Services.Asistan;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = VeriServisi.Tr;

var builder = WebApplication.CreateBuilder(args);

// LLM ayarları (LLM_API_KEY, LLM_BASE_URL, LLM_MODEL, LLM_EKSTRA): ortam değişkenleri her zaman geçerlidir.
// Geliştirme bilgisayarında ayrıca repo dışındaki ~/.config/kvkk-arsiv/llm.env dosyası okunur (anahtar repoya girmez).
var llmDosyasi = builder.Configuration["LlmAyarDosyasi"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvkk-arsiv", "llm.env");
if (File.Exists(llmDosyasi))
{
    var degerler = File.ReadAllLines(llmDosyasi)
        .Select(s => s.Trim())
        .Where(s => s.Length > 0 && !s.StartsWith('#') && s.Contains('='))
        .Select(s => (ad: s[..s.IndexOf('=')].Trim(), deger: s[(s.IndexOf('=') + 1)..].Trim()))
        .Where(x => string.IsNullOrEmpty(Environment.GetEnvironmentVariable(x.ad)))   // ortam değişkeni önceliklidir
        .ToDictionary(x => x.ad, x => (string?)x.deger);
    builder.Configuration.AddInMemoryCollection(degerler);
}

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<ArsivDeposu>();
builder.Services.AddScoped<VeriServisi>();
builder.Services.AddSingleton<LlmIstemcisi>();
builder.Services.AddSingleton<AsistanAraclari>();
builder.Services.AddSingleton<SohbetDeposu>();
builder.Services.AddSingleton<AsistanMotoru>();
// Yapay zekâ servisi yoğunken yanıt 100 sn'yi aşabiliyor.
builder.Services.AddHttpClient("llm", c => c.Timeout = TimeSpan.FromMinutes(3));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

// Sohbetlerin kime ait olduğu: kurumda giriş yapılmışsa Windows/AD kullanıcı adı, yerelde kalıcı bir tarayıcı çerezi.
app.Use(async (ctx, next) =>
{
    string? istemci = ctx.User.Identity?.IsAuthenticated == true ? ctx.User.Identity.Name : null;
    if (istemci is null)
    {
        if (!ctx.Request.Cookies.TryGetValue("kvkk_istemci", out istemci) || !Guid.TryParseExact(istemci, "N", out _))
        {
            istemci = Guid.NewGuid().ToString("N");
            ctx.Response.Cookies.Append("kvkk_istemci", istemci, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Lax, IsEssential = true, MaxAge = TimeSpan.FromDays(365),
            });
        }
    }
    ctx.Items["istemci"] = istemci;
    await next();
});

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Ham veri indirme: JSON doğrudan, SQLite istek anında güncel veriden üretilir.
app.MapGet("/indir/ihlaller.json", (ArsivDeposu depo) =>
    Results.File(Path.Combine(depo.Klasor, "ihlaller.json"), "application/json", "ihlaller.json"));

app.MapGet("/indir/ihlaller.db", (ArsivDeposu depo) =>
{
    var gecici = Path.Combine(Path.GetTempPath(), $"kvkk-ihlaller-{Guid.NewGuid():N}.db");
    SqliteAktarici.Olustur(depo.Klasor, gecici);
    var icerik = File.ReadAllBytes(gecici);
    File.Delete(gecici);
    return Results.File(icerik, "application/vnd.sqlite3", "ihlaller.db");
});

// İlk istekte beklememek için veri açılışta yüklenir.
app.Services.GetRequiredService<ArsivDeposu>().GerekirseYenile();

app.Run();
