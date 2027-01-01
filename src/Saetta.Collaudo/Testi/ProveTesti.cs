using System.Globalization;
using System.Text.RegularExpressions;
using Saetta.App;

namespace Saetta.Collaudo;

/// <summary>
/// Punto 19: i testi si scrivono in italiano nel codice. Qui si controlla che nessuno resti senza inglese quando se ne aggiunge o se ne cambia uno.
/// </summary>
static partial class ProveTesti
{
    private static string Dizionario(string cartella) => Sorgente.File(cartella, "inglese.txt").Single().Contenuto;

    private static void Nessuno(string che, IEnumerable<object> trovati)
    {
        var elenco = trovati.Select(t => t.ToString()).Distinct().ToList();
        if (elenco.Count > 0) throw new ProvaFallita($"{che}:\n{string.Join("\n", elenco.Take(30))}");
    }

    [Prova("19-testi-tutti-in-inglese")]
    static Task TuttiInInglese(Banco b)
    {
        foreach (var cartella in new[] { "Saetta.App", "Saetta.Installatore" })
        {
            var testo = Dizionario(cartella);
            var tutti = Lingua.Leggi(testo).Testi;
            var chiavi = Sorgente.InCodice(cartella).Where(t => t.DaTradurre).Select(t => t.Chiave)
                .Concat(Sorgente.File(cartella, ".xaml").SelectMany(f => Sorgente.InFinestra(f.Contenuto))).ToHashSet();
            if (chiavi.Count < 30) throw new ProvaFallita($"{cartella}: trovati solo {chiavi.Count} testi, la ricerca non funziona.");
            Nessuno($"{cartella}: senza traduzione in inglese.txt", chiavi.Where(c => !tutti.ContainsKey(c)));
            Nessuno($"{cartella}: in inglese.txt ma non piu' nel codice", Lingua.Leggi(testo.Split("\n[motore]\n")[0]).Testi.Keys.Where(c => !chiavi.Contains(c)));
            Nessuno($"{cartella}: parti variabili diverse tra italiano e inglese", tutti.Where(t => !Variabili(t.Key).SequenceEqual(Variabili(t.Value))).Select(t => t.Key));
            b.Nota($"{cartella}: {tutti.Count} testi");
        }
        return Task.CompletedTask;

        static IEnumerable<string> Variabili(string testo) => Variabile().Matches(testo).Select(m => m.Value).Order();
    }

    [Prova("19-testi-nessuno-fuori-da-T")]
    static Task NessunoFuori(Banco b)
    {
        // Registro ed etichette di Esegui restano in italiano: li legge chi sviluppa.
        Nessuno("Testo italiano che non passa da T(...)", new[] { "Saetta.App", "Saetta.Installatore" }.SelectMany(Sorgente.InCodice).Where(t => !t.DaTradurre && DaMostrare(t)));
        Nessuno("Testo scritto in una finestra senza {l:T '...'}", Sorgente.File("Saetta.App", ".xaml")
            .SelectMany(f => TestoFisso().Matches(f.Contenuto).Select(m => (f.Nome, m.Value)))
            .Where(t => t.Value is not ("Content=\"Italiano\"" or "Content=\"English\"") && !t.Value.Contains("https://")).Select(t => $"{t.Nome}: {t.Value}"));
        return Task.CompletedTask;
    }

    [Prova("19-testi-messaggi-del-motore")]
    static Task MessaggiDelMotore(Banco b)
    {
        // Motore e ponte scrivono sempre in italiano: il programma riconosce i loro messaggi quando li mostra.
        var italiano = CultureInfo.GetCultureInfo("it-IT");
        var messaggi = new[] { "Saetta.Motore", "Saetta.Ponte" }.SelectMany(Sorgente.InCodice).Where(DaMostrare).ToList();
        if (messaggi.Count < 40) throw new ProvaFallita($"Trovati solo {messaggi.Count} messaggi, la ricerca non funziona.");
        Lingua.Imposta("English", italiano, italiano);
        try
        {
            Nessuno("Messaggio senza inglese: va nella parte [motore] di inglese.txt", messaggi.Where(t => { var detto = Variabile().Replace(t.Chiave, "7"); return Lingua.Messaggio(detto) == detto; }));
        }
        finally { Lingua.Imposta("Italiano", italiano, italiano); }
        b.Nota($"{messaggi.Count} messaggi");
        return Task.CompletedTask;
    }

    [Prova("19-testi-tasti-di-scelta-rapida")]
    static Task TastiDiversi(Banco b)
    {
        var inglese = Lingua.Leggi(Dizionario("Saetta.App")).Testi;
        var file = Sorgente.File("Saetta.App", ".xaml").ToDictionary(f => f.Nome, f => f.Contenuto);
        var doppi = new List<string>();
        foreach (var (nome, xaml) in file.Where(f => f.Key.StartsWith("Finestra", StringComparison.Ordinal)))
        {
            // Un menu ha tasti suoi; un pannello usa quelli della finestra che lo contiene.
            var menu = string.Concat(Menu().Matches(xaml).Select(m => m.Value));
            var finestra = Pannello().Replace(Menu().Replace(xaml, ""), m => file[m.Groups[1].Value + ".xaml"] + m.Value);
            foreach (var (dove, pezzo) in new[] { (nome, finestra), (nome + ", menu", menu) })
                foreach (var (lingua, testi) in new[] { ("italiano", Sorgente.InFinestra(pezzo)), ("inglese", Sorgente.InFinestra(pezzo).Select(t => inglese[t])) })
                    doppi.AddRange(testi.Distinct().Where(t => t.Contains('_')).GroupBy(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1]))
                        .Where(g => g.Count() > 1).Select(g => $"{dove}, in {lingua}, tasto {g.Key}: {string.Join(", ", g)}"));
        }
        Nessuno("Un tasto di scelta rapida si ripete nella stessa finestra", doppi);
        return Task.CompletedTask;
    }

    /// <summary>Una frase, e non un pezzo di servizio.</summary>
    private static bool DaMostrare(Sorgente.Testo t) => Frase().IsMatch(Variabile().Replace(t.Chiave, "")) && !DiServizio().IsMatch(t.Prima) && !Tecnico().IsMatch(t.Chiave);

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Variabile();

    /// <summary>Almeno due parole con uno spazio in mezzo.</summary>
    [GeneratedRegex(@"\p{L}{2,}[,:;.]? \p{L}")]
    private static partial Regex Frase();

    /// <summary>Registro, etichette interne e strumenti di Windows.</summary>
    [GeneratedRegex(@"(Registro\.(Errore|Scrivi)\(|Esegui\(|Annota\()\s*$")]
    private static partial Regex DiServizio();

    /// <summary>Durate, percorsi, comandi e intestazioni HTTP.</summary>
    [GeneratedRegex(@"^(\{0\}\{1\}min |Software\\|Segoe UI|yyyy|/|""| ""/|inglese\.txt)|\(Windows NT |^[A-Z][\w-]*: [^\n]*\n")]
    private static partial Regex Tecnico();

    [GeneratedRegex(@"(?<=\s)(Text|Content|Header|Title|ToolTip|AutomationProperties\.Name|l:Extra\.Segnaposto|InputGestureText)=""[^""{]*\p{L}{2}[^""{]*""")]
    private static partial Regex TestoFisso();

    [GeneratedRegex(@"<ContextMenu.*?</ContextMenu>", RegexOptions.Singleline)]
    private static partial Regex Menu();

    [GeneratedRegex(@"<l:(Pannello\w+)")]
    private static partial Regex Pannello();
}
