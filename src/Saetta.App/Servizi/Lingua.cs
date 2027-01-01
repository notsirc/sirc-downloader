#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace Saetta.App;

/// <summary>
/// I testi si scrivono in italiano nel codice: T("...") li restituisce come sono, oppure ne cerca la traduzione in inglese.txt.
/// In italiano il dizionario non si carica nemmeno. Lo usa anche l'installer, che ha un inglese.txt suo e gira su .NET Framework.
/// </summary>
public static class Lingua
{
    public static readonly CultureInfo Italiano = CultureInfo.GetCultureInfo("it-IT");
    private static Dictionary<string, string>? _inglese;
    /// <summary>Messaggi di motore e ponte con parti variabili: arrivano gia' composti e si riconoscono dai pezzi fissi.</summary>
    private static List<(string[] Pezzi, string Inglese)> _modelli = new();

    public static bool Inglese => _inglese is not null;
    /// <summary>Per numeri e date.</summary>
    public static CultureInfo Cultura { get; private set; } = Italiano;

    /// <summary>Chiamato con i testi che non hanno traduzione: serve alle prove.</summary>
    public static Action<string>? SenzaTraduzione { get; set; }

    /// <param name="scelta">"Italiano", "English" o altro = come Windows: italiano se Windows e' in italiano, altrimenti inglese.</param>
    /// <param name="windows">La lingua di Windows.</param>
    /// <param name="formati">I formati regionali di Windows: un inglese che usa quelli britannici li conserva.</param>
    public static void Imposta(string? scelta, CultureInfo windows, CultureInfo formati)
    {
        if (scelta == "Italiano" || scelta != "English" && windows.TwoLetterISOLanguageName == "it")
        {
            (_inglese, _modelli, Cultura) = (null, new(), Italiano);
            return;
        }
        Cultura = CultureInfo.GetCultureInfo(formati.TwoLetterISOLanguageName == "en" && !formati.IsNeutralCulture ? formati.Name : "en-US");
        if (_inglese is not null) return;
        using var flusso = typeof(Lingua).Assembly.GetManifestResourceStream("inglese.txt")!;
        using var lettore = new StreamReader(flusso, Encoding.UTF8);
        (_inglese, _modelli) = Leggi(lettore.ReadToEnd());
    }

    /// <summary>Coppie di righe "it: ..." e "en: ..."; \n vale un a capo. Dopo "[motore]" vengono i messaggi che arrivano gia' composti.</summary>
    public static (Dictionary<string, string> Testi, List<(string[] Pezzi, string Inglese)> Modelli) Leggi(string file)
    {
        var testi = new Dictionary<string, string>();
        var modelli = new List<(string[], string)>();
        string? italiano = null;
        var motore = false;
        foreach (var riga in file.Replace("\r\n", "\n").Split('\n'))
        {
            var testo = riga.Length > 4 ? riga.Substring(4).Replace("\\n", "\n") : "";
            if (riga == "[motore]") motore = true;
            else if (riga.StartsWith("it: ", StringComparison.Ordinal) && italiano is null) italiano = testo;
            else if (riga.StartsWith("en: ", StringComparison.Ordinal) && italiano is not null)
            {
                testi.Add(italiano, testo);
                if (motore && italiano.Contains("{0}")) modelli.Add((Pezzi(italiano), testo));
                italiano = null;
            }
            else if (riga.Length > 0 && riga[0] != '#') throw new FormatException("inglese.txt: " + riga);
        }
        return (testi, modelli);
    }

    private static string[] Pezzi(string modello)
    {
        var segnaposto = new List<string>();
        for (var i = 0; modello.Contains("{" + i + "}"); i++) segnaposto.Add("{" + i + "}");
        return modello.Split(segnaposto.ToArray(), StringSplitOptions.None);
    }

    /// <summary>Un testo fisso, scritto per intero tra le parentesi: e' la chiave del dizionario, e le prove dei testi la cercano li'.</summary>
    public static string T(string testo) => _inglese is null ? testo : Cerca(testo);

    /// <summary>Un testo con parti variabili: la chiave nel dizionario e' "Togliere {0} download dall'elenco?".</summary>
    public static string T(Composto testo) => testo.Scrivi();

    private static string Cerca(string chiave)
    {
        if (_inglese is null || _inglese.TryGetValue(chiave, out var inglese) is false) { if (Inglese) SenzaTraduzione?.Invoke(chiave); return chiave; }
        return inglese!;
    }

    /// <summary>
    /// Un messaggio di motore o ponte, che li scrivono sempre in italiano: i primi finiscono nei file di stato della ripresa e non devono
    /// cambiare con la lingua. Qui si traducono solo per mostrarli. Se non si riconoscono restano come sono.
    /// </summary>
    public static string Messaggio(string testo)
    {
        if (_inglese is null) return testo;
        if (_inglese.TryGetValue(testo, out var esatto)) return esatto;
        foreach (var (pezzi, inglese) in _modelli)
            if (Combacia(testo, pezzi) is { } valori) return string.Format(CultureInfo.InvariantCulture, inglese, valori);
        return testo;
    }

    /// <summary>Le parti variabili, gia' tradotte; null se il testo non segue il modello.</summary>
    private static object[]? Combacia(string testo, string[] pezzi)
    {
        var ultimo = pezzi[pezzi.Length - 1];
        if (!testo.StartsWith(pezzi[0], StringComparison.Ordinal) || !testo.EndsWith(ultimo, StringComparison.Ordinal)) return null;
        var valori = new object[pezzi.Length - 1];
        int qui = pezzi[0].Length, fine = testo.Length - ultimo.Length;
        for (var i = 1; i < pezzi.Length; i++)
        {
            var dopo = i == pezzi.Length - 1 ? fine : pezzi[i].Length == 0 ? -1 : testo.IndexOf(pezzi[i], qui, StringComparison.Ordinal);
            if (dopo <= qui || dopo > fine) return null;
            valori[i - 1] = Valore(testo.Substring(qui, dopo - qui));
            qui = dopo + pezzi[i].Length;
        }
        return valori;
    }

    /// <summary>Dentro un messaggio puo' essercene un altro, oppure una quantita': il motore scrive sempre "1.234" e "3,5 GB".</summary>
    private static string Valore(string testo)
    {
        if (!testo.All(c => c is >= '0' and <= '9' or '.' or ',' or ' ' or '\u00A0' or 'K' or 'M' or 'G' or 'B')) return Messaggio(testo);
        var separatori = Cultura.NumberFormat;
        return string.Concat(testo.Select(c => c == '.' ? separatori.NumberGroupSeparator : c == ',' ? separatori.NumberDecimalSeparator : c.ToString()));
    }

    /// <summary>Raccoglie pezzi fissi e valori di un testo interpolato prima che diventino una frase sola.</summary>
    [InterpolatedStringHandler]
    public readonly struct Composto
    {
        private readonly StringBuilder _chiave;
        private readonly object?[] _valori;
        private readonly int[] _quanti;

        public Composto(int letterali, int valori) => (_chiave, _valori, _quanti) = (new(letterali + 4 * valori), new object?[valori], new int[1]);

        public void AppendLiteral(string testo) => _chiave.Append(testo);

        public void AppendFormatted<V>(V valore)
        {
            _chiave.Append('{').Append(_quanti[0]).Append('}');
            _valori[_quanti[0]++] = valore;
        }

        internal string Scrivi() => string.Format(Cultura, Cerca(_chiave.ToString()), _valori);
    }
}
