using System.Buffers;
using System.Threading.Channels;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// Trasferimento con molte connessioni da una o piu' fonti.
/// Un solo coordinatore prende tutte le decisioni (chi parte, da dove, quando rallentare): le connessioni gli mandano
/// solo messaggi, quindi la politica non ha bisogno di blocchi. I segmenti non appartengono a una fonte: ogni connessione
/// prende un segmento dalla mappa e lo scarica dalla fonte che le e' stata assegnata.
/// </summary>
internal sealed class TrasferimentoParallelo(Scaricamento s, Nucleo n)
{
    private const int PassoCoordinatore = 100;
    private const long ProgressoVero = 64 * 1024;

    private sealed class Pezzo
    {
        public required Segmento Segmento { get; init; }
        public required Fonte Fonte { get; init; }
        public required Risoluzione Ris { get; init; }
        public required CancellationTokenSource Ferma { get; init; }
        public required Misuratore Misura { get; init; }
        public long Lanciato { get; } = Environment.TickCount64;
        public long UltimoDato;
        public long Ricevuti;
        public bool Valido, Spostato;
        public Task Lavoro = Task.CompletedTask;
    }

    /// <summary>Pezzo con Esito null = risposta valida, arrivano i dati; con Esito = finito. Fonte = verifica o rinnovo concluso.</summary>
    private readonly record struct Evento(Pezzo? Pezzo, Esito? Esito, Fonte? Fonte = null, Risoluzione? Risoluzione = null, bool Rinnovo = false);

    private readonly OpzioniMotore _o = n.Opzioni;
    private readonly ArrayPool<byte> _buffer = n.PrendiBuffer();
    private readonly Channel<Evento> _eventi = Channel.CreateUnbounded<Evento>(new() { SingleReader = true });
    private readonly List<Pezzo> _pezzi = [];
    private readonly List<Task> _verifiche = [];
    private int _verificheInCorso;
    private long _prossimoRiequilibrio;
    private Esito? _fine;

    private static long Ora => Environment.TickCount64;
    private static long Ms(TimeSpan t) => (long)t.TotalMilliseconds;

