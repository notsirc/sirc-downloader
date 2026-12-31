namespace Saetta.App;

/// <summary>Riga di comando: link http/https, --ridotto e --esci (chiude il programma gia' aperto). Tutto il resto si ignora.</summary>
public sealed record Argomenti(bool Ridotto, IReadOnlyList<string> Link, bool Esci = false)
{
    public static Argomenti Leggi(IEnumerable<string> valori)
    {
        var elenco = valori.ToList();
        return new Argomenti(
            elenco.Contains("--ridotto", StringComparer.OrdinalIgnoreCase),
            elenco.Where(Collegamenti.Valido).Distinct().Take(100).ToList(),
            elenco.Contains("--esci", StringComparer.OrdinalIgnoreCase));
    }
}
