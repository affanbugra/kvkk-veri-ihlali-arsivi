// Asistan sohbet ekranının tarayıcı tarafı.
// Yazma, Enter ile gönderme, kutunun büyümesi ve kaydırma tamamen burada işlenir; sunucuya yalnızca
// gönderilen mesaj gider. Böylece yazarken hiçbir gecikme olmaz.
window.sohbet = {
  baglan(form, kutu, dotnet) {
    if (!form || !kutu || form.dataset.bagli) return;
    form.dataset.bagli = "1";
    const mesgul = () => form.dataset.mesgul === "true";

    const boyutla = () => {
      kutu.style.height = "auto";
      kutu.style.height = Math.min(kutu.scrollHeight, 200) + "px";
    };

    const gonder = () => {
      const metin = kutu.value.trim();
      if (!metin || mesgul()) return;
      kutu.value = "";
      boyutla();
      form.dataset.mesgul = "true";          // sunucu yanıtı gelene kadar çift gönderimi engelle
      dotnet.invokeMethodAsync("GonderJs", metin)
        .then((kabul) => { if (!kabul) { form.dataset.mesgul = "false"; kutu.value = metin; boyutla(); } })
        .catch(() => { form.dataset.mesgul = "false"; kutu.value = metin; boyutla(); });
    };

    kutu.addEventListener("input", boyutla);
    kutu.addEventListener("keydown", (e) => {
      if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
        e.preventDefault();
        gonder();
      } else if (e.key === "Escape" && mesgul()) {
        dotnet.invokeMethodAsync("DurdurJs");
      }
    });
    form.addEventListener("submit", (e) => {
      e.preventDefault();
      if (mesgul()) dotnet.invokeMethodAsync("DurdurJs");
      else gonder();
    });
    boyutla();
    kutu.focus();
  },

  odakla(kutu) { if (kutu) kutu.focus(); },

  // Kullanıcı yukarı kaydırıp eski mesajları okuyorsa zorla aşağı atma.
  kaydir(akis, zorla) {
    if (!akis) return;
    const altaYakin = akis.scrollHeight - akis.scrollTop - akis.clientHeight < 140;
    if (zorla || altaYakin) akis.scrollTop = akis.scrollHeight;
  },

  async kopyala(metin) {
    try { await navigator.clipboard.writeText(metin); return true; } catch { return false; }
  },
};