    public async Task<Esito> EseguiAsync(CancellationToken esterno)
    {
        using var tutto = CancellationTokenSource.CreateLinkedTokenSource(esterno);
        var ct = tutto.Token;
        foreach (var f in s.Fonti) f.AzzeraPolitica();
        Task<bool>? evento = null;
        try
        {
            while (true)
            {
                if (s.Mappa.Completa) return new(TipoEsito.Completo);
                if (_fine is not null) return _fine;
                CuraFonti(ct);
                TogliEccesso();
                Lancia(ct);
                Riequilibra();
                CambiaConnessioniLente();
                if (_pezzi.Count == 0 && _verificheInCorso == 0) return EsitoFinale();

                evento ??= _eventi.Reader.WaitToReadAsync(ct).AsTask();
                await Task.WhenAny(evento, Task.Delay(PassoCoordinatore, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!evento.IsCompleted) continue;
                evento = null;
                while (_eventi.Reader.TryRead(out var e)) Gestisci(e, ct);
            }
        }
        finally
        {
            // Nessuno deve scrivere dopo l'uscita: il file sta per essere salvato e chiuso.
            await tutto.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_pezzi.Select(p => p.Lavoro).Concat(_verifiche)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach (var p in _pezzi) { s.Mappa.Libera(p.Segmento); p.Ferma.Dispose(); }
            if (evento is not null) await ((Task)evento).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private Esito EsitoFinale()
    {
        // Un mirror in errore va ricontrollato alla prossima sessione, altrimenti lo si crederebbe ancora buono.
        foreach (var f in s.Fonti)
            if (f is { Principale: false, Stato: StatoFonte.Pronta, ErroriDiFila: > 0, UltimoEsito: { } errore }) s.NonPronta(f, errore);

        var p = s.Principale;
        var esito = p.UltimoEsito ?? new Esito(TipoEsito.Rete, p.Messaggio ?? "Connessione interrotta.");
        return p.Stato is StatoFonte.Pronta or StatoFonte.DaVerificare ? esito with { Tipo = esito.Tipo is TipoEsito.Rifiutato or TipoEsito.Cambiato ? TipoEsito.Rete : esito.Tipo } : s.EsitoSenzaFonti(esito);
    }

    // ---- Fonti ----

    private void CuraFonti(CancellationToken ct)
    {
        var ora = Ora;
        foreach (var f in s.Fonti)
        {
            if (f.Tetto == 0) f.AzzeraPolitica(); // aggiunta a download in corso
            if (f.Stato is StatoFonte.DaVerificare or StatoFonte.NonDisponibile && ora >= f.ProssimaProva) Verifica(f, rinnovo: false, ct);
            if (f.Limitata && ora >= f.ProssimaRisalita && f.Tetto < s.ConnessioniRichieste && f.Lanciate >= f.Tetto)
            {
                // Risalita: una connessione alla volta, con prudenza oltre il numero che il server aveva gia' rifiutato.
                f.Tetto++;
                f.ProssimaRisalita = ora + Ms(f.Tetto >= f.LimiteNoto ? f.IntervalloOltre : _o.IntervalloRisalita);
            }
        }
    }

    private void Verifica(Fonte f, bool rinnovo, CancellationToken ct)
    {
        if (!s.PrendiVerifica(f)) return;
        _verificheInCorso++;
        _verifiche.Add(Task.Run(async () =>
        {
            Esito? errore = new(TipoEsito.Rete);
            Risoluzione? ris = null;
            try { (errore, ris, _) = await s.PreparaAsync(f, saltaConservata: rinnovo, serveRange: true, daFermo: false, ct).ConfigureAwait(false); }
            catch (Exception e) { errore = Esito.Da(e); }
            finally
            {
                lock (s.Blocco) f.InVerifica = false;
                _eventi.Writer.TryWrite(new(null, errore, f, ris, rinnovo));
            }
        }, CancellationToken.None));
    }

    private int Funzionanti(Fonte f)
    {
        var limite = Ora - Math.Max(2000, Ms(_o.AttesaLettura) / 2);
        return _pezzi.Count(p => p.Fonte == f && p.Valido && Volatile.Read(ref p.UltimoDato) >= limite);
    }

    // ---- Lancio e distribuzione ----

    private bool PuoLanciare(Fonte f) =>
        f is { Stato: StatoFonte.Pronta, Ris.Range: true, InVerifica: false } && Ora >= f.NonPrimaDi && f.Lanciate < f.Tetto;

    /// <summary>Velocita' che ci si aspetta da una connessione in piu' su questa fonte: quella attuale divisa con le altre.</summary>
    private static double Resa(Fonte f, double media) => f.Misura.Velocita is > 0 and var v ? v / (f.Lanciate + 1) : media;

    private Fonte? ScegliFonte()
    {
        var pronte = s.Fonti.Where(PuoLanciare).ToList();
        if (pronte.Count <= 1) return pronte.FirstOrDefault();
        if (pronte.Find(f => f.Lanciate == 0) is { } ferma) return ferma; // senza provarla non se ne conosce la velocita'
        var media = pronte.Where(f => f.Misura.Velocita > 0).Select(f => f.Misura.Velocita / Math.Max(1, f.Lanciate)).DefaultIfEmpty(1).Average();
        return pronte.MaxBy(f => Resa(f, media));
    }

    private long Minimo()
    {
        var totale = s.Dimensione ?? long.MaxValue;
        return Math.Clamp(totale / (s.ConnessioniRichieste * 2L), Math.Min(_o.SegmentoMinimoAssoluto, _o.SegmentoMinimo), _o.SegmentoMinimo);
    }

    private void Lancia(CancellationToken ct)
    {
        var minimo = Minimo();
        while (_pezzi.Count < s.ConnessioniRichieste && ScegliFonte() is { } fonte && s.Mappa.Prendi(minimo) is { } segmento)
        {
            var pezzo = new Pezzo
            {
                Segmento = segmento,
                Fonte = fonte,
                Ris = fonte.Ris!,
                Ferma = CancellationTokenSource.CreateLinkedTokenSource(ct),
                Misura = new Misuratore(_o.FinestraVelocita),
            };
            fonte.Lanciate++;
            _pezzi.Add(pezzo);
            pezzo.Lavoro = Task.Run(() => LavoraAsync(pezzo), CancellationToken.None);
        }
    }

    private static void Sposta(Pezzo p)
    {
        p.Spostato = true;
        p.Ferma.Cancel();
    }

    /// <summary>L'utente ha ridotto le connessioni o ha tolto una fonte.</summary>
    private void TogliEccesso()
    {
        var fonti = s.Fonti;
        foreach (var p in _pezzi) if (!p.Spostato && !fonti.Contains(p.Fonte)) Sposta(p);
        var troppi = _pezzi.Count(p => !p.Spostato) - s.ConnessioniRichieste;
        foreach (var p in _pezzi.Where(p => !p.Spostato).OrderBy(p => p.Ricevuti).Take(Math.Max(0, troppi)).ToList()) Sposta(p);
    }

    private bool ConLimiti => n.Limite.Limite > 0 || s.LimiteProprio.Limite > 0;

    /// <summary>
    /// Con tutti i posti occupati una fonte nuova o piu' veloce resterebbe ferma: ogni tanto le si cede una connessione
    /// di quella che rende meno. Uno spostamento per volta, cosi' la velocita' misurata resta attendibile.
    /// </summary>
    private void Riequilibra()
    {
        if (Ora < _prossimoRiequilibrio || _pezzi.Count < s.ConnessioniRichieste || _pezzi.Exists(p => p.Spostato)) return;
        var candidata = s.Fonti.Where(PuoLanciare).OrderByDescending(f => f.Lanciate == 0).ThenByDescending(f => Resa(f, 0)).FirstOrDefault();
        if (candidata is null || (ConLimiti && candidata.Lanciate > 0)) return;
        var cedente = s.Fonti.Where(f => f != candidata && f.Lanciate > 1).MinBy(f => f.Misura.Velocita / f.Lanciate);
        if (cedente is null) return;
        if (candidata.Lanciate > 0 && Resa(candidata, 0) <= 1.5 * cedente.Misura.Velocita / cedente.Lanciate) return;
        _prossimoRiequilibrio = Ora + Ms(_o.IntervalloRiequilibrio);
        if (_pezzi.Where(p => p.Fonte == cedente).MinBy(p => p.Misura.Velocita) is { } pezzo) Sposta(pezzo);
    }

    /// <summary>
    /// Verso la fine resta spesso un ultimo tratto, troppo corto da dividere, su una connessione rimasta lenta:
    /// si riapre altrove dal punto in cui era.
    /// </summary>
    private void CambiaConnessioniLente()
    {
        if (ConLimiti || _pezzi.Count < 1 || _pezzi.Count >= s.ConnessioniRichieste || _pezzi.Exists(p => p.Spostato)) return;
        var media = s.Fonti.Where(f => f.Misura.Velocita > 0).Select(f => f.Misura.Velocita / Math.Max(1, f.Lanciate)).DefaultIfEmpty(0).Max();
        foreach (var p in _pezzi)
        {
            if (!p.Valido || Ora - p.Lanciato < 5000 || p.Segmento.Sostituzioni >= 3) continue;
            var (posizione, fine) = s.Mappa.Limiti(p.Segmento);
            var velocita = Math.Max(1, p.Misura.Velocita);
            if ((fine - posizione) / velocita < 10 || velocita > media / 4) continue;
            p.Segmento.Sostituzioni++;
            Sposta(p);
            return;
        }
    }

    // ---- Reazioni ----

    private void Gestisci(Evento e, CancellationToken ct)
    {
        if (e.Fonte is not null) { VerificaConclusa(e); return; }
        var p = e.Pezzo!;
        var f = p.Fonte;
        if (e.Esito is not { } esito)
        {
            p.Valido = true;
            lock (s.Blocco) f.Attive++;
            s.InCorso();
            // Avvio graduale: ogni connessione accettata ne permette altre due, quindi raddoppiano a ogni giro.
            if (!f.Limitata) f.Tetto = Math.Min(Impostazioni.ConnessioniMassime, f.Tetto + 2);
            return;
        }

        _pezzi.Remove(p);
        f.Lanciate--;
        if (p.Valido) lock (s.Blocco) f.Attive--;
        s.Mappa.Libera(p.Segmento);
        p.Ferma.Dispose();

        var progresso = p.Ricevuti >= ProgressoVero || esito.Tipo == TipoEsito.Completo;
        if (progresso) f.ErroriDiFila = f.RinnoviInutili = 0;
        if (p.Spostato || esito.Tipo == TipoEsito.Completo) return;
        if (esito.Tipo == TipoEsito.Errore) { _fine = esito; return; }
        f.UltimoEsito = esito;

        switch (esito.Tipo)
        {
            case TipoEsito.Rete when progresso:
                return; // caduta normale: il segmento riparte subito da dove era

            case TipoEsito.Cambiato:
                // Le altre connessioni della stessa fonte potrebbero gia' ricevere il file nuovo.
                foreach (var altro in _pezzi.Where(x => x.Fonte == f)) Sposta(altro);
                Rinnova(f, esito, ct);
                return;

            case TipoEsito.Rifiutato when Funzionanti(f) == 0:
                if (_pezzi.Exists(x => x.Fonte == f)) Frena(f, esito); // altre stanno ancora aspettando risposta: decide l'ultima
                else Rinnova(f, esito, ct);
                return;

            // Un link firmato puo' scadere mentre le connessioni gia' aperte continuano: si rinnova prima di pensare a un limite.
            case TipoEsito.Rifiutato when Ora - p.Ris.OttenutaA >= Ms(_o.EtaMinimaRinnovo) && Ora - f.UltimoRinnovo >= 3 * Ms(_o.EtaMinimaRinnovo):
                f.UltimoRinnovo = Ora;
                Verifica(f, rinnovo: true, ct);
                return;
        }

        if (Funzionanti(f) > 0) { Limita(f, p, esito); return; }
        Frena(f, esito);
        // Le altre fonti possono fare a meno di questa: la si riprova con calma.
        if (f.ErroriDiFila >= 3 && !_pezzi.Exists(x => x.Fonte == f) && s.Fonti.Exists(x => x != f && x.Stato == StatoFonte.Pronta)) s.NonPronta(f, esito);
    }

    private void Rinnova(Fonte f, Esito esito, CancellationToken ct)
    {
        if (++f.RinnoviInutili > 2)
        {
            // Interrogato di nuovo, il server ha sempre offerto il file di prima: si contraddice, non e' cambiato il file.
            if (esito.Tipo == TipoEsito.Cambiato)
                f.UltimoEsito = esito = new(TipoEsito.Incoerente, "Il server dà risposte che si contraddicono.") { SeNonTorna = esito };
            s.NonPronta(f, esito);
            return;
        }
        f.UltimoRinnovo = Ora;
        Verifica(f, rinnovo: true, ct);
    }

    private void VerificaConclusa(Evento e)
    {
        var f = e.Fonte!;
        _verificheInCorso--;
        if (!s.Fonti.Contains(f)) return;
        if (e.Esito is null)
        {
            s.Pronta(f, e.Risoluzione!);
            f.NonPrimaDi = 0;
            return;
        }
        // Il rinnovo e' fallito ma le connessioni aperte lavorano ancora: allora era un limite.
        if (e.Rinnovo && f.Stato == StatoFonte.Pronta && Funzionanti(f) > 0 && e.Esito.Tipo != TipoEsito.Cambiato) { Limita(f, null, e.Esito); return; }
        if (e.Esito.Tipo == TipoEsito.Cambiato && f.Principale && s.Mappa.Presenti == 0)
        {
            // Cambiato prima di scrivere qualcosa: non c'e' nulla da difendere, si riparte con il file nuovo.
            _fine = new(TipoEsito.Ricomincia, "Il file sul server è appena cambiato.");
            return;
        }
        f.UltimoEsito = e.Esito;
        s.NonPronta(f, e.Esito);
    }

    /// <summary>Nessuna connessione della fonte funziona: prima di riprovare si aspetta sempre di piu'.</summary>
    private void Frena(Fonte f, Esito esito)
    {
        var attesa = Math.Min(Ms(_o.AttesaRiprovaMassima), Ms(_o.AttesaRiprovaMinima) << Math.Min(6, f.ErroriDiFila++));
        f.NonPrimaDi = Math.Max(f.NonPrimaDi, Ora + Math.Max(attesa, Ms(esito.Attesa ?? TimeSpan.Zero)));
    }

    /// <summary>
    /// Regola 7: altre connessioni funzionano, quindi il server ne accetta solo un certo numero. Si dimezza una volta sola
    /// per ondata di rifiuti; le connessioni che lavorano non si toccano, si smette solo di rimpiazzarle.
    /// </summary>
    private void Limita(Fonte f, Pezzo? rifiutato, Esito esito)
    {
        var ora = Ora;
        var attesa = Math.Max(Ms(esito.Attesa ?? TimeSpan.Zero), Ms(_o.IntervalloRisalita));
        if (rifiutato is null || rifiutato.Lanciato >= f.UltimoDimezzamento)
        {
            var lavorano = Math.Max(1, Funzionanti(f));
            if (f.Limitata && f.Tetto > f.LimiteNoto)
            {
                // Tentativo oltre il limite conosciuto: si torna li' e si aspetta di piu' prima del prossimo.
                f.Tetto = f.LimiteNoto;
                f.IntervalloOltre = TimeSpan.FromMilliseconds(Math.Min(f.IntervalloOltre.TotalMilliseconds * 2, 300_000));
                attesa = Math.Max(attesa, Ms(f.IntervalloOltre));
            }
            else
            {
                f.LimiteNoto = lavorano;
                f.Tetto = Math.Max(1, Math.Min(f.Tetto, lavorano + 1) / 2);
                f.IntervalloOltre = _o.IntervalloRisalita * 6;
            }
            f.Limitata = true;
            f.UltimoDimezzamento = ora;
            f.ProssimaRisalita = ora + attesa;
        }
        if (esito.Attesa is { } chiesta) f.NonPrimaDi = Math.Max(f.NonPrimaDi, ora + Ms(chiesta));
        f.NonPrimaDi = Math.Max(f.NonPrimaDi, ora + Math.Min(200, Ms(_o.AttesaRiprovaMinima)));
    }

    // ---- Una connessione ----

    private async Task LavoraAsync(Pezzo p)
    {
        Esito esito;
        try { esito = await ScaricaAsync(p).ConfigureAwait(false); }
        catch (Exception e) { esito = p.Ferma.IsCancellationRequested ? new(TipoEsito.Spostato) : Esito.Da(e); }
        _eventi.Writer.TryWrite(new(p, esito));
    }

    private async Task<Esito> ScaricaAsync(Pezzo p)
    {
        var ct = p.Ferma.Token;
        var (mappa, segmento, fonte, ris) = (s.Mappa, p.Segmento, p.Fonte, p.Ris);
        while (true)
        {
            var (da, fine) = mappa.Limiti(segmento);
            if (da >= fine) return new(TipoEsito.Completo);
            var seInvariato = fonte.SenzaIfRange ? null : ris.SeInvariato;
            using var r = await n.Http.InviaAsync(fonte.Credenziali, ris.Url, (da, fine - 1), seInvariato, ct).ConfigureAwait(false);
            var dimensione = s.Dimensione ?? fine;
            if (r.Codice == 200)
            {
                if (Sonda.Controlla200(r, dimensione, ris, s.AttesiDa(fonte)) is { } diverso) return diverso;
                // Il file e' lo stesso ma If-Range non e' piaciuto: capita con ETag diversi tra server gemelli.
                if (seInvariato is not null) { fonte.SenzaIfRange = true; continue; }
                return new(TipoEsito.SenzaRange, "Il server ha smesso di accettare richieste parziali.");
            }
            if (r.Codice == 416 && r.Intervallo is { Length: { } totale } && totale != dimensione) return Sonda.Cambiato(dimensione, totale);
            if (r.Codice != 206) return Sonda.DaCodice(r, _o);
            if (Sonda.Controlla206(r, da, fine - 1, dimensione, ris, s.AttesiDa(fonte)) is { } errore) return errore;

            Volatile.Write(ref p.UltimoDato, Ora);
            _eventi.Writer.TryWrite(new(p, null));
            mappa.Misura(segmento, p.Misura);
            return await RiceviAsync(p, r, ct).ConfigureAwait(false);
        }
    }

    private async Task<Esito> RiceviAsync(Pezzo p, RispostaHttp r, CancellationToken ct)
    {
        var buffer = _buffer.Rent(_o.DimensioneBuffer);
        try
        {
            using var lettura = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                var (posizione, fine) = s.Mappa.Limiti(p.Segmento);
                if (posizione >= fine) return new(TipoEsito.Completo);
                var massimo = Math.Min(n.Limite.Porzione(_o.DimensioneBuffer), s.LimiteProprio.Porzione(_o.DimensioneBuffer));
                var letti = await s.LeggiConAttesaAsync(r, buffer.AsMemory(0, (int)Math.Min(massimo, fine - posizione)), lettura, ct).ConfigureAwait(false);
                if (letti == 0) return new(TipoEsito.Rete, "Il server ha chiuso la connessione prima della fine.");

                // Durante la lettura un'altra connessione puo' aver preso la coda del segmento: si scrive solo cio' che resta nostro.
                var (dove, utili) = s.Mappa.Prenota(p.Segmento, letti);
                if (utili > 0)
                {
                    await s.Parziale.ScriviAsync(buffer.AsMemory(0, utili), dove).ConfigureAwait(false);
                    s.Mappa.Conferma(p.Segmento);
                    p.Ricevuti += utili;
                    p.Misura.Aggiungi(utili);
                    p.Fonte.Misura.Aggiungi(utili);
                    s.Misura.Aggiungi(utili);
                }
                Volatile.Write(ref p.UltimoDato, Ora);
                if (utili < letti) return new(TipoEsito.Completo);

                Volatile.Write(ref p.UltimoDato, long.MaxValue); // ferma per il limite di velocita', non perche' il server tace
                await n.Limite.AttendiAsync(letti, ct).ConfigureAwait(false);
                await s.LimiteProprio.AttendiAsync(letti, ct).ConfigureAwait(false);
                Volatile.Write(ref p.UltimoDato, Ora);
            }
        }
        finally { _buffer.Return(buffer); }
    }
}
