using System.Collections.Concurrent;
using System.Diagnostics;
using Saetta.Contratti;
using Saetta.Motore;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>
/// Lato figlio: il collaudo rilanciato con --figlio, da uccidere a meta'. Argomenti: dati, cartella, url, connessioni, tempi (prove o veri).
/// Riprende cio' che trova; se l'elenco e' vuoto aggiunge l'indirizzo.
/// </summary>
static class ProcessoFiglio
{
    public static async Task<int> EseguiAsync(string[] a)
    {
        var (dati, cartella, url, connessioni) = (a[0], a[1], a[2], int.Parse(a[3]));
        var fine = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uscita = new Lock();
        void Scrivi(string riga) { lock (uscita) { Console.Out.WriteLine(riga); Console.Out.Flush(); } }

        var motore = new MotoreDownload(dati, a[4] == "veri" ? new OpzioniMotore { UsaProxySistema = false } : OpzioniMotore.PerProve());
        motore.Cambiato += v =>
        {
            Scrivi($"{v.Stato} {v.Scaricati}");
            if (v.Stato == StatoDownload.Completato) fine.TrySetResult(0);
            if (Definitivo(v.Stato) && v.Stato != StatoDownload.Completato) { Scrivi($"FALLITO {v.Messaggio}"); fine.TrySetResult(3); }
        };
        await motore.CaricaAsync();
        if (motore.Impostazioni.CartellaPredefinita != cartella) await motore.SalvaImpostazioniAsync(motore.Impostazioni with { CartellaPredefinita = cartella });
        var elenco = motore.Elenco();
        if (elenco.Count > 0) Scrivi($"RIPRESO {elenco[0].Stato} {elenco[0].Scaricati}");
        var id = elenco.Count > 0 ? elenco[0].Id : await motore.AggiungiAsync(new RichiestaDownload { Url = url, Cartella = cartella, Connessioni = connessioni });
        if (motore.Trova(id)?.Stato == StatoDownload.Completato) fine.TrySetResult(0);

        // Se il padre muore, stdin si chiude e il figlio non resta orfano.
        _ = Task.Run(async () =>
        {
            while (await Console.In.ReadLineAsync() is { } comando)
                if (comando == "pausa") { await motore.PausaAsync(id); Scrivi($"PAUSATO {motore.Trova(id)!.Scaricati}"); }
            Environment.Exit(9);
        });
        var codice = await fine.Task;
        await motore.DisposeAsync();
        Scrivi("FINE");
        return codice;
    }
}

/// <summary>Lato padre.</summary>
sealed class Figlio : IAsyncDisposable
{
    private readonly Process _processo;
    private readonly ConcurrentQueue<string> _righe = new();
    private readonly Banco _banco;

    public Figlio(Banco banco, string dati, string cartella, string url, int connessioni, bool tempiVeri = false)
    {
        _banco = banco;
        var programma = Environment.ProcessPath!;
        var avvio = new ProcessStartInfo(programma) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        // Con "dotnet Saetta.Collaudo.dll" il programma e' dotnet e serve anche la dll.
        if (Path.GetFileNameWithoutExtension(programma).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) avvio.ArgumentList.Add(typeof(Figlio).Assembly.Location);
        foreach (var x in (string[])["--figlio", dati, cartella, url, connessioni.ToString(), tempiVeri ? "veri" : "prove"]) avvio.ArgumentList.Add(x);
        _processo = Process.Start(avvio)!;
        _processo.OutputDataReceived += (_, e) => { if (e.Data is not null) _righe.Enqueue(e.Data); };
        _processo.ErrorDataReceived += (_, e) => { if (e.Data is not null) _righe.Enqueue("ERRORE " + e.Data); };
        _processo.BeginOutputReadLine();
        _processo.BeginErrorReadLine();
        banco.AllaFine(this);
    }

    public IReadOnlyList<string> Righe => [.. _righe];
    public bool Finito => _processo.HasExited;
    public string Ultime => string.Join(" | ", Righe.TakeLast(12));

    public async Task<string> AttendiRigaAsync(string inizio, double secondi)
    {
        string? trovata = null;
        await _banco.AttendiAsync(() => (trovata = Righe.FirstOrDefault(r => r.StartsWith(inizio, StringComparison.Ordinal))) is not null || Finito, secondi, $"riga \"{inizio}\" dal processo figlio ({Ultime})");
        return trovata ?? throw new ProvaFallita($"il processo figlio e' finito senza dire \"{inizio}\": {Ultime}");
    }

    public void Comanda(string testo) { _processo.StandardInput.WriteLine(testo); _processo.StandardInput.Flush(); }

    /// <summary>Terminazione brutale: nessun Dispose, nessun flush.</summary>
    public void Uccidi()
    {
        try { _processo.Kill(); } catch (InvalidOperationException) { }
        _processo.WaitForExit();
    }

    public async Task<int> FinisciAsync(double secondi)
    {
        await _banco.AttendiAsync(() => Finito, secondi, $"fine del processo figlio ({Ultime})");
        return _processo.ExitCode;
    }

    public ValueTask DisposeAsync()
    {
        if (!_processo.HasExited) Uccidi();
        _processo.Dispose();
        return ValueTask.CompletedTask;
    }
}
