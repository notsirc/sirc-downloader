'use strict';
// Logica comune alle due estensioni: questo file e' identico in entrambe le cartelle.

const Ponte = (() => {
  const api = globalThis.browser ?? globalThis.chrome;
  const azione = api.action ?? api.browserAction;
  const conContenitori = typeof api.runtime.getBrowserInfo === 'function'; // esiste solo nel browser con cookieStoreId

  const PORTE = [47615, 47616, 47617];
  const ID_APP = 'Saetta'; // identificativo fisso del protocollo: non e' il nome mostrato
  const ATTESA_APP = 2000;
  const ATTESA_ABBINAMENTO = 65000;
  const PAUSA_ASSENTE = 5000;
  const FILTRO = { urls: ['http://*/*', 'https://*/*'], types: ['main_frame', 'sub_frame', 'other'] };

  const nomeApp = () => api.i18n.getMessage('nomeApp');

  // ---------------------------------------------------------------- Opzioni

  const PREDEFINITE = Object.freeze({
    attiva: true, dimensioneMinima: 1024 * 1024, estensioniEscluse: [], sitiEsclusi: [], finestrePrivate: false,
  });

  const normalizzaEstensione = testo => {
    const pulita = String(testo).trim().replace(/^\*?\./, '').toLowerCase();
    return /^[a-z0-9_-]{1,20}$/.test(pulita) ? pulita : null;
  };

  const normalizzaSito = testo => {
    const pulito = String(testo).trim().replace(/^\*\./, '');
    if (!pulito) return null;
    try {
      return new URL(pulito.includes('://') ? pulito : `http://${pulito}`).hostname.replace(/^www\./, '') || null;
    } catch { return null; }
  };

  const elenco = (valori, pulisci) => Array.isArray(valori) ? [...new Set(valori.map(pulisci).filter(Boolean))].sort() : [];

  function normalizza(grezze) {
    const o = grezze ?? {};
    return {
      attiva: o.attiva !== false,
      dimensioneMinima: Number.isFinite(o.dimensioneMinima) && o.dimensioneMinima >= 0 ? Math.round(o.dimensioneMinima) : PREDEFINITE.dimensioneMinima,
      estensioniEscluse: elenco(o.estensioniEscluse, normalizzaEstensione),
      sitiEsclusi: elenco(o.sitiEsclusi, normalizzaSito),
      finestrePrivate: o.finestrePrivate === true,
    };
  }

  const leggiOpzioni = async () => normalizza((await api.storage.local.get('opzioni')).opzioni);

  async function salvaOpzioni(modifiche) {
    const opzioni = normalizza({ ...await leggiOpzioni(), ...modifiche });
    await api.storage.local.set({ opzioni });
    return opzioni;
  }

  const hostDi = url => { try { return new URL(url).hostname; } catch { return ''; } };
  const appartiene = (host, sito) => host === sito || host.endsWith(`.${sito}`);
  const sitoEscluso = (url, opzioni) => { const host = hostDi(url); return opzioni.sitiEsclusi.some(s => appartiene(host, s)); };

  // ---------------------------------------------------------------- Lettura di indirizzi e intestazioni

  /** Indirizzo http/https senza frammento ne' credenziali, altrimenti null. */
  function indirizzo(testo) {
    try {
      const url = new URL(testo);
      if (url.protocol !== 'http:' && url.protocol !== 'https:') return null;
      url.hash = '';
      url.username = '';
      url.password = '';
      return url.href;
    } catch { return null; }
  }

  const trovaIntestazione = (lista, nome) => (lista ?? []).find(h => h.name.toLowerCase() === nome);
  const valoreDi = (lista, nome) => trovaIntestazione(lista, nome)?.value;

  const nomeBase = percorso => String(percorso ?? '').split(/[\\/]/).pop() || null;
  const estensioneDi = nome => /\.([a-z0-9_-]{1,20})$/i.exec(nome ?? '')?.[1].toLowerCase() ?? '';
  const nomeDaUrl = url => { try { return decodeURIComponent(new URL(url).pathname.split('/').pop()); } catch { return ''; } };

  /** Alcuni server mandano UTF-8 grezzo, che i browser consegnano come se fosse Latin-1. */
  function riparaUtf8(testo) {
    if (!/[\x80-\xff]/.test(testo) || /[^\x00-\xff]/.test(testo)) return testo;
    try { return new TextDecoder('utf-8', { fatal: true }).decode(Uint8Array.from(testo, c => c.charCodeAt(0))); }
    catch { return testo; }
  }

  function leggiDisposizione(valore) {
    if (!valore) return { allegato: false, nome: null };
    const allegato = valore.split(';', 1)[0].trim().toLowerCase() === 'attachment';
    let nome = null;
    const esteso = /;\s*filename\*\s*=\s*"?utf-8'[^']*'([^;"\s]+)/i.exec(valore);
    if (esteso) { try { nome = decodeURIComponent(esteso[1]); } catch { /* si prova con filename semplice */ } }
    if (!nome) {
      const semplice = /;\s*filename\s*=\s*(?:"((?:[^"\\]|\\.)*)"|([^;"]+))/i.exec(valore);
      if (semplice) nome = riparaUtf8(semplice[1]?.replace(/\\(["\\])/g, '$1') ?? semplice[2].trim());
    }
    return { allegato, nome: nomeBase(nome) };
  }

  function descriviRisposta(d) {
    const h = d.responseHeaders;
    const { allegato, nome } = leggiDisposizione(valoreDi(h, 'content-disposition'));
    const mime = (valoreDi(h, 'content-type') ?? '').split(';', 1)[0].trim().toLowerCase();
    const intervallo = /^bytes (\d+)-\d+\/(\d+|\*)$/i.exec(valoreDi(h, 'content-range') ?? '');
    const codifica = valoreDi(h, 'content-encoding');

    let dimensione = null; // null = sconosciuta
    if (d.statusCode === 206) dimensione = intervallo && intervallo[2] !== '*' ? Number(intervallo[2]) : null;
    // Con una compressione Content-Length non e' la dimensione del file.
    else if ((!codifica || codifica.toLowerCase() === 'identity') && /^\d{1,15}$/.test(valoreDi(h, 'content-length') ?? '')) dimensione = Number(valoreDi(h, 'content-length'));

    // Un 206 che non parte da zero e' la ripresa di un download gia' del browser.
    const riuscita = d.statusCode === 200 || (d.statusCode === 206 && intervallo?.[1] === '0');
    return { allegato, nome, mime, dimensione, riuscita };
  }

  // Solo tipi che nessun browser mostra. Tutto il resto (PDF, immagini, video, testo) lo decide il browser:
  // se poi diventa un download, lo si intercetta da downloads.
  const BINARI = new Set([
    'application/octet-stream', 'binary/octet-stream', 'application/x-binary', 'application/download', 'application/x-download', 'application/force-download',
    'application/zip', 'application/x-zip', 'application/x-zip-compressed', 'application/x-rar', 'application/x-rar-compressed', 'application/vnd.rar',
    'application/x-7z-compressed', 'application/gzip', 'application/x-gzip', 'application/x-tar', 'application/x-gtar', 'application/x-compressed-tar',
    'application/x-bzip', 'application/x-bzip2', 'application/x-xz', 'application/zstd', 'application/x-lzma',
    'application/x-msdownload', 'application/x-msdos-program', 'application/x-dosexec', 'application/x-executable', 'application/x-msi', 'application/x-ms-installer',
    'application/vnd.microsoft.portable-executable', 'application/java-archive', 'application/vnd.android.package-archive',
    'application/x-iso9660-image', 'application/x-cd-image', 'application/x-apple-diskimage', 'application/x-debian-package',
    'application/vnd.debian.binary-package', 'application/x-rpm', 'application/x-redhat-package-manager', 'application/x-bittorrent',
    'application/epub+zip', 'application/msword', 'application/x-mobipocket-ebook',
  ]);
  const BINARI_PREFISSI = ['application/vnd.openxmlformats-officedocument.', 'application/vnd.oasis.opendocument.', 'application/vnd.ms-'];

  /** Riconosce un download dalle sole intestazioni di risposta. Nel dubbio dice no: resta la rete di sicurezza di downloads. */
  function riconosci(d) {
    if (d.method !== 'GET' || (d.type !== 'main_frame' && d.type !== 'sub_frame')) return null;
    const risposta = descriviRisposta(d);
    if (!risposta.riuscita) return null;
    if (risposta.allegato) return risposta;
    if (!BINARI.has(risposta.mime) && !BINARI_PREFISSI.some(p => risposta.mime.startsWith(p))) return null;
    // Un PDF servito come octet-stream puo' essere mostrato nel browser.
    return estensioneDi(risposta.nome ?? nomeDaUrl(d.url)) === 'pdf' ? null : risposta;
  }

  // ---------------------------------------------------------------- Richieste viste passare

  const EXTRA = { authorization: 'Authorization', accept: 'Accept', 'accept-language': 'Accept-Language', origin: 'Origin', 'x-requested-with': 'X-Requested-With' };
  const DURATA_VOCE = 5 * 60 * 1000;
  const MASSIMO_VOCI = 200;

  /**
   * Ricorda le intestazioni reali delle richieste recenti, per requestId.
   * Con un deposito (storage.session, solo in memoria) sopravvive allo spegnimento del service worker.
   */
  class Registro {
    constructor(deposito = null) {
      this.voci = new Map();
      this.accessi = new Set();
      this.deposito = deposito;
      this.pronto = deposito ? this.#ripristina() : Promise.resolve();
    }

    async #ripristina() {
      try {
        const tutto = await this.deposito.get(null);
        for (const [chiave, valore] of Object.entries(tutto)) {
          if (chiave === 'accessi') valore.forEach(a => this.accessi.add(a));
          else if (chiave.startsWith('r:') && !this.voci.has(chiave.slice(2))) this.voci.set(chiave.slice(2), valore);
        }
      } catch { /* senza deposito si lavora con la sola memoria */ }
    }

    #scrivi(id, voce) {
      voce.quando = Date.now();
      this.voci.set(id, voce);
      this.deposito?.set({ [`r:${id}`]: voce }).catch(() => {});
      const scadute = [...this.voci].filter(([, v]) => voce.quando - v.quando > DURATA_VOCE).map(([k]) => k);
      if (this.voci.size - scadute.length > MASSIMO_VOCI) scadute.push(this.voci.keys().next().value);
      this.#togli(scadute);
    }

    #togli(ids) {
      if (!ids.length) return;
      ids.forEach(id => this.voci.delete(id));
      this.deposito?.remove(ids.map(id => `r:${id}`)).catch(() => {});
    }

    /** onSendHeaders: si ripete a ogni passo di una catena, con lo stesso requestId. */
    inviata(d) {
      const url = indirizzo(d.url);
      if (!url) return;
      const cookie = trovaIntestazione(d.requestHeaders, 'cookie');
      const extra = {};
      for (const [chiave, nome] of Object.entries(EXTRA)) {
        const valore = valoreDi(d.requestHeaders, chiave);
        if (valore) extra[nome] = valore;
      }
      this.#scrivi(d.requestId, {
        url, metodo: d.method, tipo: d.type, scheda: d.tabId, privata: d.incognito === true,
        pagina: indirizzo(d.originUrl ?? d.documentUrl),
        cookie: cookie?.value, referer: valoreDi(d.requestHeaders, 'referer'), userAgent: valoreDi(d.requestHeaders, 'user-agent'), extra,
        illeggibile: Boolean(cookie && typeof cookie.value !== 'string'), // cookie non testuali: la richiesta non sarebbe la stessa
        primo: this.voci.get(d.requestId)?.primo ?? { url, cookie: cookie?.value, metodo: d.method },
      });
    }

    /** onBeforeRedirect: serve quando il primo passo non e' mai partito davvero (es. passaggio automatico a https). */
    reindirizzata(d) {
      if (this.voci.has(d.requestId)) return;
      this.#scrivi(d.requestId, { url: null, metodo: d.method, extra: {}, primo: { url: indirizzo(d.url), metodo: d.method } });
    }

    /** onHeadersReceived: aggiunge la risposta e dimentica subito cio' che non puo' essere un download. */
    ricevuta(d) {
      if (d.statusCode >= 300 && d.statusCode < 400 || d.statusCode === 401 || d.statusCode === 407) return;
      const url = indirizzo(d.url);
      if (!url) return;
      const risposta = descriviRisposta(d);
      const pagina = !risposta.allegato && d.type !== 'other' && /^(text\/html|application\/xhtml\+xml)$/.test(risposta.mime);
      if (!risposta.riuscita || pagina) { this.#togli([d.requestId]); return; }

      const nota = this.voci.get(d.requestId);
      // Se l'invio non e' stato visto mancano le intestazioni: i cookie si recuperano dopo.
      const voce = nota?.url ? nota : {
        url, metodo: d.method, tipo: d.type, scheda: d.tabId, privata: d.incognito === true,
        pagina: indirizzo(d.originUrl ?? d.documentUrl), extra: {}, primo: nota?.primo ?? null, parziale: true,
      };
      this.#scrivi(d.requestId, { ...voce, risposta });
    }

    /** onErrorOccurred prima di una risposta: non diventera' un download. */
    fallita(d) {
      if (!this.voci.get(d.requestId)?.risposta) this.#togli([d.requestId]);
    }

    /** onAuthRequired: siti con accesso HTTP, di cui un browser puo' nascondere l'intestazione Authorization. */
    accesso(d) {
      if (d.isProxy) return;
      this.accessi.add(new URL(d.url).origin);
      this.deposito?.set({ accessi: [...this.accessi] }).catch(() => {});
    }

    senzaCredenziali(voce) {
      return !voce.extra.Authorization && this.accessi.has(new URL(voce.url).origin);
    }

    /** L'app e' gia' stata interpellata per questa richiesta: non si chiede due volte. */
    decidi(voce) {
      voce.decisa = true;
      for (const [id, v] of this.voci) if (v === voce) this.#scrivi(id, voce);
    }

    perId(requestId) { return this.voci.get(requestId) ?? null; }

    /** La richiesta piu' recente per quell'indirizzo, solo se e' un GET riuscito e non ancora deciso. */
    perUrl(url) {
      const recente = prova => [...this.voci.values()].filter(v => v.risposta && prova(v)).reduce((a, b) => !a || b.quando >= a.quando ? b : a, null);
      const voce = recente(v => v.url === url) ?? recente(v => v.primo?.url === url);
      return voce && voce.metodo === 'GET' && !voce.decisa ? voce : null;
    }
  }

  // ---------------------------------------------------------------- Cookie per il menu contestuale

  async function deposito(scheda) {
    if (!scheda) return undefined;
    if (scheda.cookieStoreId) return scheda.cookieStoreId;
    return (await api.cookies.getAllCookieStores()).find(s => s.tabIds.includes(scheda.id))?.id;
  }

  /** Cookie che il browser manderebbe aprendo l'indirizzo in una scheda dello stesso profilo o contenitore. */
  async function cookiePer(url, scheda) {
    const storeId = await deposito(scheda);
    // Senza il deposito giusto si userebbero i cookie della sessione normale in una finestra privata.
    if (!storeId && scheda?.incognito) return undefined;
    const filtro = { url, partitionKey: {} };
    if (storeId) filtro.storeId = storeId;
    if (conContenitori) filtro.firstPartyDomain = null;
    const trovati = await api.cookies.getAll(filtro);
    const { protocol, hostname } = new URL(url);
    const utili = trovati.filter(({ partitionKey: p }) => {
      if (!p?.topLevelSite) return true;
      // Aprendo il link, il sito principale e' quello del link stesso: le altre partizioni non c'entrano.
      const sito = new URL(p.topLevelSite);
      return !p.hasCrossSiteAncestor && sito.protocol === protocol && appartiene(hostname, sito.hostname);
    });
    return utili.map(c => c.name ? `${c.name}=${c.value}` : c.value).join('; ') || undefined;
  }

  /** Come strict-origin-when-cross-origin, la regola predefinita dei browser. */
  function refererPer(pagina, url) {
    if (!pagina) return undefined;
    const da = new URL(pagina), a = new URL(url);
    if (da.origin === a.origin) return pagina;
    return da.protocol === 'https:' && a.protocol === 'http:' ? undefined : `${da.origin}/`;
  }

  // ---------------------------------------------------------------- Dialogo con l'app

  async function chiama(porta, percorso, corpo, { token, attesa, segnale } = {}) {
    const controllo = new AbortController();
    const orologio = setTimeout(() => controllo.abort(), attesa);
    segnale?.addEventListener('abort', () => controllo.abort());
    try {
      const intestazioni = { 'Content-Type': 'application/json', 'X-Saetta': '1' };
      if (token) intestazioni.Authorization = `Bearer ${token}`;
      const risposta = await fetch(`http://127.0.0.1:${porta}${percorso}`, {
        method: 'POST', headers: intestazioni, body: JSON.stringify(corpo),
        credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: controllo.signal,
      });
      return { codice: risposta.status, dati: await risposta.json() };
    } finally { clearTimeout(orologio); }
  }

  /**
   * Le tre porte insieme e non in ordine: su Windows una porta chiusa puo' impiegare fino a 2 secondi a rifiutare.
   * Senza token ne' dati, finche' non risponde davvero l'app.
   */
  async function trovaPorta(attesa) {
    const fine = new AbortController();
    try {
      return await Promise.any(PORTE.map(async porta => {
        const { codice, dati } = await chiama(porta, '/v1/stato', {}, { attesa, segnale: fine.signal });
        if (codice !== 200 || dati?.app !== ID_APP) throw new Error('altro programma');
        return porta;
      }));
    } catch { return null; } finally { fine.abort(); }
  }

  const leggiToken = async () => (await api.storage.local.get('token')).token;

  async function statoApp() {
    const assente = { raggiungibile: false, collegato: false };
    const porta = await trovaPorta(ATTESA_APP);
    if (!porta) return assente;
    try {
      const { dati } = await chiama(porta, '/v1/stato', {}, { token: await leggiToken(), attesa: ATTESA_APP });
      assenteFino = 0;
      return { raggiungibile: true, collegato: dati.collegato === true, versione: String(dati.versione ?? '') };
    } catch { return assente; }
  }

  let assenteFino = 0;

  /** Propone un download all'app. Entro 2 secondi risponde sempre; qualunque problema vale "no". */
  async function consegna(corpo) {
    const no = motivo => ({ accettato: false, motivo });
    if (Date.now() < assenteFino) return no('assente');

    const fine = Date.now() + ATTESA_APP;
    const resta = () => Math.max(1, fine - Date.now());
    const tentativo = async () => {
      const token = await leggiToken();
      if (!token) return no('scollegato');
      const porta = await trovaPorta(resta());
      if (!porta) { assenteFino = Date.now() + PAUSA_ASSENTE; return no('assente'); }
      const { codice, dati } = await chiama(porta, '/v1/scarica', corpo, { token, attesa: resta() });
      if (codice === 401) { await api.storage.local.remove('token'); return no('scollegato'); }
      return codice === 200 && dati?.accettato === true ? { accettato: true } : no('rifiutato');
    };
    let orologio;
    const scadenza = new Promise(risolvi => { orologio = setTimeout(() => risolvi(no('assente')), ATTESA_APP + 50); });
    try { return await Promise.race([tentativo().catch(() => no('assente')), scadenza]); }
    finally { clearTimeout(orologio); }
  }

  /** Sei cifre uniformi: i valori in eccesso si scartano per non favorire i codici bassi. */
  function nuovoCodice() {
    const numero = new Uint32Array(1);
    do crypto.getRandomValues(numero); while (numero[0] >= 4294000000);
    return String(numero[0] % 1000000).padStart(6, '0');
  }

  function nomeBrowser() {
    if (conContenitori) return 'Firefox';
    return navigator.userAgent.includes('Edg/') ? 'Edge' : 'Chrome';
  }

  async function abbina(codice) {
    const porta = await trovaPorta(ATTESA_APP);
    if (!porta) return { riuscito: false, errore: `${nomeApp()} non risponde: aprilo e riprova.` };
    try {
      const { codice: esito, dati } = await chiama(porta, '/v1/abbina', { nome: nomeBrowser(), codice }, { attesa: ATTESA_ABBINAMENTO });
      if (esito !== 200 || typeof dati?.token !== 'string') return { riuscito: false, errore: String(dati?.errore ?? 'Collegamento non riuscito.') };
      await api.storage.local.set({ token: dati.token });
      return { riuscito: true };
    } catch { return { riuscito: false, errore: 'Il collegamento si è interrotto: riprova.' }; }
  }

  // ---------------------------------------------------------------- Decisione sul singolo download

  function ammesso({ url, pagina, nome, dimensione, privata }, opzioni) {
    if (!opzioni.attiva || (privata && !opzioni.finestrePrivate)) return false;
    if (dimensione !== null && (dimensione === 0 || dimensione < opzioni.dimensioneMinima)) return false;
    if (opzioni.estensioniEscluse.includes(estensioneDi(nome) || estensioneDi(nomeDaUrl(url)))) return false;
    return !sitoEscluso(url, opzioni) && !(pagina && sitoEscluso(pagina, opzioni));
  }

  function componi(voce, { nome, dimensione, pagina, cookie }) {
    const { primo } = voce;
    // Un indirizzo iniziale raggiunto con POST non si puo' rifare da soli.
    const origine = primo?.url && primo.metodo === 'GET' && primo.url !== voce.url ? primo : null;
    return {
      url: voce.url, cookie: cookie || undefined,
      urlOrigine: origine?.url, cookieOrigine: origine?.cookie || undefined,
      referer: /^https?:/.test(voce.referer ?? '') ? voce.referer : undefined,
      userAgent: voce.userAgent ?? navigator.userAgent,
      intestazioni: Object.keys(voce.extra).length ? voce.extra : undefined,
      paginaOrigine: pagina ?? undefined, nomeFile: nome ?? undefined, dimensioneNota: dimensione ?? undefined,
    };
  }

  /** true solo se l'app ha preso in carico il download e il browser puo' lasciarlo. */
  async function proponi(registro, voce, { nome, pagina, privata, scheda = null }) {
    const { dimensione } = voce.risposta;
    if (voce.metodo !== 'GET' || voce.decisa || voce.illeggibile || registro.senzaCredenziali(voce)) return false;
    if (!ammesso({ url: voce.url, pagina, nome, dimensione, privata: privata || voce.privata }, await leggiOpzioni())) return false;

    registro.decidi(voce);
    const cookie = voce.parziale ? await cookiePer(voce.url, scheda).catch(() => undefined) : voce.cookie;
    const esito = await consegna(componi(voce, { nome, dimensione, pagina, cookie }));
    segnala(esito);
    return esito.accettato;
  }

  // ---------------------------------------------------------------- Icona, menu, avvio

  function segnala({ motivo }) {
    const stato = motivo === 'scollegato' ? undefined : { raggiungibile: motivo !== 'assente', collegato: motivo !== 'assente' };
    aggiornaIcona(stato).catch(() => {});
  }

  /** L'icona e' a colori solo quando i download vengono davvero passati all'app. */
  async function aggiornaIcona(noto) {
    const stato = noto ?? await statoApp();
    const { attiva } = await leggiOpzioni();
    const titolo = !stato.raggiungibile ? 'non è aperto, i download restano al browser'
      : !stato.collegato ? 'questo browser non è collegato'
      : !attiva ? 'cattura spenta' : 'collegato';
    const accesa = stato.raggiungibile && stato.collegato && attiva;
    // Percorsi scritti qui e non letti dal manifest: un browser li restituisce relativi, l'altro gia' completi di indirizzo.
    const path = Object.fromEntries([16, 32, 48, 128].map(lato => [lato, `/icone/${accesa ? 'fulmine' : 'spento'}-${lato}.png`]));
    await azione.setIcon({ path });
    await azione.setTitle({ title: `${nomeApp()}: ${titolo}` });
    await azione.setBadgeText({ text: stato.raggiungibile && !stato.collegato ? '!' : '' });
    return stato;
  }

  async function scaricaLink(info, scheda) {
    const url = indirizzo(info.linkUrl);
    if (!url) return;
    const esito = await consegna({
      url, cookie: await cookiePer(url, scheda).catch(() => undefined),
      referer: refererPer(indirizzo(info.frameUrl ?? info.pageUrl), url),
      userAgent: navigator.userAgent, paginaOrigine: indirizzo(info.pageUrl) ?? undefined,
    });
    segnala(esito);
    if (esito.accettato) return;

    // Il file e' stato chiesto: se l'app non lo prende, lo scarica il browser.
    const richiesta = { url };
    if (scheda?.incognito) {
      if (!conContenitori) return; // qui il download finirebbe nella sessione normale
      richiesta.incognito = true;
    } else if (conContenitori && scheda?.cookieStoreId) richiesta.cookieStoreId = scheda.cookieStoreId;
    await api.downloads.download(richiesta);
  }

  let menu = Promise.resolve();
  /** In fila: due avvii ravvicinati creerebbero due volte la stessa voce. */
  function creaMenu() {
    menu = menu.catch(() => {}).then(async () => {
      await api.contextMenus.removeAll();
      api.contextMenus.create({ id: 'scarica', title: `Scarica con ${nomeApp()}`, contexts: ['link'], targetUrlPatterns: FILTRO.urls });
    });
    return menu;
  }

  /** Va chiamata subito all'avvio dello sfondo: un service worker deve registrare gli ascoltatori senza attese. */
  function avviaSfondo() {
    const inSilenzio = promessa => { promessa.catch(() => {}); };
    api.contextMenus.onClicked.addListener((info, scheda) => { if (info.menuItemId === 'scarica') inSilenzio(scaricaLink(info, scheda)); });
    api.runtime.onInstalled.addListener(() => inSilenzio(creaMenu()));
    api.runtime.onStartup.addListener(() => inSilenzio(creaMenu()));
    api.alarms.onAlarm.addListener(() => inSilenzio(aggiornaIcona()));
    api.storage.onChanged.addListener((cambi, area) => { if (area === 'local' && (cambi.token || cambi.opzioni)) inSilenzio(aggiornaIcona()); });
    // Ricreare l'allarme a ogni risveglio lo farebbe ripartire da capo senza mai scattare.
    inSilenzio(api.alarms.get('stato').then(a => a ?? api.alarms.create('stato', { periodInMinutes: 1 })));
    inSilenzio(aggiornaIcona());
  }

  /** Mette il nome dell'app nei testi delle pagine: <span data-testo="Collega a {nome}">. */
  function scriviTesti() {
    for (const elemento of document.querySelectorAll('[data-testo]')) elemento.textContent = elemento.dataset.testo.replaceAll('{nome}', nomeApp());
    document.title = nomeApp();
  }

  return {
    api, FILTRO, PREDEFINITE, Registro, abbina, aggiornaIcona, ammesso, avviaSfondo, componi, consegna, cookiePer, creaMenu, descriviRisposta,
    hostDi, indirizzo, leggiDisposizione, leggiOpzioni, nomeApp, nomeBase, nomeDaUrl, normalizza, normalizzaSito, nuovoCodice, proponi, refererPer,
    riconosci, salvaOpzioni, scaricaLink, scriviTesti, sitoEscluso, statoApp, appartiene,
  };
})();
