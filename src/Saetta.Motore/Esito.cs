using System.Net.Http;
using System.Security.Authentication;

namespace Saetta.Motore;

internal enum TipoEsito
{
    Completo,
    /// <summary>Rete assente, connessione caduta o muta: si riprova.</summary>
    Rete,
    /// <summary>429, 503 e simili: si riprova rispettando l'attesa indicata.</summary>
    Occupato,
    /// <summary>401/403/404/410 o pagina HTML al posto del file.</summary>
    Rifiutato,
    /// <summary>Il server offre un file diverso da quello iniziato.</summary>
    Cambiato,
    /// <summary>200 al posto di 206, ma il file e' lo stesso.</summary>
    SenzaRange,
    /// <summary>206 o 416 che non corrispondono a quanto chiesto.</summary>
    Incoerente,
    /// <summary>Un mirror non si puo' ancora confrontare: servono piu' byte.</summary>
    Rimandato,
    /// <summary>Errore del server o del certificato che riprovare non risolve.</summary>
    ErroreServer,
    /// <summary>Errore locale (disco pieno, cartella non scrivibile): ferma il download.</summary>
    Errore,
    /// <summary>Connessione chiusa dal motore stesso per spostare il lavoro.</summary>
    Spostato,
    /// <summary>La sessione va ripetuta subito: sono cambiate le fonti o il modo di scaricare.</summary>
    Ricomincia,
}

internal sealed record Esito(TipoEsito Tipo, string? Messaggio = null, TimeSpan? Attesa = null)
{
    public bool Temporaneo => Tipo is TipoEsito.Rete or TipoEsito.Occupato or TipoEsito.Incoerente or TipoEsito.SenzaRange or TipoEsito.Rimandato;

    /// <summary>
    /// Una strada e' chiusa per sempre, un'altra e' solo temporaneamente ferma: si aspetta per pochi tentativi, poi vale questo esito.
    /// </summary>
    public Esito? SeNonTorna { get; init; }

    /// <summary>Traduce un'eccezione in testo per l'utente. Il testo originale non si usa: puo' contenere indirizzi.</summary>
    public static Esito Da(Exception e) => e switch
    {
        ErroreEsito x => x.Esito,
        ErroreDisco x => new(TipoEsito.Errore, x.Message),
        TimeoutException => new(TipoEsito.Rete, "Il server non risponde."),
        OperationCanceledException => new(TipoEsito.Rete, "Il server non risponde."),
        HttpRequestException { InnerException: AuthenticationException } =>
            new(TipoEsito.ErroreServer, "Il certificato di sicurezza del sito non è valido: connessione rifiutata."),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } =>
            new(TipoEsito.Rete, "Rete assente o indirizzo del server non trovato."),
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } =>
            new(TipoEsito.Rete, "Impossibile collegarsi al server."),
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } =>
            new(TipoEsito.Rete, "Il proxy di sistema non permette la connessione."),
        HttpRequestException or IOException => new(TipoEsito.Rete, "Connessione interrotta."),
        UnauthorizedAccessException => new(TipoEsito.Errore, "Windows non permette di scrivere in questa cartella."),
        _ => new(TipoEsito.Errore, $"Errore imprevisto ({e.GetType().Name})."),
    };
}

internal sealed class ErroreEsito(Esito esito) : Exception(esito.Messaggio)
{
    public Esito Esito { get; } = esito;
}

/// <summary>Errore del disco locale, tenuto distinto dagli IOException di rete.</summary>
internal sealed class ErroreDisco(string messaggio, Exception? causa = null) : Exception(messaggio, causa)
{
    public static ErroreDisco Da(Exception e) => e as ErroreDisco ?? new ErroreDisco((e.HResult & 0xFFFF) switch
    {
        _ when e is UnauthorizedAccessException => "Windows non permette di scrivere in questa cartella.",
        39 or 112 or 1295 => DiscoPieno,
        32 or 33 => "Il file parziale è usato da un altro programma: chiudilo e riprendi.",
        2 or 3 or 15 or 21 or 53 or 55 or 67 or 433 or 1167 => "La cartella di destinazione non è raggiungibile. I byte scaricati non sono stati toccati.",
        223 or 87 => "Il disco di destinazione non accetta file così grandi (FAT32 si ferma a 4 GB).",
        _ => $"Errore del disco (codice {e.HResult & 0xFFFF}).",
    }, e);

    public const string DiscoPieno = "Disco pieno: libera spazio e riprendi. I byte già scaricati sono al sicuro.";
}
