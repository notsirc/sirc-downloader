using Saetta.Contratti;

namespace Saetta.Motore;

internal readonly record struct Preparazione(Esito? Errore, Risoluzione? Risoluzione = null, RispostaHttp? Aperta = null);

/// <summary>Fonti: risoluzione dell'indirizzo, controllo che il file sia lo stesso, mirror.</summary>
internal sealed partial class Scaricamento
{
    private const int MassimoTrovate = 10;
    private const int NumeroCampioni = 6;
    private const int CampioniMinimi = 4;

    private readonly SemaphoreSlim _turnoRiferimento = new(1, 1);
    /// <summary>Posizioni scelte a caso una volta sola: la principale si interroga una volta anche con molti mirror.</summary>
    private Dictionary<long, byte[]?>? _campioni;

    // ---- Elenco ----

    /// <summary>null se l'indirizzo e' gia' presente.</summary>
    internal Fonte? AggiungiFonte(Credenziali credenziali, bool trovata)
    {
        lock (Blocco)
        {
            if (_fonti.Exists(f => f.Credenziali.Url == credenziali.Url || f.Ris?.Url == credenziali.Url)) return null;
            if (trovata && (_esclusi.Contains(credenziali.Url.AbsoluteUri) || _fonti.Count(f => f.Trovata) >= MassimoTrovate)) return null;
            if (!trovata) _esclusi.Remove(credenziali.Url.AbsoluteUri);
            var fonte = new Fonte(_n.Opzioni) { Credenziali = credenziali, Trovata = trovata };
            _fonti.Add(fonte);
            return fonte;
        }
    }

    internal Fonte? CercaFonte(string url)
    {
        var uri = Credenziali.Prova(url);
        lock (Blocco) return _fonti.Find(f => f.Credenziali.Indirizzo == url.Trim() || f.Credenziali.Url == uri);
    }

    /// <summary>Le connessioni che la usano vengono chiuse dal coordinatore; i byte gia' scritti restano, perche' verificati.</summary>
    internal bool TogliFonte(string url)
    {
        lock (Blocco)
        {
            if (CercaFonte(url) is not { Principale: false } fonte) return false;
            _fonti.Remove(fonte);
            _esclusi.Add(fonte.Credenziali.Url.AbsoluteUri);
            PubblicaBloccato();
            return true;
        }
    }

    private void AggiungiTrovate(Risoluzione ris)
    {
        if (!_n.Impostazioni().CercaSpecchi) return;
        foreach (var url in ris.Duplicati)
            AggiungiFonte(new Credenziali { Indirizzo = url.AbsoluteUri, Url = url }, trovata: true);
    }

    internal bool PrendiVerifica(Fonte f)
    {
        lock (Blocco)
        {
            if (f.InVerifica || !_fonti.Contains(f)) return false;
            return f.InVerifica = true;
        }
    }

    internal void Pronta(Fonte f, Risoluzione ris)
    {
        lock (Blocco)
        {
            (f.Ris, f.Stato, f.Verificata, f.InVerifica, f.Fallite, f.ProssimaProva) = (ris, StatoFonte.Pronta, true, false, 0, 0);
            f.Messaggio = ris.Range || !f.Principale ? null : "Non accetta richieste parziali: una sola connessione.";
            PubblicaBloccato();
        }
    }

    internal void NonPronta(Fonte f, Esito e)
    {
        lock (Blocco)
        {
            f.InVerifica = false;
            f.Stato = e.Tipo switch
            {
                TipoEsito.Cambiato => StatoFonte.FileDiverso,
                TipoEsito.Rimandato => StatoFonte.DaVerificare,
                _ => StatoFonte.NonDisponibile,
            };
            if (e.Tipo == TipoEsito.Cambiato) f.Verificata = false;
            f.Messaggio = e.Messaggio;
            var attesa = e.Tipo == TipoEsito.Rimandato
                ? TimeSpan.FromMilliseconds(Math.Min(2000, _n.Opzioni.IntervalloRiprovaFonte.TotalMilliseconds))
                : _n.Opzioni.IntervalloRiprovaFonte * (1 << Math.Min(3, f.Fallite++));
            if (e.Attesa is { } chiesta && chiesta > attesa) attesa = chiesta;
            f.ProssimaProva = Environment.TickCount64 + (long)attesa.TotalMilliseconds;
            PubblicaBloccato();
        }
    }

