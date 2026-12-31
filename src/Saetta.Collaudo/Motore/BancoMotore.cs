using System.Diagnostics;
using System.Text;
using Saetta.Contratti;
using Saetta.Motore;

namespace Saetta.Collaudo;

/// <summary>Parte del banco che guida il motore solo attraverso <see cref="IMotore"/>.</summary>
sealed partial class Banco
{
    private IMotore? _motore;
    private CancellationTokenSource? _fineMonitor;
    private Task _monitor = Task.CompletedTask;
    private readonly List<string> _violazioni = [];
    private readonly Dictionary<Guid, List<(double Quando, StatoDownload Stato)>> _storia = [];
    private readonly HashSet<Guid> _regressoAmmesso = [];

    public IMotore Motore => _motore ?? throw new InvalidOperationException("motore non aperto");
    /// <summary>Tempi del motore: brevi per non aspettare minuti, le soglie sui byte sono quelle vere.</summary>
    public OpzioniMotore Opzioni { get; set; } = OpzioniMotore.PerProve();
    public Stopwatch Orologio { get; } = Stopwatch.StartNew();
    /// <summary>Massimo di download attivi insieme (Connessione, InCorso) visto dal controllo continuo.</summary>
    public int PiccoAttivi { get; private set; }

    public async Task<IMotore> ApriAsync(Func<Impostazioni, Impostazioni>? cambia = null, string? dati = null)
    {
        var motore = new MotoreDownload(dati ?? Dati, Opzioni);
        _motore = AllaFine((IMotore)motore);
        await motore.CaricaAsync(Scadenza);
        // Mai la cartella Download vera dell'utente, neanche se una prova dimentica Cartella.
        var nuove = motore.Impostazioni with { CartellaPredefinita = Cartella };
        nuove = cambia?.Invoke(nuove) ?? nuove;
        if (nuove != motore.Impostazioni) await motore.SalvaImpostazioniAsync(nuove);
        _fineMonitor = new CancellationTokenSource();
        _monitor = Task.Run(() => SorvegliaAsync(motore, _fineMonitor.Token));
        return motore;
    }

    public async Task ChiudiAsync()
    {
        FermaMonitor();
        await _monitor;
        var motore = Motore;
        lock (_blocco) _daChiudere.Remove(motore);
        _motore = null;
        await motore.DisposeAsync();
    }

    partial void FermaMonitor() => _fineMonitor?.Cancel();

    /// <summary>Regola 1: i byte presenti non calano mai, salvo che la prova li abbia tolti di proposito.</summary>
    public void AmmettiRegresso(Guid id) { lock (_blocco) _regressoAmmesso.Add(id); }

    private async Task SorvegliaAsync(IMotore motore, CancellationToken ct)
    {
        var massimi = new Dictionary<Guid, long>();
        while (!ct.IsCancellationRequested)
        {
            var attivi = 0;
            foreach (var v in motore.Elenco())
            {
                if (v.Stato is StatoDownload.Connessione or StatoDownload.InCorso) attivi++;
                lock (_blocco)
                {
                    var storia = _storia.TryGetValue(v.Id, out var s) ? s : _storia[v.Id] = [];
                    if (storia.Count == 0 || storia[^1].Stato != v.Stato) storia.Add((Orologio.Elapsed.TotalSeconds, v.Stato));
                    var massimo = massimi.GetValueOrDefault(v.Id);
                    if (_regressoAmmesso.Contains(v.Id)) massimo = 0;
                    else if (v.Scaricati < massimo) _violazioni.Add($"i byte presenti di {v.NomeFile} sono scesi da {massimo} a {v.Scaricati} (stato {v.Stato})");
                    massimi[v.Id] = Math.Max(massimo, v.Scaricati);
                    if (v.Dimensione is { } d && v.Scaricati > d) _violazioni.Add($"{v.NomeFile}: {v.Scaricati} byte presenti su {d}");
                }
            }
            PiccoAttivi = Math.Max(PiccoAttivi, attivi);
            try { await Task.Delay(20, ct); } catch (OperationCanceledException) { return; }
        }
    }

