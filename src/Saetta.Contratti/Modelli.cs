namespace Saetta.Contratti;

/// <summary>Stato visibile di un download.</summary>
public enum StatoDownload
{
    InCoda,
    Connessione,
    InCorso,
    /// <summary>Rete assente o server in errore: il motore riprova da solo, i byte restano su disco.</summary>
    InAttesa,
    InPausa,
    /// <summary>Tutti i byte presenti: calcolo dell'impronta e rinomina finale.</summary>
    Verifica,
    Completato,
    /// <summary>Il server rifiuta l'indirizzo (401/403/404/410 o pagina HTML al posto del file). Serve un link nuovo; il parziale resta.</summary>
    LinkScaduto,
    /// <summary>Sul server il file risulta diverso da quello iniziato. Decide l'utente; il parziale resta.</summary>
    FileCambiato,
    Errore,
}

/// <summary>Tutto cio' che serve per rifare la stessa richiesta del browser.</summary>
public sealed record RichiestaDownload
{
    /// <summary>Indirizzo http/https del file. Puo' essere gia' quello finale, dopo i reindirizzamenti.</summary>
    public required string Url { get; init; }
    /// <summary>Cookie da inviare SOLO all'host di <see cref="Url"/> (valore grezzo dell'header Cookie).</summary>
    public string? Cookie { get; init; }

    /// <summary>Primo indirizzo della catena di reindirizzamenti: serve a ottenere da soli un link nuovo quando Url scade.</summary>
    public string? UrlOrigine { get; init; }
    /// <summary>Cookie da inviare SOLO all'host di <see cref="UrlOrigine"/>.</summary>
    public string? CookieOrigine { get; init; }

    public string? Referer { get; init; }
    public string? UserAgent { get; init; }
    /// <summary>Altre intestazioni (es. Authorization). Inviate solo all'host di <see cref="Url"/>.</summary>
    public IReadOnlyDictionary<string, string>? Intestazioni { get; init; }

    /// <summary>
    /// Altri siti con lo STESSO file (mirror). Il motore li verifica prima di usarli e li interroga senza cookie,
    /// referer o intestazioni della fonte principale.
    /// </summary>
    public IReadOnlyList<string>? Specchi { get; init; }

    /// <summary>Pagina da cui e' partito il download, da riaprire per rinnovare il link.</summary>
    public string? PaginaOrigine { get; init; }

    /// <summary>Cartella di destinazione; null = quella predefinita.</summary>
    public string? Cartella { get; init; }
    /// <summary>Nome scelto; null = ricavato da Content-Disposition o dall'URL. Il motore lo ripulisce sempre.</summary>
    public string? NomeFile { get; init; }
    /// <summary>Dimensione gia' nota (dal browser), solo indicativa.</summary>
    public long? DimensioneNota { get; init; }

    /// <summary>Connessioni per questo file; null = impostazione generale. Il motore puo' usarne meno se il server ne rifiuta.</summary>
    public int? Connessioni { get; init; }
    /// <summary>Limite in byte al secondo per questo file; null o 0 = nessuno.</summary>
    public long? LimiteBytesAlSecondo { get; init; }
    /// <summary>Impronta attesa in esadecimale: MD5 (32), SHA-1 (40), SHA-256 (64) o SHA-512 (128), riconosciuta dalla lunghezza.</summary>
    public string? ImprontaAttesa { get; init; }
    /// <summary>false = aggiunto in pausa.</summary>
    public bool AvviaSubito { get; init; } = true;
}

/// <summary>Intervallo del file con i byte gia' presenti su disco. Fine e' esclusiva.</summary>
public readonly record struct SegmentoVisibile(long Inizio, long Fine, long Scaricati, bool Attivo);

public enum StatoFonte
{
    DaVerificare,
    /// <summary>Confermata: stesso file, puo' fornire segmenti.</summary>
    Pronta,
    /// <summary>Dimensione o contenuto diversi: non fornisce nemmeno un byte al file.</summary>
    FileDiverso,
    /// <summary>Non risponde o non accetta richieste parziali. Il motore la riprova di tanto in tanto.</summary>
    NonDisponibile,
}