    internal Attesi AttesiDa(Fonte f)
    {
        lock (Blocco) return new Attesi(f.Ris?.Mime ?? _fonti[0].Ris?.Mime, NomeBase, _dimensioneNota);
    }

    // ---- Risoluzione ----

    /// <summary>
    /// Trova un indirizzo che funziona e controlla che dia lo stesso file: prima la risoluzione conservata,
    /// poi l'indirizzo iniziale, infine UrlOrigine. Non cambia lo stato della fonte: decide chi chiama.
    /// <paramref name="daFermo"/> = nessuno sta scrivendo: senza byte su disco qualunque file va bene.
    /// </summary>
    internal async Task<Preparazione> PreparaAsync(Fonte f, bool saltaConservata, bool serveRange, bool daFermo, CancellationToken ct, Fonte? appoggio = null)
    {
        var c = f.Credenziali;
        var indirizzi = new List<Uri>();
        if (!saltaConservata && f.Ris is { } nota) indirizzi.Add(nota.Url);
        if (!indirizzi.Contains(c.Url)) indirizzi.Add(c.Url);
        if (c.UrlOrigine is { } origine && !indirizzi.Contains(origine)) indirizzi.Add(origine);

        Esito? cambiato = null, cambiatoDerivato = null, temporaneo = null, rifiutato = null, altro = null;
        var muti = new Dictionary<string, Esito>();
        foreach (var indirizzo in indirizzi)
        {
            if (!muti.TryGetValue(indirizzo.Authority, out var errore))
            {
                var sonda = await Sonda.EseguiAsync(_n.Http, c, indirizzo, AttesiDa(f), _n.Opzioni, ct).ConfigureAwait(false);
                errore = sonda.Errore;
                // Un server irraggiungibile lo e' per tutti i suoi indirizzi: inutile aspettare tre volte.
                if (errore?.Tipo == TipoEsito.Rete) muti[indirizzo.Authority] = errore;
                if (errore is null)
                {
                    var ris = sonda.Risoluzione!;
                    try
                    {
                        errore = serveRange && !ris.Range
                            ? new(TipoEsito.SenzaRange, "Non accetta richieste parziali.")
                            : await IdentificaAsync(f, ris, daFermo, appoggio, ct).ConfigureAwait(false);
                    }
                    catch (ErroreEsito e) { errore = e.Esito; }
                    catch { sonda.Aperta?.Dispose(); throw; }
                    if (errore is null) return new(null, ris, sonda.Aperta);
                    sonda.Aperta?.Dispose();
                }
            }

            var derivato = indirizzo != c.Url && indirizzo != c.UrlOrigine;
            if (errore.Tipo == TipoEsito.Cambiato) { if (derivato) cambiatoDerivato ??= errore; else cambiato ??= errore; }
            else if (errore.Temporaneo) { if (!derivato) temporaneo ??= errore; }
            else if (errore.Tipo == TipoEsito.Rifiutato) rifiutato ??= errore;
            else altro ??= errore;
        }
        return new(cambiato ?? (temporaneo is not null ? temporaneo with { SeNonTorna = rifiutato } : cambiatoDerivato ?? rifiutato ?? altro));
    }

