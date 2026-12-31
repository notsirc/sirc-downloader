using System.Security.Cryptography;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>Vita di un download: coda, sessione di trasferimento, attese, verifica e rinomina finale.</summary>
internal sealed partial class Scaricamento
{
    private const int TentativiPrimaDiArrendersi = 5;

    /// <summary>Non lancia mai: ogni uscita lascia il file chiuso e lo stato salvato, oppure un messaggio che spiega perche' no.</summary>
    private async Task EseguiAsync(CancellationToken ct)
    {
        int tentativi = 0, rifiuti = 0, incoerenze = 0, ripartenze = 0, chiuse = 0;
        try
        {
            while (true)
            {
                Cambia(StatoDownload.InCoda);
                Esito esito;
                long prima;
                using (await _n.Coda.PrendiAsync(ct).ConfigureAwait(false))
                {
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                    prima = Mappa.Presenti;
                    Cambia(StatoDownload.Connessione);
                    try { esito = await SessioneAsync(forzaSequenziale: incoerenze >= 3, ct).ConfigureAwait(false); }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        esito = Esito.Da(e);
                        _n.Registro.Scrivi($"{Id.ToString()[..8]} sessione interrotta: {e.GetType().Name}");
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (esito.Tipo == TipoEsito.Completo) return;
                if (Mappa.Presenti > prima) tentativi = rifiuti = incoerenze = ripartenze = chiuse = 0;

                if (esito.Tipo == TipoEsito.Ricomincia && ripartenze++ < TentativiPrimaDiArrendersi) continue;
                if (esito.Tipo is TipoEsito.Incoerente or TipoEsito.SenzaRange) incoerenze++;
                if (esito.SeNonTorna is { } definitivo && ++chiuse > TentativiPrimaDiArrendersi) esito = definitivo;
                switch (esito.Tipo)
                {
                    // Subito dopo un trasferimento riuscito un rifiuto puo' essere solo un limite che il server non ha ancora liberato.
                    case TipoEsito.Rifiutato when rifiuti++ == 0 && Mappa.Presenti > prima: break;
                    case TipoEsito.Rifiutato: await ConcludiAsync(StatoDownload.LinkScaduto, esito.Messaggio).ConfigureAwait(false); return;
                    case TipoEsito.Cambiato: await ConcludiAsync(StatoDownload.FileCambiato, esito.Messaggio).ConfigureAwait(false); return;
                    case TipoEsito.Errore or TipoEsito.ErroreServer: await ConcludiAsync(StatoDownload.Errore, esito.Messaggio).ConfigureAwait(false); return;
                }
                await AttendiAsync(esito, tentativi++, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* pausa, rimozione o chiusura: lo stato finale lo decide chi ha chiesto */ }
        catch (Exception e)
        {
            _n.Registro.Scrivi($"{Id.ToString()[..8]} errore imprevisto: {e.GetType().Name}");
            Cambia(StatoDownload.Errore, Esito.Da(e).Messaggio);
        }
    }

    private async Task ConcludiAsync(StatoDownload stato, string? messaggio)
    {
        Cambia(stato, messaggio);
        await SalvaSeSiPuoAsync().ConfigureAwait(false);
    }

    /// <summary>Regola 8: attesa crescente con un po' di caso, senza limite di tentativi. Il posto in coda e' gia' stato lasciato.</summary>
    private async Task AttendiAsync(Esito esito, int tentativi, CancellationToken ct)
    {
        var o = _n.Opzioni;
        var attesa = TimeSpan.FromMilliseconds(Math.Min(o.AttesaRiprovaMassima.TotalMilliseconds, o.AttesaRiprovaMinima.TotalMilliseconds * Math.Pow(2, Math.Min(tentativi, 20))) * (0.8 + 0.4 * Random.Shared.NextDouble()));
        if (esito.Attesa is { } chiesta && chiesta > attesa) attesa = chiesta;

        TaskCompletionSource sveglia;
        lock (Blocco) sveglia = _sveglia = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await ConcludiAsync(StatoDownload.InAttesa, $"{esito.Messaggio} Riprovo tra {Math.Max(1, Math.Ceiling(attesa.TotalSeconds))} s.").ConfigureAwait(false);
        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAny(sveglia.Task, Task.Delay(attesa, fine.Token)).ConfigureAwait(false);
        await fine.CancelAsync().ConfigureAwait(false);
        lock (Blocco) _sveglia = null;
        ct.ThrowIfCancellationRequested();
    }

    // ---- Sessione ----

    private async Task<Esito> SessioneAsync(bool forzaSequenziale, CancellationToken ct)
    {
        if (await RiconciliaAsync().ConfigureAwait(false) is { } subito) return subito;
        if (_parzialeCreato && Dimensione is not null && Mappa.Completa) return await FinalizzaAsync(ct).ConfigureAwait(false);

        RispostaHttp? aperta = null;
        try
        {
            var principale = Principale;
            var p = await PreparaAsync(principale, saltaConservata: false, serveRange: false, daFermo: true, ct).ConfigureAwait(false);
            if (p.Errore is null && !p.Risoluzione!.Range && _riprendibile == true && !forzaSequenziale)
            {
                // Fino a ieri accettava Range: prima di rileggere tutto da zero si chiede un'altra volta.
                p.Aperta?.Dispose();
                await Task.Delay(_n.Opzioni.AttesaRiprovaMinima, ct).ConfigureAwait(false);
                p = await PreparaAsync(principale, saltaConservata: false, serveRange: false, daFermo: true, ct).ConfigureAwait(false);
            }
            aperta = p.Aperta;

            Fonte? guida = principale;
            if (p.Errore is null)
            {
                Adotta(principale, p.Risoluzione!);
                if (!p.Risoluzione!.Range || forzaSequenziale) await PreparaSpecchiAsync(ct).ConfigureAwait(false);
            }
            else
            {
                NonPronta(principale, p.Errore);
                guida = await RipiegaSuSpecchiAsync(ct).ConfigureAwait(false);
                if (guida is null)
                {
                    var senza = EsitoSenzaFonti(p.Errore);
                    return Fonti.Exists(f => f.Messaggio == MirrorDaSolo)
                        ? senza with { Messaggio = $"{senza.Messaggio} Un mirror funziona, ma non posso controllare che sia lo stesso file: se ti fidi, incollalo in «Rinnova link»." }
                        : senza;
                }
            }

            if (!_nomeDefinitivo && !_parzialeCreato)
            {
                NomeBase = NomiFile.Pulisci(NomeDa(guida), Cartella);
                _n.RiservaNome(this, NomeBase);
            }
            await Task.Run(ApriParzialeAsync, ct).ConfigureAwait(false);

            var specchi = Fonti.Exists(f => !f.Principale && f is { Stato: StatoFonte.Pronta, Ris.Range: true });
            var sequenziale = !specchi && (forzaSequenziale || principale.Ris is not { Range: true });
            return await TrasferisciAsync(sequenziale, aperta, ct).ConfigureAwait(false) is { Tipo: not TipoEsito.Completo } altro
                ? altro : await FinalizzaAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            aperta?.Dispose();
            await ChiudiParzialeAsync().ConfigureAwait(false);
        }
    }

    private string? NomeDa(Fonte f)
    {
        var c = f.Credenziali;
        var candidati = new[] { NomiFile.DaUrl(f.Ris!.Url), NomiFile.DaUrl(c.Url), c.UrlOrigine is { } o ? NomiFile.DaUrl(o) : null };
        return NomiFile.DaDisposizione(f.Ris.Disposizione)
            ?? candidati.FirstOrDefault(n => n is not null && Path.GetExtension(n).Length is > 1 and < 12)
            ?? candidati.FirstOrDefault(n => n is not null);
    }

    /// <summary>La fonte guida stabilisce dimensione e caratteristiche. Con byte gia' presenti e' gia' stata riconosciuta uguale.</summary>
    private void Adotta(Fonte f, Risoluzione ris)
    {
        lock (Blocco)
        {
            if (Mappa.Presenti == 0)
            {
                if (Dimensione != ris.Dimensione || f.Ris?.Confronta(ris) == Confronto.Diversi)
                {
                    // Niente su disco: il file nuovo prende il posto del vecchio, ma i mirror vanno riconfrontati.
                    Mappa = new MappaSegmenti(ris.Dimensione);
                    Dimensione = ris.Dimensione;
                    _campioni = null;
                    foreach (var altra in _fonti.Where(x => x != f)) (altra.Stato, altra.Verificata, altra.ProssimaProva) = (StatoFonte.DaVerificare, false, 0);
                }
            }
            else if (Dimensione is null && ris.Dimensione is { } totale && Mappa.FissaFine(totale)) Dimensione = totale;
            _riprendibile = ris.Range;
        }
        AggiungiTrovate(ris);
        Pronta(f, ris);
    }

    private Task PreparaSpecchiAsync(CancellationToken ct) =>
        Task.WhenAll(Fonti.Where(f => f is { Principale: false, Stato: StatoFonte.DaVerificare or StatoFonte.NonDisponibile }).Select(f => VerificaInSessioneAsync(f, ct)));

    /// <summary>true = la fonte e' pronta.</summary>
    internal async Task<bool> VerificaInSessioneAsync(Fonte f, CancellationToken ct)
    {
        if (!PrendiVerifica(f)) return false;
        try
        {
            var p = await PreparaAsync(f, saltaConservata: false, serveRange: true, daFermo: false, ct).ConfigureAwait(false);
            if (p.Errore is null) Pronta(f, p.Risoluzione!); else NonPronta(f, p.Errore);
            return p.Errore is null;
        }
        catch { lock (Blocco) f.InVerifica = false; throw; }
    }

    private const string MirrorDaSolo = "Funziona, ma non c'è nulla con cui confrontarlo: aspetto il link principale o un altro mirror.";

    /// <summary>
    /// La principale non risponde: si continua da un mirror riconosciuto. Se non c'e' ancora nemmeno un byte su disco servono due mirror
    /// indicati dall'utente che diano lo stesso file, e fanno da riferimento per gli altri (principale compresa, se torna).
    /// Uno solo non basta: potrebbe essere un altro file della stessa dimensione, e il danno si scoprirebbe solo aprendolo.
    /// </summary>
    private async Task<Fonte?> RipiegaSuSpecchiAsync(CancellationToken ct)
    {
        if (Dimensione is not null && Mappa.Presenti > 0) await PreparaSpecchiAsync(ct).ConfigureAwait(false);
        if (Fonti.Find(f => !f.Principale && f is { Stato: StatoFonte.Pronta, Ris.Range: true }) is { } pronta) return pronta;
        if (Mappa.Presenti > 0) return null;

        var soli = new List<(Fonte, Risoluzione)>();
        foreach (var f in Fonti.Where(f => f is { Principale: false, Trovata: false, Stato: not StatoFonte.FileDiverso }))
        {
            if (!PrendiVerifica(f)) continue;
            EsitoSonda sonda;
            var confermato = false;
            try
            {
                sonda = await Sonda.EseguiAsync(_n.Http, f.Credenziali, f.Credenziali.Url, AttesiDa(f), _n.Opzioni, ct).ConfigureAwait(false);
                if (sonda.Risoluzione is { Range: true } ris)
                    foreach (var (altro, suo) in soli)
                        if (confermato = await CoincidonoAsync(altro, suo, f, ris, ct).ConfigureAwait(false)) break;
            }
            catch { lock (Blocco) f.InVerifica = false; throw; }
            using var aperta = sonda.Aperta;
            var attesa = Dimensione ?? _dimensioneNota;
            if (sonda.Errore is not null) NonPronta(f, sonda.Errore);
            else if (!sonda.Risoluzione!.Range) NonPronta(f, new(TipoEsito.SenzaRange, "Non accetta richieste parziali."));
            else if (attesa is { } d && d != sonda.Risoluzione.Dimensione) NonPronta(f, new(TipoEsito.Cambiato, "La dimensione del file è diversa."));
            else if (!confermato)
            {
                NonPronta(f, new(TipoEsito.Rimandato, MirrorDaSolo));
                soli.Add((f, sonda.Risoluzione));
            }
            else
            {
                Adotta(f, sonda.Risoluzione);
                return f;
            }
        }
        return null;
    }

    /// <summary>Se un mirror gia' verificato e' solo temporaneamente fermo conviene aspettarlo, ma non per sempre.</summary>
    internal Esito EsitoSenzaFonti(Esito principale)
    {
        if (principale.Temporaneo) return principale;
        return Fonti.Exists(f => f is { Principale: false, Verificata: true, Stato: not StatoFonte.FileDiverso })
            ? new(TipoEsito.Rete, "Il link principale non funziona più e i mirror per ora non rispondono.") { SeNonTorna = principale }
            : principale;
    }

    private async Task<Esito> TrasferisciAsync(bool sequenziale, RispostaHttp? aperta, CancellationToken ct)
    {
        using var sessione = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ErroreDisco? guasto = null;
        Misura.Azzera();
        var cicli = Task.WhenAll(CicloEventiAsync(sessione.Token), CicloSalvataggioAsync());
        try
        {
            if (sequenziale) return await SequenzialeAsync(aperta, sessione.Token).ConfigureAwait(false);
            aperta?.Dispose();
            return await new TrasferimentoParallelo(this, _n).EseguiAsync(sessione.Token).ConfigureAwait(false);
        }
        catch (Exception) when (guasto is not null && !ct.IsCancellationRequested) { return Esito.Da(guasto); }
        finally
        {
            await sessione.CancelAsync().ConfigureAwait(false);
            await cicli.ConfigureAwait(false);
            lock (Blocco) foreach (var f in _fonti) f.Attive = 0;
        }

        async Task CicloSalvataggioAsync()
        {
            var ultimi = Mappa.Presenti;
            while (true)
            {
                await Task.Delay(_n.Opzioni.IntervalloSalvataggio, sessione.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (sessione.IsCancellationRequested) return;
                try
                {
                    ControllaMargine();
                    if (Mappa.Presenti is var ora && ora == ultimi) continue;
                    await SalvaAsync().ConfigureAwait(false);
                    ultimi = ora;
                }
                catch (ErroreStato e) { _n.Registro.Scrivi($"{Id.ToString()[..8]} stato non salvato ({e.InnerException?.GetType().Name}): riprovo"); }
                catch (ErroreDisco e)
                {
                    guasto = e;
                    await sessione.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
    }

    internal void InCorso(string? messaggio = null) => Cambia(StatoDownload.InCorso, messaggio);

    // ---- File parziale ----

    /// <summary>
    /// Confronta lo stato con cio' che c'e' davvero su disco. Non ci si fida dei byte oltre la fine del parziale;
    /// lo stato corretto si salva (due volte, per il .bak) PRIMA di allungare il file, altrimenti gli zeri sembrerebbero dati.
    /// </summary>
    private async Task<Esito?> RiconciliaAsync()
    {
        if (!_parzialeCreato) return null;
        var file = new FileInfo(PercorsoParziale);
        if (file.Exists)
        {
            if (Mappa.UltimoPresente <= file.Length) return null;
            _n.Registro.Scrivi($"{Id.ToString()[..8]} parziale più corto del previsto: si riscarica solo cio' che manca");
            lock (Blocco) Mappa = Mappa.Entro(file.Length);
            await SalvaAsync(ancheBak: true).ConfigureAwait(false);
            return null;
        }

        // Crash tra la rinomina finale e l'ultimo salvataggio: il lavoro e' finito.
        if (Dimensione is { } d && Mappa.Completa && new FileInfo(PercorsoFinale) is { Exists: true } finito && finito.Length == d)
        {
            Cambia(StatoDownload.Completato, _avviso);
            await SalvaSeSiPuoAsync().ConfigureAwait(false);
            return new(TipoEsito.Completo);
        }
        if (Mappa.Presenti > 0 && !Directory.Exists(Cartella))
            return new(TipoEsito.Errore, "La cartella di destinazione non è raggiungibile: ricollega il disco e riprendi. Lo stato è conservato.");

        _n.Registro.Scrivi($"{Id.ToString()[..8]} parziale mancante: si riparte da zero");
        lock (Blocco)
        {
            Mappa = new MappaSegmenti(Dimensione);
            (_parzialeCreato, _nomeParziale) = (false, null);
        }
        await SalvaAsync(ancheBak: true).ConfigureAwait(false);
        return null;
    }

    private async Task ApriParzialeAsync()
    {
        try
        {
            Directory.CreateDirectory(Cartella);
            ControllaSpazio();
            for (var tentativo = 0; !_parzialeCreato; tentativo++)
            {
                // Si annuncia il file prima di crearlo: dopo un crash qui il nome risulta comunque nostro.
                lock (Blocco) (_parzialeCreato, _nomeParziale) = (true, NomeFile);
                await SalvaAsync(ancheBak: true).ConfigureAwait(false);
                try { FileParziale.Crea(PercorsoParziale, Dimensione); }
                catch (IOException e) when ((e.HResult & 0xFFFF) is 80 or 183 && tentativo < 20)
                {
                    lock (Blocco) (_parzialeCreato, _nomeParziale) = (false, null);
                    _n.RiservaNome(this, NomeBase);
                }
                catch
                {
                    if (!File.Exists(PercorsoParziale)) lock (Blocco) (_parzialeCreato, _nomeParziale) = (false, null);
                    throw;
                }
            }
            var file = FileParziale.Apri(PercorsoParziale);
            lock (Blocco) _file = file;
            if (Dimensione is { } d && file.Lunghezza != d) file.ImpostaLunghezza(d);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    /// <summary>
    /// Se il flush finale fallisce, i byte scritti dopo l'ultimo salvataggio riuscito non sono certi: si torna a quella mappa.
    /// </summary>
    private async Task ChiudiParzialeAsync()
    {
        await _salvataggio.WaitAsync().ConfigureAwait(false);
        try
        {
            FileParziale? file;
            lock (Blocco) file = _file;
            if (file is null) return;
            try { await Task.Run(file.Flush).ConfigureAwait(false); }
            catch (ErroreDisco)
            {
                _n.Registro.Scrivi($"{Id.ToString()[..8]} flush finale fallito: si torna all'ultimo stato sicuro");
                lock (Blocco) Mappa = (_segmentiSicuri is null ? null : MappaSegmenti.Da(_segmentiSicuri, Dimensione)) ?? new MappaSegmenti(Dimensione);
            }
            lock (Blocco) _file = null;
            file.Dispose();
        }
        finally { _salvataggio.Release(); }
    }

    private long? Liberi() => _n.Opzioni.SpazioLibero?.Invoke(Cartella) ?? Disco.SpazioLibero(Cartella);

    /// <summary>Cio' che resta da occupare: un file sparse usa solo i blocchi gia' scritti, uno normale e' gia' tutto riservato.</summary>
    private void ControllaSpazio()
    {
        if (Dimensione is not { } totale || Liberi() is not { } liberi) return;
        var serve = totale - (_parzialeCreato ? Disco.Occupati(PercorsoParziale) : 0);
        if (serve > liberi)
            throw new ErroreDisco($"Spazio insufficiente: servono ancora {Disco.Quantita(serve)}, liberi {Disco.Quantita(liberi)}. I byte già scaricati sono al sicuro.");
    }

    private void ControllaMargine()
    {
        if (Liberi() is not { } liberi || liberi >= _n.Opzioni.MargineDisco) return;
        if (Dimensione is { } totale && totale - Mappa.Presenti <= liberi) return;
        throw new ErroreDisco(ErroreDisco.DiscoPieno);
    }

    // ---- Conclusione ----

    private async Task<Esito> FinalizzaAsync(CancellationToken ct)
    {
        await ChiudiParzialeAsync().ConfigureAwait(false);
        // Il flush puo' aver fallito e riportato indietro la mappa.
        if (Dimensione is not { } totale || !Mappa.Completa) return new(TipoEsito.Ricomincia, "Alcuni byte vanno riscaricati.");
        // Prima al sicuro, poi visibile: un'uccisione appena compare "Verifica" non deve far riscaricare nulla.
        await SalvaAsync().ConfigureAwait(false);
        Cambia(StatoDownload.Verifica);

        try
        {
            var file = new FileInfo(PercorsoParziale);
            if (file.Length > totale) using (var f = FileParziale.Apri(PercorsoParziale)) f.ImpostaLunghezza(totale);
            else if (file.Length < totale) return new(TipoEsito.Ricomincia, "Il file parziale è più corto del previsto.");

            if (_impronta is not null && !await ImprontaGiustaAsync(_impronta, ct).ConfigureAwait(false))
                return new(TipoEsito.Errore, "L'impronta non corrisponde: il file scaricato non è quello atteso. Controlla l'impronta o scegli Ricomincia.");

            await Task.Run(RifinisciAsync, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }

        Cambia(StatoDownload.Completato, _avviso);
        await SalvaSeSiPuoAsync().ConfigureAwait(false);
        return new(TipoEsito.Completo);
    }

    private async Task RifinisciAsync()
    {
        using (var file = File.OpenHandle(PercorsoParziale, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Disco.RendiSparse(file, false); // un disco virtuale o un'immagine sparse non si monta: a file pieno l'attributo non serve piu'
        // Prima della rinomina: il file finito non esiste mai senza il segno "viene da Internet". Senza URL, per privacy.
        try { await File.WriteAllTextAsync(PercorsoParziale + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n").ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { /* solo NTFS */ }

        for (var tentativo = 0; ; tentativo++)
        {
            try
            {
                Disco.ConPazienza(() => File.Move(PercorsoParziale, PercorsoFinale, overwrite: false));
                return;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 80 or 183 && tentativo < 20)
            {
                // Nel frattempo e' comparso un file con quel nome. Il parziale non si sposta: un crash qui non deve farlo perdere.
                _n.RiservaNome(this, NomeBase);
                await SalvaAsync(ancheBak: true).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> ImprontaGiustaAsync(string attesa, CancellationToken ct)
    {
        using var calcolo = IncrementalHash.CreateHash(attesa.Length switch
        {
            32 => HashAlgorithmName.MD5,
            40 => HashAlgorithmName.SHA1,
            64 => HashAlgorithmName.SHA256,
            _ => HashAlgorithmName.SHA512,
        });
        using var file = File.OpenHandle(PercorsoParziale, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        long posizione = 0;
        while (await RandomAccess.ReadAsync(file, buffer, posizione, ct).ConfigureAwait(false) is > 0 and var n)
        {
            calcolo.AppendData(buffer, 0, n);
            posizione += n;
        }
        return Convert.ToHexString(calcolo.GetHashAndReset()).Equals(attesa, StringComparison.OrdinalIgnoreCase);
    }
}
