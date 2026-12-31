using System.Buffers;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// Importa il parziale di un altro programma.
///
/// Compromesso: confrontare ogni byte con il server equivarrebbe a riscaricare tutto, quindi si va a campioni. Il file si divide in
/// tratti senza zone vuote e poi in blocchi (al massimo circa 512, almeno 1 MB l'uno); di ogni blocco si chiedono al server
/// l'inizio e la fine (16 KB ciascuno). Il blocco si tiene solo se entrambi combaciano, altrimenti si riscarica tutto.
/// Funziona perche' questi programmi scrivono ogni segmento in ordine e lasciano a zero cio' che manca: i guasti stanno ai bordi,
/// ed e' li' che si guarda. Costa al massimo circa 16 MB di traffico. Non puo' scoprire byte rovinati in mezzo a un blocco, ne' un buco
/// sotto 1 KB: per quella certezza serve un'impronta attesa, che si controlla alla fine. Senza impronta il file finito porta un avviso.
/// </summary>
internal sealed partial class Scaricamento
{
    private const int Pagina = 4096;
    /// <summary>Un buco di almeno 1023 byte contiene per forza un settore intero a zero, comunque sia allineato.</summary>
    private const int Settore = 512;
    private const int CampioneImportazione = 16 * 1024;

    public async Task ImportaAsync(string percorso, CancellationToken ct)
    {
        var principale = Principale;
        var p = await PreparaAsync(principale, saltaConservata: false, serveRange: false, daFermo: true, ct).ConfigureAwait(false);
        p.Aperta?.Dispose();
        if (p.Errore is not null) throw new InvalidOperationException($"Impossibile importare: {p.Errore.Messaggio}");
        if (!p.Risoluzione!.Range || p.Risoluzione.Dimensione is not (> 0 and { } dimensione))
            throw new InvalidOperationException("Impossibile importare: il server non accetta richieste parziali, quindi non si può controllare che cosa è già stato scaricato.");
        Adotta(principale, p.Risoluzione);
        if (!_nomeDefinitivo)
        {
            NomeBase = NomiFile.Pulisci(NomeDa(principale), Cartella);
            _n.RiservaNome(this, NomeBase);
        }

        try
        {
            await Task.Run(ApriParzialeAsync, ct).ConfigureAwait(false);
            // L'originale si apre in sola lettura e senza pretese: l'altro programma puo' averlo ancora aperto.
            using var originale = File.OpenHandle(percorso, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var tratti = await CopiaPieniAsync(originale, dimensione, ct).ConfigureAwait(false);

            var misuraBlocco = Math.Max(1024 * 1024, dimensione / 512);
            var blocchi = tratti.SelectMany(t => Dividi(t, misuraBlocco)).ToList();
            var buoni = new bool[blocchi.Count];
            await Parallel.ForAsync(0, blocchi.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, fermo) =>
                buoni[i] = await BloccoGiustoAsync(blocchi[i], fermo).ConfigureAwait(false)).ConfigureAwait(false);

            var confermati = new List<(long Da, long A)>();
            foreach (var (da, a) in blocchi.Where((_, i) => buoni[i]))
            {
                if (confermati.Count > 0 && confermati[^1].A == da) confermati[^1] = (confermati[^1].Da, a);
                else confermati.Add((da, a));
            }
            lock (Blocco)
            {
                Mappa = MappaSegmenti.DaZone(confermati, dimensione);
                if (_impronta is null && confermati.Count > 0)
                    _avviso = "La parte importata da un altro programma è stata controllata solo a campioni: se il file non si apre, scegli Ricomincia.";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
        finally { await ChiudiParzialeAsync().ConfigureAwait(false); }
        await SalvaAsync(ancheBak: true).ConfigureAwait(false);
        _n.Registro.Scrivi($"{Id.ToString()[..8]} importati {Mappa.Presenti} byte su {dimensione}");
    }

    private static IEnumerable<(long Da, long A)> Dividi((long Da, long A) tratto, long misura)
    {
        for (var da = tratto.Da; da < tratto.A;)
        {
            // Un avanzo piccolo si unisce al blocco precedente.
            var a = tratto.A - da < misura * 3 / 2 ? tratto.A : da + misura;
            yield return (da, a);
            da = a;
        }
    }

    /// <summary>
    /// Copia solo le zone non vuote e ne restituisce i confini. L'ultima pagina prima di una zona vuota si scarta: puo' essere scritta a meta'.
    /// Le zone piu' corte del minimo si riscaricano: tenerle creerebbe migliaia di segmenti minuscoli.
    /// </summary>
    private async Task<List<(long Da, long A)>> CopiaPieniAsync(Microsoft.Win32.SafeHandles.SafeFileHandle originale, long dimensione, CancellationToken ct)
    {
        var minimo = Math.Max(256 * 1024, dimensione / 4096);
        var limite = Math.Min(dimensione, RandomAccess.GetLength(originale));
        var tratti = new List<(long Da, long A)>();
        long inizio = -1;
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            for (long posizione = 0; posizione < limite;)
            {
                ct.ThrowIfCancellationRequested();
                var letti = await FileParziale.LeggiTuttoAsync(originale, buffer.AsMemory(0, (int)Math.Min(1024 * 1024, limite - posizione)), posizione).ConfigureAwait(false);
                if (letti == 0) break;
                var pieno = false;
                for (var o = 0; o < letti; o += Settore)
                {
                    var vuota = buffer.AsSpan(o, Math.Min(Settore, letti - o)).IndexOfAnyExcept((byte)0) < 0;
                    pieno |= !vuota;
                    // Il primo settore dopo un vuoto puo' cominciare con gli ultimi zeri del buco: si parte da quello dopo.
                    if (!vuota && inizio < 0) inizio = posizione + o == 0 ? 0 : posizione + o + Settore;
                    if (vuota) Chiudi(posizione + o);
                }
                if (pieno) await Parziale.ScriviAsync(buffer.AsMemory(0, letti), posizione).ConfigureAwait(false);
                posizione += letti;
            }
            // Se il file dell'altro programma finisce prima della fine vera, anche l'ultima pagina e' dubbia.
            if (limite == dimensione) { if (inizio >= 0 && inizio < limite) tratti.Add((inizio, limite)); }
            else Chiudi((limite + Pagina - 1) / Pagina * Pagina);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return tratti;

        void Chiudi(long fine)
        {
            if (inizio >= 0 && Math.Min(fine - Pagina, limite) - inizio >= minimo) tratti.Add((inizio, Math.Min(fine - Pagina, limite)));
            inizio = -1;
        }
    }

    private async Task<bool> BloccoGiustoAsync((long Da, long A) blocco, CancellationToken ct)
    {
        var n = (int)Math.Min(CampioneImportazione, blocco.A - blocco.Da);
        return await UgualeAsync(blocco.A - n).ConfigureAwait(false) && (blocco.A - blocco.Da == n || await UgualeAsync(blocco.Da).ConfigureAwait(false));

        async Task<bool> UgualeAsync(long da)
        {
            var nostri = new byte[n];
            if (await Parziale.LeggiAsync(nostri, da).ConfigureAwait(false) != n) return false;
            var f = Principale;
            for (var tentativo = 0; tentativo < 4; tentativo++)
            {
                try
                {
                    var suoi = await Sonda.LeggiPezzoAsync(_n.Http, f.Credenziali, f.Ris!, da, n, AttesiDa(f), _n.Opzioni, ct).ConfigureAwait(false);
                    return nostri.AsSpan().SequenceEqual(suoi);
                }
                catch (ErroreEsito e) when (e.Esito.Temporaneo)
                {
                    var attesa = _n.Opzioni.AttesaRiprovaMinima * (1 << tentativo);
                    await Task.Delay(e.Esito.Attesa is { } chiesta && chiesta > attesa ? chiesta : attesa, ct).ConfigureAwait(false);
                }
                catch (ErroreEsito) { return false; }
            }
            return false; // non confermato: si riscarica
        }
    }
}