    /// <summary>null = e' lo stesso file di prima (o non c'e' ancora nulla con cui mescolarlo).</summary>
    private async Task<Esito?> IdentificaAsync(Fonte f, Risoluzione ris, bool daFermo, Fonte? appoggio, CancellationToken ct)
    {
        long presenti;
        long? dimensione;
        Risoluzione? prima;
        bool verificata;
        lock (Blocco) (presenti, dimensione, prima, verificata) = (Mappa.Presenti, Dimensione ?? appoggio?.Ris?.Dimensione, f.Ris, f.Verificata);

        // La principale che torna mentre lavorano i mirror si controlla come un mirror: il metro sono loro e il disco.
        var soloDisco = f.Principale && (daFermo || !AltreFidate(f, appoggio).Any());
        if (f.Principale)
        {
            if (presenti == 0 && soloDisco) return daFermo || dimensione is null || dimensione == ris.Dimensione ? null : Sonda.Cambiato(dimensione.Value, ris.Dimensione ?? 0);
            if (dimensione is null) return ris.Dimensione is { } nuova && nuova < presenti ? Sonda.Cambiato(presenti, nuova) : null;
            if (ris.Dimensione is { } totale && totale != dimensione) return Sonda.Cambiato(dimensione.Value, totale);
            // Senza Range si rilegge da zero confrontando ogni byte: i campioni non servono.
            if (!ris.Range || ris.Dimensione is null) return null;
        }
        else
        {
            if (dimensione is null) return new(TipoEsito.Rimandato, "In attesa di conoscere la dimensione del file.");
            if (ris.Dimensione != dimensione) return new(TipoEsito.Cambiato, "La dimensione del file è diversa.");
        }

        var confronto = prima?.Confronta(ris) ?? Confronto.Ignoto;
        if (verificata && confronto == Confronto.Uguali) return null;
        // Stesso indirizzo, validatori tutti diversi: il file e' stato sostituito. Sullo stesso server i campioni potrebbero
        // cadere solo su parti uguali (immagini disco), quindi qui non bastano: decide l'utente.
        if (f.Principale && confronto == Confronto.Diversi && prima!.Url.Authority == ris.Url.Authority && prima.Url.AbsolutePath == ris.Url.AbsolutePath)
            return new(TipoEsito.Cambiato, "Il file sul server è cambiato da quando il download è iniziato.");
        return await ConfrontaAsync(f, ris, dimensione.Value, soloDisco, appoggio, ct).ConfigureAwait(false);
    }

    // ---- Campioni ----

