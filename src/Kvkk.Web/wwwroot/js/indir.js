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
