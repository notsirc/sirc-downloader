'use strict';

(() => {
  const trova = id => document.getElementById(id);
  Ponte.scriviTesti();

  async function collega() {
    const codice = Ponte.nuovoCodice();
    trova('riprova').hidden = true;
    trova('codice').textContent = `${codice.slice(0, 3)} ${codice.slice(3)}`;
    delete trova('esito').dataset.esito;

    const fine = Date.now() + 60000;
    const conta = () => { trova('esito').textContent = `In attesa della tua conferma: ${Math.max(0, Math.ceil((fine - Date.now()) / 1000))} secondi.`; };
    conta();
    const orologio = setInterval(conta, 1000);
    const { riuscito, errore } = await Ponte.abbina(codice);
    clearInterval(orologio);

    trova('esito').textContent = riuscito ? 'Collegato. Puoi chiudere questa scheda.' : errore;
    trova('esito').dataset.esito = riuscito ? 'bene' : 'attenzione';
    trova('riprova').hidden = riuscito;
    if (!riuscito) trova('codice').textContent = '– – –';
    await Ponte.aggiornaIcona();
  }

  trova('riprova').addEventListener('click', collega);
  collega();
})();
