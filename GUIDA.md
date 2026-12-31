# Sirc Downloader: guida

Scarica i file con molte connessioni insieme, riprende da dove era rimasto e prende i download dal browser. Niente servizi, pubblicità o torrent.

## Avvio

**Con l'installer:** aprilo, premi **Installa** e il programma parte. Lo ritrovi nel menu Start. Si toglie dalle impostazioni di Windows, in **App installate**: l'elenco dei download resta, a meno che tu chieda di eliminarlo. I file scaricati non vengono mai toccati.

**Senza installer:** apri `app\Downloader.exe`. Per toglierlo basta cancellare la cartella, dopo aver spento **Avvia con Windows** nelle impostazioni se l'avevi acceso.

In entrambi i casi elenco dei download e impostazioni stanno nella cartella `dati`, accanto al programma.

Chiudendo la finestra il programma resta nell'area di notifica, vicino all'orologio. Per uscire del tutto: clic destro sull'icona, **Esci**.

## Aggiornare

Premi **?** in alto a destra (o F1): vedi la versione installata, l'ultima disponibile e le novità. **Aggiorna adesso** scarica la versione nuova, ne controlla la firma, la installa e riapre il programma. I download in corso ripartono da dove erano. Se la versione nuova non si avvia, torna quella di prima.

Dopo un aggiornamento, se le novità parlano dell'estensione, ricaricala: in Chrome o Edge con la freccia circolare nella pagina delle estensioni.

## Collegare Chrome o Edge

1. Apri `chrome://extensions` (in Edge `edge://extensions`) e attiva **Modalità sviluppatore**.
2. Premi **Carica estensione non pacchettizzata** e scegli la cartella `estensioni\chrome`, che sta nella cartella del programma o del progetto. Con l'installer è `%LOCALAPPDATA%\Programs\Sirc Downloader\estensioni\chrome`: incolla questo indirizzo nella finestra di scelta. Poi non spostarla.
3. Con il programma aperto, premi l'icona del fulmine e **Collega**.
4. Controlla che il codice di 6 cifre sia lo stesso nelle due finestre e accetta.

Da quel momento i download sopra 1 MB passano al programma. Se il programma è chiuso, li scarica il browser come sempre.

## Collegare Firefox

Serve la versione 140 o successiva.

**Per provarla subito** (dura fino alla chiusura del browser):

1. Apri `about:debugging#/runtime/this-firefox`.
2. Premi **Carica componente aggiuntivo temporaneo** e scegli `estensioni\firefox\manifest.json`.
3. Collega come in Chrome, dal punto 3.

**Per installarla in modo permanente** bisogna farla firmare da Mozilla. È gratis e l'estensione non viene pubblicata nel catalogo:

1. In PowerShell 7 (`pwsh`), dalla cartella del progetto, esegui `.\prepara-pacchetto.ps1`. In Windows PowerShell gli script sono disattivati. Crea uno zip in `pacchetti`.
2. Accedi ad addons.mozilla.org con un tuo account, apri il **Developer Hub** e scegli **Submit a New Add-on**.
3. Scegli **On your own**, cioè distribuzione per conto proprio, e carica lo zip.
4. Quando è pronto scarica il file `.xpi` e aprilo con Firefox.

Mozilla riceve il codice dell'estensione e l'email dell'account. Il file firmato non scade, quindi conservalo. Va firmato di nuovo solo se cambi l'estensione o il nome dell'app, con un numero più alto: `.\prepara-pacchetto.ps1 -Versione 1.1.1`.

## Ripresa dei download

- **Uscita, crash, riavvio del PC**: alla riapertura del programma i download in corso ripartono da soli da dove erano. Quelli in pausa aspettano che premi **Avvia**. Un'interruzione brusca fa riscaricare al massimo circa 2 secondi di dati.
- **Link scaduto**: il programma prova prima a rinnovarlo da sé. Se non basta, premi **Rinnova link**: riapri la pagina e premi di nuovo il download, oppure incolla il link nuovo. Prima di continuare confronta il file con i pezzi già scaricati.
- **Download lasciato a metà da un altro programma**: **Importa parziale**, per file `.crdownload` o `.part`.
- **Server che non permette la ripresa**: il programma te lo segnala. Dopo un'interruzione deve rileggere il file dall'inizio.

## Mirror

Un mirror è un altro sito con lo stesso file. Puoi incollarne più d'uno in **Aggiungi**, o aggiungerli a download iniziato con **Aggiungi mirror**. Il programma controlla che dimensione e campioni coincidano, poi scarica da tutti insieme. Se un sito cade, continua con gli altri. Se il link principale non risponde già all'inizio, servono due mirror uguali tra loro: di uno solo non può sapere se è il file giusto, quindi aspetta e te lo dice. Se ti fidi, incollalo in **Rinnova link**. Usa anche i mirror che il sito stesso dichiara, ma non ne cerca in giro per il web.

## Quante connessioni

Quelle predefinite sono 16, il massimo è 256. Aumentarle serve solo se il sito limita la velocità di ogni connessione. Molti server ne rifiutano troppe: in quel caso il programma scende da solo.

## Cambiare il nome

1. Scrivi il nome nuovo in `nome-app.txt`.
2. Esci dal programma ed esegui `.\compila.ps1` in PowerShell 7.
3. Ricarica l'estensione in Chrome o Edge. Quella di Firefox va firmata di nuovo.

Download, impostazioni e collegamenti restano.

## Pubblicare una versione nuova

Solo per l'autore del progetto.

1. Aumenta `<Version>` in `src\Directory.Build.props`.
2. In PowerShell 7 esegui `.\crea-rilascio.ps1`. Crea installer e firma in `rilascio\<versione>`, e non pubblica nulla.
3. Su GitHub crea un rilascio con etichetta `v1.2.0` (il numero della versione), scrivi le novità e allega **tutti e due** i file.

La prima volta lo script crea la chiave di firma in `chiavi`. Fanne subito una copia su una chiavetta con `.\crea-rilascio.ps1 -CopiaChiave F:\chiave-sirc`: chiede una password e la protegge. **Non pubblicarla e non perderla:** senza, chi ha già il programma non può più aggiornarlo con il pulsante.

## Limiti da conoscere

- **Mirror e file importati si controllano a campioni.** Un file quasi identico, diverso solo in un punto lontano dai campioni, può sfuggire e rovinare il risultato. Se il sito pubblica l'impronta (SHA-256, MD5…), incollala in **Avanzate**: alla fine il file viene controllato per intero.
- Niente torrent, video in streaming (HLS, DASH) o contenuti protetti.
- I moduli inviati (`POST`) e i file creati dalla pagina restano al browser.

## Cartelle

| Cartella | Contenuto |
|---|---|
| `app` | Il programma pronto e i tuoi dati (`app\dati`) |
| `estensioni` | Le estensioni dei browser |
| `src` | Il codice, con le prove automatiche in `Saetta.Collaudo` |
| `docs` | Architettura e immagini |
| `strumenti` | Il compilatore .NET, circa 790 MB. Serve solo a ricompilare: `app` funziona senza |

«Saetta» è il nome interno del codice: non compare nel programma e non va cambiato.
