// Asistan için LLM aracısı. Sadece oturum açmış kullanıcılar ulaşabilir (_middleware.js).
// API anahtarı Cloudflare'de gizli ayar olarak durur ve tarayıcıya hiç gönderilmez.
// Model, sıcaklık ve en fazla yanıt uzunluğu burada sabitlenir; istemci sadece mesajları ve araç tanımlarını gönderir.

const EN_FAZLA_ISTEK_BOYUTU = 400_000;   // karakter
const EN_FAZLA_MESAJ = 80;
const EN_FAZLA_YANIT_TOKEN = 2500;

const json = (veri, durum) =>
  new Response(JSON.stringify(veri), { status: durum, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });

export async function onRequestPost({ request, env }) {
  if (!env.LLM_API_KEY || !env.LLM_BASE_URL || !env.LLM_MODEL) return json({ hata: "Asistan yapılandırılmamış" }, 503);

  const metin = await request.text();
  if (metin.length > EN_FAZLA_ISTEK_BOYUTU) return json({ hata: "İstek çok büyük" }, 413);

  let govde;
  try { govde = JSON.parse(metin); } catch { return json({ hata: "Geçersiz istek" }, 400); }
  if (!Array.isArray(govde.messages) || govde.messages.length === 0 || govde.messages.length > EN_FAZLA_MESAJ)
    return json({ hata: "Geçersiz mesajlar" }, 400);

  let ekstra = {};
  try { ekstra = JSON.parse(env.LLM_EKSTRA || "{}"); } catch { /* hatalı ayar yok sayılır */ }

  const istek = {
    ...ekstra,
    model: env.LLM_MODEL,
    messages: govde.messages,
    tools: Array.isArray(govde.tools) ? govde.tools : undefined,
    temperature: 0,
    max_tokens: EN_FAZLA_YANIT_TOKEN,
  };

  let yanit;
  try {
    yanit = await fetch(env.LLM_BASE_URL.replace(/\/$/, "") + "/chat/completions", {
      method: "POST",
      headers: { Authorization: `Bearer ${env.LLM_API_KEY}`, "Content-Type": "application/json" },
      body: JSON.stringify(istek),
    });
  } catch {
    return json({ hata: "Yapay zekâ servisine ulaşılamadı" }, 502);
  }
  return new Response(yanit.body, { status: yanit.status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}
