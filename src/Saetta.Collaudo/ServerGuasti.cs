using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Saetta.Collaudo;

/// <summary>Una richiesta vista dal server, con cio' che e' stato davvero inviato in risposta.</summary>
sealed class Richiesta
{
    private long _inviati;

    public required long Numero { get; init; }
    /// <summary>Secondi dall'accensione del server.</summary>
    public required double Quando { get; init; }
    public required string Metodo { get; init; }
    public required string Percorso { get; init; }
    public required string Query { get; init; }
    public required string Versione { get; init; }
    public required List<KeyValuePair<string, string>> Intestazioni { get; init; }
    /// <summary>Numero della connessione TCP che l'ha portata.</summary>
    public required long Connessione { get; init; }
    /// <summary>Risposte in corso per la stessa risorsa all'arrivo, compresa questa.</summary>
    public int Simultanee { get; set; }

    public int Stato { get; set; }
    /// <summary>Posizione nel file del primo byte inviato.</summary>
    public long Inizio { get; set; }
    public long LunghezzaPrevista { get; set; }
    public bool CorpoDelFile { get; set; }
    public long Inviati { get => Interlocked.Read(ref _inviati); }
    public void Conta(int n) => Interlocked.Add(ref _inviati, n);

    public string? this[string nome] => Intestazioni.FirstOrDefault(i => i.Key.Equals(nome, StringComparison.OrdinalIgnoreCase)).Value;
    public string? Range => this["Range"];
    public string? IfRange => this["If-Range"];
    public string? Cookie => this["Cookie"];

    /// <summary>Intervallo chiesto (fine compresa, null se aperta); null senza Range o se non valido.</summary>
    public (long Da, long? A)? Intervallo
    {
        get
        {
            var testo = Range;
            if (testo is null || !testo.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
            var parti = testo[6..].Split('-');
            if (parti.Length != 2 || !long.TryParse(parti[0], NumberStyles.None, CultureInfo.InvariantCulture, out var da)) return null;
            if (parti[1].Length == 0) return (da, null);
            return long.TryParse(parti[1], NumberStyles.None, CultureInfo.InvariantCulture, out var a) && a >= da ? (da, a) : null;
        }
    }

    public override string ToString() => $"#{Numero} t={Quando:0.00}s {Metodo} {Percorso} [{Range ?? "senza Range"}] -> {Stato}, inviati {Inviati}";
}

/// <summary>Cio' che il server pubblica in un certo momento: si sostituisce in blocco per simulare un file cambiato.</summary>
sealed record Edizione(Contenuto Contenuto)
{
    public string? ETag { get; init; }
    public DateTimeOffset? Modificato { get; init; }
    public string? Disposizione { get; init; }
    public string Tipo { get; init; } = "application/octet-stream";
}

/// <summary>Risposta preparata dal server; il gancio <see cref="Risorsa.Modifica"/> puo' cambiarla per provocare un guasto.</summary>
sealed class Piano
{
    public int Stato = 200;
    public List<KeyValuePair<string, string>> Intestazioni = [];
    public Contenuto? File;
    public byte[]? Testo;
    public long Inizio;
    public long Lunghezza;
    public bool DichiaraLunghezza = true;
    public bool Chunked;
    /// <summary>Interrompe la risposta dopo questi byte di corpo.</summary>
    public long? TagliaDopo;
    /// <summary>true = RST, false = chiusura ordinata (FIN), che un client distratto scambia per fine del file.</summary>
    public bool Brusco = true;
    /// <summary>Dopo questi byte non invia piu' nulla ma lascia aperta la connessione.</summary>
    public long? MutaDopo;
    /// <summary>Non invia neppure le intestazioni.</summary>
    public bool MaiRispondere;
    public TimeSpan Ritardo;
    /// <summary>Byte al secondo per questa risposta; null = quella della risorsa, 0 = nessun limite.</summary>
    public long? Velocita;
    public bool ChiudiDopo;

    public string? this[string nome]
    {
        get => Intestazioni.FirstOrDefault(i => i.Key.Equals(nome, StringComparison.OrdinalIgnoreCase)).Value;
        set
        {
            Intestazioni.RemoveAll(i => i.Key.Equals(nome, StringComparison.OrdinalIgnoreCase));
            if (value is not null) Intestazioni.Add(new(nome, value));
        }
    }