    /// <summary>
    /// Confronta alcuni pezzi. Per la principale il metro sono i byte su disco; per un mirror anche una fonte gia' fidata,
    /// cosi' si puo' verificare subito e in punti non ancora scaricati.
    /// </summary>
    internal async Task<Esito?> ConfrontaAsync(Fonte f, Risoluzione ris, long dimensione, bool soloDisco, Fonte? appoggio, CancellationToken ct)
    {
        if (dimensione == 0) return null;
        var lunghezza = (int)Math.Min(_n.Opzioni.DimensioneCampione, dimensione);
        var confrontati = 0;
        long bytesDaDisco = 0;
        var visti = new HashSet<long>();

        if (!soloDisco)
        {
            var posizioni = PosizioniCampioni(dimensione, lunghezza);
            foreach (var da in posizioni)
            {
                var n = (int)Math.Min(lunghezza, dimensione - da);
                var atteso = await RiferimentoAsync(f, da, n, appoggio, ct).ConfigureAwait(false);
                if (atteso is null) continue;
                if (!await UgualeAsync(da, atteso).ConfigureAwait(false)) return Diverso();
                visti.Add(da);
                confrontati++;
            }
            if (confrontati >= Math.Min(CampioniMinimi, posizioni.Count)) return null;
        }

        // Zone gia' su disco. I pezzi tutti uguali (zeri) provano poco: si usano solo se non c'e' di meglio.
        var zone = Mappa.ZonePresenti();
        var presenti = zone.Sum(z => z.A - z.Da);
        var (scelte, tutto) = CampioniPresenti(zone, presenti, lunghezza);
        var deboli = new List<(long Da, byte[] Dati)>();
        foreach (var (da, n) in scelte)
        {
            if (!tutto && confrontati >= NumeroCampioni) break;
            if (visti.Contains(da)) continue;
            var atteso = await LeggiDaDiscoAsync(da, n, ct).ConfigureAwait(false);
            if (atteso is null) continue;
            if (!tutto && atteso.AsSpan().IndexOfAnyExcept(atteso[0]) < 0) { deboli.Add((da, atteso)); continue; }
            if (!await UgualeAsync(da, atteso).ConfigureAwait(false)) return Diverso();
            confrontati++;
            bytesDaDisco += n;
        }
        foreach (var (da, atteso) in deboli)
        {
            if (confrontati >= CampioniMinimi) break;
            if (!await UgualeAsync(da, atteso).ConfigureAwait(false)) return Diverso();
            confrontati++;
        }

        if (soloDisco || confrontati >= CampioniMinimi) return null;
        // Principale spenta e pochi byte su disco: se combaciano tutti non c'e' altro da poter controllare.
        if (tutto && presenti > 0 && bytesDaDisco >= presenti && !AltreFidate(f, appoggio).Any()) return null;
        return new(TipoEsito.Rimandato, "In attesa di altri dati con cui confrontarlo.");

        static Esito Diverso() => new(TipoEsito.Cambiato, "Il contenuto è diverso: non è lo stesso file.");

        async Task<bool> UgualeAsync(long da, byte[] atteso)
        {
            for (var tentativo = 0; ; tentativo++)
            {
                try
                {
                    var avuto = await Sonda.LeggiPezzoAsync(_n.Http, f.Credenziali, ris, da, atteso.Length, AttesiDa(f), _n.Opzioni, ct).ConfigureAwait(false);
                    return avuto.AsSpan().SequenceEqual(atteso);
                }
                catch (ErroreEsito e) when (tentativo < 2 && e.Esito.Tipo is TipoEsito.Rete or TipoEsito.Occupato)
                {
                    await Task.Delay(_n.Opzioni.AttesaRiprovaMinima * (tentativo + 1), ct).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Inizio, fine e punti casuali; un file piccolo si confronta tutto.</summary>
    private List<long> PosizioniCampioni(long dimensione, int lunghezza)
    {
        lock (Blocco)
        {
            if (_campioni is null)
            {
                _campioni = [];
                if (dimensione <= (long)lunghezza * NumeroCampioni)
                    for (long da = 0; da < dimensione; da += lunghezza) _campioni[da] = null;
                else
                {
                    _campioni[0] = null;
                    _campioni[dimensione - lunghezza] = null;
                    while (_campioni.Count < NumeroCampioni) _campioni[Random.Shared.NextInt64(1, dimensione - lunghezza)] = null;
                }
            }
            return [.. _campioni.Keys];
        }
    }

    /// <summary>Due mirror danno gli stessi campioni? Un errore di rete vale no: si riprova alla prossima sessione.</summary>
    private async Task<bool> CoincidonoAsync(Fonte a, Risoluzione risA, Fonte b, Risoluzione risB, CancellationToken ct)
    {
        if (risA.Dimensione is not { } dimensione || risB.Dimensione != dimensione) return false;
        var lunghezza = (int)Math.Min(_n.Opzioni.DimensioneCampione, dimensione);
        try
        {
            foreach (var da in dimensione == 0 ? [] : PosizioniCampioni(dimensione, lunghezza))
            {
                var n = (int)Math.Min(lunghezza, dimensione - da);
                var pezzi = await Task.WhenAll(
                    Sonda.LeggiPezzoAsync(_n.Http, a.Credenziali, risA, da, n, AttesiDa(a), _n.Opzioni, ct),
                    Sonda.LeggiPezzoAsync(_n.Http, b.Credenziali, risB, da, n, AttesiDa(b), _n.Opzioni, ct)).ConfigureAwait(false);
                if (!pezzi[0].AsSpan().SequenceEqual(pezzi[1])) return false;
            }
            return true;
        }
        catch (ErroreEsito) { return false; }
    }

    private static (List<(long Da, int Lunghezza)> Scelte, bool Tutto) CampioniPresenti(List<(long Da, long A)> zone, long presenti, int lunghezza)
    {
        var scelte = new List<(long, int)>();
        if (presenti <= (long)lunghezza * NumeroCampioni && zone.Count <= NumeroCampioni * 2)
        {
            foreach (var (da, a) in zone)
                for (var p = da; p < a; p += lunghezza) scelte.Add((p, (int)Math.Min(lunghezza, a - p)));
            return (scelte, true);
        }
        Aggiungi(zone[0].Da);
        Aggiungi(zone[^1].A - 1);
        for (var i = 0; i < NumeroCampioni * 2; i++)
        {
            var salto = Random.Shared.NextInt64(presenti);
            foreach (var (da, a) in zone)
            {
                if (salto < a - da) { Aggiungi(da + salto); break; }
                salto -= a - da;
            }
        }
        return (scelte, false);

        void Aggiungi(long punto)
        {
            var (da, a) = zone.Find(z => punto >= z.Da && punto < z.A);
            var inizio = Math.Max(da, Math.Min(punto, a - lunghezza));
            if (!scelte.Exists(s => s.Item1 == inizio)) scelte.Add((inizio, (int)Math.Min(lunghezza, a - inizio)));
        }
    }

    private IEnumerable<Fonte> AltreFidate(Fonte esclusa, Fonte? appoggio) =>
        Fonti.Prepend(appoggio).Where(x => x is { Stato: StatoFonte.Pronta, Ris.Range: true } && x != esclusa).Select(x => x!);

    /// <summary>Byte di cui ci si fida: quelli su disco, altrimenti chiesti a una fonte gia' pronta. null se nessuno li puo' dare ora.</summary>
    private async Task<byte[]?> RiferimentoAsync(Fonte esclusa, long da, int lunghezza, Fonte? appoggio, CancellationToken ct)
    {
        if (Mappa.ZonePresenti().Exists(z => z.Da <= da && da + lunghezza <= z.A)
            && await LeggiDaDiscoAsync(da, lunghezza, ct).ConfigureAwait(false) is { } suDisco) return suDisco;

        await _turnoRiferimento.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int epoca;
            lock (Blocco) epoca = _epoca;
            lock (Blocco) if (_campioni?.GetValueOrDefault(da) is { } gia && gia.Length == lunghezza) return gia;
            foreach (var fidata in AltreFidate(esclusa, appoggio))
            {
                try
                {
                    var dati = await Sonda.LeggiPezzoAsync(_n.Http, fidata.Credenziali, fidata.Ris!, da, lunghezza, AttesiDa(fidata), _n.Opzioni, ct).ConfigureAwait(false);
                    lock (Blocco) if (epoca == _epoca && _campioni?.ContainsKey(da) == true) _campioni[da] = dati;
                    return dati;
                }
                catch (ErroreEsito) { /* forse e' al limite di connessioni: si prova con un'altra o con il disco */ }
            }
            return null;
        }
        finally { _turnoRiferimento.Release(); }
    }

    /// <summary>Apre il parziale per conto suo, cosi' funziona anche a download fermo. null se non si legge tutto.</summary>
    private async Task<byte[]?> LeggiDaDiscoAsync(long da, int lunghezza, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            using var file = File.OpenHandle(PercorsoParziale, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
            var dati = new byte[lunghezza];
            return await FileParziale.LeggiTuttoAsync(file, dati, da).ConfigureAwait(false) == lunghezza ? dati : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- Comandi sui link ----

    /// <summary>Verifica subito un mirror appena aggiunto, anche a download fermo.</summary>
    internal async Task<FonteVisibile> VerificaSpecchioAsync(Fonte f, CancellationToken ct)
    {
        int epoca;
        Fonte principale;
        lock (Blocco) (epoca, principale) = (_epoca, _fonti[0]);
        if (PrendiVerifica(f))
        {
            Esito? errore = null;
            Risoluzione? ris = null;
            try
            {
                Fonte? appoggio = null;
                if (principale.Stato != StatoFonte.Pronta)
                {
                    // Download mai partito o fermo: si chiede alla principale solo per confrontare, senza toccarne lo stato.
                    var p = await PreparaAsync(principale, saltaConservata: false, serveRange: false, daFermo: true, ct).ConfigureAwait(false);
                    p.Aperta?.Dispose();
                    if (p.Errore is null) appoggio = new Fonte(_n.Opzioni) { Credenziali = principale.Credenziali, Principale = true, Ris = p.Risoluzione, Stato = StatoFonte.Pronta };
                }
                (errore, ris, _) = await PreparaAsync(f, saltaConservata: false, serveRange: true, daFermo: false, ct, appoggio).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException) { errore = Esito.Da(e); }
            catch (OperationCanceledException) { lock (Blocco) f.InVerifica = false; throw; }

            bool vale;
            lock (Blocco) vale = epoca == _epoca;
            if (!vale) NonPronta(f, new(TipoEsito.Rimandato));
            else if (errore is null) Pronta(f, ris!);
            else NonPronta(f, errore);
        }
        else
        {
            // La sta gia' verificando il trasferimento in corso.
            while (true)
            {
                lock (Blocco) if (!f.InVerifica || !_fonti.Contains(f)) break;
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
        lock (Blocco) return f.Visibile();
    }

    internal readonly record struct Valutazione(EsitoNuovoLink Esito, Fonte? Fonte, int Epoca);

    /// <summary>Confronta un link nuovo con cio' che c'e' gia', senza modificare nulla.</summary>
    internal async Task<Valutazione> ValutaLinkAsync(RichiestaDownload nuovo, bool forza, CancellationToken ct)
    {
        var f = new Fonte(_n.Opzioni) { Credenziali = Credenziali.Da(nuovo).Eredita(Principale.Credenziali), Principale = true };
        long? dimensione;
        long presenti;
        int epoca;
        lock (Blocco) (dimensione, presenti, epoca) = (Dimensione, File.Exists(PercorsoParziale) ? Mappa.Presenti : 0, _epoca);

        var esito = EsitoNuovoLink.NonRaggiungibile;
        foreach (var indirizzo in new[] { f.Credenziali.Url, f.Credenziali.UrlOrigine })
        {
            if (indirizzo is null) continue;
            var sonda = await Sonda.EseguiAsync(_n.Http, f.Credenziali, indirizzo, AttesiDa(f), _n.Opzioni, ct).ConfigureAwait(false);
            if (sonda.Errore is not null) continue;
            using var aperta = sonda.Aperta;
            var ris = f.Ris = sonda.Risoluzione!;

            if (dimensione is not null && ris.Dimensione is not null && ris.Dimensione != dimensione) { esito = EsitoNuovoLink.FileDiverso; continue; }
            if (presenti == 0) return new(EsitoNuovoLink.Accettato, f, epoca);
            if (!ris.Range || dimensione is null || ris.Dimensione is null)
            {
                if (aperta is not null && await InizioDiversoAsync(aperta, ct).ConfigureAwait(false)) { esito = EsitoNuovoLink.FileDiverso; continue; }
                return new(forza ? EsitoNuovoLink.Accettato : EsitoNuovoLink.NonVerificabile, f, epoca);
            }

            Esito? diverso;
            try { diverso = await ConfrontaAsync(f, ris, dimensione.Value, soloDisco: true, null, ct).ConfigureAwait(false); }
            catch (ErroreEsito e) { diverso = e.Esito; }
            switch (diverso?.Tipo)
            {
                case null: return new(EsitoNuovoLink.Accettato, f, epoca);
                case TipoEsito.Cambiato: esito = EsitoNuovoLink.FileDiverso; break;
                case TipoEsito.SenzaRange: return new(forza ? EsitoNuovoLink.Accettato : EsitoNuovoLink.NonVerificabile, f, epoca);
            }
        }
        return new(esito, null, epoca);
    }

    /// <summary>Senza Range si puo' almeno guardare l'inizio: se e' diverso, il file e' di sicuro un altro.</summary>
    private async Task<bool> InizioDiversoAsync(RispostaHttp r, CancellationToken ct)
    {
        if (Mappa.ZonePresenti() is not [{ Da: 0 } prima, ..]) return false;
        var n = (int)Math.Min(_n.Opzioni.DimensioneCampione, prima.A);
        if (await LeggiDaDiscoAsync(0, n, ct).ConfigureAwait(false) is not { } atteso) return false;
        var avuto = new byte[n];
        try { n = await Sonda.LeggiAsync(r, avuto, _n.Opzioni, ct).ConfigureAwait(false); }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
        return !avuto.AsSpan(0, n).SequenceEqual(atteso.AsSpan(0, n));
    }

    /// <summary>Da chiamare a download fermo. false se nel frattempo il download e' ripartito da zero.</summary>
    internal bool AdottaLink(Valutazione v, RichiestaDownload nuovo)
    {
        lock (Blocco)
        {
            if (v.Epoca != _epoca) return false;
            var f = v.Fonte!;
            (f.Stato, f.Verificata) = (StatoFonte.Pronta, true);
            _fonti[0] = f;
            _fonti.RemoveAll(x => x != f && x.Credenziali.Url == f.Credenziali.Url); // Un mirror promosso a link principale.
            if (Credenziali.Prova(nuovo.PaginaOrigine) is not null) _pagina = nuovo.PaginaOrigine;
            if (nuovo.DimensioneNota is > 0) _dimensioneNota = nuovo.DimensioneNota;
            if (_stato is StatoDownload.LinkScaduto or StatoDownload.FileCambiato or StatoDownload.Errore) (_stato, _messaggio) = (StatoDownload.InPausa, null);
        }
        foreach (var specchio in nuovo.Specchi ?? [])
            if (Credenziali.Prova(specchio) is not null) AggiungiFonte(Credenziali.Specchio(specchio), trovata: false);
        return true;
    }
}
