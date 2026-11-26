// Siteye giriş kapısı (Cloudflare Pages Functions).
// Her istek buradan geçer: sayfalar, veri dosyaları (JSON, SQLite, metinler) ve /api/* dahil.
// Ortak şifre Cloudflare'de SITE_SIFRESI gizli ayarında durur. Doğru şifre girilince 30 gün geçerli,
// şifreyle imzalanmış (HMAC) bir çerez verilir. Şifre değişirse tüm oturumlar kendiliğinden geçersiz olur.

const CEREZ = "kvkk_oturum";
const GECERLILIK_GUN = 30;
const kodla = (s) => new TextEncoder().encode(s);

async function imzala(sifre, veri) {
  const anahtar = await crypto.subtle.importKey("raw", kodla(sifre), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const imza = new Uint8Array(await crypto.subtle.sign("HMAC", anahtar, kodla(veri)));
  return btoa(String.fromCharCode(...imza)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// Zamanlama saldırılarına karşı sabit süreli karşılaştırma (iki değerin özetleri karşılaştırılır).
async function esitMi(a, b) {
  const [x, y] = await Promise.all([a, b].map(async (s) => new Uint8Array(await crypto.subtle.digest("SHA-256", kodla(s)))));
  let fark = 0;
  for (let i = 0; i < x.length; i++) fark |= x[i] ^ y[i];
  return fark === 0;
}

async function oturumGecerliMi(istek, sifre) {
  const cerez = (istek.headers.get("Cookie") || "").split(";").map((c) => c.trim()).find((c) => c.startsWith(CEREZ + "="));
  if (!cerez) return false;
  const [bitis, imza] = cerez.slice(CEREZ.length + 1).split(".");
  if (!bitis || !imza || Number(bitis) * 1000 < Date.now()) return false;
  return esitMi(imza, await imzala(sifre, `${CEREZ}:${bitis}`));
}

function girisSayfasi(hatali) {
  const html = `<!doctype html><html lang="tr"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex,nofollow">
<title>Giriş · KVKK İhlal Arşivi</title>
<link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=Plus+Jakarta+Sans:wght@400;500;600;700&display=swap">
<style>
  *{box-sizing:border-box} body{margin:0;min-height:100vh;display:grid;place-items:center;padding:24px;
  font-family:"Plus Jakarta Sans",system-ui,sans-serif;color:#1c1414;background:#f8f7f7}
  .kart{width:100%;max-width:380px;background:#fff;border:1px solid #ebe8e8;border-radius:20px;padding:32px 28px;
  box-shadow:0 1px 2px rgb(28 20 20/.04),0 12px 32px -18px rgb(220 38 38/.25)}
  .logo{display:grid;place-items:center;width:44px;height:44px;border-radius:12px;color:#fff;margin-bottom:16px;
  background:linear-gradient(145deg,#f05252,#b91c1c);box-shadow:0 6px 14px -6px rgb(220 38 38/.7)}
  h1{margin:0 0 4px;font-size:20px;letter-spacing:-.02em} p{margin:0 0 22px;color:#625a5a;font-size:14px}
  label{display:block;font-size:13px;font-weight:500;margin-bottom:6px}
  input{width:100%;height:44px;padding:0 14px;font:inherit;font-size:15px;border:1px solid #ebe8e8;border-radius:12px;background:#faf9f9}
  input:focus{outline:none;background:#fff;border-color:#fbcaca;box-shadow:0 0 0 4px #fef1f1}
  button{width:100%;height:44px;margin-top:14px;border:0;border-radius:12px;background:#dc2626;color:#fff;font:inherit;font-weight:600;font-size:15px;cursor:pointer}
  button:hover{background:#b91c1c} .hata{margin:12px 0 0;color:#b91c1c;font-size:13px}
</style></head><body>
<form class="kart" method="post" action="/giris">
  <div class="logo"><svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><rect width="18" height="11" x="3" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg></div>
  <h1>KVKK İhlal Arşivi</h1>
  <p>Devam etmek için erişim şifresini girin.</p>
  <label for="sifre">Şifre</label>
  <input id="sifre" name="sifre" type="password" autocomplete="current-password" autofocus required>
  <button type="submit">Giriş yap</button>
  ${hatali ? '<p class="hata" role="alert">Şifre hatalı. Tekrar deneyin.</p>' : ""}
</form></body></html>`;
  return new Response(html, {
    status: hatali ? 401 : 200,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex, nofollow" },
  });
}

export async function onRequest({ request, env, next }) {
  const sifre = env.SITE_SIFRESI;
  if (!sifre) return new Response("Site yapılandırılmamış.", { status: 503 });   // şifre yoksa kapı kapalı kalır
  const url = new URL(request.url);

  if (url.pathname === "/giris" && request.method === "POST") {
    const form = await request.formData();
    if (!(await esitMi(String(form.get("sifre") || ""), sifre))) {
      await new Promise((r) => setTimeout(r, 800));   // deneme-yanılmayı yavaşlat
      return girisSayfasi(true);
    }
    const bitis = Math.floor(Date.now() / 1000) + GECERLILIK_GUN * 86400;
    const deger = `${bitis}.${await imzala(sifre, `${CEREZ}:${bitis}`)}`;
    return new Response(null, {
      status: 303,
      headers: { Location: "/", "Set-Cookie": `${CEREZ}=${deger}; Path=/; Max-Age=${GECERLILIK_GUN * 86400}; HttpOnly; Secure; SameSite=Lax` },
    });
  }

  if (url.pathname === "/cikis") {
    return new Response(null, {
      status: 303,
      headers: { Location: "/", "Set-Cookie": `${CEREZ}=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Lax` },
    });
  }

  if (await oturumGecerliMi(request, sifre)) {
    const yanit = await next();
    const kopya = new Response(yanit.body, yanit);
    kopya.headers.set("X-Robots-Tag", "noindex, nofollow");
    return kopya;
  }

  if (url.pathname.startsWith("/api/")) {
    return new Response(JSON.stringify({ hata: "Oturum gerekli" }), { status: 401, headers: { "Content-Type": "application/json" } });
  }
  return girisSayfasi(false);
}