    public void Rispondi(int stato, string testo = "", string tipo = "text/plain; charset=utf-8")
    {
        Stato = stato;
        File = null;
        Testo = Encoding.UTF8.GetBytes(testo);
        Inizio = 0;
        Lunghezza = Testo.Length;
        Chunked = false;
        DichiaraLunghezza = true;
        Intestazioni.Clear();
        this["Content-Type"] = tipo;
    }

    public void Reindirizza(string dove)
    {
        Rispondi(302);
        this["Location"] = dove;
    }

    /// <summary>Come un server che non conosce Range: tutto il file con 200.</summary>
    public void TuttoIlFile(Contenuto file)
    {
        Stato = 200;
        File = file;
        Inizio = 0;
        Lunghezza = file.Dimensione;
        this["Content-Range"] = null;
        this["Accept-Ranges"] = null;
    }
}

/// <summary>Un indirizzo del server. Le proprieta' si possono cambiare durante la prova.</summary>
sealed class Risorsa(ServerGuasti server, string percorso)
{
    private readonly Lock _blocco = new();
    private int _inCorso, _datiInCorso;
    internal readonly ConcurrentDictionary<long, Socket> Attive = new();

    public string Percorso { get; } = percorso;
    public string Url => server.Base + Percorso;
    /// <summary>Stesso server visto con un altro nome host.</summary>
    public string UrlLocalhost => server.BaseLocalhost + Percorso;

    public volatile Edizione? Edizione;
    public volatile bool AccettaRange = true;
    public volatile bool RispettaIfRange = true;
    /// <summary>Byte al secondo per connessione; 0 = nessun limite. Vale anche per le risposte gia' in corso.</summary>
    public long Velocita { get => Interlocked.Read(ref _velocita); set => Interlocked.Exchange(ref _velocita, value); }
    private long _velocita;
    /// <summary>Oltre questo numero di risposte insieme risponde <see cref="StatoOltre"/>; 0 = senza limite.</summary>
    public volatile int MassimoInsieme;
    public volatile int StatoOltre = 503;
    public volatile string? RetryAfterOltre = "1";
    public volatile Action<Richiesta, Piano>? Modifica;

    public int Picco { get; private set; }
    /// <summary>Massimo di risposte insieme che portavano piu' di un byte del file (esclude la sonda).</summary>
    public int PiccoDati { get; private set; }

    public IReadOnlyList<Richiesta> Richieste => [.. server.Richieste.Where(r => r.Percorso == Percorso)];
    public long ByteInviati => Richieste.Where(r => r.CorpoDelFile).Sum(r => r.Inviati);

    /// <summary>Taglia adesso tutte le risposte in corso.</summary>
    public void TagliaTutte()
    {
        foreach (var s in Attive.Values) ServerGuasti.Abbatti(s);
    }

    internal int Entra() { lock (_blocco) { _inCorso++; if (_inCorso > Picco) Picco = _inCorso; return _inCorso; } }
    internal void Esci() { lock (_blocco) _inCorso--; }
    internal void EntraDati() { lock (_blocco) { _datiInCorso++; if (_datiInCorso > PiccoDati) PiccoDati = _datiInCorso; } }
    internal void EsciDati() { lock (_blocco) _datiInCorso--; }

    internal Piano Prepara(Richiesta q, int insieme)
    {
        var piano = new Piano();
        var edizione = Edizione;
        if (edizione is null) piano.Rispondi(404, "non trovato");
        else if (MassimoInsieme > 0 && insieme > MassimoInsieme)
        {
            piano.Rispondi(StatoOltre, "troppe connessioni");
            if (StatoOltre is 429 or 503) piano["Retry-After"] = RetryAfterOltre;
        }
        else Normale(q, piano, edizione);
        Modifica?.Invoke(q, piano);
        return piano;
    }

