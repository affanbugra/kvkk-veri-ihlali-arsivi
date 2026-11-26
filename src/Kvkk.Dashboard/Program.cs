using System.Globalization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Kvkk.Dashboard;
using Kvkk.Dashboard.Services;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = VeriServisi.Tr;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Asistan isteklerinde yapay zekâ servisi yoğunken 100 sn'yi aşabiliyor; varsayılan sınır 3 dakikaya çıkarıldı.
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress), Timeout = TimeSpan.FromMinutes(3) });
builder.Services.AddScoped<VeriServisi>();
builder.Services.AddScoped<Asistan>();

await builder.Build().RunAsync();
