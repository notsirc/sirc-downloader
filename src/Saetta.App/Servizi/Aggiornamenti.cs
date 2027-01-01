using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>L'ultima versione pubblicata. Programma e Firma mancano se chi l'ha pubblicata non ha allegato l'installer.</summary>
public sealed record Rilascio(Version Versione, string Novita, Uri? Programma, Uri? Firma);

/// <summary>
/// Cerca e scarica gli aggiornamenti da GitHub. Contatta la rete solo quando l'utente apre la finestra delle informazioni.
/// Un installer si avvia solo se la firma corrisponde alla chiave pubblica compilata nel programma:
/// chi rubasse l'account GitHub non potrebbe comunque far eseguire un file suo.
/// </summary>
public sealed class Aggiornamenti
{
    private const int DimensioneMassima = 200 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly byte[] _chiave;

    public Aggiornamenti(string repository, string chiavePubblica, HttpMessageHandler? rete = null)
    {
        _repository = repository;
        _chiave = Convert.FromBase64String(chiavePubblica);
        _http = new HttpClient(rete ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Downloader", null)); // GitHub lo pretende
    }

    public Version Installata { get; init; } = Version.Parse(Marchio.Versione);

    /// <summary>null se non e' ancora stato pubblicato nulla.</summary>
    public async Task<Rilascio?> UltimoAsync(CancellationToken ct)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var risposta = await _http.GetAsync($"https://api.github.com/repos/{_repository}/releases/latest", limite.Token);
            if (risposta.StatusCode == HttpStatusCode.NotFound) return null;
            if (risposta.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new IOException(T("GitHub ha ricevuto troppe richieste da questa rete. Riprova tra un'ora."));
            if (!risposta.IsSuccessStatusCode) throw new IOException(T($"GitHub ha risposto con un errore ({(int)risposta.StatusCode}). Riprova più tardi."));
            using var documento = JsonDocument.Parse(await risposta.Content.ReadAsStringAsync(limite.Token));
            return Leggi(documento.RootElement);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(T("GitHub non risponde. Controlla la connessione e riprova.")); }
        catch (HttpRequestException) { throw new IOException(T("Non riesco a raggiungere GitHub. Controlla la connessione e riprova.")); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new IOException(T("GitHub ha risposto in un modo che non capisco. Riprova più tardi.")); }
    }

