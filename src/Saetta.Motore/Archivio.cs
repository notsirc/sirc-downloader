using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// File JSON che sopravvivono a crash e mancanza di corrente: si scrive un temporaneo, si fa flush, poi la versione
/// attuale diventa .bak e il temporaneo prende il suo posto. In ogni istante almeno uno dei due e' intero.
/// Struttura: {"sha256":"...","dati":{...}}; l'impronta e' calcolata sul testo esatto di "dati".
/// </summary>
internal static class Archivio
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Bak(string percorso) => percorso + ".bak";

    public static void Scrivi<T>(string percorso, T valore) where T : class
    {
        var dati = JsonSerializer.Serialize(valore, Json);
        var testo = $"{{\"sha256\":\"{Impronta(dati)}\",\"dati\":{dati}}}";
        var temporaneo = percorso + ".tmp";
        try
        {
            using (var file = new FileStream(temporaneo, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(Encoding.UTF8.GetBytes(testo));
                file.Flush(flushToDisk: true);
            }
            // Un file attuale rovinato non deve prendere il posto di un .bak ancora buono.
            if (LeggiUno<T>(percorso) is not null)
                Disco.ConPazienza(() => File.Move(percorso, Bak(percorso), overwrite: true));
            Disco.ConPazienza(() => File.Move(temporaneo, percorso, overwrite: true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    /// <summary>Prima il file, poi il .bak. null se nessuno dei due e' leggibile o supera il controllo.</summary>
    public static T? Leggi<T>(string percorso, Func<T, bool>? valido = null) where T : class
    {
        foreach (var file in new[] { percorso, Bak(percorso) })
            if (LeggiUno<T>(file) is { } valore && (valido is null || valido(valore))) return valore;
        return null;
    }

    private static T? LeggiUno<T>(string file) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            byte[] testo = [];
            Disco.ConPazienza(() => testo = File.ReadAllBytes(file));
            using var documento = JsonDocument.Parse(testo);
            var dati = documento.RootElement.GetProperty("dati").GetRawText();
            return documento.RootElement.GetProperty("sha256").GetString() == Impronta(dati)
                ? JsonSerializer.Deserialize<T>(dati, Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static string Impronta(string testo) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(testo)));
}

/// <summary>Stato di un download su disco. Tutto cio' che puo' contenere segreti sta in <see cref="Segreti"/>, cifrato.</summary>
internal sealed record StatoSalvato
{
    public int Versione { get; init; } = 1;
    public required Guid Id { get; init; }
    public required string NomeFile { get; init; }
    public required string NomeBase { get; init; }
    public bool NomeDefinitivo { get; init; }
    public required string Cartella { get; init; }
    public long? Dimensione { get; init; }
    public long? DimensioneNota { get; init; }
    public bool? Riprendibile { get; init; }
    public StatoDownload Stato { get; init; }
    public string? Messaggio { get; init; }
    /// <summary>Dubbio da mostrare quando il file sara' completo.</summary>
    public string? Avviso { get; init; }
    /// <summary>true = il file .incompleto con quel nome e' nostro (o sta per essere creato).</summary>
    public bool ParzialeCreato { get; init; }
    /// <summary>Nome del parziale senza estensione: puo' differire da NomeFile se all'ultimo il nome risulta occupato.</summary>
    public string? NomeParziale { get; init; }
    /// <summary>Terne inizio, fine, posizione; fine -1 = dimensione ignota.</summary>
    public List<long[]>? Segmenti { get; init; }
    public DateTimeOffset CreatoIl { get; init; }
    public DateTimeOffset? CompletatoIl { get; init; }
    public long? Limite { get; init; }
    public int? Connessioni { get; init; }
    public string? ImprontaAttesa { get; init; }
    /// <summary>Solo per riconoscere il download se i segreti non si possono decifrare.</summary>
    public string? Server { get; init; }
    public string? Segreti { get; init; }
}

internal sealed record SegretiSalvati
{
    public List<FonteSalvata> Fonti { get; init; } = [];
    public string? PaginaOrigine { get; init; }
    /// <summary>Mirror tolti dall'utente: il server puo' riproporli, noi no.</summary>
    public List<string> Esclusi { get; init; } = [];
}

internal sealed record FonteSalvata
{
    public required string Url { get; init; }
    public string? Cookie { get; init; }
    public string? UrlOrigine { get; init; }
    public string? CookieOrigine { get; init; }
    public string? Referer { get; init; }
    public string? UserAgent { get; init; }
    public Dictionary<string, string>? Intestazioni { get; init; }
    public bool Principale { get; init; }
    public bool Trovata { get; init; }
    public StatoFonte Stato { get; init; }
    public string? Messaggio { get; init; }
    public bool Verificata { get; init; }
    public Risoluzione? Risoluzione { get; init; }
}

/// <summary>
/// Registro condiviso: riga per riga, al massimo 1 MB in due file. Qui non passano mai indirizzi completi, cookie o intestazioni.
/// </summary>
internal sealed class Registro(string cartella)
{
    private const long Massimo = 512 * 1024;
    private readonly Lock _blocco = new();
    private readonly string _percorso = Path.Combine(cartella, "registro.log");

    public void Scrivi(string testo)
    {
        lock (_blocco)
        {
            try
            {
                if (new FileInfo(_percorso) is { Exists: true, Length: > Massimo })
                    File.Move(_percorso, Path.Combine(cartella, "registro.vecchio.log"), overwrite: true);
                using var file = new FileStream(_percorso, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                file.Write(Encoding.UTF8.GetBytes($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} motore {testo}{Environment.NewLine}"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* il registro non deve fermare nulla */ }
        }
    }
}
