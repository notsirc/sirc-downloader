using System.Diagnostics;
using System.Reflection;

namespace Saetta.Collaudo;

/// <summary>Segna un metodo statico <c>Task Metodo(Banco banco)</c> come prova.</summary>
[AttributeUsage(AttributeTargets.Method)]
sealed class ProvaAttribute(string nome) : Attribute
{
    public string Nome { get; } = nome;
    public int Secondi { get; init; } = 60;
    /// <summary>Misura tempi o velocita': si esegue quando non c'e' altro in corso.</summary>
    public bool DaSola { get; init; }
}

sealed class ProvaFallita(string messaggio) : Exception(messaggio);

static class Programma
{
    private const string Aiuto = """
        Collaudo di Saetta. Uso: Saetta.Collaudo [filtri] [opzioni]

          filtri            esegue solo le prove il cui nome contiene uno dei testi; !testo le esclude
          --elenco          mostra i nomi delle prove ed esce
          --seme N          ripete le stesse scelte casuali
          --insieme N       prove contemporanee (predefinito 4)
          --volte N         ripete ogni prova N volte
          --cartella P      cartella per i file temporanei
          --conserva        non cancella i file delle prove fallite
          --grandi          aggiunge lo scaricamento completo di un file oltre 4 GB
        """;

    /// <summary>Chiesto da riga di comando: scrive davvero piu' di 4 GB.</summary>
    public static bool Grandi { get; private set; }

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args is ["--figlio", ..]) return await Figlio(args[1..]);

        var filtri = new List<string>();
        int seme = Random.Shared.Next(1, 1_000_000), insieme = 4, volte = 1;
        string? cartella = null;
        bool conserva = false, elenco = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Valore() => ++i < args.Length ? args[i] : throw new ArgumentException($"Manca il valore di {args[i - 1]}");
            switch (args[i])
            {
                case "--seme": seme = int.Parse(Valore()); break;
                case "--insieme": insieme = Math.Max(1, int.Parse(Valore())); break;
                case "--volte": volte = Math.Max(1, int.Parse(Valore())); break;
                case "--cartella": cartella = Valore(); break;
                case "--conserva": conserva = true; break;
                case "--elenco": elenco = true; break;
                case "--grandi": Grandi = true; break;
                case var a when a.StartsWith("--", StringComparison.Ordinal): Console.WriteLine(Aiuto); return 2;
                default: filtri.Add(args[i]); break;
            }
        }

        var si = filtri.Where(f => !f.StartsWith('!')).ToList();
        var no = filtri.Where(f => f.StartsWith('!')).Select(f => f[1..]).ToList();
        var prove = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Select(m => (Metodo: m, Dati: m.GetCustomAttribute<ProvaAttribute>()))
            .Where(p => p.Dati is not null)
            .Select(p => new Prova(p.Dati!, p.Metodo.CreateDelegate<Func<Banco, Task>>()))
            .Where(p => (si.Count == 0 || si.Any(f => Corrisponde(p.Dati.Nome, f)))
                     && !no.Any(f => Corrisponde(p.Dati.Nome, f)))
            .OrderBy(p => p.Dati.Nome, StringComparer.Ordinal)
            .ToList();
        if (elenco) { foreach (var p in prove) Console.WriteLine(p.Dati.Nome); return 0; }
        if (prove.Count == 0) { Console.WriteLine("Nessuna prova corrisponde al filtro."); return 2; }
        if (volte > 1) prove = [.. prove.SelectMany(p => Enumerable.Repeat(p, volte))];

        var radice = Path.Combine(Path.GetFullPath(cartella ?? Path.GetTempPath()), $"saetta-collaudo-{Environment.ProcessId}");
        Directory.CreateDirectory(radice);
        Console.WriteLine($"Seme {seme} (per ripetere: --seme {seme}). Prove: {prove.Count}, insieme: {insieme}.");
        Console.WriteLine();

        var tempo = Stopwatch.StartNew();
        var falliti = new List<string>();
        var passate = 0;
        async Task Esegui(Prova p, int numero)
        {
            // Il seme dipende dal nome, cosi' una prova filtrata ripete le stesse scelte dell'esecuzione completa.
            var suo = unchecked(seme + (int)Seme(p.Dati.Nome) + numero % volte);
            var (errore, durata, note) = await EseguiAsync(p, Path.Combine(radice, $"{numero:000}"), suo, conserva);
            lock (falliti)
            {
                if (errore is null) passate++; else falliti.Add(p.Dati.Nome);
                Console.WriteLine($"{(errore is null ? "PASSA    " : "FALLISCE ")} {p.Dati.Nome}  ({durata.TotalSeconds:0.0} s)");
                foreach (var n in note) Console.WriteLine($"            {n}");
                if (errore is not null) Console.WriteLine($"          > {errore.Replace("\n", "\n            ")}");
            }
        }

        var numerate = prove.Select((p, i) => (p, i)).ToList();
        await Parallel.ForEachAsync(numerate.Where(x => !x.p.Dati.DaSola), new ParallelOptions { MaxDegreeOfParallelism = insieme }, async (x, _) => await Esegui(x.p, x.i));
        foreach (var (p, i) in numerate.Where(x => x.p.Dati.DaSola)) await Esegui(p, i);

        if (!conserva || falliti.Count == 0) Banco.Elimina(radice);
        else Console.WriteLine($"\nFile delle prove fallite in {radice}");
        Console.WriteLine();
        Console.WriteLine($"Passate {passate} su {prove.Count} in {tempo.Elapsed.TotalSeconds:0} s. Seme {seme}.");
        if (falliti.Count > 0) Console.WriteLine($"FALLITE {falliti.Count}: {string.Join(", ", falliti.Distinct().Order())}");
        return falliti.Count == 0 ? 0 : 1;
    }

    /// <summary>Un filtro che comincia con una cifra indica il gruppo ("16-" non deve prendere "09-416-...").</summary>
    private static bool Corrisponde(string nome, string filtro) => filtro.Length > 0 && char.IsAsciiDigit(filtro[0])
        ? nome.StartsWith(filtro, StringComparison.OrdinalIgnoreCase)
        : nome.Contains(filtro, StringComparison.OrdinalIgnoreCase);

    private sealed record Prova(ProvaAttribute Dati, Func<Banco, Task> Corpo);

    private static uint Seme(string nome) => nome.Aggregate(2166136261u, (h, c) => (h ^ c) * 16777619u) & 0xFFFFFF;

    private static async Task<(string? Errore, TimeSpan Durata, IReadOnlyList<string> Note)> EseguiAsync(Prova prova, string cartella, int seme, bool conserva)
    {
        var orologio = Stopwatch.StartNew();
        using var scadenza = new CancellationTokenSource();
        var banco = new Banco(prova.Dati.Nome, cartella, seme, scadenza.Token);
        string? errore = null;
        try
        {
            var corpo = Task.Run(() => prova.Corpo(banco));
            if (await Task.WhenAny(corpo, Task.Delay(TimeSpan.FromSeconds(prova.Dati.Secondi))) != corpo)
            {
                errore = $"tempo massimo di {prova.Dati.Secondi} s superato. {banco.Situazione()}";
                scadenza.Cancel();
                await Task.WhenAny(corpo, Task.Delay(3000));
                _ = corpo.ContinueWith(t => t.Exception, TaskScheduler.Default);
            }
            else
            {
                await corpo;
                banco.ControlliFinali();
            }
        }
        catch (ProvaFallita e) { errore = e.Message; }
        catch (Exception e) { errore = $"eccezione inattesa: {e}"; }
        var durata = orologio.Elapsed;

        scadenza.Cancel();
        try
        {
            var chiusura = banco.DisposeAsync().AsTask();
            if (await Task.WhenAny(chiusura, Task.Delay(20_000)) != chiusura) errore ??= "la chiusura (DisposeAsync) non e' finita entro 20 s";
            else await chiusura;
        }
        catch (Exception e) { errore ??= $"errore in chiusura: {e}"; }
        if (errore is null || !conserva) Banco.Elimina(cartella);
        return (errore, durata, banco.Note);
    }

    private static Task<int> Figlio(string[] args)
    {
        var metodo = Type.GetType("Saetta.Collaudo.ProcessoFiglio")?.GetMethod("EseguiAsync", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        return metodo is null ? Task.FromResult(2) : (Task<int>)metodo.Invoke(null, [args])!;
    }
}
