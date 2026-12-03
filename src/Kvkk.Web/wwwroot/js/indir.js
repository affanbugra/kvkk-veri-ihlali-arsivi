window.dosyaIndir = async (dosyaAdi, akisRef) => {
  const buffer = await akisRef.arrayBuffer();
  const url = URL.createObjectURL(new Blob([buffer]));
  const a = document.createElement("a");
  a.href = url;
  a.download = dosyaAdi;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
};

window.enAltaKaydir = (el) => { if (el) el.scrollTop = el.scrollHeight; };

// data-ipucu taşıyan grafik öğesinin üzerine gelince kısa balon gösterir.
(() => {
  let balon;
  const gizle = () => { if (balon) balon.hidden = true; };
  document.addEventListener("pointermove", (e) => {
    const el = e.target.closest?.("[data-ipucu]");
    if (!el) return gizle();
    balon ??= Object.assign(document.createElement("div"), { className: "ipucu-balonu" });
    if (!balon.isConnected) document.body.appendChild(balon);
    balon.textContent = el.dataset.ipucu;
    balon.style.left = e.clientX + "px"; balon.style.top = e.clientY + "px"; balon.hidden = false;
  });
  document.addEventListener("scroll", gizle, true);
  document.addEventListener("click", gizle, true);
})();
