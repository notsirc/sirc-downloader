using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// Motore di download. Tiene l'elenco, la coda e le impostazioni; il lavoro vero sta in <see cref="Scaricamento"/>
/// (un download), <see cref="TrasferimentoParallelo"/> (le connessioni) e <see cref="MappaSegmenti"/> (i byte presenti).
/// Un Id sconosciuto: Pausa e Rimuovi non fanno nulla, gli altri comandi lanciano KeyNotFoundException.
/// </summary>
public sealed class MotoreDownload : IMotore
{
    private readonly string _cartellaDati;
    private readonly OpzioniMotore _opzioni;
    private readonly CancellationTokenSource _chiusura = new();
    private readonly Postino _postino = new();
    private readonly Nucleo _n;
    private readonly Lock _blocco = new();
    private readonly Lock _nomi = new();
    private readonly SemaphoreSlim _turnoImpostazioni = new(1, 1);
    private readonly List<Scaricamento> _elenco = [];
    private volatile Impostazioni _impostazioni = new();
    private bool _caricato;
    private int _chiuso;

    public event Action<VoceDownload>? Cambiato;
    public event Action<Guid>? Rimosso;

    /// <param name="cartellaDati">Dove stanno impostazioni, stati e registro. Viene creata se manca.</param>
    /// <param name="opzioni">Tempi e soglie; null = valori normali. Serve alle prove.</param>
    public MotoreDownload(string cartellaDati, OpzioniMotore? opzioni = null)
    {
        _cartellaDati = Path.GetFullPath(cartellaDati);
        _opzioni = opzioni ?? new OpzioniMotore();
        var stati = Path.Combine(_cartellaDati, "download");
        Directory.CreateDirectory(stati);
        _n = new Nucleo
        {
            Opzioni = _opzioni,
            Http = new ClientHttp(_opzioni),
            Coda = new Coda(_impostazioni.DownloadContemporanei),
            Limite = new Limitatore(),
            Registro = new Registro(_cartellaDati),
            CartellaStati = stati,
            Impostazioni = () => _impostazioni,
            RiservaNome = RiservaNome,
            Pubblica = voce => { if (!_postino.Ingolfato || voce.Stato != StatoDownload.InCorso) _postino.Spedisci(Cambiato, voce); },
            Chiusura = _chiusura.Token,
        };
        // Quando la rete torna non ha senso aspettare la fine dell'attesa crescente.
        NetworkChange.NetworkAddressChanged += ReteCambiata;
    }

    private void ReteCambiata(object? mittente, EventArgs e)
    {
        foreach (var s in Tutti()) if (s.Stato == StatoDownload.InAttesa) s.Sveglia();
    }

