using System.Buffers;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// Una sola connessione, dall'inizio alla fine: per i server senza Range o che non dicono la dimensione.
/// Se cade si ricomincia a leggere da zero, ma i byte gia' presenti non si riscrivono: si confrontano mentre passano,
/// quindi un file diverso viene scoperto prima di aggiungere anche un solo byte.
/// </summary>
internal sealed partial class Scaricamento
{
    private async Task<Esito> SequenzialeAsync(RispostaHttp? aperta, CancellationToken ct)
    {
        var fonte = Principale;
        var ris = fonte.Ris!;
        using var r = aperta ?? await _n.Http.InviaAsync(fonte.Credenziali, ris.Url, null, null, ct).ConfigureAwait(false);
        if (r.Codice is not (200 or 203)) return Sonda.DaCodice(r, _n.Opzioni);
        if (Sonda.Controlla200(r, Dimensione, ris, AttesiDa(fonte)) is { } errore) return errore;

        InCorso(Mappa.Presenti > 0 ? "Il server non permette di riprendere: rileggo la parte già scaricata per controllarla." : null);
        lock (Blocco) fonte.Attive = 1;

        using var specchi = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sorveglianza = SorvegliaSpecchiAsync(specchi.Token);
        var dati = ArrayPool<byte>.Shared.Rent(_n.Opzioni.DimensioneBuffer);
        var confronto = ArrayPool<byte>.Shared.Rent(_n.Opzioni.DimensioneBuffer);
        Segmento? attuale = null;
        long posizione = 0;
        try
        {
            using var lettura = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                var massimo = Math.Min(_n.Limite.Porzione(_n.Opzioni.DimensioneBuffer), LimiteProprio.Porzione(_n.Opzioni.DimensioneBuffer));
                var n = await LeggiConAttesaAsync(r, dati.AsMemory(0, massimo), lettura, ct).ConfigureAwait(false);
                if (n == 0) break;
                fonte.Misura.Aggiungi(n);
                Misura.Aggiungi(n);

                for (var fatti = 0; fatti < n;)
                {
                    var (presente, lunghezza, segmento) = Mappa.Classifica(posizione);
                    if (segmento is null) return new(TipoEsito.Cambiato, "Il file sul server è più lungo di prima.");
                    var tratto = (int)Math.Min(lunghezza, n - fatti);
                    if (presente)
                    {
                        if (await Parziale.LeggiAsync(confronto.AsMemory(0, tratto), posizione).ConfigureAwait(false) != tratto
                            || !confronto.AsSpan(0, tratto).SequenceEqual(dati.AsSpan(fatti, tratto)))
                            return new(TipoEsito.Cambiato, "Il file sul server non coincide con la parte già scaricata.");
                    }
                    else
                    {
                        if (attuale != segmento)
                        {
                            if (attuale is not null) Mappa.Libera(attuale);
                            Mappa.Occupa(attuale = segmento);
                            InCorso();
                        }
                        Mappa.Prenota(segmento, tratto);
                        await Parziale.ScriviAsync(dati.AsMemory(fatti, tratto), posizione).ConfigureAwait(false);
                        Mappa.Conferma(segmento);
                    }
                    posizione += tratto;
                    fatti += tratto;
                }

                if (Dimensione is not null && Mappa.Completa) return new(TipoEsito.Completo);
                if (sorveglianza is { IsCompletedSuccessfully: true, Result: true })
                    return new(TipoEsito.Ricomincia, "Un mirror permette più connessioni.");
                await _n.Limite.AttendiAsync(n, ct).ConfigureAwait(false);
                await LimiteProprio.AttendiAsync(n, ct).ConfigureAwait(false);
            }

            // Fine della risposta: vale come fine del file solo se i conti tornano.
            var attesa = Dimensione ?? r.Lunghezza ?? (r.FineIncerta ? _dimensioneNota : null);
            if (attesa is { } totale && posizione < totale) return new(TipoEsito.Rete, "Il server ha chiuso la connessione prima della fine.");
            if (Dimensione is null)
            {
                if (!Mappa.FissaFine(posizione)) return new(TipoEsito.Cambiato, "Il file sul server è più corto di prima.");
                lock (Blocco) Dimensione = posizione;
                if (r.FineIncerta && _dimensioneNota is null)
                    _avviso = "Il server non ha dichiarato la dimensione: non si può sapere se il file è intero, controllalo.";
            }
            return new(TipoEsito.Completo);
        }
        catch (Exception e) when (e is not ErroreDisco && !ct.IsCancellationRequested) { return Esito.Da(e); }
        finally
        {
            if (attuale is not null) Mappa.Libera(attuale);
            await specchi.CancelAsync().ConfigureAwait(false);
            await ((Task)sorveglianza).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ArrayPool<byte>.Shared.Return(dati);
            ArrayPool<byte>.Shared.Return(confronto);
        }
    }

    /// <summary>Una lettura con il limite di silenzio. Il timer si ferma subito dopo, cosi' disco e limiti di velocita' non contano.</summary>
    internal async ValueTask<int> LeggiConAttesaAsync(RispostaHttp r, Memory<byte> dove, CancellationTokenSource lettura, CancellationToken ct)
    {
        try
        {
            lettura.CancelAfter(_n.Opzioni.AttesaLettura);
            var flusso = await r.Corpo.ReadAsStreamAsync(lettura.Token).ConfigureAwait(false);
            var n = await flusso.ReadAsync(dove, lettura.Token).ConfigureAwait(false);
            lettura.CancelAfter(Timeout.InfiniteTimeSpan);
            return n;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
    }

    /// <summary>
    /// La principale non sa dare pezzi, ma un mirror forse si': appena ci sono abbastanza byte su disco lo si confronta.
    /// true = ce n'e' uno pronto e conviene passare alle connessioni in parallelo.
    /// </summary>
    private async Task<bool> SorvegliaSpecchiAsync(CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(200, ct).ConfigureAwait(false);
            if (Dimensione is null || Mappa.Presenti < (long)CampioniMinimi * _n.Opzioni.DimensioneCampione) continue;
            foreach (var f in Fonti)
            {
                if (f.Principale || f.Stato is StatoFonte.FileDiverso || Environment.TickCount64 < f.ProssimaProva) continue;
                if (f.Stato == StatoFonte.Pronta || await VerificaInSessioneAsync(f, ct).ConfigureAwait(false)) return true;
            }
        }
    }
}
