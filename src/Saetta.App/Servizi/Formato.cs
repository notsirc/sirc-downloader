using System.Globalization;
using System.Text.RegularExpressions;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Numeri e tempi come li legge una persona. Unita' da 1024, come Esplora file.</summary>
public static partial class Formato
{
    public static readonly CultureInfo Italiano = CultureInfo.GetCultureInfo("it-IT");
    private static readonly string[] Unita = ["byte", "KB", "MB", "GB", "TB"];
    /// <summary>Spazio unificatore: numero e unita' non vanno mai a capo separati.</summary>
    private const char Unito = '\u00A0';

    public static string Dimensione(double byteTotali)
    {
        var valore = Math.Max(0, byteTotali);
        var i = 0;
        while (valore >= 1024 && i < Unita.Length - 1) { valore /= 1024; i++; }
        // 1023,96 arrotonderebbe a "1.024": meglio passare all'unita' successiva.
        if (i > 0 && i < Unita.Length - 1 && Math.Round(valore) >= 1024) { valore /= 1024; i++; }
        var forma = i == 0 || valore >= 100 ? "0" : valore >= 10 || i == 1 ? "0.0" : "0.00";
        return valore.ToString(forma, Italiano) + Unito + Unita[i];
    }

    public static string Dimensione(long byteTotali) => Dimensione((double)byteTotali);

    public static string Dimensione(long? byteTotali) => byteTotali is { } b ? Dimensione((double)b) : "Sconosciuta";

    public static string Velocita(double byteAlSecondo) => Dimensione(byteAlSecondo) + "/s";

    public static string Limite(long? byteAlSecondo) => byteAlSecondo is > 0 and var b ? Velocita(b) : "Nessun limite";

    public static string Tempo(TimeSpan? tempo)
    {
        if (tempo is not { } t || t < TimeSpan.Zero) return "";
        if (t.TotalDays >= 30) return "Oltre un mese";
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}{Unito}g {t.Hours}{Unito}h";
        if (t.TotalHours >= 1) return $"{t.Hours}{Unito}h {t.Minutes}{Unito}min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}{Unito}min {t.Seconds}{Unito}s";
        return $"{Math.Max(1, (int)Math.Ceiling(t.TotalSeconds))}{Unito}s";
    }

    /// <summary>Quota da 0 a 1; null se la dimensione non e' nota.</summary>
    public static double? Quota(VoceDownload voce) =>
        voce.Stato == StatoDownload.Completato ? 1
        : voce.Dimensione is > 0 and var d ? Math.Clamp((double)voce.Scaricati / d, 0, 1)
        : null;

    /// <summary>100% compare solo a download finito.</summary>
    public static string Percentuale(VoceDownload voce) => Quota(voce) switch
    {
        null => "",
        1 when voce.Stato == StatoDownload.Completato => "100%",
        var q => $"{Math.Min(99, (int)(q.Value * 100))}%",
    };

    public static string Stato(StatoDownload stato) => stato switch
    {
        StatoDownload.InCoda => "In coda",
        StatoDownload.Connessione => "Si collega",
        StatoDownload.InCorso => "In corso",
        StatoDownload.InAttesa => "In attesa",
        StatoDownload.InPausa => "In pausa",
        StatoDownload.Verifica => "Verifica",
        StatoDownload.Completato => "Completato",
        StatoDownload.LinkScaduto => "Link scaduto",
        StatoDownload.FileCambiato => "File cambiato",
        _ => "Errore",
    };

    [GeneratedRegex(@"^(\d+(?:[.,]\d+)?)\s*(b|k|kb|m|mb|g|gb)?(?:\s*/\s*s)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RegolaLimite();

    /// <summary>
    /// Capisce "2,5 MB/s", "800 KB", "3" (MB), "Nessun limite" e vuoto. false se il testo non ha senso.
    /// </summary>
    public static bool LeggiLimite(string? testo, out long byteAlSecondo)
    {
        byteAlSecondo = 0;
        var pulito = (testo ?? "").Replace(Unito, ' ').Trim();
        if (pulito.Length == 0 || pulito == "0" || pulito.StartsWith("nessun", StringComparison.OrdinalIgnoreCase)) return true;
        var m = RegolaLimite().Match(pulito);
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var numero)) return false;
        double fattore = char.ToLowerInvariant(m.Groups[2].Value.FirstOrDefault('m')) switch { 'b' => 1, 'k' => 1024, 'g' => 1024 * 1024 * 1024, _ => 1024 * 1024 };
        var totale = numero * fattore;
        if (totale is < 1024 or > 1e15) return false;
        byteAlSecondo = (long)totale;
        return true;
    }

    public static string Plurale(int quanti, string uno, string molti) => $"{quanti} {(quanti == 1 ? uno : molti)}";
}