/// <summary>Un sito da cui arriva il file: quello principale o un mirror.</summary>
public sealed record FonteVisibile
{
    public required string Url { get; init; }
    public bool Principale { get; init; }
    /// <summary>true = indicata dal server stesso (RFC 6249), non dall'utente.</summary>
    public bool Trovata { get; init; }
    public StatoFonte Stato { get; init; }
    public int ConnessioniAttive { get; init; }
    public double Velocita { get; init; }
    public string? Messaggio { get; init; }
}

/// <summary>Fotografia immutabile di un download, per l'interfaccia. Non contiene mai cookie o intestazioni.</summary>
public sealed record VoceDownload
{
    public required Guid Id { get; init; }
    public required string Url { get; init; }
    public string? PaginaOrigine { get; init; }
    public required string NomeFile { get; init; }
    public required string Cartella { get; init; }
    /// <summary>Percorso del file finito; prima del completamento, percorso previsto.</summary>
    public string PercorsoFinale => Path.Combine(Cartella, NomeFile);
    public long? Dimensione { get; init; }
    public long Scaricati { get; init; }
    /// <summary>Byte al secondo, media mobile di pochi secondi.</summary>
    public double Velocita { get; init; }
    public TimeSpan? TempoResiduo { get; init; }
    public StatoDownload Stato { get; init; }
    /// <summary>Spiegazione breve in italiano, adatta all'utente. Mai cookie o token.</summary>
    public string? Messaggio { get; init; }
    public int ConnessioniAttive { get; init; }
    public int ConnessioniRichieste { get; init; }
    /// <summary>true = il server accetta richieste parziali; null = non ancora noto.</summary>
    public bool? Riprendibile { get; init; }
    public IReadOnlyList<SegmentoVisibile> Segmenti { get; init; } = [];
    /// <summary>La fonte principale e' sempre la prima.</summary>
    public IReadOnlyList<FonteVisibile> Fonti { get; init; } = [];
    public DateTimeOffset CreatoIl { get; init; }
    public DateTimeOffset? CompletatoIl { get; init; }
    public long? LimiteBytesAlSecondo { get; init; }
}

/// <summary>Risultato della domanda al server prima di scaricare.</summary>
public sealed record InfoLink(bool Raggiungibile, string? NomeFile, long? Dimensione, bool Riprendibile, string? TipoMime, string? Messaggio);

public enum EsitoNuovoLink
{
    /// <summary>Stesso file: il download continua dai byte gia' presenti.</summary>
    Accettato,
    /// <summary>Dimensione o contenuto diversi: nulla e' stato modificato.</summary>
    FileDiverso,
    /// <summary>Il nuovo indirizzo non risponde o e' rifiutato: nulla e' stato modificato.</summary>
    NonRaggiungibile,
    /// <summary>Il server non permette di confrontare i byte: serve <c>forza: true</c>.</summary>
    NonVerificabile,
}

public sealed record Impostazioni
{
    public const int ConnessioniMinime = 1;
    public const int ConnessioniMassime = 256;

    /// <summary>Vuota = cartella Download dell'utente.</summary>
    public string CartellaPredefinita { get; init; } = "";
    public int ConnessioniPerFile { get; init; } = 16;
    public int DownloadContemporanei { get; init; } = 3;
    /// <summary>Limite complessivo in byte al secondo; 0 = nessuno.</summary>
    public long LimiteBytesAlSecondo { get; init; }
    /// <summary>Mostra la finestra di conferma quando il download arriva dal browser.</summary>
    public bool ChiediConfermaDalBrowser { get; init; } = true;
    public bool ChiudiNellAreaDiNotifica { get; init; } = true;
    public bool AvvisaAlTermine { get; init; } = true;
    public bool SorvegliaAppunti { get; init; }
    /// <summary>Usa i mirror che il server stesso elenca nelle intestazioni Link rel=duplicate (RFC 6249).</summary>
    public bool CercaSpecchi { get; init; } = true;
    /// <summary>Le finestre le disegna la scheda grafica invece del processore: decine di MB in piu', utile solo con schermi molto grandi.</summary>
    public bool UsaSchedaGrafica { get; init; }
    /// <summary>"Sistema", "Chiaro" o "Scuro".</summary>
    public string Tema { get; init; } = "Sistema";
}
