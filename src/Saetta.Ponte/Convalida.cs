using System.Globalization;
using System.Text.Json;
using Saetta.Contratti;

namespace Saetta.Ponte;

/// <summary>
/// Trasforma il JSON del browser in dati fidati. Si leggono solo i campi previsti dal protocollo:
/// cartella, connessioni, limiti, impronta e specchi vengono ignorati anche se presenti.
/// </summary>
internal static class Convalida
{
    private const int MassimoUrl = 16 * 1024;
    private const int MassimoCookie = 64 * 1024;
    private const int MassimoIntestazione = 8 * 1024;
    private const int MassimoUserAgent = 1024;
    private const int MassimoNomeFile = 255;
    private const int MassimoNomeBrowser = 40;

    private static readonly string[] IntestazioniAmmesse = ["Authorization", "Accept", "Accept-Language", "Origin", "X-Requested-With"];

    private static readonly JsonDocumentOptions Rigido = new() { MaxDepth = 8, AllowDuplicateProperties = false };

    public static JsonElement Oggetto(byte[] corpo)
    {
        try
        {
            using var documento = JsonDocument.Parse(corpo, Rigido);
            if (documento.RootElement.ValueKind != JsonValueKind.Object) throw NonValido("il corpo");
            return documento.RootElement.Clone();
        }
        catch (JsonException) { throw NonValido("il corpo"); }
    }

    public static (string Nome, string Codice) Abbinamento(JsonElement corpo)
    {
        var nome = Testo(corpo, "nome", MassimoNomeBrowser)?.Trim();
        // Il nome compare nella domanda all'utente: niente simboli con cui imitare altro testo.
        if (string.IsNullOrEmpty(nome) || !nome.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')')) throw NonValido("nome");
        var codice = Testo(corpo, "codice", 6);
        if (codice is not { Length: 6 } || !codice.All(char.IsAsciiDigit)) throw NonValido("codice");
        return (nome, codice);
    }

    public static RichiestaDownload Download(JsonElement corpo)
    {
        var urlOrigine = Indirizzo(corpo, "urlOrigine");
        var cookieOrigine = Testo(corpo, "cookieOrigine", MassimoCookie);
        return new RichiestaDownload
        {
            Url = Indirizzo(corpo, "url") ?? throw NonValido("url"),
            Cookie = Testo(corpo, "cookie", MassimoCookie),
            UrlOrigine = urlOrigine,
            // Senza il suo indirizzo quel cookie non ha un host a cui appartenere.
            CookieOrigine = urlOrigine is null ? null : cookieOrigine,
            Referer = Indirizzo(corpo, "referer"),
            UserAgent = Testo(corpo, "userAgent", MassimoUserAgent),
            Intestazioni = Intestazioni(corpo),
            PaginaOrigine = Indirizzo(corpo, "paginaOrigine"),
            NomeFile = NomeFile(corpo),
            DimensioneNota = Dimensione(corpo),
        };
    }

    private static string? Testo(JsonElement oggetto, string nome, int massimo) =>
        oggetto.TryGetProperty(nome, out var valore) && valore.ValueKind != JsonValueKind.Null ? Stringa(valore, nome, massimo) : null;

    private static string? Stringa(JsonElement valore, string nome, int massimo)
    {
        if (valore.ValueKind != JsonValueKind.String) throw NonValido(nome);
        string testo;
        try { testo = valore.GetString()!; }
        catch (InvalidOperationException) { throw NonValido(nome); } // UTF-8 o surrogati non validi
        // CR e LF permetterebbero di aggiungere intestazioni alla richiesta del motore.
        if (testo.Length > massimo || testo.Any(char.IsControl)) throw NonValido(nome);
        return testo.Length == 0 ? null : testo;
    }

    private static string? Indirizzo(JsonElement corpo, string nome)
    {
        if (Testo(corpo, nome, MassimoUrl) is not { } testo) return null;
        // La pagina di origine viene riaperta da Windows: qualunque schema diverso da http/https avvierebbe altro.
        if (testo.Any(char.IsWhiteSpace) || testo.Contains('\\')
            || !Uri.TryCreate(testo, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.Host.Length == 0 || uri.UserInfo.Length != 0) throw NonValido(nome);
        return testo;
    }

    private static Dictionary<string, string>? Intestazioni(JsonElement corpo)
    {
        const string campo = "intestazioni";
        if (!corpo.TryGetProperty(campo, out var oggetto) || oggetto.ValueKind == JsonValueKind.Null) return null;
        if (oggetto.ValueKind != JsonValueKind.Object) throw NonValido(campo);

        var risultato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var voce in oggetto.EnumerateObject())
        {
            var nome = IntestazioniAmmesse.FirstOrDefault(a => a.Equals(voce.Name, StringComparison.OrdinalIgnoreCase)) ?? throw NonValido(campo);
            if (Stringa(voce.Value, campo, MassimoIntestazione) is { } valore && !risultato.TryAdd(nome, valore)) throw NonValido(campo);
        }
        return risultato.Count == 0 ? null : risultato;
    }

    private static string? NomeFile(JsonElement corpo)
    {
        if (Testo(corpo, "nomeFile", 4096) is not { } testo) return null;
        testo = testo[(testo.LastIndexOfAny(['/', '\\']) + 1)..];
        // I caratteri di formato (es. U+202E) fanno sembrare "gpj.exe" un'immagine.
        testo = string.Concat(testo.Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim();
        return testo.Length is 0 or > MassimoNomeFile || testo is "." or ".." ? null : testo;
    }

    private static long? Dimensione(JsonElement corpo)
    {
        const string campo = "dimensioneNota";
        if (!corpo.TryGetProperty(campo, out var valore) || valore.ValueKind == JsonValueKind.Null) return null;
        if (valore.ValueKind != JsonValueKind.Number || !valore.TryGetInt64(out var byteTotali) || byteTotali < 0) throw NonValido(campo);
        return byteTotali;
    }

    private static ErroreHttp NonValido(string campo) => new(400, $"Dati non validi: {campo}.");
}
