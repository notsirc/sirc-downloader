# Sirc Downloader: architettura

> Il nome visibile sta solo in `nome-app.txt`. "Saetta" è il nome in codice usato nei sorgenti: l'utente non lo vede mai. Per cambiare nome si modifica quel file e si rilancia `compila.ps1`.

Download manager personale per Windows 11. Scarica file HTTP/HTTPS con più connessioni, riprende quasi sempre, cattura i download dal browser. Niente pubblicità, telemetria, account o pacchetti di terzi.

## Cartelle

| Percorso | Contenuto |
|---|---|
| `src/Saetta.Contratti` | Modelli e interfacce comuni (`IMotore`, `IPonte`) e cifratura DPAPI |
| `src/Saetta.Motore` | Motore di download: classe `MotoreDownload : IMotore` |
| `src/Saetta.Ponte` | Server locale per le estensioni: classe `PonteLocale : IPonte` |
| `src/Saetta.App` | Interfaccia WPF in italiano e in inglese, eseguibile `Downloader.exe` (nome fisso, così collegamenti e avvio automatico non si rompono) |
| `src/Saetta.Collaudo` | Server che simula guasti e prove automatiche (programma console) |
| `estensioni/chrome` | Estensione Manifest V3 per Chrome ed Edge |
| `estensioni/firefox` | Estensione Manifest V2 per Firefox |
| `src/Saetta.Installatore` | Installer e disinstallatore, con le loro prove (`prove.ps1`) |
| `strumenti/dotnet` | SDK .NET 10 locale, facoltativo e non versionato: senza, si usa quello installato nel PC |
| `app` | Programma pronto all'uso; i suoi dati stanno in `app/dati`. Non versionato |

Costruttori pubblici concordati:

- `new MotoreDownload(string cartellaDati)`
- `new PonteLocale(string cartellaDati, int primaPorta = 47615)`

## Dati su disco

Tutto in `cartellaDati` (per l'app: `dati` accanto all'eseguibile), così il programma è portatile:

- `impostazioni.json`
- `download/<id>.json` e `download/<id>.json.bak`: stato di ogni download, con checksum. Cookie, intestazioni e URL completi sono cifrati con `Protezione`.
- `interfaccia.json`: cartelle recenti, posizione della finestra, aspetto, lingua e scelte della scheda Energia.
- `browser.json`: browser collegati; del token si salva solo l'hash SHA-256.
- `registro.log`: registro ruotato, massimo 1 MB. **Mai** cookie, token, intestazioni o query string degli URL.

Il parziale sta nella cartella di destinazione come `<nome>.incompleto` (sparse, `Marchio.EstensioneParziale`) e viene rinominato alla fine.

## Regole del motore

