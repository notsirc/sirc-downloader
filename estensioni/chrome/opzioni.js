'use strict';

(async () => {
  const trova = id => document.getElementById(id);
  const MB = 1024 * 1024;
  Ponte.scriviTesti();

  function mostra(opzioni) {
    trova('minimo').value = Number((opzioni.dimensioneMinima / MB).toFixed(3));
    trova('estensioni').value = opzioni.estensioniEscluse.join(', ');
    trova('siti').value = opzioni.sitiEsclusi.join('\n');
    trova('private').checked = opzioni.finestrePrivate;
  }
  mostra(await Ponte.leggiOpzioni());

  trova('modulo').addEventListener('submit', async evento => {
    evento.preventDefault();
    // Si rimostra cio' che e' stato salvato davvero: le voci non valide spariscono sotto gli occhi dell'utente.
    mostra(await Ponte.salvaOpzioni({
      dimensioneMinima: trova('minimo').valueAsNumber * MB,
      estensioniEscluse: trova('estensioni').value.split(/[\s,;]+/),
      sitiEsclusi: trova('siti').value.split(/[\s,;]+/),
      finestrePrivate: trova('private').checked,
    }));
    trova('esito').textContent = 'Salvato.';
    trova('esito').dataset.esito = 'bene';
  });
  trova('modulo').addEventListener('input', () => { trova('esito').textContent = ''; });
})();