    private void Normale(Richiesta q, Piano piano, Edizione e)
    {
        var file = e.Contenuto;
        piano.File = file;
        piano.Lunghezza = file.Dimensione;
        piano["Content-Type"] = e.Tipo;
        piano["ETag"] = e.ETag;
        piano["Last-Modified"] = e.Modificato?.ToString("R", CultureInfo.InvariantCulture);
        piano["Content-Disposition"] = e.Disposizione;
        if (!AccettaRange) return;
        piano["Accept-Ranges"] = "bytes";
        if (q.Intervallo is not { } r) return;
        if (RispettaIfRange && q.IfRange is { } condizione)
        {
            // RFC 9110: un ETag debole in If-Range non vale mai come "uguale".
            var uguale = condizione.StartsWith('"') ? condizione == e.ETag : condizione == piano["Last-Modified"];
            if (!uguale) return;
        }
        if (r.Da >= file.Dimensione)
        {
            piano.Rispondi(416);
            piano["Content-Range"] = $"bytes */{file.Dimensione}";
            return;
        }
        var ultimo = Math.Min(r.A ?? long.MaxValue, file.Dimensione - 1);
        piano.Stato = 206;
        piano.Inizio = r.Da;
        piano.Lunghezza = ultimo - r.Da + 1;
        piano["Content-Range"] = $"bytes {r.Da}-{ultimo}/{file.Dimensione}";
    }
}

/// <summary>Server HTTP/1.1 minimo, solo su loopback, che sbaglia a comando e ricorda tutto.</summary>
sealed class ServerGuasti : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Risorsa> _risorse = new();
    private readonly ConcurrentQueue<Richiesta> _richieste = new();
    private readonly ConcurrentDictionary<long, Socket> _connessioni = new();
    private readonly Stopwatch _orologio = Stopwatch.StartNew();
    private readonly List<TcpListener> _ascolto = [];
    private CancellationTokenSource _acceso = new();
    private long _numeroRichiesta, _numeroConnessione, _erroriInterni;

    private readonly bool _soloIPv4;

    /// <param name="soloIPv4">true = "localhost" risponde solo su 127.0.0.1 e rifiuta su ::1, come un sito con IPv6 guasto.</param>
    public ServerGuasti(bool soloIPv4 = false)
    {
        _soloIPv4 = soloIPv4;
        Riaccendi();
    }

    public int Porta { get; private set; }
    public string Base => $"http://127.0.0.1:{Porta}";
    public string BaseLocalhost => $"http://localhost:{Porta}";
    public double Adesso => _orologio.Elapsed.TotalSeconds;
    public IReadOnlyList<Richiesta> Richieste => [.. _richieste];
    public long ConnessioniAccettate => Interlocked.Read(ref _numeroConnessione);
    public long ErroriInterni => Interlocked.Read(ref _erroriInterni);
    public string? UltimoErrore { get; private set; }

    public Risorsa Risorsa(string percorso) => _risorse.GetOrAdd(percorso, p => new Risorsa(this, p));

    public Risorsa Pubblica(string percorso, Contenuto contenuto, long velocita = 0, string? etag = "auto")
    {
        var r = Risorsa(percorso);
        r.Velocita = velocita;
        r.Edizione = new Edizione(contenuto) { ETag = etag == "auto" ? $"\"{contenuto.Seme:x}-{contenuto.Dimensione:x}\"" : etag };
        return r;
    }

    public void Riaccendi()
    {
        _acceso = new CancellationTokenSource();
        var quattro = new TcpListener(IPAddress.Loopback, Porta);
        quattro.Start(512);
        Porta = ((IPEndPoint)quattro.LocalEndpoint).Port;
        _ascolto.Add(quattro);
        _ = AccettaAsync(quattro, _acceso.Token);
        if (_soloIPv4) return;
        // "localhost" su Windows prova prima ::1: senza questo ascolto ogni connessione perderebbe circa 2 secondi.
        try
        {
            var sei = new TcpListener(IPAddress.IPv6Loopback, Porta);
            sei.Start(512);
            _ascolto.Add(sei);
            _ = AccettaAsync(sei, _acceso.Token);
        }
        catch (SocketException) { }
    }

    /// <summary>Come staccare la spina: niente ascolto e tutte le connessioni cadono.</summary>
    public void Spegni()
    {
        _acceso.Cancel();
        foreach (var a in _ascolto) a.Stop();
        _ascolto.Clear();
        foreach (var s in _connessioni.Values) Abbatti(s);
    }

    public ValueTask DisposeAsync()
    {
        Spegni();
        return ValueTask.CompletedTask;
    }

    internal static void Abbatti(Socket s)
    {
        try { s.LingerState = new LingerOption(true, 0); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        s.Dispose();
    }

    private async Task AccettaAsync(TcpListener ascolto, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket s;
            try { s = await ascolto.AcceptSocketAsync(ct); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; } // Client ucciso prima dell'accettazione.
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = ServiAsync(s, Interlocked.Increment(ref _numeroConnessione), ct);
        }
    }

