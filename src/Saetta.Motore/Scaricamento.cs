using System.Text.Json;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>Lo stato non si e' potuto scrivere nella cartella dati (il file parziale invece sta bene).</summary>
internal sealed class ErroreStato(Exception causa) : Exception("Lo stato del download non si può salvare: controlla la cartella dati e lo spazio libero.", causa);

/// <summary>
/// Un download: dati, fotografia per l'interfaccia, salvataggio.
/// Regole dei blocchi: Cancello serializza i comandi dell'utente; Blocco protegge i campi e non si tiene mai durante un await;
/// _salvataggio garantisce che uno stato piu' vecchio non sovrascriva uno piu' nuovo e che il file non si chiuda durante un flush.
/// </summary>
internal sealed partial class Scaricamento
{
    private readonly Nucleo _n;
    private readonly SemaphoreSlim _salvataggio = new(1, 1);
    private readonly List<Fonte> _fonti = [];
    private readonly List<string> _esclusi = [];

    internal readonly Lock Blocco = new();
    internal readonly SemaphoreSlim Cancello = new(1, 1);
    internal readonly Misuratore Misura;
    internal readonly Limitatore LimiteProprio = new();

    private StatoDownload _stato;
    private string? _messaggio, _avviso, _pagina, _impronta, _nomeParziale;
    private long? _dimensioneNota;
    private bool? _riprendibile;
    private DateTimeOffset? _completatoIl;
    private int? _connessioni;
    private bool _parzialeCreato, _nomeDefinitivo, _rimosso;
    private List<long[]>? _segmentiSicuri;
    private long _ultimoEvento;
    private int _epoca;
    private (string Chiaro, string Cifrato)? _segreti;

    private FileParziale? _file;
    private CancellationTokenSource? _ferma;
    private Task _esecuzione = Task.CompletedTask;
    private TaskCompletionSource? _sveglia;

    public Guid Id { get; }
    public DateTimeOffset CreatoIl { get; private init; }
    public string Cartella { get; private init; }
    public string NomeBase { get; private set; } = "";
    public string NomeFile { get; private set; } = "";
    public long? Dimensione { get; private set; }
    public MappaSegmenti Mappa { get; private set; } = new(null);

    private Scaricamento(Nucleo nucleo, Guid id, string cartella)
    {
        _n = nucleo;
        Id = id;
        Cartella = cartella;
        Misura = new Misuratore(nucleo.Opzioni.FinestraVelocita);
    }

    public static Scaricamento Nuovo(Nucleo nucleo, RichiestaDownload richiesta, string cartella)
    {
        var s = new Scaricamento(nucleo, Guid.NewGuid(), cartella)
        {
            CreatoIl = DateTimeOffset.Now,
            _stato = richiesta.AvviaSubito ? StatoDownload.InCoda : StatoDownload.InPausa,
            _dimensioneNota = richiesta.DimensioneNota is > 0 ? richiesta.DimensioneNota : null,
            _connessioni = richiesta.Connessioni,
            _impronta = NormalizzaImpronta(richiesta.ImprontaAttesa),
            _pagina = Credenziali.Prova(richiesta.PaginaOrigine) is null ? null : richiesta.PaginaOrigine,
        };
        s.LimiteProprio.Limite = richiesta.LimiteBytesAlSecondo ?? 0;
        var credenziali = Credenziali.Da(richiesta);
        s._fonti.Add(new Fonte(nucleo.Opzioni) { Credenziali = credenziali, Principale = true });
        foreach (var specchio in richiesta.Specchi ?? [])
            if (Credenziali.Prova(specchio) is not null) s.AggiungiFonte(Credenziali.Specchio(specchio), trovata: false);

        s._nomeDefinitivo = !string.IsNullOrWhiteSpace(richiesta.NomeFile);
        s.NomeBase = NomiFile.Pulisci(s._nomeDefinitivo ? richiesta.NomeFile : NomiFile.DaUrl(credenziali.Url) ?? (credenziali.UrlOrigine is { } o ? NomiFile.DaUrl(o) : null), cartella);
        nucleo.RiservaNome(s, s.NomeBase);
        return s;
    }