1. **Mai perdere byte.** Un parziale si butta solo se l'utente rimuove il download o sceglie "Ricomincia". Nessun errore del server lo tronca.
2. **Ordine di scrittura:** dati, flush su disco, poi stato (file temporaneo, flush, rename con sostituzione, copia `.bak`). Lo stato non dichiara mai byte non ancora scritti.
3. **Sonda:** `GET` con `Range: bytes=0-0`. Conta la risposta `206` con `Content-Range` valido, non `Accept-Ranges`.
4. **Ogni `206` va controllato:** inizio, fine e totale devono coincidere con l'atteso. `If-Range` solo con ETag forte, altrimenti con `Last-Modified`.
5. **`200` al posto di `206`:** se il file è lo stesso si rilegge da zero scartando i byte già presenti (una connessione). Se è cambiato: `FileCambiato`.
6. **`401/403/404/410`, o HTML al posto del file:** prima si riprova da `UrlOrigine` (e dall'indirizzo iniziale), poi `LinkScaduto`. Se altre connessioni stanno funzionando è un limite di connessioni, non un link scaduto.
7. **`429/503` o connessioni aggiuntive rifiutate:** si rispetta `Retry-After`, si dimezzano le connessioni e si risale una alla volta.
8. **Rete assente:** `InAttesa`, con tentativi senza limite e attesa crescente fino a 60 secondi.
9. **Segmentazione dinamica:** la connessione libera prende metà del segmento con più tempo residuo; minimo 1 MiB, ridotto per file piccoli.
10. **HTTP/1.1 esatto** e `Accept-Encoding: identity`, così ogni segmento ha davvero la sua connessione.
11. **Cookie e intestazioni** vanno solo all'host a cui appartengono, anche dopo un reindirizzamento. I certificati TLS si controllano sempre.
12. **Nomi file** ripuliti da percorsi, caratteri vietati, nomi riservati di Windows. Mai sovrascrivere: `nome (1).ext`.
13. A fine download si scrive `Zone.Identifier` con `ZoneId=3`, senza URL, così SmartScreen continua a controllare.

### Mirror (più siti con lo stesso file)

- Le fonti arrivano da `RichiestaDownload.Specchi`, da `AggiungiSpecchioAsync` e, se `CercaSpecchi` è attivo, dalle intestazioni `Link: <...>; rel=duplicate` del server (RFC 6249), al massimo 10.
- **Prima si verifica, poi si usa:** stessa dimensione e almeno 4 campioni da 64 KB identici, presi in punti casuali più inizio e fine, confrontati con byte già su disco o con la fonte principale. Una fonte diversa non fornisce nemmeno un byte.
- **Link principale che non risponde già all'inizio, con zero byte su disco:** servono due mirror indicati dall'utente che coincidano tra loro. Uno da solo non basta, perché non c'è nulla con cui confrontarlo: si aspetta il link principale, e l'utente può sceglierlo da «Rinnova link».
- Ogni fonte ha i propri validatori (`ETag`, `Last-Modified`), limiti di connessioni, errori e velocità. Cookie, referer e intestazioni della fonte principale non vanno mai ai mirror.
- Le connessioni si dividono tra le fonti pronte, favorendo le più veloci. Con furto di lavoro anche tra fonti diverse.
- Se la fonte principale cade o scade, si continua dai mirror. `LinkScaduto` solo quando nessuna fonte funziona.
- Il motore non cerca mirror sul web e non invia a nessuno il nome dei file scaricati.

## Protocollo tra estensione e app

Server HTTP solo su `127.0.0.1`, prima porta libera tra 47615, 47616 e 47617. L'estensione prova le tre porte in ordine. Un tentativo fallito o lento non deve mai far perdere il download: continua il browser.

Regole comuni, controllate prima di leggere il corpo:

- Solo `POST` con `Content-Type: application/json` e `X-Saetta: 1` (più `OPTIONS` per il preflight). Corpo massimo 256 KB, tempo massimo 5 secondi per riceverlo.
- `Host` deve essere `127.0.0.1:<porta>` o `localhost:<porta>` (difesa da DNS rebinding).
- `Origin`, se presente, deve iniziare con `chrome-extension://` o `moz-extension://`. Qualsiasi altro valore, `null` compreso: `403`. Le intestazioni CORS si danno solo a queste origini.
- Per `/v1/abbina` l'`Origin` è obbligatorio. Il token vale solo per l'origine che lo ha ottenuto.
- Risposte sempre JSON. Errori: `{"errore":"testo"}`, nella lingua del programma (`PonteLocale.Traduci`), perché l'estensione li mostra così come arrivano.

| Percorso | Token | Richiesta | Risposta |
|---|---|---|---|
| `/v1/stato` | facoltativo | `{}` | `{"app":"Saetta","nome":"<Marchio.Nome>","versione":"1.3.1","collegato":true}`; `app` è fisso, `nome` è quello da mostrare |
| `/v1/abbina` | no | `{"nome":"Chrome","codice":"123456"}` | `200 {"token":"..."}` se l'utente accetta, altrimenti `403`. Attesa fino a 60 s, una richiesta alla volta (`429`). |
| `/v1/scarica` | `Authorization: Bearer <token>` | vedi sotto | `{"accettato":true}` o `{"accettato":false}`; `401` se il token non vale più |

Il codice a 6 cifre lo genera l'estensione e lo mostra; l'app mostra lo stesso codice e chiede "Collegare questo browser?".

Corpo di `/v1/scarica` (solo `url` è obbligatorio, i nomi seguono `RichiestaDownload`):

```json
{
  "url": "https://...", "cookie": "a=1; b=2",
  "urlOrigine": "https://...", "cookieOrigine": "c=3",
  "referer": "https://...", "userAgent": "...",
  "intestazioni": {"Authorization": "..."},
  "paginaOrigine": "https://...",
  "nomeFile": "file.zip", "dimensioneNota": 123
}
```

L'estensione cattura solo `GET` http/https andati a buon fine. `POST`, `blob:` e `data:` restano al browser.

### Rinnovo di un link scaduto

L'utente preme "Rinnova link": l'app apre la pagina di origine nel browser predefinito e si mette in attesa. Il download successivo che arriva dal ponte, se ha nome o dimensione compatibile, passa a `SostituisciLinkAsync` invece di creare una voce nuova.

## Lingua

I testi si scrivono in italiano nel codice, e l'italiano è anche la chiave: `T("Aggiungi")`, `T($"Togliere «{nome}» dall'elenco?")`, in XAML `{l:T 'Aggiungi'}`. Le traduzioni stanno in `src/Saetta.App/Risorse/inglese.txt`, che si legge solo quando il programma è in inglese: in italiano non costa nulla.

- **Scelta:** italiano se Windows è in italiano, altrimenti inglese, oppure quella delle impostazioni. Cambiandola le finestre si ricreano senza riavviare. Numeri e date usano sempre `Lingua.Cultura`.
- **Motore e ponte non si traducono.** I loro messaggi finiscono nei file di stato, che devono restare uguali in ogni lingua. Si traducono solo quando si mostrano, con `Lingua.Messaggio`, usando la parte `[motore]` del dizionario. Chi aggiunge o cambia un messaggio aggiorna anche quella.
- **Testo senza traduzione:** resta in italiano, non si rompe nulla. Le prove `19-testi-…` del collaudo leggono i sorgenti e falliscono se manca l'inglese di un testo o di un messaggio del motore, se una frase non passa da `T(...)` o se un tasto di scelta rapida inglese si ripete nella stessa finestra. In più `--cattura` nella versione di prova elenca quelli mancanti in `senza-traduzione.txt` e quelli tagliati in `testi-tagliati.txt`.
- **Attenzione:** in `T($"...")` una parte variabile che è una `const` viene fusa dal compilatore con la frase, e la chiave non si trova più. Non si usano nemmeno formati come `{n:0.0}`.
- **Installer:** stesso `Lingua.cs`, con un dizionario suo. Segue Windows; il programma, quando si aggiorna, gli passa la propria lingua con `/lingua:it` o `/lingua:en`.
- **Novità nella finestra ?:** se le note del rilascio hanno le parti `## Italiano` e `## English`, si mostra solo quella giusta.

## PC sveglio

`Veglia` chiede a Windows di non sospendere il PC (`PowerSetRequest`, solo sistema: lo schermo può spegnersi) finché un download è al lavoro. La richiesta muore con il processo, quindi un crash non lascia il PC sveglio. Con «Anche nelle attese lunghe» spenta la si lascia dopo 10 minuti senza dati.

## Barra delle applicazioni

`FinestraPrincipale.AggiornaBarra` mostra la percentuale complessiva (`TaskbarItemInfo`, creato solo quando serve). Rosso quando un download si ferma e serve l'utente, finché non guarda la finestra (`Regia.ServeUtente` e `Visto()`).

## Aggiornamenti

- `github.txt` contiene `utente/progetto`: da lì vengono autore, pagina e indirizzo degli aggiornamenti. `chiave-pubblica.txt` è la chiave che verifica le firme. Se manca uno dei due, la finestra **?** dice che il programma non è pubblicato.
- `Aggiornamenti` legge `api.github.com/repos/<utente/progetto>/releases/latest` solo quando si apre la finestra **?**. Non invia nulla del PC: l'unica intestazione è `User-Agent: Downloader`.
- Un rilascio contiene `Installa-<nome>-<versione>.exe` e lo stesso nome con `.firma` (ECDSA P-256 su SHA-256, in Base64). Firma sbagliata, o versione scritta nel file diversa da quella annunciata: il file si cancella e non si avvia.
- La chiave privata sta in `chiavi/`, cifrata con DPAPI e ignorata da git. La crea e la usa solo `crea-rilascio.ps1`.

## Installer

Un solo eseguibile per .NET Framework 4, presente in ogni Windows 10 e 11, con dentro il programma e il runtime .NET (cartella `runtime`, cercata per prima da `Downloader.exe`). `Disinstalla.exe` è lo stesso codice senza contenuto.

1. Controlla l'impronta del contenuto, lo estrae in `.nuovo` e prova `Downloader.exe --controllo`. Finora non ha toccato nulla.
2. Fa chiudere il programma con `Downloader.exe --esci`, che mette al sicuro i download. Non lo termina mai di forza.
3. Sposta i file vecchi in `.precedente` e i nuovi al loro posto. Un errore, o un'interruzione ritrovata la volta dopo, rimette quelli vecchi.
4. Riapre il programma. Se cade nei primi 8 secondi con un errore, torna la versione di prima.

Si toccano solo i nomi scritti in `file-installati.txt`. `dati` non può farne parte.

## Memoria

Vicino all'orologio il programma deve pesare poco: circa 20 MB privati se non si apre mai la finestra, sotto i 40 dopo l'uso. La RAM occupata davvero (il working set, librerie condivise comprese) scende a 10-15 MB a riposo. Con l'estensione del browser collegata risale piano fino a 30-40: ogni minuto chiede `/v1/stato`, e Windows rimette in RAM le parti di .NET che servono per rispondere. Non è una perdita: la salita rallenta da sola e la parte solo del programma resta intorno a 10 MB.

- **Le finestre le disegna il processore** (`RenderMode.SoftwareOnly`, deciso in `App` prima di ogni finestra). La scheda grafica costa circa 60 MB che Windows non restituisce fino alla chiusura del programma, e durante un download il processore lavora lo stesso. Si può accendere nelle impostazioni (`UsaSchedaGrafica`).
- **`Regia.Finestra` è `null` quando la finestra è chiusa.** Si crea in `MostraFinestra()` e si distrugge alla chiusura: chi vive più a lungo di lei non deve tenerne un riferimento o un evento. Filtro, selezione e colonne passano da `FinestraPrincipale.Aspetto`. Le finestre legate a lei, come un rinnovo in attesa, si staccano prima e restano aperte.
- **Ridotta a icona la finestra vale come chiusa:** l'elenco si aggiorna una volta al secondo invece di sette, e appena si riapre fa subito un passaggio.
- **`Riposo`** restituisce la memoria a Windows una volta sola, dopo 30 secondi senza download al lavoro e senza finestre sullo schermo. Mai mentre arrivano dati. Un download `InAttesa` non conta come al lavoro: in un'attesa lunga la memoria si restituisce una volta, non a ogni tentativo. Dopo la raccolta lascia andare anche le pagine ferme (`EmptyWorkingSet`), quasi tutte librerie di .NET e WPF: il working set scende da circa 117 a 11 MB, la memoria privata no. Se intanto un download è ripartito, non le tocca.
- **I buffer di rete** stanno in una riserva comune ai download attivi (`Nucleo.PrendiBuffer`), che sparisce con l'ultimo di loro.

## Compilazione

```powershell
.\compila.ps1                              # programma in .\app
.\compila.ps1 -Prove                       # prima esegue le prove del motore e del ponte
.\src\Saetta.Installatore\prove.ps1        # prove dell'installer, con un programma finto
.\crea-rilascio.ps1                        # installer firmato in .\rilascio
```

Le prove compilano in cartelle separate con `--artifacts-path`, per non bloccarsi a vicenda.
