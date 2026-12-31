namespace Saetta.Contratti;

/// <summary>
/// Motore di download. Tutti i metodi sono sicuri da qualunque thread.
/// Gli eventi arrivano da thread del pool: chi disegna deve passare dal proprio Dispatcher.
/// </summary>
public interface IMotore : IAsyncDisposable
{
    /// <summary>Fotografia nuova di un download: a ogni cambio di stato e, durante il trasferimento, al massimo 4 volte al secondo.</summary>
    event Action<VoceDownload>? Cambiato;
    event Action<Guid>? Rimosso;

    Impostazioni Impostazioni { get; }
    Task SalvaImpostazioniAsync(Impostazioni nuove);

    /// <summary>
    /// Carica elenco e impostazioni dalla cartella dati. I download interrotti da un crash o da un riavvio
    /// ripartono da soli; quelli in pausa restano in pausa.
    /// </summary>
    Task CaricaAsync(CancellationToken ct = default);

    IReadOnlyList<VoceDownload> Elenco();
    VoceDownload? Trova(Guid id);

    /// <summary>Interroga il server senza scaricare (pulsante "Domanda").</summary>
    Task<InfoLink> InterrogaAsync(RichiestaDownload richiesta, CancellationToken ct = default);

    /// <summary>Lancia ArgumentException con testo in italiano se l'indirizzo non e' http/https valido.</summary>
    Task<Guid> AggiungiAsync(RichiestaDownload richiesta);
    Task AvviaAsync(Guid id);
    /// <summary>Al ritorno i dati e lo stato sono al sicuro su disco.</summary>
    Task PausaAsync(Guid id);
    /// <summary><paramref name="eliminaFile"/> riguarda il file finito; il parziale di un download incompleto viene sempre tolto.</summary>
    Task RimuoviAsync(Guid id, bool eliminaFile);
    /// <summary>Butta i byte scaricati e riparte da zero. Solo su richiesta esplicita dell'utente.</summary>
    Task RicominciaAsync(Guid id);

    /// <summary>
    /// Sostituisce il link mantenendo i byte presenti. Prima confronta dimensione e campioni gia' scaricati.
    /// Se accettato, il download riparte. <paramref name="forza"/> salta solo l'esito NonVerificabile.
    /// </summary>
    Task<EsitoNuovoLink> SostituisciLinkAsync(Guid id, RichiestaDownload nuovo, bool forza = false, CancellationToken ct = default);

    /// <summary>
    /// Continua un parziale lasciato da un altro programma (.crdownload, .part...). Lavora su una COPIA, l'originale non viene toccato.
    /// Ogni blocco si confronta con il server a campioni (inizio e fine) e si riscarica se manca o non combacia.
    /// Un guasto piccolo in mezzo a un blocco puo' sfuggire: solo l'impronta attesa da' la certezza. Senza impronta
    /// il download finito porta in Messaggio un avviso, mai un Completato silenzioso.
    /// </summary>
    Task<Guid> ImportaParzialeAsync(string percorsoParziale, RichiestaDownload richiesta, CancellationToken ct = default);

    Task CambiaLimiteAsync(Guid id, long? bytesAlSecondo);

    /// <summary>
    /// Aggiunge un mirror, anche a download in corso, e lo verifica. Al ritorno Stato dice se e' stato accettato;
    /// una fonte diversa o irraggiungibile non tocca il download. Lancia ArgumentException se l'indirizzo non e' http/https valido.
    /// </summary>
    Task<FonteVisibile> AggiungiSpecchioAsync(Guid id, string url, CancellationToken ct = default);
    Task RimuoviSpecchioAsync(Guid id, string url);
}

/// <summary>Richiesta arrivata dall'estensione del browser.</summary>
public sealed record DownloadDalBrowser(string Browser, RichiestaDownload Richiesta);

/// <summary>Browser collegato, senza il suo token.</summary>
public sealed record BrowserCollegato(string Id, string Nome, DateTimeOffset CollegatoIl);

/// <summary>Server locale che riceve i download dalle estensioni. Protocollo in docs/ARCHITETTURA.md.</summary>
public interface IPonte : IAsyncDisposable
{
    /// <summary>Porta effettiva, 0 se fermo.</summary>
    int Porta { get; }
    /// <summary>Lancia IOException con testo in italiano se tutte le porte sono occupate.</summary>
    Task AvviaAsync(CancellationToken ct = default);
    IReadOnlyList<BrowserCollegato> Collegati();
    Task ScollegaAsync(string id);

    /// <summary>
    /// Decide se collegare un browser: riceve nome e codice a 6 cifre mostrato anche dall'estensione.
    /// Il ponte annulla il token dopo 60 secondi. Se null, ogni richiesta viene rifiutata.
    /// </summary>
    Func<string, string, CancellationToken, Task<bool>>? ChiediCollegamento { get; set; }

    /// <summary>
    /// Prende in carico un download. true = ci pensa l'app e il browser annulla il suo; false = continua il browser.
    /// Deve rispondere subito: le finestre di conferma si aprono dopo la risposta.
    /// </summary>
    Func<DownloadDalBrowser, Task<bool>>? RiceviDownload { get; set; }
}
