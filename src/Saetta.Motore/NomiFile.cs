using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Saetta.Motore;

/// <summary>Ricava e ripulisce il nome del file. Tutto cio' che arriva dalla rete e' considerato ostile.</summary>
internal static partial class NomiFile
{
    private const string Ripiego = "download";
    private static readonly UTF8Encoding Utf8Severo = new(false, true);

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Riservati();

    [GeneratedRegex(@"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=")]
    private static partial Regex ParolaCodificata();

    /// <summary>
    /// Le intestazioni arrivano come Latin-1, un carattere per byte: se quei byte sono UTF-8 valido, lo erano dall'inizio.
    /// </summary>
    public static string DaIntestazione(string testo)
    {
        if (testo.All(c => c < 0x80) || testo.Any(c => c > 0xFF)) return testo;
        try { return Utf8Severo.GetString(Encoding.Latin1.GetBytes(testo)); }
        catch (DecoderFallbackException) { return testo; }
    }

    /// <summary>Nome da Content-Disposition: filename* (RFC 8187) ha la precedenza su filename. null se assente o vuoto.</summary>
    public static string? DaDisposizione(string? intestazione)
    {
        if (string.IsNullOrWhiteSpace(intestazione)) return null;
        string? semplice = null, esteso = null;
        foreach (var (chiave, valore) in Parametri(intestazione))
        {
            if (chiave.Equals("filename*", StringComparison.OrdinalIgnoreCase)) esteso ??= DecodificaEsteso(valore);
            else if (chiave.Equals("filename", StringComparison.OrdinalIgnoreCase)) semplice ??= DecodificaSemplice(valore);
        }
        return Utile(esteso) ?? Utile(semplice);

        static string? Utile(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }

    public static bool EAllegato(string? intestazione) =>
        intestazione?.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase) == true || DaDisposizione(intestazione) is not null;

    private static IEnumerable<(string Chiave, string Valore)> Parametri(string testo)
    {
        var i = 0;
        while (i < testo.Length)
        {
            while (i < testo.Length && (testo[i] == ';' || char.IsWhiteSpace(testo[i]))) i++;
            var inizio = i;
            while (i < testo.Length && testo[i] is not ('=' or ';')) i++;
            var chiave = testo[inizio..i].Trim();
            if (i >= testo.Length || testo[i] == ';') continue;
            i++;
            while (i < testo.Length && char.IsWhiteSpace(testo[i])) i++;
            var valore = new StringBuilder();
            if (i < testo.Length && testo[i] == '"')
            {
                for (i++; i < testo.Length && testo[i] != '"'; i++)
                {
                    // La barra protegge solo virgolette e barre: molti server scrivono percorsi Windows senza raddoppiarle.
                    if (testo[i] == '\\' && i + 1 < testo.Length && testo[i + 1] is '"' or '\\') i++;
                    valore.Append(testo[i]);
                }
                while (i < testo.Length && testo[i] != ';') i++;
            }
            else
            {
                while (i < testo.Length && testo[i] != ';') valore.Append(testo[i++]);
            }
            yield return (chiave, valore.ToString().Trim());
        }
    }

