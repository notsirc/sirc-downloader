# Sirc Downloader

[Read in English](README.md)

**Creato da [notsirc](https://github.com/notsirc).** Se usi o ridistribuisci questi file, la citazione va conservata: vedi [Licenza e citazione](#licenza-e-citazione).

Un download manager per Windows che fa una cosa sola: scaricare file HTTP e HTTPS in fretta e senza perderli per strada. Usa molte connessioni insieme, riprende da dove era rimasto e prende i download dal browser. Niente pubblicità, account, telemetria o torrent.

![La finestra principale durante un download con 16 connessioni e tre fonti](docs/immagini/principale-scuro.png)

## Che cosa fa

- **Download paralleli:** 16 connessioni per file, fino a 256. Quando una finisce, aiuta quelle rimaste indietro.
- **Ripresa:** dopo un'uscita, un crash, un riavvio o una caduta di rete riparte da dove era. Un'interruzione brusca fa riscaricare al massimo circa 2 secondi di dati.
- **Link scaduti:** riapri la pagina, premi di nuovo il download e il programma continua il file già iniziato, dopo aver controllato che sia lo stesso.
- **Mirror:** scarica lo stesso file da più siti insieme, e continua se uno cade.
- **Estensioni** per Chrome, Edge e Firefox: i download del browser passano al programma. Se è chiuso, li scarica il browser come sempre.
- **Importa** i file `.crdownload` e `.part` lasciati a metà da altri programmi.
- **Tiene sveglio il PC** finché scarica, poi lo lascia sospendere. Si può spegnere.
- **In italiano e in inglese**, secondo la lingua di Windows. Le estensioni dei browser per ora sono solo in italiano.

## Installazione

Serve Windows 11 a 64 bit. Dovrebbe funzionare anche su Windows 10, ma non è stato provato. Scarica `Installa-Sirc-Downloader-….exe` dalla pagina [Releases](https://github.com/notsirc/sirc-downloader/releases) e aprilo. Si installa solo per il tuo utente, senza permessi di amministratore.

L'installer non ha un certificato a pagamento, quindi Windows può mostrare «PC protetto da Windows»: premi **Ulteriori informazioni**, poi **Esegui comunque**. Prima puoi confrontare l'impronta SHA-256 con quella scritta nella pagina del rilascio:

```powershell
Get-FileHash .\Installa-Sirc-Downloader-1.3.1.exe
```

Poi collega il browser: i passi sono nella [guida](GUIDA.md).

## Aggiornamenti

Il pulsante **?** in alto a destra mostra la versione installata e l'ultima disponibile, e permette di aggiornare. Il programma contatta GitHub solo quando apri quella finestra. Installa un aggiornamento solo se la sua firma è valida; se la versione nuova non parte, rimette quella di prima.

## Privacy

Il programma non raccoglie e non invia dati. Le estensioni parlano solo con il programma, sullo stesso PC. Cookie e indirizzi completi dei download sono salvati cifrati con la protezione di Windows del tuo utente.

## Compilare dai sorgenti

Servono l'[SDK di .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) e PowerShell 7. Non si scaricano altri pacchetti.

```powershell
.\compila.ps1
```

Il programma pronto è in `app`. Come è fatto dentro: [docs/ARCHITETTURA.md](docs/ARCHITETTURA.md). Permessi delle estensioni: [estensioni/LEGGIMI.md](estensioni/LEGGIMI.md).

## Licenza e citazione

Copyright © 2026 notsirc. Software libero con licenza [GNU GPL versione 3](LICENSE), senza alcuna garanzia, con un termine aggiuntivo previsto dalla sezione 7(b) e scritto in [NOTICE.md](NOTICE.md).

Puoi usarlo, modificarlo e ridistribuirlo. Se distribuisci il programma, una sua parte o una versione modificata, devi:

- **citare notsirc** nel README, con il link a questo progetto;
- lasciare la stessa citazione nella finestra **?** del programma;
- rendere disponibile il codice sorgente con la stessa licenza e dire che cosa hai cambiato.

Se ne parli o lo proponi su una pagina web, metti per favore la stessa citazione anche lì:

```markdown
Basato su [Sirc Downloader](https://github.com/notsirc/sirc-downloader) di notsirc
```

---

Made in Italy with ❤️ 🇮🇹
