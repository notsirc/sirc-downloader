'use strict';

(async () => {
  const { api } = Ponte;
  const trova = id => document.getElementById(id);
  Ponte.scriviTesti();

  const [scheda] = await api.tabs.query({ active: true, currentWindow: true });
  const url = Ponte.indirizzo(scheda?.url);
  const sito = url && Ponte.normalizzaSito(url);

  function mostra(opzioni) {
    trova('attiva').checked = opzioni.attiva;
    trova('sito').textContent = sito || 'Non disponibile in questa pagina';
    trova('catturaSito').checked = Boolean(sito) && !Ponte.sitoEscluso(url, opzioni);
    trova('catturaSito').disabled = !sito || !opzioni.attiva;
  }
  mostra(await Ponte.leggiOpzioni());

  trova('attiva').addEventListener('change', async evento => mostra(await Ponte.salvaOpzioni({ attiva: evento.target.checked })));

  trova('catturaSito').addEventListener('change', async evento => {
    const { sitiEsclusi } = await Ponte.leggiOpzioni();
    // Per riattivare il sito va tolta anche l'eventuale esclusione del dominio che lo contiene.
    const altri = sitiEsclusi.filter(s => !Ponte.appartiene(sito, s));
    mostra(await Ponte.salvaOpzioni({ sitiEsclusi: evento.target.checked ? altri : [...altri, sito] }));
  });

  // Il codice sta in una scheda a parte: il popup si chiude appena si passa alla finestra dell'app, e il collegamento cadrebbe.
  trova('collega').addEventListener('click', async () => {
    await api.tabs.create({ url: api.runtime.getURL('collega.html') });
    window.close();
  });
  trova('opzioni').addEventListener('click', async () => { await api.runtime.openOptionsPage(); window.close(); });

  const { raggiungibile, collegato, versione } = await Ponte.aggiornaIcona();
  const stato = trova('stato');
  stato.textContent = !raggiungibile ? 'App non aperta: i download restano al browser.'
    : collegato ? `Collegato (versione ${versione}).` : 'App aperta, ma questo browser non è collegato.';
  stato.dataset.esito = raggiungibile && collegato ? 'bene' : 'attenzione';
  trova('collega').hidden = !raggiungibile || collegato;
})();