    partial void ControlliMotore()
    {
        lock (_blocco) Esigi(_violazioni.Count == 0, string.Join("\n", _violazioni.Distinct().Take(5)));
    }

    public string Storia(Guid id) { lock (_blocco) return _storia.TryGetValue(id, out var s) ? string.Join(" > ", s.Select(x => $"{x.Stato}@{x.Quando:0.0}")) : "nessuno"; }
    public bool Passato(Guid id, StatoDownload stato) { lock (_blocco) return _storia.TryGetValue(id, out var s) && s.Any(x => x.Stato == stato); }

    partial void SituazioneMotore(StringBuilder testo)
    {
        try
        {
            foreach (var v in _motore?.Elenco() ?? [])
            {
                testo.Append($"\n{v.NomeFile}: {v.Stato}, {v.Scaricati}/{v.Dimensione?.ToString() ?? "?"}, connessioni {v.ConnessioniAttive}, messaggio \"{v.Messaggio}\", stati {Storia(v.Id)}");
                if (v.Fonti.Count > 1) foreach (var f in v.Fonti) testo.Append($"\n  fonte {f.Url}: {f.Stato}, connessioni {f.ConnessioniAttive}, \"{f.Messaggio}\"");
            }
        }
        catch (Exception e) { testo.Append($"\n(motore non interrogabile: {e.Message})"); }
    }

    public RichiestaDownload Chiedi(string url, int connessioni = 8, string? nome = null) =>
        new() { Url = url, Cartella = Cartella, Connessioni = connessioni, NomeFile = nome };

    public Task<Guid> AggiungiAsync(string url, int connessioni = 8) => Motore.AggiungiAsync(Chiedi(url, connessioni));

    public VoceDownload Voce(Guid id) => Motore.Trova(id) ?? throw new ProvaFallita("il download e' sparito dall'elenco");

    public static bool Definitivo(StatoDownload s) => s is StatoDownload.Completato or StatoDownload.Errore or StatoDownload.LinkScaduto or StatoDownload.FileCambiato;

    public async Task<VoceDownload> AttendiStatoAsync(Guid id, double secondi, params StatoDownload[] attesi)
    {
        var fine = Environment.TickCount64 + (long)(secondi * 1000);
        while (true)
        {
            Scadenza.ThrowIfCancellationRequested();
            var v = Voce(id);
            if (attesi.Contains(v.Stato)) return v;
            Esigi(!Definitivo(v.Stato), $"stato {v.Stato} (\"{v.Messaggio}\") invece di {string.Join("/", attesi)}. {Situazione()}");
            Esigi(Environment.TickCount64 < fine, $"dopo {secondi:0.#} s lo stato e' {v.Stato} invece di {string.Join("/", attesi)}. {Situazione()}");
            await Task.Delay(10, Scadenza);
        }
    }

    public async Task<VoceDownload> AttendiByteAsync(Guid id, long quanti, double secondi = 30)
    {
        await AttendiAsync(() => Voce(id).Scaricati >= quanti || Definitivo(Voce(id).Stato), secondi, $"{quanti} byte scaricati");
        var v = Voce(id);
        Esigi(v.Scaricati >= quanti, $"fermo a {v.Scaricati} byte nello stato {v.Stato} (\"{v.Messaggio}\"). {Situazione()}");
        return v;
    }

    /// <summary>Aggiunge, aspetta i byte indicati e mette in pausa controllando il parziale su disco.</summary>
    public async Task<VoceDownload> FinoAPausaAsync(RichiestaDownload richiesta, long quanti, Contenuto c)
    {
        var id = await Motore.AggiungiAsync(richiesta);
        await AttendiByteAsync(id, quanti);
        await Motore.PausaAsync(id);
        var v = Voce(id);
        Esigi(v.Stato == StatoDownload.InPausa, $"dopo PausaAsync lo stato e' {v.Stato}");
        VerificaParziale(v, c);
        return v;
    }