    private static string? DecodificaEsteso(string valore)
    {
        var parti = valore.Split('\'', 3);
        if (parti.Length != 3) return null;
        try
        {
            Encoding? codifica = parti[0].Trim().ToLowerInvariant() switch
            {
                "utf-8" or "utf8" or "" => Utf8Severo,
                "iso-8859-1" or "latin1" or "windows-1252" or "us-ascii" => Encoding.Latin1,
                _ => null,
            };
            return codifica is null ? null : DecodificaPercento(parti[2], codifica);
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static string DecodificaSemplice(string valore)
    {
        valore = DaIntestazione(valore);
        if (valore.Contains("=?", StringComparison.Ordinal)) valore = ParolaCodificata().Replace(valore, DecodificaParola);
        return ProvaPercento(valore);
    }

    /// <summary>RFC 2047: fuori standard qui, ma alcuni server lo usano.</summary>
    private static string DecodificaParola(Match m)
    {
        try
        {
            Encoding codifica = m.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ? Utf8Severo : Encoding.Latin1;
            return m.Groups[2].Value is "b" or "B"
                ? codifica.GetString(Convert.FromBase64String(m.Groups[3].Value))
                : DecodificaPercento(m.Groups[3].Value.Replace('_', ' ').Replace('=', '%'), codifica);
        }
        catch (Exception e) when (e is FormatException or DecoderFallbackException) { return m.Value; }
    }

    private static string DecodificaPercento(string testo, Encoding codifica)
    {
        var risultato = new StringBuilder(testo.Length);
        var sequenza = new List<byte>();
        for (var i = 0; i < testo.Length; i++)
        {
            if (testo[i] == '%' && i + 2 < testo.Length && byte.TryParse(testo.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
            {
                sequenza.Add(b);
                i += 2;
                continue;
            }
            Svuota();
            risultato.Append(testo[i]);
        }
        Svuota();
        return risultato.ToString();

        void Svuota()
        {
            if (sequenza.Count == 0) return;
            risultato.Append(codifica.GetString(sequenza.ToArray()));
            sequenza.Clear();
        }
    }

    private static string ProvaPercento(string testo)
    {
        if (!testo.Contains('%', StringComparison.Ordinal)) return testo;
        try { return DecodificaPercento(testo, Utf8Severo); }
        catch (DecoderFallbackException) { return testo; }
    }

    /// <summary>Ultimo pezzo del percorso, decodificato. null se il percorso finisce con "/".</summary>
    public static string? DaUrl(Uri url)
    {
        var nome = ProvaPercento(url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..]);
        return string.IsNullOrWhiteSpace(nome) ? null : nome;
    }

    /// <summary>
    /// Nome sicuro per Windows: niente percorsi, caratteri vietati o invisibili, nomi riservati, punti e spazi finali.
    /// La lunghezza lascia posto a " (999)", all'estensione del parziale e, se possibile, resta sotto i 260 caratteri totali.
    /// </summary>
    public static string Pulisci(string? nome, string cartella)
    {
        nome ??= Ripiego;
        nome = nome[(nome.LastIndexOfAny(['/', '\\']) + 1)..];
        var pulito = new StringBuilder(nome.Length);
        for (var i = 0; i < nome.Length; i++)
        {
            var c = nome[i];
            if (char.IsSurrogate(c))
            {
                if (!char.IsSurrogatePair(nome, i)) continue;
                pulito.Append(c).Append(nome[++i]);
            }
            else if (c is '<' or '>' or ':' or '"' or '|' or '?' or '*') pulito.Append('_');
            // I caratteri invisibili (es. U+202E) servono a travestire un .exe da .jpg.
            else if (char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) pulito.Append(c);
        }
        nome = pulito.ToString().Trim().TrimEnd('.', ' ');
        if (nome.Trim('.', ' ').Length == 0) nome = Ripiego;

        var massimo = Math.Clamp(250 - cartella.Length - 1 - 6 - 11, 60, 200);
        if (nome.Length > massimo)
        {
            var (radice, estensione) = Dividi(nome);
            if (estensione.Length > 20) (radice, estensione) = (nome, "");
            var taglio = massimo - estensione.Length;
            if (char.IsHighSurrogate(radice[taglio - 1])) taglio--;
            nome = radice[..taglio].TrimEnd('.', ' ') + estensione;
        }
        if (Riservati().IsMatch(nome) || nome.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) nome = "_" + nome;
        // Esplora risorse apre da solo questi file per disegnarne l'icona: come fa Chrome, si rendono innocui.
        if (Path.GetExtension(nome).ToLowerInvariant() is ".lnk" or ".scf" or ".local") nome += ".download";
        return nome;
    }

    /// <summary>"foto.tar.gz" con numero 2 diventa "foto (2).tar.gz".</summary>
    public static string Numerato(string nome, int numero)
    {
        if (numero == 0) return nome;
        var (radice, estensione) = Dividi(nome);
        return $"{radice} ({numero}){estensione}";
    }

    private static (string Radice, string Estensione) Dividi(string nome)
    {
        var estensione = Path.GetExtension(nome);
        var radice = nome[..^estensione.Length];
        if (radice.Length == 0) return (nome, "");
        if (radice.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && radice.Length > 4)
            (radice, estensione) = (radice[..^4], radice[^4..] + estensione);
        return (radice, estensione);
    }
}
