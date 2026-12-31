using System.Text;

namespace Saetta.Collaudo;

/// <summary>Attrezzatura di una prova: cartelle proprie, server, scelte casuali ripetibili. La parte col motore e' in Motore/BancoMotore.cs.</summary>
sealed partial class Banco : IAsyncDisposable
{
    private readonly List<string> _note = [];
    private readonly List<IAsyncDisposable> _daChiudere = [];
    private readonly Lock _blocco = new();

    public Banco(string nome, string radice, int seme, CancellationToken scadenza)
    {
        Nome = nome;
        Radice = radice;
        Caso = new Random(seme);
        Scadenza = scadenza;
        // La destinazione e' annidata: un nome come ..\..\x resta sotto Radice e ControlliFinali lo scopre.
        Dati = Path.Combine(radice, "dati");
        Cartella = Path.Combine(radice, "a", "b", "scaricati");
        Directory.CreateDirectory(Dati);
        Directory.CreateDirectory(Cartella);
    }

    public string Nome { get; }
    public string Radice { get; }
    public string Dati { get; }
    public string Cartella { get; }
    public Random Caso { get; }
    public CancellationToken Scadenza { get; }
    public IReadOnlyList<string> Note { get { lock (_blocco) return [.. _note]; } }

    public void Nota(string testo) { lock (_blocco) _note.Add(testo); }

    public static void Esigi(bool condizione, string altrimenti)
    {
        if (!condizione) throw new ProvaFallita(altrimenti);
    }

    public T AllaFine<T>(T cosa) where T : IAsyncDisposable
    {
        lock (_blocco) _daChiudere.Add(cosa);
        return cosa;
    }

    public ServerGuasti NuovoServer(bool soloIPv4 = false)
    {
        var s = AllaFine(new ServerGuasti(soloIPv4));
        lock (_blocco) _server.Add(s);
        return s;
    }
    private readonly List<ServerGuasti> _server = [];
    /// <summary>Server creati dalla prova, in ordine.</summary>
    public IReadOnlyList<ServerGuasti> Server { get { lock (_blocco) return [.. _server]; } }

    public Contenuto NuovoContenuto(long dimensione) => new((ulong)Caso.NextInt64(1, long.MaxValue), dimensione);

    public async Task AttendiAsync(Func<bool> condizione, double secondi, string cosa)
    {
        var fine = Environment.TickCount64 + (long)(secondi * 1000);
        while (!condizione())
        {
            Scadenza.ThrowIfCancellationRequested();
            Esigi(Environment.TickCount64 < fine, $"dopo {secondi:0.#} s non e' successo: {cosa}. {Situazione()}");
            await Task.Delay(15, Scadenza);
        }
    }

    /// <summary>Testo per un'intestazione con i byte UTF-8 cosi' come sono (il server scrive in Latin1).</summary>
    public static string Grezzo(string testo) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(testo));

    public string Situazione()
    {
        var testo = new StringBuilder();
        SituazioneMotore(testo);
        List<ServerGuasti> server;
        lock (_blocco) server = [.. _server];
        foreach (var s in server)
        {
            testo.Append($"\nUltime richieste al server {s.Porta}:");
            foreach (var r in s.Richieste.TakeLast(6)) testo.Append("\n  ").Append(r);
        }
        return testo.ToString();
    }

    public void ControlliFinali()
    {
        foreach (var s in _server) Esigi(s.ErroriInterni == 0, $"difetto del server di prova, non del motore: {s.UltimoErrore}");
        var fuori = Directory.EnumerateFiles(Radice, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Dati + "\\", StringComparison.OrdinalIgnoreCase) && !f.StartsWith(Cartella + "\\", StringComparison.OrdinalIgnoreCase)
                     && !f.StartsWith(Path.Combine(Radice, "libera") + "\\", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Esigi(fuori.Count == 0, "file scritti fuori dalla cartella scelta: " + string.Join(", ", fuori.Select(f => Path.GetRelativePath(Cartella, f))));
        ControlliMotore();
    }

    partial void SituazioneMotore(StringBuilder testo);
    partial void ControlliMotore();
    partial void FermaMonitor();

    public async ValueTask DisposeAsync()
    {
        FermaMonitor();
        List<IAsyncDisposable> tutti;
        lock (_blocco) { tutti = [.. _daChiudere]; _daChiudere.Clear(); }
        tutti.Reverse();
        foreach (var x in tutti) await x.DisposeAsync();
    }

    public static void Elimina(string cartella)
    {
        // Il prefisso serve se il motore ha creato per errore nomi come CON o con punti finali.
        var estesa = @"\\?\" + Path.GetFullPath(cartella);
        for (var i = 0; i < 20; i++)
        {
            try { if (Directory.Exists(cartella)) Directory.Delete(estesa, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        Console.WriteLine($"Attenzione: non riesco a cancellare {cartella}");
    }
}