    private static string? NormalizzaImpronta(string? testo)
    {
        testo = testo?.Trim().Replace(" ", "", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(testo)) return null;
        if (testo.Length is not (32 or 40 or 64 or 128) || !testo.All(char.IsAsciiHexDigit))
            throw new ArgumentException("L'impronta attesa non è valida: servono 32, 40, 64 o 128 cifre esadecimali.");
        return testo;
    }

    // ---- Lettura ----

    public StatoDownload Stato { get { lock (Blocco) return _stato; } }
    public string PercorsoFinale => Path.Combine(Cartella, NomeFile);
    /// <summary>Il parziale tiene il nome con cui e' nato, anche se il file finito ne dovra' prendere un altro.</summary>
    public string PercorsoParziale => Path.Combine(Cartella, (_nomeParziale ?? NomeFile) + Marchio.EstensioneParziale);
    public int ConnessioniRichieste => Math.Clamp(_connessioni ?? _n.Impostazioni().ConnessioniPerFile, Impostazioni.ConnessioniMinime, Impostazioni.ConnessioniMassime);
    internal FileParziale Parziale => _file ?? throw new InvalidOperationException("File parziale chiuso.");
    internal Fonte Principale { get { lock (Blocco) return _fonti[0]; } }
    internal List<Fonte> Fonti { get { lock (Blocco) return [.. _fonti]; } }

    /// <summary>Un nome resta impegnato finche' il download non e' finito; dopo, ci pensa il file stesso.</summary>
    public bool OccupaNome { get { lock (Blocco) return !_rimosso && _stato != StatoDownload.Completato; } }

    internal bool HaParziale { get { lock (Blocco) return _parzialeCreato; } }

    internal void ImpostaNome(string nome) { lock (Blocco) NomeFile = nome; }

    public VoceDownload Fotografa() { lock (Blocco) return FotografaBloccato(); }

    private VoceDownload FotografaBloccato()
    {
        var presenti = _stato == StatoDownload.Completato ? Dimensione ?? 0 : Mappa.Presenti;
        var velocita = _stato == StatoDownload.InCorso ? Misura.Velocita : 0;
        return new VoceDownload
        {
            Id = Id,
            Url = _fonti[0].Credenziali.Indirizzo,
            PaginaOrigine = _pagina,
            NomeFile = NomeFile,
            Cartella = Cartella,
            Dimensione = Dimensione ?? _dimensioneNota,
            Scaricati = presenti,
            Velocita = velocita,
            TempoResiduo = velocita >= 1 && Dimensione is { } d ? TimeSpan.FromSeconds(Math.Min((d - presenti) / velocita, 8640000)) : null,
            Stato = _stato,
            Messaggio = _messaggio,
            ConnessioniAttive = _fonti.Sum(f => f.Attive),
            ConnessioniRichieste = ConnessioniRichieste,
            Riprendibile = _riprendibile,
            Segmenti = Mappa.Visibili(),
            Fonti = _fonti.ConvertAll(f => f.Visibile()),
            CreatoIl = CreatoIl,
            CompletatoIl = _completatoIl,
            LimiteBytesAlSecondo = LimiteProprio.Limite is > 0 and var l ? l : null,
        };
    }

    // ---- Eventi ----

    internal void Cambia(StatoDownload stato, string? messaggio = null)
    {
        lock (Blocco)
        {
            if (_stato == stato && _messaggio == messaggio) return;
            if (_stato != stato) _n.Registro.Scrivi($"{Id.ToString()[..8]} {_stato} -> {stato}{(messaggio is null ? "" : ": " + messaggio)}");
            (_stato, _messaggio) = (stato, messaggio);
            if (stato == StatoDownload.Completato) _completatoIl = DateTimeOffset.Now;
            PubblicaBloccato();
        }
    }

    internal void Pubblica() { lock (Blocco) PubblicaBloccato(); }

    /// <summary>Si pubblica dentro il blocco: cosi' l'ultimo evento consegnato corrisponde sempre allo stato attuale.</summary>
    private void PubblicaBloccato()
    {
        if (_rimosso) return;
        _ultimoEvento = Environment.TickCount64;
        _n.Pubblica(FotografaBloccato());
    }

