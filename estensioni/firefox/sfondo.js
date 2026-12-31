'use strict';
// Pagina di sfondo di Firefox: webRequest puo' fermare la risposta, quindi si decide prima che il download nasca.

const { api, FILTRO, Registro } = Ponte;
const registro = new Registro();

// L'app accetta solo richieste con l'origine dell'estensione. Se il browser la nasconde (Origin assente o "null"),
// la si dichiara: vale solo per le richieste partite da questa estensione, mai per quelle dei siti.
const RADICE = api.runtime.getURL('');
api.webRequest.onBeforeSendHeaders.addListener(d => {
  if (!d.originUrl?.startsWith(RADICE)) return {};
  const altre = d.requestHeaders.filter(h => h.name.toLowerCase() !== 'origin');
  return { requestHeaders: [...altre, { name: 'Origin', value: RADICE.replace(/\/$/, '') }] };
}, { urls: ['http://127.0.0.1/*'] }, ['blocking', 'requestHeaders']);

api.webRequest.onSendHeaders.addListener(d => registro.inviata(d), FILTRO, ['requestHeaders']);
api.webRequest.onBeforeRedirect.addListener(d => registro.reindirizzata(d), FILTRO);
api.webRequest.onAuthRequired.addListener(d => registro.accesso(d), FILTRO);
api.webRequest.onErrorOccurred.addListener(d => registro.fallita(d), FILTRO);

api.webRequest.onHeadersReceived.addListener(async d => {
  try {
    registro.ricevuta(d);
    const risposta = Ponte.riconosci(d);
    const voce = risposta && registro.perId(d.requestId);
    if (!voce) return {};
    // Si annulla solo con un si' esplicito dell'app.
    return await Ponte.proponi(registro, voce, { nome: risposta.nome, pagina: voce.pagina, privata: d.incognito }) ? { cancel: true } : {};
  } catch { return {}; }
}, FILTRO, ['blocking', 'responseHeaders']);

// Rete di sicurezza per i download non riconoscibili dalle intestazioni (es. <a download> su un'immagine).
// Se l'app e' gia' stata interpellata per la stessa richiesta, perUrl non restituisce nulla: niente doppioni.
async function valuta(download) {
  if (download.byExtensionId || download.state !== 'in_progress') return;
  const url = Ponte.indirizzo(download.url);
  const voce = url && registro.perUrl(url);
  if (!voce) return;
  const pagina = voce.pagina ?? Ponte.indirizzo(download.referrer);
  // Niente pausa nell'attesa: qui riprendere richiede che il server lo permetta, e il file si potrebbe perdere.
  if (!await Ponte.proponi(registro, voce, { nome: Ponte.nomeBase(download.filename), pagina, privata: download.incognito })) return;
  await api.downloads.cancel(download.id);
  await api.downloads.erase({ id: download.id });
}
api.downloads.onCreated.addListener(download => { valuta(download).catch(() => {}); });

Ponte.creaMenu().catch(() => {});
Ponte.avviaSfondo();
