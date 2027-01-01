using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Saetta.Collaudo;

/// <summary>I sorgenti di programma, motore, ponte e installer, chiusi dentro il collaudo per controllarne i testi.</summary>
static partial class Sorgente
{
    /// <param name="Prima">Il codice che precede il testo, per capire a che cosa serve.</param>
    /// <param name="Chiave">Il testo con {0}, {1}... al posto delle parti variabili.</param>
    public sealed record Testo(string File, string Prima, string Chiave)
    {
        /// <summary>Scritto tra le parentesi di T(...).</summary>
        public bool DaTradurre => FineT().IsMatch(Prima);
        public override string ToString() => $"{File}: «{Chiave.Replace("\n", "\\n")}»";
    }

    public static IEnumerable<(string Nome, string Contenuto)> File(string cartella, string estensione)
    {
        var io = Assembly.GetExecutingAssembly();
        foreach (var nome in io.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            // Il dizionario del programma ha il nome che si aspetta Lingua.cs.
            var percorso = nome == "inglese.txt" ? "sorgenti/../Saetta.App/inglese.txt" : nome.Replace('\\', '/');
            if (!percorso.StartsWith($"sorgenti/../{cartella}/", StringComparison.Ordinal) || !percorso.EndsWith(estensione, StringComparison.Ordinal)) continue;
            using var lettore = new StreamReader(io.GetManifestResourceStream(nome)!);
            yield return (percorso[(percorso.LastIndexOf('/') + 1)..], lettore.ReadToEnd().ReplaceLineEndings("\n"));
        }
    }

    public static List<Testo> InCodice(string cartella) => File(cartella, ".cs").Where(f => f.Nome != "Lingua.cs").SelectMany(f => Letterali(f.Nome, f.Contenuto)).ToList();

    public static IEnumerable<string> InFinestra(string xaml) => TestoXaml().Matches(xaml).Select(m => Sbarra().Replace(m.Groups[1].Value, "$1"));

    [GeneratedRegex(@"(?<![\w.])T\($")]
    private static partial Regex FineT();

    [GeneratedRegex(@"\{l:T '((?:\\.|[^'\\])*)'\}")]
    private static partial Regex TestoXaml();

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex Sbarra();

    /// <summary>Tutti i testi tra virgolette di un file C#, compresi quelli dentro le parti variabili di un altro.</summary>
    public static List<Testo> Letterali(string file, string codice)
    {
        var trovati = new List<Testo>();
        for (var i = 0; i < codice.Length;)
        {
            if (Da(i, "//")) i = Oltre(i, "\n");
            else if (Da(i, "/*")) i = Oltre(i, "*/");
            else if (codice[i] == '\'') i = Carattere(i);
            else if (Comincia(i)) i = Leggi(i);
            else i++;
        }
        return trovati;

        bool Da(int i, string inizio) => string.CompareOrdinal(codice, i, inizio, 0, inizio.Length) == 0;
        int Oltre(int i, string fine) => codice.IndexOf(fine, i, StringComparison.Ordinal) is >= 0 and var dove ? dove + fine.Length : codice.Length;
        int Carattere(int i) => codice[i + 1] == '\\' ? codice.IndexOf('\'', i + 3) + 1 : i + 3;
        bool Comincia(int i) => codice[i] == '"' || codice[i] is '$' or '@' && i + 1 < codice.Length && codice[i + 1] is '$' or '@' or '"';

        int Leggi(int inizio)
        {
            var j = inizio;
            while (codice[j] is '$' or '@') j++;
            var (variabile, letterale) = (codice[inizio..j].Contains('$'), codice[inizio..j].Contains('@'));
            if (Da(j, "\"\"\"")) return Oltre(j + 3, "\"\"\""); // Solo testi di servizio.
            var chiave = new StringBuilder();
            var quante = 0;
            for (j++; ;)
            {
                var c = codice[j];
                if (c == '"' && letterale && codice[j + 1] == '"') { chiave.Append('"'); j += 2; }
                else if (c == '"') break;
                else if (c == '\\' && !letterale)
                {
                    if (codice[j + 1] == 'u') { chiave.Append((char)Convert.ToInt32(codice.Substring(j + 2, 4), 16)); j += 6; continue; }
                    chiave.Append(codice[j + 1] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', var altro => altro });
                    j += 2;
                }
                else if (variabile && c is '{' or '}' && codice[j + 1] == c) { chiave.Append(c); j += 2; } // Una graffa vera si scrive doppia.
                else if (variabile && c == '{')
                {
                    j++;
                    for (var aperte = 1; aperte > 0;)
                    {
                        if (Comincia(j)) { j = Leggi(j); continue; }
                        if (codice[j] == '\'') { j = Carattere(j); continue; }
                        aperte += codice[j] switch { '{' => 1, '}' => -1, _ => 0 };
                        j++;
                    }
                    chiave.Append('{').Append(quante++).Append('}');
                }
                else { chiave.Append(c); j++; }
            }
            trovati.Add(new(file, codice[Math.Max(0, inizio - 80)..inizio], chiave.ToString()));
            return j + 1;
        }
    }
}