    /// <summary>Aspetta il completamento e confronta il risultato con SHA-256.</summary>
    public async Task<VoceDownload> CompletaAsync(Guid id, Contenuto atteso, double secondi = 40, Contenuto? altro = null)
    {
        var v = await AttendiStatoAsync(id, secondi, StatoDownload.Completato);
        VerificaFinito(v, atteso, altro);
        return v;
    }

    public static void VerificaFinito(VoceDownload v, Contenuto atteso, Contenuto? altro = null)
    {
        Esigi(File.Exists(v.PercorsoFinale), $"Completato, ma il file {v.NomeFile} non esiste");
        var differenza = atteso.Confronta(v.PercorsoFinale, altro);
        Esigi(differenza is null, $"FILE ROVINATO in stato Completato: {differenza}");
        Esigi(!File.Exists(Parziale(v)), "Completato, ma il parziale e' rimasto");
        Esigi(v.Scaricati == atteso.Dimensione && v.Dimensione == atteso.Dimensione, $"Completato con {v.Scaricati}/{v.Dimensione} invece di {atteso.Dimensione}");
    }

    public static string Parziale(VoceDownload v) => v.PercorsoFinale + Marchio.EstensioneParziale;

    public static List<(long Da, long A)> Presenti(VoceDownload v) =>
        [.. v.Segmenti.Where(s => s.Scaricati > 0).Select(s => (s.Inizio, s.Inizio + s.Scaricati))];

    /// <summary>Lo stato dichiara solo byte che su disco ci sono davvero e sono giusti. Da usare a download fermo.</summary>
    public static void VerificaParziale(VoceDownload v, Contenuto atteso)
    {
        Esigi(File.Exists(Parziale(v)), $"nello stato {v.Stato} il parziale non esiste piu'");
        var presenti = Presenti(v);
        Esigi(presenti.Sum(p => p.A - p.Da) == v.Scaricati, $"i segmenti contengono {presenti.Sum(p => p.A - p.Da)} byte ma Scaricati dice {v.Scaricati}");
        foreach (var (da, a) in presenti)
        {
            var errore = atteso.ConfrontaTratto(Parziale(v), da, a);
            Esigi(errore is null, $"nel parziale il tratto {da}-{a}, dichiarato presente, e' sbagliato: {errore}");
        }
    }

    /// <summary>Byte gia' presenti prima della ripresa che il server ha dovuto inviare di nuovo.</summary>
    public static long Riscaricati(IEnumerable<Richiesta> dopo, IReadOnlyList<(long Da, long A)> presenti) =>
        dopo.Where(r => r.CorpoDelFile && r.Inviati > 0)
            .Sum(r => presenti.Sum(p => Math.Max(0, Math.Min(p.A, r.Inizio + r.Inviati) - Math.Max(p.Da, r.Inizio))));

    /// <summary>Byte gia' presenti riscaricati: la soglia copre sonda e campioni, su file di molti MiB.</summary>
    public void ControllaRipresa(Risorsa r, double dopoIl, VoceDownload ferma, Contenuto c, long soglia = 256 * 1024)
    {
        var dopo = r.Richieste.Where(q => q.Quando >= dopoIl).ToList();
        var riscaricati = Riscaricati(dopo, Presenti(ferma));
        Nota($"presenti {MB(ferma.Scaricati)}, di questi riscaricati {riscaricati} byte; mancavano {MB(c.Dimensione - ferma.Scaricati)}, inviati dopo la ripresa {MB(dopo.Sum(q => q.CorpoDelFile ? q.Inviati : 0))}");
        Esigi(riscaricati <= soglia, $"riscaricati {riscaricati} byte gia' presenti (soglia {soglia})");
    }

    public static string MB(long n) => $"{n / 1048576.0:0.00} MiB";
}