    private async Task CicloEventiAsync(CancellationToken ct)
    {
        var intervallo = (long)_n.Opzioni.IntervalloEventi.TotalMilliseconds;
        while (!ct.IsCancellationRequested)
        {
            long trascorsi;
            lock (Blocco)
            {
                trascorsi = Environment.TickCount64 - _ultimoEvento;
                if (trascorsi >= intervallo) { PubblicaBloccato(); trascorsi = 0; }
            }
            await Task.Delay((int)Math.Max(1, intervallo - trascorsi), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // ---- Salvataggio ----

    private string PercorsoStato => Path.Combine(_n.CartellaStati, Id.ToString("D") + ".json");

    /// <summary>
    /// Regola 2: fotografia della mappa, flush dei dati, poi stato. La fotografia viene prima del flush, quindi
    /// dichiara solo byte la cui scrittura era gia' finita e che il flush mette al sicuro.
    /// <paramref name="ancheBak"/> scrive due volte: serve quando il .bak dichiarerebbe byte che non ci sono piu'.
    /// </summary>
    internal async Task SalvaAsync(bool ancheBak = false)
    {
        await _salvataggio.WaitAsync().ConfigureAwait(false);
        try
        {
            StatoSalvato foto;
            FileParziale? file;
            lock (Blocco)
            {
                if (_rimosso) return;
                foto = CreaStato();
                file = _file;
            }
            await Task.Run(() =>
            {
                file?.Flush();
                _segmentiSicuri = foto.Segmenti;
                try
                {
                    Archivio.Scrivi(PercorsoStato, foto);
                    if (ancheBak) Archivio.Scrivi(PercorsoStato, foto);
                }
                catch (ErroreDisco e) { throw new ErroreStato(e); }
            }).ConfigureAwait(false);
        }
        finally { _salvataggio.Release(); }
    }

    /// <summary>Come SalvaAsync, ma un fallimento finisce nel messaggio invece di interrompere chi chiama.</summary>
    internal async Task SalvaSeSiPuoAsync()
    {
        try { await SalvaAsync().ConfigureAwait(false); }
        catch (Exception e) when (e is ErroreStato or ErroreDisco)
        {
            _n.Registro.Scrivi($"{Id.ToString()[..8]} stato non salvato ({(e.InnerException ?? e).GetType().Name})");
            lock (Blocco) { _messaggio = _messaggio is null ? e.Message : $"{_messaggio} {e.Message}"; PubblicaBloccato(); }
        }
    }

    private StatoSalvato CreaStato()
    {
        var segreti = new SegretiSalvati
        {
            PaginaOrigine = _pagina,
            Esclusi = [.. _esclusi],
            Fonti = _fonti.ConvertAll(f => new FonteSalvata
            {
                Url = f.Credenziali.Indirizzo,
                Cookie = f.Credenziali.Cookie,
                UrlOrigine = f.Credenziali.UrlOrigine?.AbsoluteUri,
                CookieOrigine = f.Credenziali.CookieOrigine,
                Referer = f.Credenziali.Referer,
                UserAgent = f.Credenziali.UserAgent,
                Intestazioni = f.Credenziali.Intestazioni is { } i ? new(i) : null,
                Principale = f.Principale,
                Trovata = f.Trovata,
                Stato = f.Stato,
                Messaggio = f.Messaggio,
                Verificata = f.Verificata,
                Risoluzione = f.Ris,
            }),
        };
        var chiaro = JsonSerializer.Serialize(segreti, Archivio.Json);
        if (_segreti?.Chiaro != chiaro) _segreti = (chiaro, Protezione.Cifra(chiaro));

        return new StatoSalvato
        {
            Id = Id,
            NomeFile = NomeFile,
            NomeBase = NomeBase,
            NomeDefinitivo = _nomeDefinitivo,
            Cartella = Cartella,
            Dimensione = Dimensione,
            DimensioneNota = _dimensioneNota,
            Riprendibile = _riprendibile,
            Stato = _stato,
            Messaggio = _messaggio,
            Avviso = _avviso,
            ParzialeCreato = _parzialeCreato,
            NomeParziale = _nomeParziale,
            Segmenti = _stato == StatoDownload.Completato ? null : Mappa.Salvabile(),
            CreatoIl = CreatoIl,
            CompletatoIl = _completatoIl,
            Limite = LimiteProprio.Limite is > 0 and var l ? l : null,
            Connessioni = _connessioni,
            ImprontaAttesa = _impronta,
            Server = _fonti[0].Credenziali.Url.Host,
            Segreti = _segreti.Value.Cifrato,
        };
    }

    public static bool Valido(StatoSalvato s) =>
        SoloNome(s.NomeFile) && (s.NomeParziale is null || SoloNome(s.NomeParziale)) && Path.IsPathFullyQualified(s.Cartella)
        && (s.Stato == StatoDownload.Completato || (s.Segmenti is not null && MappaSegmenti.Da(s.Segmenti, s.Dimensione) is not null));

    private static bool SoloNome(string nome) => nome.Length > 0 && Path.GetFileName(nome) == nome;

    public static Scaricamento Carica(Nucleo nucleo, StatoSalvato v)
    {
        var s = new Scaricamento(nucleo, v.Id, v.Cartella)
        {
            CreatoIl = v.CreatoIl,
            NomeFile = v.NomeFile,
            NomeBase = v.NomeBase,
            Dimensione = v.Dimensione,
            _nomeDefinitivo = v.NomeDefinitivo,
            _dimensioneNota = v.DimensioneNota,
            _riprendibile = v.Riprendibile,
            _stato = v.Stato,
            _messaggio = v.Messaggio,
            _avviso = v.Avviso,
            _parzialeCreato = v.ParzialeCreato,
            _nomeParziale = v.ParzialeCreato ? v.NomeParziale : null,
            _completatoIl = v.CompletatoIl,
            _connessioni = v.Connessioni,
            _impronta = v.ImprontaAttesa,
            _segmentiSicuri = v.Segmenti,
        };
        s.LimiteProprio.Limite = v.Limite ?? 0;
        s.Mappa = v.Stato == StatoDownload.Completato
            ? MappaSegmenti.DaZone(v.Dimensione is > 0 and var d ? [(0, d)] : [], v.Dimensione ?? 0)
            : MappaSegmenti.Da(v.Segmenti!, v.Dimensione)!;

        SegretiSalvati? segreti = null;
        try { segreti = Protezione.Decifra(v.Segreti) is { } chiaro ? JsonSerializer.Deserialize<SegretiSalvati>(chiaro, Archivio.Json) : null; }
        catch (JsonException) { }

        foreach (var f in segreti?.Fonti ?? [])
        {
            if (Credenziali.Prova(f.Url) is null || (f.Principale != (s._fonti.Count == 0))) continue;
            s._fonti.Add(new Fonte(nucleo.Opzioni)
            {
                Credenziali = Credenziali.Da(new RichiestaDownload
                {
                    Url = f.Url, Cookie = f.Cookie, UrlOrigine = f.UrlOrigine, CookieOrigine = f.CookieOrigine,
                    Referer = f.Referer, UserAgent = f.UserAgent, Intestazioni = f.Intestazioni,
                }),
                Principale = f.Principale,
                Trovata = f.Trovata,
                // Dopo un riavvio si ricontrolla: se i validatori sono gli stessi basta una domanda, senza campioni.
                Stato = f.Stato == StatoFonte.Pronta && v.Stato != StatoDownload.Completato ? StatoFonte.DaVerificare : f.Stato,
                Messaggio = f.Messaggio,
                Verificata = f.Verificata,
                Ris = f.Risoluzione,
            });
        }
        s._esclusi.AddRange(segreti?.Esclusi ?? []);
        s._pagina = segreti?.PaginaOrigine;

        if (s._fonti.Count == 0)
        {
            // Cartella dati copiata da un altro PC o utente: i segreti non si leggono, ma i byte valgono ancora.
            var indirizzo = $"https://{(Uri.CheckHostName(v.Server ?? "") == UriHostNameType.Unknown ? "sconosciuto.invalid" : v.Server)}/";
            s._fonti.Add(new Fonte(nucleo.Opzioni) { Credenziali = Credenziali.Specchio(indirizzo), Principale = true, Stato = StatoFonte.NonDisponibile });
            if (v.Stato != StatoDownload.Completato)
                (s._stato, s._messaggio) = (StatoDownload.LinkScaduto, "Il link salvato non si può leggere con questo utente o PC: serve un link nuovo. I byte scaricati restano.");
        }
        return s;
    }

    // ---- Comandi (chi chiama tiene Cancello) ----

    public bool InEsecuzione => !_esecuzione.IsCompleted;

    /// <summary>La posizione in coda si prende prima di tornare al chiamante, quindi l'ordine delle chiamate e' rispettato.</summary>
    public void Avvia()
    {
        _ferma?.Dispose();
        _ferma = CancellationTokenSource.CreateLinkedTokenSource(_n.Chiusura);
        Cambia(StatoDownload.InCoda);
        _esecuzione = EseguiAsync(_ferma.Token);
    }

    /// <summary>Al ritorno nessuno scrive piu' nel parziale e il file e' chiuso.</summary>
    public async Task FermaAsync()
    {
        if (_ferma is not null) await _ferma.CancelAsync().ConfigureAwait(false);
        await _esecuzione.ConfigureAwait(false);
    }

    /// <summary>Interrompe l'attesa in corso, se c'e'.</summary>
    public void Sveglia() { lock (Blocco) _sveglia?.TrySetResult(); }

    public async Task RimuoviAsync(bool eliminaFile)
    {
        await FermaAsync().ConfigureAwait(false);
        await _salvataggio.WaitAsync().ConfigureAwait(false);
        try
        {
            bool parziale, finito;
            lock (Blocco)
            {
                finito = _stato == StatoDownload.Completato;
                parziale = _parzialeCreato && !finito;
                _rimosso = true;
                _epoca++;
            }
            await Task.Run(() =>
            {
                if (parziale) Elimina(PercorsoParziale);
                if (finito && eliminaFile) Elimina(PercorsoFinale);
                Elimina(PercorsoStato);
                Elimina(Archivio.Bak(PercorsoStato));
                Elimina(PercorsoStato + ".tmp");
            }).ConfigureAwait(false);
        }
        finally { _salvataggio.Release(); }
    }

    private void Elimina(string percorso)
    {
        try { if (File.Exists(percorso)) Disco.ConPazienza(() => File.Delete(percorso)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _n.Registro.Scrivi($"{Id.ToString()[..8]} file non eliminato (codice {e.HResult & 0xFFFF})");
        }
    }

    /// <summary>
    /// Prima si salva lo stato vuoto, anche nel .bak, poi si elimina il parziale: al contrario, un crash nel mezzo
    /// lascerebbe uno stato che dichiara byte inesistenti.
    /// </summary>
    public async Task AzzeraAsync()
    {
        string? vecchio;
        lock (Blocco)
        {
            vecchio = _parzialeCreato && _stato != StatoDownload.Completato ? PercorsoParziale : null;
            Mappa = new MappaSegmenti(null);
            Dimensione = null;
            _riprendibile = null;
            (_parzialeCreato, _nomeParziale) = (false, null);
            _completatoIl = null;
            _avviso = null;
            _stato = StatoDownload.InPausa;
            _messaggio = null;
            _epoca++;
            _campioni = null;
            foreach (var f in _fonti)
            {
                f.Verificata = false;
                f.Ris = f.Principale ? f.Ris is { } r ? new Risoluzione { Url = r.Url, Mime = r.Mime } : null : null;
                (f.Stato, f.Messaggio, f.ProssimaProva, f.Fallite) = (StatoFonte.DaVerificare, null, 0, 0);
            }
            Misura.Azzera();
        }
        await SalvaAsync(ancheBak: true).ConfigureAwait(false);
        if (vecchio is not null) await Task.Run(() => Elimina(vecchio)).ConfigureAwait(false);
        _n.RiservaNome(this, NomeBase);
    }

    public void Riposa(StatoDownload stato) { lock (Blocco) if (_stato is not (StatoDownload.Completato or StatoDownload.LinkScaduto or StatoDownload.FileCambiato or StatoDownload.Errore)) Cambia(stato); }
}
