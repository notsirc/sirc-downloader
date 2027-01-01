using System.Text.Json.Serialization;

namespace Saetta.Motore;

internal enum Confronto { Uguali, Diversi, Ignoto }

/// <summary>Che cosa si sa del file su una fonte. Si conserva: rifare la catena a ogni segmento brucerebbe i link monouso.</summary>
internal sealed record Risoluzione
{
    /// <summary>Indirizzo finale, dopo i reindirizzamenti. Spesso e' un link firmato che scade.</summary>
    public required Uri Url { get; init; }
    public long? Dimensione { get; init; }
    public bool Range { get; init; }
    public string? ETag { get; init; }
    public string? Modificato { get; init; }
    public string? Mime { get; init; }

    [JsonIgnore] public string? Disposizione { get; init; }
    [JsonIgnore] public IReadOnlyList<Uri> Duplicati { get; init; } = [];
    [JsonIgnore] public long OttenutaA { get; init; } = Environment.TickCount64;

    /// <summary>Valore di If-Range: ETag forte, altrimenti la data.</summary>
    [JsonIgnore] public string? SeInvariato => ETag ?? Modificato;

    public static Risoluzione Da(RispostaHttp r, long? dimensione, bool range) => new()
    {
        Url = r.Url,
        Dimensione = dimensione,
        Range = range,
        ETag = r.ETagForte,
        Modificato = r.Modificato,
        Mime = r.Mime,
        Disposizione = r.Disposizione,
        Duplicati = r.Duplicati,
    };

    /// <summary>
    /// ETag diverso con data uguale resta Ignoto: capita con piu' server dietro lo stesso indirizzo, e decidono i campioni.
    /// </summary>
    private static Confronto Confronta(string? etagA, string? dataA, string? etagB, string? dataB)
    {
        var stessaData = dataA is not null && dataA == dataB;
        if (etagA is not null && etagB is not null) return etagA == etagB ? Confronto.Uguali : stessaData ? Confronto.Ignoto : Confronto.Diversi;
        if (dataA is not null && dataB is not null) return stessaData ? Confronto.Uguali : Confronto.Diversi;
        return Confronto.Ignoto;
    }

    public Confronto Confronta(RispostaHttp r) => Confronta(ETag, Modificato, r.ETagForte, r.Modificato);
    public Confronto Confronta(Risoluzione r) => Confronta(ETag, Modificato, r.ETag, r.Modificato);
}

/// <summary>Cio' che ci si aspetta di ricevere: serve a riconoscere una pagina di accesso al posto del file.</summary>
internal sealed record Attesi(string? Mime, string? Nome, long? DimensioneNota)
{
    private static readonly HashSet<string> EstensioniPagina = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".html", ".htm", ".xhtml", ".xht", ".shtml", ".php", ".php5", ".asp", ".aspx", ".ashx", ".jsp", ".jspx", ".do", ".action", ".cgi", ".pl", ".cfm",
    };

    private static bool EHtml(string? mime) => mime is "text/html" or "application/xhtml+xml";

    public bool SembraPagina(RispostaHttp r)
    {
        if (!EHtml(r.Mime)) return false;
        if (Mime is not null) return !EHtml(Mime);
        if (NomiFile.EAllegato(r.Disposizione)) return false;
        var totale = r.Codice == 206 ? r.Intervallo?.Length : r.Lunghezza;
        if (DimensioneNota is > 0 && totale is not null && totale != DimensioneNota) return true;
        return !EstensioniPagina.Contains(Path.GetExtension(Nome ?? NomiFile.DaUrl(r.Url) ?? "").Trim());
    }
}

internal sealed record EsitoSonda(Esito? Errore, Risoluzione? Risoluzione = null, RispostaHttp? Aperta = null);

/// <summary>Prima domanda a un server, e controlli comuni a tutte le risposte.</summary>
internal static class Sonda
{
    public static readonly Esito Pagina = new(TipoEsito.Rifiutato, "Il sito risponde con una pagina web al posto del file: il link è scaduto o serve accedere.");

    /// <summary>
    /// GET con Range 0-0: conta la risposta, non Accept-Ranges. Se il server ignora Range la risposta 200 resta aperta
    /// e si usa per scaricare, cosi' un link monouso non viene sprecato.
    /// </summary>
    public static async Task<EsitoSonda> EseguiAsync(ClientHttp http, Credenziali credenziali, Uri partenza, Attesi attesi, OpzioniMotore opzioni, CancellationToken ct)
    {
        RispostaHttp? r = null;
        try
        {
            r = await http.InviaAsync(credenziali, partenza, (0, 0), null, ct).ConfigureAwait(false);
            if (r.Codice == 206 && r.Intervallo is { Unit: "bytes", From: 0, To: 0, Length: { } totale })
            {
                if (attesi.SembraPagina(r)) return new(Pagina);
                // Letto l'unico byte, la connessione torna disponibile per il primo segmento.
                await LeggiAsync(r, new byte[1], opzioni, ct).ConfigureAwait(false);
                return new(null, Risoluzione.Da(r, totale, range: true));
            }
            if (r.Codice == 416 && r.Intervallo is { HasLength: true, Length: 0 })
                return new(null, Risoluzione.Da(r, 0, range: true));

            // Totale ignoto, intervallo sbagliato o Range rifiutato: si chiede il file intero.
            if (r.Codice is 206 or 400 or 405 or 406 or 416 or 501)
            {
                r.Dispose();
                r = null;
                r = await http.InviaAsync(credenziali, partenza, null, null, ct).ConfigureAwait(false);
            }

            if (r.Codice is 200 or 203)
            {
                if (attesi.SembraPagina(r)) return new(Pagina);
                var aperta = r;
                r = null;
                return new(null, Risoluzione.Da(aperta, aperta.Lunghezza, range: false), aperta);
            }
            return new(DaCodice(r, opzioni));
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(Esito.Da(e)); }
        finally { r?.Dispose(); }
    }