    private async Task ServiAsync(Socket s, long numero, CancellationToken ct)
    {
        _connessioni[numero] = s;
        try
        {
            s.NoDelay = true;
            // Buffer piccoli: i byte contati come inviati sono quasi solo quelli davvero arrivati al client.
            s.SendBufferSize = 32 * 1024;
            var buffer = new byte[64 * 1024];
            var pieni = 0;
            while (true)
            {
                int fine;
                while ((fine = buffer.AsSpan(0, pieni).IndexOf("\r\n\r\n"u8)) < 0)
                {
                    if (pieni == buffer.Length) return;
                    var n = await s.ReceiveAsync(buffer.AsMemory(pieni), ct);
                    if (n == 0) return;
                    pieni += n;
                }
                var testa = Encoding.Latin1.GetString(buffer, 0, fine);
                pieni -= fine + 4;
                Buffer.BlockCopy(buffer, fine + 4, buffer, 0, pieni);
                if (Interpreta(testa, numero) is not { } q) return;
                if (long.TryParse(q["Content-Length"], out var corpo))
                {
                    while (corpo > 0)
                    {
                        if (pieni == 0 && (pieni = await s.ReceiveAsync(buffer.AsMemory(), ct)) == 0) return;
                        var via = (int)Math.Min(corpo, pieni);
                        corpo -= via;
                        pieni -= via;
                        Buffer.BlockCopy(buffer, via, buffer, 0, pieni);
                    }
                }
                if (!await RispondiAsync(s, numero, q, ct)) return;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e)
        {
            // Un difetto del server di prova non deve passare per un difetto del motore: il banco lo controlla.
            UltimoErrore = e.ToString();
            Interlocked.Increment(ref _erroriInterni);
        }
        finally
        {
            _connessioni.TryRemove(numero, out _);
            s.Dispose();
        }
    }

    private Richiesta? Interpreta(string testa, long connessione)
    {
        var righe = testa.Split("\r\n");
        var prima = righe[0].Split(' ');
        if (prima.Length != 3) return null;
        var bersaglio = prima[1];
        if (Uri.TryCreate(bersaglio, UriKind.Absolute, out var assoluto) && assoluto.Scheme.StartsWith("http", StringComparison.Ordinal)) bersaglio = assoluto.PathAndQuery;
        var domanda = bersaglio.IndexOf('?');
        var q = new Richiesta
        {
            Numero = Interlocked.Increment(ref _numeroRichiesta),
            Quando = Adesso,
            Metodo = prima[0],
            Percorso = domanda < 0 ? bersaglio : bersaglio[..domanda],
            Query = domanda < 0 ? "" : bersaglio[(domanda + 1)..],
            Versione = prima[2],
            Connessione = connessione,
            Intestazioni = [.. righe.Skip(1).Select(r => r.Split(':', 2)).Where(p => p.Length == 2).Select(p => new KeyValuePair<string, string>(p[0].Trim(), p[1].Trim()))],
        };
        _richieste.Enqueue(q);
        return q;
    }

    /// <summary>true se la connessione puo' servire un'altra richiesta.</summary>
    private async Task<bool> RispondiAsync(Socket s, long numero, Richiesta q, CancellationToken ct)
    {
        var risorsa = Risorsa(q.Percorso);
        var insieme = risorsa.Entra();
        risorsa.Attive[numero] = s;
        var dati = false;
        try
        {
            q.Simultanee = insieme;
            var piano = risorsa.Prepara(q, insieme);
            q.Stato = piano.Stato;
            q.Inizio = piano.Inizio;
            q.LunghezzaPrevista = piano.Lunghezza;
            q.CorpoDelFile = piano.File is not null && q.Metodo != "HEAD";
            if (q.CorpoDelFile && piano.Lunghezza > 1) { dati = true; risorsa.EntraDati(); }

            if (piano.Ritardo > TimeSpan.Zero) await Task.Delay(piano.Ritardo, ct);
            if (piano.MaiRispondere) { await AttendiChiusuraAsync(s, ct); return false; }

            var testa = new StringBuilder($"HTTP/1.1 {piano.Stato} {(HttpStatusCode)piano.Stato}\r\n");
            foreach (var (nome, valore) in piano.Intestazioni) testa.Append(nome).Append(": ").Append(valore).Append("\r\n");
            if (piano.Chunked) testa.Append("Transfer-Encoding: chunked\r\n");
            else if (piano.DichiaraLunghezza) testa.Append("Content-Length: ").Append(piano.Lunghezza).Append("\r\n");
            var chiudi = piano.ChiudiDopo || (!piano.Chunked && !piano.DichiaraLunghezza);
            if (chiudi) testa.Append("Connection: close\r\n");
            testa.Append("\r\n");
            // Latin1 conserva un byte per carattere: un nome in UTF-8 grezzo si prepara con Banco.Grezzo.
            await InviaAsync(s, Encoding.Latin1.GetBytes(testa.ToString()), ct);
            if (q.Metodo == "HEAD") return !chiudi;

            var esito = await CorpoAsync(s, risorsa, piano, q, ct);
            if (!esito) return false;
            if (!chiudi) return true;
            s.Shutdown(SocketShutdown.Send);
            await AttendiChiusuraAsync(s, ct);
            return false;
        }
        finally
        {
            risorsa.Attive.TryRemove(numero, out _);
            if (dati) risorsa.EsciDati();
            risorsa.Esci();
        }
    }

    private async Task<bool> CorpoAsync(Socket s, Risorsa risorsa, Piano piano, Richiesta q, CancellationToken ct)
    {
        // Il client che se ne va si nota subito: altrimenti si conterebbero come inviati (e come connessioni aperte) blocchi mai arrivati.
        using var finito = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sparito = ClientSparitoAsync(s, finito.Token);
        try { return await CorpoAsync(s, risorsa, piano, q, sparito, ct); }
        finally { await finito.CancelAsync(); await sparito; }
    }

    private static async Task<bool> ClientSparitoAsync(Socket s, CancellationToken ct)
    {
        try { return await s.ReceiveAsync(new byte[1].AsMemory(), SocketFlags.Peek, ct) == 0; }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { return true; }
    }

    private async Task<bool> CorpoAsync(Socket s, Risorsa risorsa, Piano piano, Richiesta q, Task<bool> sparito, CancellationToken ct)
    {
        var blocco = new byte[64 * 1024];
        var orologio = Stopwatch.StartNew();
        double dovuto = 0;
        for (long fatti = 0; ;)
        {
            if (sparito.IsCompleted && await sparito) return false;
            if (piano.TagliaDopo is { } taglio && fatti >= taglio)
            {
                if (piano.Brusco) Abbatti(s);
                else { s.Shutdown(SocketShutdown.Send); await AttendiChiusuraAsync(s, ct); }
                return false;
            }
            if (piano.MutaDopo is { } muta && fatti >= muta) { await AttendiChiusuraAsync(s, ct); return false; }
            if (fatti >= piano.Lunghezza) break;

            var velocita = piano.Velocita ?? risorsa.Velocita;
            var massimo = velocita > 0 ? Math.Clamp(velocita / 20, 512, blocco.Length) : blocco.Length;
            var n = (int)Math.Min(massimo, piano.Lunghezza - fatti);
            if (piano.TagliaDopo is { } t) n = (int)Math.Min(n, t - fatti);
            if (piano.MutaDopo is { } m) n = (int)Math.Min(n, m - fatti);
            if (piano.File is { } file) file.Leggi(piano.Inizio + fatti, blocco.AsSpan(0, n));
            else piano.Testo.AsSpan((int)fatti, n).CopyTo(blocco);

            if (piano.Chunked) await InviaAsync(s, Encoding.ASCII.GetBytes($"{n:x}\r\n"), ct);
            await InviaAsync(s, blocco.AsMemory(0, n), ct);
            if (piano.Chunked) await InviaAsync(s, "\r\n"u8.ToArray(), ct);
            q.Conta(n);
            fatti += n;

            if (velocita > 0)
            {
                dovuto += (double)n / velocita;
                var anticipo = dovuto - orologio.Elapsed.TotalSeconds;
                if (anticipo > 0.002)
                {
                    var pausa = Task.Delay(TimeSpan.FromSeconds(anticipo), ct);
                    if (await Task.WhenAny(pausa, sparito) == sparito && !await sparito) await pausa;
                }
            }
        }
        if (piano.Chunked) await InviaAsync(s, "0\r\n\r\n"u8.ToArray(), ct);
        return true;
    }

    private static async Task InviaAsync(Socket s, ReadOnlyMemory<byte> dati, CancellationToken ct)
    {
        while (dati.Length > 0) dati = dati[await s.SendAsync(dati, ct)..];
    }

    private static async Task AttendiChiusuraAsync(Socket s, CancellationToken ct)
    {
        var scarto = new byte[256];
        try { while (await s.ReceiveAsync(scarto.AsMemory(), ct) > 0) { } }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }
}
