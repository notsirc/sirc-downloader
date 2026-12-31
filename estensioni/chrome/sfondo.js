'use strict';
// Service worker di Chrome ed Edge: qui webRequest osserva soltanto, a decidere e' downloads.onDeterminingFilename.
importScripts('comune.js');

const { api, FILTRO, Registro } = Ponte;
const registro = new Registro(api.storage.session);

// Un evento dopo l'altro, e solo dopo aver ripreso cio' che era noto prima dello spegnimento.
let coda = registro.pronto;
const inOrdine = gestisci => dettagli => { coda = coda.then(() => gestisci(dettagli)).catch(() => {}); };

api.webRequest.onSendHeaders.addListener(inOrdine(d => registro.inviata(d)), FILTRO, ['requestHeaders', 'extraHeaders']);
api.webRequest.onBeforeRedirect.addListener(inOrdine(d => registro.reindirizzata(d)), FILTRO);
api.webRequest.onHeadersReceived.addListener(inOrdine(d => registro.ricevuta(d)), FILTRO, ['responseHeaders', 'extraHeaders']);
api.webRequest.onAuthRequired.addListener(inOrdine(d => registro.accesso(d)), FILTRO);
api.webRequest.onErrorOccurred.addListener(inOrdine(d => registro.fallita(d)), FILTRO);

async function valuta(download) {
  if (download.byExtensionId || download.state !== 'in_progress') return;
  const url = Ponte.indirizzo(download.finalUrl || download.url); // esclude blob:, data: e simili
  if (!url) return;
  await coda;
  // Nessuna richiesta corrispondente: potrebbe essere un POST, quindi resta al browser.
  const voce = registro.perUrl(url);
  if (!voce) return;

  const scheda = voce.scheda >= 0 ? await api.tabs.get(voce.scheda).catch(() => null) : null;
  const pagina = [scheda?.url, download.referrer].map(Ponte.indirizzo).find(p => p && p !== url && p !== voce.primo?.url);
  const preso = await Ponte.proponi(registro, voce, {
    nome: Ponte.nomeBase(download.filename), pagina, privata: download.incognito || scheda?.incognito === true, scheda,
  });
  if (!preso) return;
  await api.downloads.cancel(download.id);
  await api.downloads.erase({ id: download.id });
}

api.downloads.onDeterminingFilename.addListener((download, suggerisci) => {
  // suggerisci() va chiamata sempre, altrimenti il download resterebbe fermo.
  valuta(download).catch(() => {}).finally(() => { try { suggerisci(); } catch { /* gia' annullato */ } });
  return true;
});

Ponte.avviaSfondo();