    private List<Scaricamento> Tutti() { lock (_blocco) return [.. _elenco]; }
    private Scaricamento? Cerca(Guid id) { lock (_blocco) return _elenco.Find(s => s.Id == id); }
    private Scaricamento Esige(Guid id) => Cerca(id) ?? throw new KeyNotFoundException("Questo download non è più nell'elenco.");
    private void Aperto() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _chiuso) != 0, this);

    /// <summary>Esce dal thread dell'interfaccia: cosi' nemmeno le parti sincrone (file, cifratura) la bloccano.</summary>
    private static ConfiguredTaskAwaitable SulPool() => Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

    // ---- Impostazioni ----

    public Impostazioni Impostazioni => _impostazioni;

    private string FileImpostazioni => Path.Combine(_cartellaDati, "impostazioni.json");

    public async Task SalvaImpostazioniAsync(Impostazioni nuove)
    {
        ArgumentNullException.ThrowIfNull(nuove);
        Aperto();
        await SulPool();
        await _turnoImpostazioni.WaitAsync().ConfigureAwait(false);
        try
        {
            var valide = Normalizza(nuove);
            Archivio.Scrivi(FileImpostazioni, valide);
            Applica(valide);
        }
        finally { _turnoImpostazioni.Release(); }
        foreach (var s in Tutti()) if (s.Stato != StatoDownload.Completato) s.Pubblica(); // cambia ConnessioniRichieste
    }

    private static Impostazioni Normalizza(Impostazioni i) => i with
    {
        CartellaPredefinita = i.CartellaPredefinita?.Trim() ?? "",
        ConnessioniPerFile = Math.Clamp(i.ConnessioniPerFile, Impostazioni.ConnessioniMinime, Impostazioni.ConnessioniMassime),
        DownloadContemporanei = Math.Clamp(i.DownloadContemporanei, 1, 100),
        LimiteBytesAlSecondo = Math.Max(0, i.LimiteBytesAlSecondo),
        Tema = string.IsNullOrWhiteSpace(i.Tema) ? "Sistema" : i.Tema,
    };

    private void Applica(Impostazioni i)
    {
        _impostazioni = i;
        _n.Limite.Limite = i.LimiteBytesAlSecondo;
        _n.Coda.Limite = i.DownloadContemporanei;
    }

    // ---- Caricamento ----

    public async Task CaricaAsync(CancellationToken ct = default)
    {
        Aperto();
        await SulPool();
        lock (_blocco)
        {
            if (_caricato) return;
            _caricato = true;
        }
        if (Archivio.Leggi<Impostazioni>(FileImpostazioni) is { } salvate) Applica(Normalizza(salvate));

        var letti = new List<StatoSalvato>();
        var file = Directory.EnumerateFiles(_n.CartellaStati, "*.json").Concat(Directory.EnumerateFiles(_n.CartellaStati, "*.json.bak").Select(f => f[..^4]));
        foreach (var percorso in file.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(percorso), out var id)) continue;
            if (Archivio.Leggi<StatoSalvato>(percorso, s => s.Id == id && Scaricamento.Valido(s)) is { } stato) letti.Add(stato);
            else _n.Registro.Scrivi($"{id.ToString()[..8]} stato e copia di riserva illeggibili: file lasciati dove sono");
        }

        var daAvviare = new List<Scaricamento>();
        lock (_blocco)
        {
            foreach (var stato in letti.OrderBy(s => s.CreatoIl))
            {
                if (_elenco.Exists(s => s.Id == stato.Id)) continue;
                var s = Scaricamento.Carica(_n, stato);
                _elenco.Add(s);
                if (s.Stato is StatoDownload.InCoda or StatoDownload.Connessione or StatoDownload.InCorso or StatoDownload.InAttesa or StatoDownload.Verifica) daAvviare.Add(s);
            }
        }
        foreach (var s in Tutti().Except(daAvviare)) s.Pubblica();
        foreach (var s in daAvviare)
        {
            await s.Cancello.WaitAsync(ct).ConfigureAwait(false);
            try { if (!s.InEsecuzione && !_chiusura.IsCancellationRequested) s.Avvia(); }
            finally { s.Cancello.Release(); }
        }
    }

    // ---- Lettura ----

    public IReadOnlyList<VoceDownload> Elenco() => Tutti().ConvertAll(s => s.Fotografa());
    public VoceDownload? Trova(Guid id) => Cerca(id)?.Fotografa();

    public async Task<InfoLink> InterrogaAsync(RichiestaDownload richiesta, CancellationToken ct = default)
    {
        Aperto();
        Credenziali credenziali;
        try { credenziali = Credenziali.Da(richiesta); }
        catch (ArgumentException e) { return new(false, null, null, false, null, e.Message); }
        await SulPool();

        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct, _chiusura.Token);
        var attesi = new Attesi(null, richiesta.NomeFile ?? NomiFile.DaUrl(credenziali.Url), richiesta.DimensioneNota);
        Esito? errore = null;
        foreach (var indirizzo in new[] { credenziali.Url, credenziali.UrlOrigine })
        {
            if (indirizzo is null) continue;
            var sonda = await Sonda.EseguiAsync(_n.Http, credenziali, indirizzo, attesi, _opzioni, fine.Token).ConfigureAwait(false);
            sonda.Aperta?.Dispose();
            if (sonda.Risoluzione is { } r)
            {
                var nome = NomiFile.Pulisci(string.IsNullOrWhiteSpace(richiesta.NomeFile) ? NomiFile.DaDisposizione(r.Disposizione) ?? NomiFile.DaUrl(r.Url) ?? NomiFile.DaUrl(credenziali.Url) : richiesta.NomeFile, "");
                var riprendibile = r.Range && r.Dimensione is not null;
                return new(true, nome, r.Dimensione, riprendibile, r.Mime, riprendibile ? null : "Il server non permette di riprendere: si usera' una sola connessione.");
            }
            errore ??= sonda.Errore;
        }
        return new(false, null, null, false, null, errore?.Messaggio);
    }

    // ---- Nomi ----

    /// <summary>
    /// Primo nome libero: nessun file finito, nessun parziale e nessun altro download in elenco, ne' come nome finale ne' come parziale.
    /// </summary>
    private void RiservaNome(Scaricamento chi, string desiderato)
    {
        lock (_nomi)
        {
            var impegnati = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in Tutti())
            {
                if (s == chi || !s.OccupaNome) continue;
                impegnati.Add(s.PercorsoFinale);
                impegnati.Add(s.PercorsoFinale + Marchio.EstensioneParziale);
                impegnati.Add(s.PercorsoParziale);
            }
            for (var i = 0; ; i++)
            {
                var nome = NomiFile.Numerato(desiderato, i);
                var finale = Path.Combine(chi.Cartella, nome);
                var parziale = finale + Marchio.EstensioneParziale;
                if (impegnati.Contains(finale) || impegnati.Contains(parziale) || Path.Exists(finale)) continue;
                // Il parziale gia' creato da questo stesso download non e' un ostacolo.
                if (Path.Exists(parziale) && !(chi.HaParziale && parziale.Equals(chi.PercorsoParziale, StringComparison.OrdinalIgnoreCase))) continue;
                chi.ImpostaNome(nome);
                return;
            }
        }
    }

    private string CartellaPer(RichiestaDownload r)
    {
        var cartella = string.IsNullOrWhiteSpace(r.Cartella) ? _impostazioni.CartellaPredefinita : r.Cartella.Trim();
        if (string.IsNullOrWhiteSpace(cartella)) cartella = Disco.CartellaDownloadUtente();
        if (!Path.IsPathFullyQualified(cartella)) throw new ArgumentException("La cartella di destinazione deve essere un percorso completo, per esempio D:\\Download.");
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(cartella)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { throw new ArgumentException("La cartella di destinazione non è valida."); }
    }

    /// <summary>Nome e posto in elenco si prendono insieme: due aggiunte contemporanee non possono avere lo stesso nome.</summary>
    private Scaricamento Crea(RichiestaDownload richiesta)
    {
        lock (_nomi)
        {
            var s = Scaricamento.Nuovo(_n, richiesta, CartellaPer(richiesta));
            lock (_blocco) _elenco.Add(s);
            return s;
        }
    }

    // ---- Comandi ----

    public async Task<Guid> AggiungiAsync(RichiestaDownload richiesta)
    {
        ArgumentNullException.ThrowIfNull(richiesta);
        Aperto();
        _ = Credenziali.Valida(richiesta.Url);
        await SulPool();
        var s = Crea(richiesta);
        await s.Cancello.WaitAsync().ConfigureAwait(false);
        try
        {
            s.Pubblica();
            await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
            if (richiesta.AvviaSubito && !_chiusura.IsCancellationRequested) s.Avvia();
        }
        finally { s.Cancello.Release(); }
        return s.Id;
    }

    /// <summary>Esegue un comando con il download tutto per se'. false se intanto e' stato rimosso.</summary>
    private async Task<bool> ConCancelloAsync(Scaricamento s, Func<Task> comando)
    {
        await s.Cancello.WaitAsync().ConfigureAwait(false);
        try
        {
            Aperto();
            if (Cerca(s.Id) is null) return false;
            await comando().ConfigureAwait(false);
            return true;
        }
        finally { s.Cancello.Release(); }
    }

    public async Task AvviaAsync(Guid id)
    {
        Aperto();
        var s = Esige(id);
        await SulPool();
        s.Sveglia();
        await ConCancelloAsync(s, async () =>
        {
            // Gia' concluso ma ancora occupato a salvare: senza aspettarlo il comando andrebbe perso.
            if (s.Stato is StatoDownload.Errore or StatoDownload.LinkScaduto or StatoDownload.FileCambiato) await s.FermaAsync().ConfigureAwait(false);
            if (!s.InEsecuzione && s.Stato != StatoDownload.Completato) s.Avvia();
        }).ConfigureAwait(false);
    }

    public async Task PausaAsync(Guid id)
    {
        Aperto();
        if (Cerca(id) is not { } s) return;
        await SulPool();
        await ConCancelloAsync(s, async () =>
        {
            await s.FermaAsync().ConfigureAwait(false);
            s.Riposa(StatoDownload.InPausa);
            await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task RimuoviAsync(Guid id, bool eliminaFile)
    {
        Aperto();
        if (Cerca(id) is not { } s) return;
        await SulPool();
        await ConCancelloAsync(s, async () =>
        {
            await s.RimuoviAsync(eliminaFile).ConfigureAwait(false);
            lock (_blocco) _elenco.Remove(s);
            _postino.Spedisci(Rimosso, id);
        }).ConfigureAwait(false);
    }

    public async Task RicominciaAsync(Guid id)
    {
        Aperto();
        var s = Esige(id);
        await SulPool();
        await ConCancelloAsync(s, async () =>
        {
            await s.FermaAsync().ConfigureAwait(false);
            await s.AzzeraAsync().ConfigureAwait(false);
            s.Avvia();
        }).ConfigureAwait(false);
    }

    public async Task<EsitoNuovoLink> SostituisciLinkAsync(Guid id, RichiestaDownload nuovo, bool forza = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nuovo);
        Aperto();
        var s = Esige(id);
        _ = Credenziali.Valida(nuovo.Url);
        if (s.Stato == StatoDownload.Completato) throw new InvalidOperationException("Il download è già completo.");
        await SulPool();

        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct, _chiusura.Token);
        // Il confronto non tocca nulla e puo' durare: il cancello si prende solo per applicare il risultato.
        var valutazione = await s.ValutaLinkAsync(nuovo, forza, fine.Token).ConfigureAwait(false);
        if (valutazione.Esito != EsitoNuovoLink.Accettato) return valutazione.Esito;
        var esito = EsitoNuovoLink.Accettato;
        await ConCancelloAsync(s, async () =>
        {
            if (s.Stato == StatoDownload.Completato) return;
            await s.FermaAsync().ConfigureAwait(false);
            if (!s.AdottaLink(valutazione, nuovo)) esito = EsitoNuovoLink.NonVerificabile;
            else await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
            s.Avvia();
        }).ConfigureAwait(false);
        return esito;
    }

    public async Task<Guid> ImportaParzialeAsync(string percorsoParziale, RichiestaDownload richiesta, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(richiesta);
        Aperto();
        _ = Credenziali.Valida(richiesta.Url);
        await SulPool();
        if (!File.Exists(percorsoParziale)) throw new FileNotFoundException("Il file parziale da importare non esiste.");

        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct, _chiusura.Token);
        var s = Crea(richiesta with { AvviaSubito = false });
        await s.Cancello.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            try { await s.ImportaAsync(percorsoParziale, fine.Token).ConfigureAwait(false); }
            catch
            {
                // Resta solo l'originale, che non e' stato toccato: la nostra copia non serve.
                await s.RimuoviAsync(eliminaFile: false).ConfigureAwait(false);
                lock (_blocco) _elenco.Remove(s);
                _postino.Spedisci(Rimosso, s.Id);
                throw;
            }
            s.Pubblica();
            if (richiesta.AvviaSubito) s.Avvia();
        }
        finally { s.Cancello.Release(); }
        return s.Id;
    }

    public async Task CambiaLimiteAsync(Guid id, long? bytesAlSecondo)
    {
        Aperto();
        var s = Esige(id);
        s.LimiteProprio.Limite = bytesAlSecondo ?? 0;
        await SulPool();
        s.Pubblica();
        await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
    }

    public async Task<FonteVisibile> AggiungiSpecchioAsync(Guid id, string url, CancellationToken ct = default)
    {
        Aperto();
        var credenziali = Credenziali.Specchio(url);
        var s = Esige(id);
        await SulPool();
        if (s.Stato == StatoDownload.Completato)
            return new() { Url = credenziali.Indirizzo, Stato = StatoFonte.NonDisponibile, Messaggio = "Il download è già completo." };

        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct, _chiusura.Token);
        var fonte = s.AggiungiFonte(credenziali, trovata: false) ?? s.CercaFonte(url);
        if (fonte is null || fonte.Principale || fonte.Stato == StatoFonte.Pronta)
            return fonte?.Visibile() ?? new() { Url = credenziali.Indirizzo, Stato = StatoFonte.NonDisponibile, Messaggio = "Questo indirizzo è già tra le fonti." };
        try { return await s.VerificaSpecchioAsync(fonte, fine.Token).ConfigureAwait(false); }
        finally { await s.SalvaSeSiPuoAsync().ConfigureAwait(false); }
    }

    public async Task RimuoviSpecchioAsync(Guid id, string url)
    {
        Aperto();
        var s = Esige(id);
        await SulPool();
        if (s.TogliFonte(url)) await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
    }

    // ---- Chiusura ----

    /// <summary>Ferma tutto e salva. I download attivi restano segnati come attivi, cosi' ripartono al prossimo avvio.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _chiuso, 1) != 0) return;
        await SulPool();
        NetworkChange.NetworkAddressChanged -= ReteCambiata;
        await _chiusura.CancelAsync().ConfigureAwait(false);
        var ferme = Task.WhenAll(Tutti().Select(async s =>
        {
            await s.Cancello.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!s.InEsecuzione && s.Stato is StatoDownload.Completato or StatoDownload.InPausa) return;
                await s.FermaAsync().ConfigureAwait(false);
                s.Riposa(StatoDownload.InCoda);
                await s.SalvaSeSiPuoAsync().ConfigureAwait(false);
            }
            finally { s.Cancello.Release(); }
        }));
        try { await ferme.WaitAsync(_opzioni.AttesaChiusura).ConfigureAwait(false); }
        catch (TimeoutException) { _n.Registro.Scrivi("chiusura: un download non ha finito in tempo, vale l'ultimo stato salvato"); }
        await _postino.ChiudiAsync().ConfigureAwait(false);
        _n.Http.Dispose();
    }
}