    public static Esito DaCodice(RispostaHttp r, OpzioniMotore opzioni)
    {
        TimeSpan? attesa = r.Attesa is { } a ? (a < opzioni.AttesaRetryAfterMassima ? a : opzioni.AttesaRetryAfterMassima) : null;
        return r.Codice switch
        {
            429 => new(TipoEsito.Occupato, "Il server chiede di rallentare (429).", attesa),
            503 => new(TipoEsito.Occupato, "Il server è occupato (503).", attesa),
            202 or 408 or 425 or >= 500 => new(TipoEsito.Occupato, $"Il server ha un problema temporaneo ({r.Codice}).", attesa),
            407 => new(TipoEsito.ErroreServer, "Il proxy di sistema richiede un accesso (407)."),
            416 => new(TipoEsito.Incoerente, "Il server non accetta l'intervallo richiesto (416)."),
            404 or 410 => new(TipoEsito.Rifiutato, $"Il file non si trova più a questo indirizzo ({r.Codice}): serve un link nuovo."),
            >= 400 => new(TipoEsito.Rifiutato, $"Il server rifiuta il link ({r.Codice}): è scaduto o serve accedere."),
            _ => new(TipoEsito.ErroreServer, $"Risposta inattesa del server ({r.Codice})."),
        };
    }

    /// <summary>Regola 4: inizio, fine e totale devono essere quelli chiesti, e il file quello di prima. null = tutto a posto.</summary>
    public static Esito? Controlla206(RispostaHttp r, long da, long a, long dimensione, Risoluzione atteso, Attesi attesi)
    {
        if (attesi.SembraPagina(r)) return Pagina;
        if (r.Intervallo is not { Unit: "bytes" } i) return new(TipoEsito.Incoerente, "Il server risponde con un intervallo non valido.");
        if (i.Length is { } totale && totale != dimensione) return Cambiato(dimensione, totale);
        if (atteso.Confronta(r) == Confronto.Diversi) return new(TipoEsito.Cambiato, "Il file sul server è cambiato durante il download.");
        if (i.From != da || i.To != a || i.Length is null || (r.Lunghezza is { } l && l != a - da + 1))
            return new(TipoEsito.Incoerente, "Il server risponde con un intervallo diverso da quello chiesto.");
        return null;
    }

    /// <summary>Un 200 e' accettabile solo se offre lo stesso file. null = stesso file, per quanto si puo' sapere.</summary>
    public static Esito? Controlla200(RispostaHttp r, long? dimensione, Risoluzione? atteso, Attesi attesi)
    {
        if (attesi.SembraPagina(r)) return Pagina;
        if (dimensione is { } d && r.Lunghezza is { } l && l != d) return Cambiato(d, l);
        if (atteso?.Confronta(r) == Confronto.Diversi) return new(TipoEsito.Cambiato, "Il file sul server è cambiato.");
        return null;
    }

    public static Esito Cambiato(long prima, long ora) =>
        new(TipoEsito.Cambiato, string.Create(Disco.Italiano, $"Sul server c'è un file diverso: era di {prima:N0} byte, ora è di {ora:N0}."));

    /// <summary>Riempie il buffer o si ferma alla fine della risposta. Una connessione muta diventa TimeoutException.</summary>
    public static async Task<int> LeggiAsync(RispostaHttp r, Memory<byte> dove, OpzioniMotore opzioni, CancellationToken ct)
    {
        using var attesa = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            attesa.CancelAfter(opzioni.AttesaLettura);
            var flusso = await r.Corpo.ReadAsStreamAsync(attesa.Token).ConfigureAwait(false);
            var letti = 0;
            while (letti < dove.Length)
            {
                attesa.CancelAfter(opzioni.AttesaLettura);
                var n = await flusso.ReadAsync(dove[letti..], attesa.Token).ConfigureAwait(false);
                if (n == 0) break;
                letti += n;
            }
            return letti;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
    }

    /// <summary>Legge un pezzo esatto per confrontarlo. ErroreEsito se il server non lo da' come chiesto.</summary>
    public static async Task<byte[]> LeggiPezzoAsync(ClientHttp http, Credenziali credenziali, Risoluzione ris, long da, int lunghezza, Attesi attesi, OpzioniMotore opzioni, CancellationToken ct)
    {
        try
        {
            using var r = await http.InviaAsync(credenziali, ris.Url, (da, da + lunghezza - 1), null, ct).ConfigureAwait(false);
            if (r.Codice == 200) throw new ErroreEsito(new(TipoEsito.SenzaRange, "Il server non accetta richieste parziali."));
            if (r.Codice != 206) throw new ErroreEsito(DaCodice(r, opzioni));
            if (Controlla206(r, da, da + lunghezza - 1, ris.Dimensione ?? -1, ris, attesi) is { } errore) throw new ErroreEsito(errore);
            var dati = new byte[lunghezza];
            if (await LeggiAsync(r, dati, opzioni, ct).ConfigureAwait(false) != lunghezza) throw new ErroreEsito(new(TipoEsito.Rete, "Connessione interrotta."));
            return dati;
        }
        catch (Exception e) when (e is not ErroreEsito && !ct.IsCancellationRequested) { throw new ErroreEsito(Esito.Da(e)); }
    }
}