    private static Rilascio Leggi(JsonElement r)
    {
        if (LeggiVersione(r.GetProperty("tag_name").GetString()) is not { } versione) throw new FormatException();
        var file = r.GetProperty("assets").EnumerateArray()
            .Select(a => (Nome: a.GetProperty("name").GetString() ?? "", Url: a.GetProperty("browser_download_url").GetString()))
            .Where(a => Uri.TryCreate(a.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps).ToList();
        var programma = file.Find(a => a.Nome.StartsWith("Installa-", StringComparison.Ordinal) && a.Nome.EndsWith(".exe", StringComparison.Ordinal));
        var firma = file.Find(a => a.Nome == programma.Nome + ".firma");
        var novita = r.TryGetProperty("body", out var corpo) ? corpo.GetString() : null;
        return programma.Url is null || firma.Url is null
            ? new(versione, Pulite(novita), null, null)
            : new(versione, Pulite(novita), new Uri(programma.Url), new Uri(firma.Url));
    }

    /// <summary>"v1.2" e "1.2.0" sono la stessa versione.</summary>
    public static Version? LeggiVersione(string? testo) =>
        Version.TryParse(testo?.Trim().TrimStart('v', 'V'), out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;

    /// <summary>Le novita' sono scritte in Markdown: si mostrano come testo semplice, mai interpretate.</summary>
    public static string Pulite(string? testo)
    {
        var righe = DellaLingua((testo ?? "").ReplaceLineEndings("\n").Split('\n')).Select(r => r.TrimEnd().TrimStart('#').Replace("**", "").Replace("`", ""))
            .Select(r => r.TrimStart() is ['-' or '*', ' ', .. var resto] ? "• " + resto : r.Trim());
        var pulito = string.Join("\n", righe).Trim();
        return pulito.Length > 4000 ? pulito[..4000] + "…" : pulito;
    }

    /// <summary>Le note hanno una parte "## Italiano" e una "## English": si mostra solo quella di chi legge. Senza parti si mostra tutto.</summary>
    private static string[] DellaLingua(string[] righe)
    {
        int Dove(string titolo) => Array.FindIndex(righe, r => r.Trim() == titolo);
        var (mia, altra) = Lingua.Inglese ? (Dove("## English"), Dove("## Italiano")) : (Dove("## Italiano"), Dove("## English"));
        return mia < 0 ? righe : righe[(mia + 1)..(altra > mia ? altra : righe.Length)];
    }

    /// <summary>Scarica l'installer nella cartella indicata e ne restituisce il percorso, solo dopo aver controllato firma e versione.</summary>
    public async Task<string> ScaricaAsync(Rilascio rilascio, string cartella, IProgress<double> avanzamento, CancellationToken ct)
    {
        if (rilascio.Programma is null || rilascio.Firma is null) throw new InvalidOperationException(T("Questa versione non ha un installer da scaricare."));
        Pulisci(cartella);
        Directory.CreateDirectory(cartella);
        var file = Path.Combine(cartella, $"Installa-{rilascio.Versione}-{Guid.NewGuid():N}.exe");
        try
        {
            var firma = Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(await LeggiAsync(rilascio.Firma, 4096, null, ct)).Trim());
            var programma = await LeggiAsync(rilascio.Programma, DimensioneMassima, avanzamento, ct);
            using (var chiave = ECDsa.Create())
            {
                chiave.ImportSubjectPublicKeyInfo(_chiave, out _);
                if (!chiave.VerifyData(programma, firma, HashAlgorithmName.SHA256)) throw new InvalidOperationException(T("La firma dell'aggiornamento non è valida: non lo installo. La versione attuale resta com'è."));
            }
            await File.WriteAllBytesAsync(file, programma, ct);
            // Un installer vecchio ha una firma valida: ripubblicarlo come nuovo non deve bastare a farlo eseguire.
            if (LeggiVersione(FileVersionInfo.GetVersionInfo(file).ProductVersion) != rilascio.Versione)
                throw new InvalidOperationException(T("Il file scaricato non è la versione annunciata: non lo installo. La versione attuale resta com'è."));
            return file;
        }
        catch (Exception e)
        {
            try { File.Delete(file); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            throw e switch
            {
                HttpRequestException => new IOException(T("Il download dell'aggiornamento si è interrotto. Riprova.")),
                FormatException or CryptographicException => new InvalidOperationException(T("La firma dell'aggiornamento non è valida: non lo installo. La versione attuale resta com'è.")),
                _ => e,
            };
        }
    }

    /// <summary>Toglie gli installer gia' usati. Uno ancora aperto si toglie la volta dopo.</summary>
    public static void Pulisci(string cartella)
    {
        if (!Directory.Exists(cartella)) return;
        foreach (var vecchio in Directory.EnumerateFiles(cartella, "Installa-*.exe"))
        {
            try { File.Delete(vecchio); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<byte[]> LeggiAsync(Uri indirizzo, int massimo, IProgress<double>? avanzamento, CancellationToken ct)
    {
        using var silenzio = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silenzio.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var risposta = await _http.GetAsync(indirizzo, HttpCompletionOption.ResponseHeadersRead, silenzio.Token);
            risposta.EnsureSuccessStatusCode();
            var totale = risposta.Content.Headers.ContentLength;
            await using var flusso = await risposta.Content.ReadAsStreamAsync(silenzio.Token);
            using var memoria = new MemoryStream();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                silenzio.CancelAfter(TimeSpan.FromSeconds(30));
                var letti = await flusso.ReadAsync(buffer, silenzio.Token);
                if (letti == 0) break;
                if (memoria.Length + letti > massimo) throw new IOException(T("Il file dell'aggiornamento è troppo grande: non lo scarico."));
                memoria.Write(buffer, 0, letti);
                if (totale > 0) avanzamento?.Report((double)memoria.Length / totale.Value);
            }
            return memoria.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(T("GitHub non risponde. Riprova più tardi.")); }
    }
}
