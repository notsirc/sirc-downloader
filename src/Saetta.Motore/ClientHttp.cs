using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>Indirizzi e credenziali di una fonte. Un mirror ha solo Url.</summary>
internal sealed record Credenziali
{
    private static readonly HashSet<string> Gestite = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Content-Length", "Content-Type", "Content-Encoding", "Transfer-Encoding", "TE", "Trailer",
        "Upgrade", "Expect", "Accept-Encoding", "Range", "If-Range", "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since",
        "Cookie", "User-Agent", "Referer", "Proxy-Authorization", "Proxy-Connection", "HTTP2-Settings",
    };

    /// <summary>Testo originale, da mostrare e salvare.</summary>
    public required string Indirizzo { get; init; }
    public required Uri Url { get; init; }
    public string? Cookie { get; init; }
    public Uri? UrlOrigine { get; init; }
    public string? CookieOrigine { get; init; }
    public string? Referer { get; init; }
    public string? UserAgent { get; init; }
    public IReadOnlyDictionary<string, string>? Intestazioni { get; init; }

    /// <summary>ArgumentException con testo per l'utente se l'indirizzo non va bene.</summary>
    public static Credenziali Da(RichiestaDownload r)
    {
        var url = Valida(r.Url);
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? cookie = Pulita(r.Cookie), agente = Pulita(r.UserAgent), referer = Pulita(r.Referer);
        foreach (var (nome, valore) in r.Intestazioni ?? new Dictionary<string, string>())
        {
            if (Pulita(valore) is not { } v || !NomeValido(nome)) continue;
            if (nome.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) cookie ??= v;
            else if (nome.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) agente ??= v;
            else if (nome.Equals("Referer", StringComparison.OrdinalIgnoreCase)) referer ??= v;
            else if (!Gestite.Contains(nome)) extra[nome] = v;
        }

        var indirizzo = r.Url.Trim();
        if (url.UserInfo.Length > 0)
        {
            // utente:password nell'indirizzo diventa un'intestazione, cosi' non resta visibile nell'elenco.
            extra.TryAdd("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(url.UserInfo))));
            url = new UriBuilder(url) { UserName = "", Password = "" }.Uri;
            indirizzo = url.AbsoluteUri;
        }

        return new Credenziali
        {
            Indirizzo = indirizzo,
            Url = url,
            Cookie = cookie,
            UrlOrigine = Prova(r.UrlOrigine) is { } origine && origine != url ? origine : null,
            CookieOrigine = Pulita(r.CookieOrigine),
            Referer = referer,
            UserAgent = agente,
            Intestazioni = extra.Count > 0 ? extra : null,
        };
    }

    public static Credenziali Specchio(string url)
    {
        var uri = Valida(url);
        return uri.UserInfo.Length > 0 ? Da(new RichiestaDownload { Url = url }) : new Credenziali { Indirizzo = url.Trim(), Url = uri };
    }

    public static Uri Valida(string? testo) =>
        Prova(testo) ?? throw new ArgumentException("L'indirizzo non è valido: deve iniziare con http:// o https://.");

    public static Uri? Prova(string? testo) =>
        Uri.TryCreate(testo?.Trim(), UriKind.Absolute, out var url) && EHttp(url) && url.Host.Length > 0 ? url : null;

    public static bool EHttp(Uri url) => url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps;

    private static bool NomeValido(string nome) =>
        nome.Length > 0 && nome.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal));

    /// <summary>Un a capo dentro un valore permetterebbe di aggiungere intestazioni a piacere: il valore si scarta.</summary>
    private static string? Pulita(string? valore) =>
        string.IsNullOrWhiteSpace(valore) || valore.Any(c => c < ' ' && c != '\t' || c == 0x7F) ? null : valore.Trim();

    /// <summary>
    /// true se cio' che appartiene a <paramref name="proprietario"/> puo' andare a <paramref name="destinazione"/>:
    /// stesso host e porta, e mai da https a http. Il passaggio da http a https sulle porte normali e' ammesso.
    /// </summary>
    private static bool StessoServer(Uri proprietario, Uri destinazione) =>
        proprietario.IdnHost.Equals(destinazione.IdnHost, StringComparison.OrdinalIgnoreCase)
        && !(proprietario.Scheme == Uri.UriSchemeHttps && destinazione.Scheme == Uri.UriSchemeHttp)
        && (proprietario.Port == destinazione.Port || (proprietario.IsDefaultPort && destinazione.IsDefaultPort));

    /// <summary>
    /// Un link incollato a mano porta solo l'indirizzo: riprende lo User-Agent di prima e, solo se il server e' lo stesso, il cookie.
    /// </summary>
    public Credenziali Eredita(Credenziali vecchie) => this with
    {
        UserAgent = UserAgent ?? vecchie.UserAgent,
        Cookie = Cookie ?? (StessoServer(vecchie.Url, Url) ? vecchie.Cookie : null)
            ?? (vecchie.UrlOrigine is { } origine && StessoServer(origine, Url) ? vecchie.CookieOrigine : null),
    };

    /// <summary>Si ricalcola a ogni salto: dopo un reindirizzamento altrove resta solo lo User-Agent.</summary>
    public void Applica(HttpRequestMessage messaggio, Uri url, bool daOrigine)
    {
        var suUrl = StessoServer(Url, url);
        var suOrigine = UrlOrigine is not null && StessoServer(UrlOrigine, url);
        var (primo, secondo) = (suUrl ? Cookie : null, suOrigine ? CookieOrigine : null);
        if (daOrigine) (primo, secondo) = (secondo, primo);

        Aggiungi("User-Agent", UserAgent ?? "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        Aggiungi("Accept", "*/*");
        Aggiungi("Accept-Encoding", "identity");
        Aggiungi("Cookie", primo ?? secondo);
        if (suUrl || suOrigine) Aggiungi("Referer", Referer);
        if (suUrl)
        {
            foreach (var (nome, valore) in Intestazioni ?? new Dictionary<string, string>())
            {
                messaggio.Headers.Remove(nome);
                Aggiungi(nome, valore);
            }
        }

        void Aggiungi(string nome, string? valore)
        {
            if (valore is not null) messaggio.Headers.TryAddWithoutValidation(nome, valore);
        }
    }
}

/// <summary>Risposta finale, dopo i reindirizzamenti. Chiuderla senza aver letto tutto chiude anche la connessione.</summary>
internal sealed class RispostaHttp(HttpResponseMessage messaggio, Uri url, IReadOnlyList<Uri> duplicati) : IDisposable
{
    public Uri Url { get; } = url;
    /// <summary>Mirror elencati dal server (RFC 6249), raccolti lungo tutta la catena.</summary>
    public IReadOnlyList<Uri> Duplicati { get; } = duplicati;
    public int Codice => (int)messaggio.StatusCode;
    public HttpContent Corpo => messaggio.Content;
    public ContentRangeHeaderValue? Intervallo => messaggio.Content.Headers.ContentRange;
    public long? Lunghezza => messaggio.Content.Headers.ContentLength;
    /// <summary>Senza lunghezza ne' chunked la fine del file si confonde con una connessione caduta.</summary>
    public bool FineIncerta => Lunghezza is null && messaggio.Headers.TransferEncodingChunked != true;
    public string? Mime => messaggio.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
    public string? Disposizione => Grezza(messaggio.Content.Headers, "Content-Disposition");
    public string? ETagForte => messaggio.Headers.ETag is { IsWeak: false } tag ? tag.Tag : null;
    public string? Modificato => Grezza(messaggio.Content.Headers, "Last-Modified");

    public TimeSpan? Attesa => messaggio.Headers.RetryAfter switch
    {
        { Delta: { } durata } => durata,
        { Date: { } data } => data - DateTimeOffset.UtcNow is { Ticks: > 0 } resto ? resto : TimeSpan.Zero,
        _ => null,
    };

    public static string? Grezza(HttpHeaders intestazioni, string nome) =>
        intestazioni.NonValidated.TryGetValues(nome, out var valori) && valori.Count > 0 ? valori.First() : null;

    public void Dispose() => messaggio.Dispose();
}

/// <summary>
/// Un solo client per tutto il motore. HTTP/1.1 esatto: con HTTP/2 tutti i segmenti finirebbero nella stessa connessione.
/// Reindirizzamenti e cookie si gestiscono qui, perche' .NET non sa a quale host appartengono le credenziali del browser.
/// </summary>
internal sealed class ClientHttp : IDisposable
{
    private readonly HttpClient _client;
    private readonly OpzioniMotore _opzioni;

    public ClientHttp(OpzioniMotore opzioni)
    {
        _opzioni = opzioni;
        _client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = int.MaxValue,
            ConnectTimeout = opzioni.AttesaConnessione,
            ConnectCallback = CollegaAsync,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
            // Un segmento accorciato lascia una risposta a meta': meglio chiudere che scaricare byte inutili.
            MaxResponseDrainSize = 0,
            UseProxy = opzioni.UsaProxySistema,
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ResponseHeaderEncodingSelector = (_, _) => Encoding.Latin1,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// Tentativi sfalsati su tutti gli indirizzi del server (RFC 8305). .NET li prova uno dopo l'altro: con un IPv6 che non
    /// risponde il tempo di connessione finirebbe prima di arrivare a IPv4.
    /// </summary>
    private static async ValueTask<Stream> CollegaAsync(SocketsHttpConnectionContext contesto, CancellationToken ct)
    {
        var dove = contesto.DnsEndPoint;
        var indirizzi = IPAddress.TryParse(dove.Host, out var numerico) ? [numerico] : await Dns.GetHostAddressesAsync(dove.Host, ct).ConfigureAwait(false);
        var v6 = indirizzi.Where(i => i.AddressFamily == AddressFamily.InterNetworkV6).ToList();
        var v4 = indirizzi.Where(i => i.AddressFamily == AddressFamily.InterNetwork).ToList();
        var ordine = new List<IPAddress>();
        for (var i = 0; i < Math.Max(v6.Count, v4.Count) && ordine.Count < 8; i++)
        {
            if (i < v6.Count) ordine.Add(v6[i]);
            if (i < v4.Count) ordine.Add(v4[i]);
        }
        if (ordine.Count == 0) throw new SocketException((int)SocketError.HostNotFound);

        using var basta = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tentativi = new List<Task<Socket>>();
        Exception? ultimo = null;
        try
        {
            for (var prossimo = 0; prossimo < ordine.Count || tentativi.Count > 0;)
            {
                if (prossimo < ordine.Count) tentativi.Add(ProvaAsync(ordine[prossimo++], dove.Port, basta.Token));
                var primo = Task.WhenAny(tentativi);
                if (prossimo < ordine.Count) await Task.WhenAny(primo, Task.Delay(250, basta.Token)).ConfigureAwait(false);
                else await primo.ConfigureAwait(false);
                foreach (var finito in tentativi.Where(t => t.IsCompleted).ToList())
                {
                    tentativi.Remove(finito);
                    try { return new NetworkStream(await finito.ConfigureAwait(false), ownsSocket: true); }
                    catch (Exception e) when (!ct.IsCancellationRequested) { ultimo = e; }
                }
            }
            throw ultimo ?? new SocketException((int)SocketError.HostUnreachable);
        }
        finally
        {
            await basta.CancelAsync().ConfigureAwait(false);
            // Chi arriva dopo il vincitore va chiuso, altrimenti il server vedrebbe una connessione in piu'.
            foreach (var perdente in tentativi)
                _ = perdente.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
        }
    }

    private static async Task<Socket> ProvaAsync(IPAddress indirizzo, int porta, CancellationToken ct)
    {
        var presa = new Socket(indirizzo.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await presa.ConnectAsync(new IPEndPoint(indirizzo, porta), ct).ConfigureAwait(false);
            return presa;
        }
        catch
        {
            presa.Dispose();
            throw;
        }
    }

    /// <param name="intervallo">Primo e ultimo byte, compresi; null = tutto il file.</param>
    public async Task<RispostaHttp> InviaAsync(Credenziali credenziali, Uri partenza, (long Da, long A)? intervallo, string? seInvariato, CancellationToken ct)
    {
        var daOrigine = partenza == credenziali.UrlOrigine;
        var url = partenza;
        var duplicati = new List<Uri>();
        for (var salto = 0; ; salto++)
        {
            using var richiesta = new HttpRequestMessage(HttpMethod.Get, url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            credenziali.Applica(richiesta, url, daOrigine);
            if (intervallo is { } i)
            {
                richiesta.Headers.Range = new RangeHeaderValue(i.Da, i.A);
                if (seInvariato is not null) richiesta.Headers.TryAddWithoutValidation("If-Range", seInvariato);
            }

            var risposta = await InviaUnaAsync(richiesta, ct).ConfigureAwait(false);
            try
            {
                AggiungiDuplicati(risposta, url, duplicati);
                if ((int)risposta.StatusCode is not (301 or 302 or 303 or 307 or 308))
                {
                    var finale = new RispostaHttp(risposta, url, duplicati);
                    risposta = null;
                    return finale;
                }

                var dove = RispostaHttp.Grezza(risposta.Headers, "Location");
                if (dove is null || !Uri.TryCreate(url, NomiFile.DaIntestazione(dove.Trim()), out var prossimo) || !Credenziali.EHttp(prossimo))
                    throw new ErroreEsito(new(TipoEsito.Rifiutato, "Il server reindirizza verso un indirizzo non valido."));
                if (salto >= _opzioni.MassimoReindirizzamenti)
                    throw new ErroreEsito(new(TipoEsito.Rifiutato, "Il server reindirizza all'infinito: probabilmente serve accedere al sito."));
                url = prossimo;
            }
            finally { risposta?.Dispose(); }
        }
    }

    private async Task<HttpResponseMessage> InviaUnaAsync(HttpRequestMessage richiesta, CancellationToken ct)
    {
        using var attesa = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attesa.CancelAfter(_opzioni.AttesaConnessione + _opzioni.AttesaIntestazioni);
        try { return await _client.SendAsync(richiesta, HttpCompletionOption.ResponseHeadersRead, attesa.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
    }

    /// <summary>Link: &lt;http://altro/file&gt;; rel=duplicate; pri=1</summary>
    private static void AggiungiDuplicati(HttpResponseMessage risposta, Uri url, List<Uri> trovati)
    {
        if (!risposta.Headers.NonValidated.TryGetValues("Link", out var righe)) return;
        foreach (var riga in righe)
        {
            for (var i = riga.IndexOf('<', StringComparison.Ordinal); i >= 0 && trovati.Count < 50;)
            {
                var chiusa = riga.IndexOf('>', i);
                if (chiusa < 0) break;
                var prossima = riga.IndexOf('<', chiusa);
                var parametri = riga[(chiusa + 1)..(prossima < 0 ? riga.Length : prossima)];
                var duplicato = parametri.Split(';', ',').Select(p => p.Split('=', 2)).Any(p => p.Length == 2
                    && p[0].Trim().Equals("rel", StringComparison.OrdinalIgnoreCase)
                    && p[1].Trim().Trim('"').Split(' ').Contains("duplicate", StringComparer.OrdinalIgnoreCase));
                if (duplicato && Uri.TryCreate(url, riga[(i + 1)..chiusa].Trim(), out var altro) && Credenziali.EHttp(altro)
                    // Un sito https non deve farci ripiegare su un mirror in chiaro senza che l'utente lo sappia.
                    && !(url.Scheme == Uri.UriSchemeHttps && altro.Scheme == Uri.UriSchemeHttp)
                    && !trovati.Contains(altro)) trovati.Add(altro);
                i = prossima;
            }
        }
    }
}
