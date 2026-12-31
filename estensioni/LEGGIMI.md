# Estensioni del browser

Passano all'app i download avviati nel browser. Se l'app è chiusa, non risponde entro 2 secondi o rifiuta, il download prosegue normalmente nel browser.

## Installazione in Chrome ed Edge

1. Apri `chrome://extensions` (in Edge `edge://extensions`) e attiva **Modalità sviluppatore**.
2. Scegli **Carica estensione non pacchettizzata** e seleziona la cartella `estensioni/chrome`. Non spostarla dopo: il browser la legge da lì.
3. Con l'app aperta, premi l'icona del fulmine e poi il pulsante **Collega**. Si apre una scheda con un codice a 6 cifre.
4. Nella finestra dell'app controlla che il codice sia lo stesso e accetta entro 60 secondi.

L'ID è sempre `ikclihajppejhhdjpipmgijgkmlflfoh`, perché il manifest contiene una chiave pubblica fissa. Chrome, Edge e ogni profilo si collegano separatamente.

## Installazione in Firefox

Serve la versione 140 o successiva. L'estensione è nel [catalogo di Mozilla](https://addons.mozilla.org/firefox/addon/sirc-downloader/): installala da lì e collega l'app come sopra.

Per provare una modifica: `about:debugging#/runtime/this-firefox`, **Carica componente aggiuntivo temporaneo**, `estensioni/firefox/manifest.json`. Dura fino alla chiusura del browser.

Firefox installa in modo permanente solo estensioni firmate. `prepara-pacchetto.ps1 -Versione <numero più alto>` crea in `pacchetti` lo zip da caricare su addons.mozilla.org. Chi distribuisce una propria versione deve usare un altro `id` nel manifest e può scegliere la distribuzione **On your own**, fuori dal catalogo; l'autore invece non deve mai cambiarlo.

## Permessi

| Permesso | A che cosa serve |
|---|---|
| `http://*/*`, `https://*/*` | Un download può partire da qualsiasi sito. Serve anche per parlare con l'app su `127.0.0.1` |
| `webRequest` | Leggere cookie, referer e user agent della richiesta reale: senza, i file protetti da accesso non si scaricherebbero fuori dal browser |
| `webRequestBlocking` (solo Firefox) | Fermare la risposta mentre si chiede all'app, prima che il download nasca |
| `downloads` | Riconoscere un download, annullarlo **solo** dopo il sì dell'app, avviarlo nel browser se l'app non c'è |
| `cookies` | Solo per la voce di menu "Scarica con…": lì la richiesta non è ancora partita e i cookie vanno chiesti al browser |
| `contextMenus` | La voce di menu sui link |
| `storage` | Opzioni e collegamento con l'app |
| `alarms` | Controllare una volta al minuto se l'app è aperta, per il colore dell'icona |

Nessun dato va su internet: le estensioni possono contattare solo `127.0.0.1` (porte 47615-47617), e lo impone anche la regola `connect-src` del manifest. In Firefox l'avviso su "attività di navigazione" e "contenuto dei siti" riguarda indirizzi e cookie passati all'app sullo stesso PC.

## Che cosa resta al browser

- Pagine, immagini, video e PDF mostrati nel browser, e le richieste interne dei siti.
- Moduli inviati (`POST`), `blob:`, `data:`, file creati da altre estensioni.
- Finestre private, salvo l'opzione apposita. La voce di menu invece vale come scelta esplicita.
- File sotto la dimensione minima (1 MB se non cambiata), tipi e siti esclusi nelle opzioni.
- Siti con accesso HTTP (la finestrella nome e password del browser), quando il browser non rivela le credenziali alle estensioni.

## Per chi modifica

- Il nome visibile sta solo in `_locales/it/messages.json`, chiave `nomeApp`.
- `comune.js`, le pagine e `stile.css` sono identici nelle due cartelle; cambiano solo `manifest.json` e `sfondo.js`.
- `key` in `estensioni/chrome/manifest.json` è una chiave **pubblica**. La privata non è mai stata salvata: non serve, perché l'estensione si carica come cartella.
