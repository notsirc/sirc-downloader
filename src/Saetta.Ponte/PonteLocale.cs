using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Saetta.Contratti;

namespace Saetta.Ponte;

/// <summary>
/// Server HTTP minimo su 127.0.0.1 per le estensioni del browser. Protocollo in docs/ARCHITETTURA.md.
/// Usa TcpListener perche' HttpListener richiederebbe una prenotazione di indirizzo da amministratore.
/// </summary>
public sealed partial class PonteLocale : IPonte
{
    private const int PorteDaProvare = 3;
    private const int MassimoConnessioni = 32;
    private const int MassimoScarto = 512 * 1024;
    private static readonly TimeSpan TempoRichiesta = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TempoAbbinamento = TimeSpan.FromSeconds(60);
    /// <summary>Sotto i 2 secondi dopo i quali l'estensione lascia proseguire il browser.</summary>
    private static readonly TimeSpan TempoRisposta = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan TempoScarto = TimeSpan.FromSeconds(1);
    private static readonly string Versione = typeof(PonteLocale).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    private readonly int _primaPorta;
    private readonly RegistroBrowser _registro;
    private readonly TurnoAbbinamento _turno = new();
    private readonly SemaphoreSlim _posti = new(MassimoConnessioni);
    private readonly SemaphoreSlim _avvio = new(1);
    private readonly CancellationTokenSource _chiusura = new();
    private TcpListener? _ascolto;
    private Task _ciclo = Task.CompletedTask;
    private volatile int _porta;
    private bool _chiuso;

    public PonteLocale(string cartellaDati, int primaPorta = 47615)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartellaDati);
        ArgumentOutOfRangeException.ThrowIfLessThan(primaPorta, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(primaPorta, IPEndPoint.MaxPort - PorteDaProvare + 1);
        _primaPorta = primaPorta;
        _registro = new RegistroBrowser(cartellaDati);
    }

    public int Porta => _porta;
    public Func<string, string, CancellationToken, Task<bool>>? ChiediCollegamento { get; set; }
    public Func<DownloadDalBrowser, Task<bool>>? RiceviDownload { get; set; }
    /// <summary>Mette nella lingua di chi usa il programma gli errori che l'estensione mostra cosi' come arrivano.</summary>
    public Func<string, string>? Traduci { get; init; }

    public IReadOnlyList<BrowserCollegato> Collegati() => _registro.Elenco();

    public Task ScollegaAsync(string id) => Task.Run(() => _registro.Togli(id));

    public async Task AvviaAsync(CancellationToken ct = default)
    {
        await _avvio.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_chiuso, this);
            if (_ascolto is not null) return;

            SocketException? ultimo = null;
            for (var porta = _primaPorta; porta < _primaPorta + PorteDaProvare; porta++)
            {
                // Uso esclusivo: nessun altro programma puo' mettersi in ascolto sulla stessa porta e ricevere i cookie.
                var ascolto = new TcpListener(IPAddress.Loopback, porta) { ExclusiveAddressUse = true };
                try { ascolto.Start(); }
                catch (SocketException e)
                {
                    ultimo = e;
                    ascolto.Dispose();
                    continue;
                }
                _ascolto = ascolto;
                _porta = porta;
                _ciclo = Task.Run(() => AccettaAsync(ascolto), CancellationToken.None);
                return;
            }
            throw new IOException(
                $"Il collegamento con il browser non è disponibile: le porte da {_primaPorta} a {_primaPorta + PorteDaProvare - 1} sono occupate da altri programmi.", ultimo);
        }
        finally { _avvio.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _avvio.WaitAsync();
        try
        {
            if (_chiuso) return;
            _chiuso = true;
            _porta = 0;
            await _chiusura.CancelAsync();
            _ascolto?.Dispose();
            await _ciclo;
            // Le connessioni aperte finiscono da sole dopo l'annullamento; non si aspetta oltre se una resta appesa.
            for (var i = 0; i < MassimoConnessioni; i++)
                if (!await _posti.WaitAsync(TempoScarto)) break;
        }
        finally { _avvio.Release(); }
    }

    private async Task AccettaAsync(TcpListener ascolto)
    {
        while (!_chiusura.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await ascolto.AcceptTcpClientAsync(_chiusura.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException)
            {
                // Es. client sparito prima dell'accettazione: il server continua.
                await Task.Delay(50, CancellationToken.None);
                continue;
            }

            if (_posti.Wait(0)) _ = Task.Run(() => ServiAsync(client), CancellationToken.None);
            else client.Dispose();
        }
    }

    private async Task ServiAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var flusso = client.GetStream();
                await RispondiAsync(flusso);
                await ChiudiAsync(client, flusso);
            }
        }
        // Una connessione andata male riguarda solo se stessa.
        catch (Exception) { }
        finally { _posti.Release(); }
    }

    /// <summary>Chiudere con dati ancora in arrivo farebbe perdere la risposta al client (es. 413 durante l'invio).</summary>
    private async Task ChiudiAsync(TcpClient client, NetworkStream flusso)
    {
        client.Client.Shutdown(SocketShutdown.Send);
        using var tempo = Scadenza(TempoScarto);
        var cestino = new byte[8192];
        int n, totale = 0;
        while (totale < MassimoScarto && (n = await flusso.ReadAsync(cestino, tempo.Token)) > 0) totale += n;
    }

    private CancellationTokenSource Scadenza(TimeSpan durata)
    {
        var fonte = CancellationTokenSource.CreateLinkedTokenSource(_chiusura.Token);
        fonte.CancelAfter(durata);
        return fonte;
    }

    private async Task RispondiAsync(NetworkStream flusso)
    {
        string? origine = null;
        try
        {
            RichiestaHttp? richiesta;
            using (var tempo = Scadenza(TempoRichiesta)) richiesta = await RichiestaHttp.LeggiAsync(flusso, tempo.Token);
            if (richiesta is null) return;

            ControllaHost(richiesta);
            origine = OrigineAmmessa(richiesta);
            richiesta.LunghezzaCorpo();

            if (richiesta.Metodo == "OPTIONS")
            {
                if (origine is null) throw new ErroreHttp(403, "Origine non ammessa.");
                await ScriviPreflightAsync(flusso, origine, richiesta);
                return;
            }
            if (richiesta.Metodo != "POST") throw new ErroreHttp(405, "Metodo non ammesso.");
            // Un sito non puo' aggiungere questa intestazione senza preflight, e il preflight gli viene negato.
            if (richiesta.Intestazione("X-Saetta") != "1") throw new ErroreHttp(403, "Richiesta non ammessa.");
            if (!TipoJson().IsMatch(richiesta.Intestazione("Content-Type") ?? "")) throw new ErroreHttp(415, "Serve application/json.");

            await SmistaAsync(flusso, richiesta, origine);
        }
        catch (ErroreHttp e)
        {
            await ScriviAsync(flusso, e.Codice, new { errore = Traduci?.Invoke(e.Message) ?? e.Message }, origine, e.RiprovaFraSecondi);
        }
    }

    private async Task SmistaAsync(NetworkStream flusso, RichiestaHttp richiesta, string? origine)
    {
        var browser = _registro.Verifica(origine, richiesta.Intestazione("Authorization"));
        switch (richiesta.Percorso)
        {
            case "/v1/stato":
                await CorpoAsync();
                await ScriviAsync(flusso, 200, new { app = Marchio.IdTecnico, nome = Marchio.Nome, versione = Versione, collegato = browser is not null }, origine);
                return;

            case "/v1/abbina":
                if (origine is null) throw new ErroreHttp(403, "Origine non ammessa.");
                var (nome, codice) = Convalida.Abbinamento(await CorpoAsync());
                await AbbinaAsync(flusso, origine, nome, codice);
                return;

            case "/v1/scarica":
                if (browser is null) throw new ErroreHttp(401, "Browser non collegato.");
                var download = Convalida.Download(await CorpoAsync());
                var accettato = await ConsegnaAsync(new DownloadDalBrowser(browser.Nome, download));
                await ScriviAsync(flusso, 200, new { accettato }, origine);
                return;

            default:
                throw new ErroreHttp(404, "Percorso sconosciuto.");
        }

        async Task<JsonElement> CorpoAsync()
        {
            using var tempo = Scadenza(TempoRichiesta);
            return Convalida.Oggetto(await richiesta.LeggiCorpoAsync(flusso, tempo.Token));
        }
    }

    private async Task<bool> ConsegnaAsync(DownloadDalBrowser download)
    {
        if (RiceviDownload is not { } ricevi) return false;
        try { return await Osserva(Task.Run(() => ricevi(download))).WaitAsync(TempoRisposta, _chiusura.Token); }
        // Nel dubbio "no": il browser continua e il file non si perde.
        catch (Exception) { return false; }
    }

    private async Task AbbinaAsync(NetworkStream flusso, string origine, string nome, string codice)
    {
        if (ChiediCollegamento is not { } chiedi) throw new ErroreHttp(403, $"{Marchio.Nome} non accetta collegamenti in questo momento.");

        _turno.Prendi();
        var accettato = false;
        var scaduto = false;
        try
        {
            using var tempo = Scadenza(TempoAbbinamento);
            using var fineSorveglianza = new CancellationTokenSource();
            var sorveglianza = AnnullaSeSiScollegaAsync(flusso, tempo, fineSorveglianza.Token);
            try { accettato = await Osserva(Task.Run(() => chiedi(nome, codice, tempo.Token))).WaitAsync(tempo.Token); }
            catch (Exception) { accettato = false; }
            // Un si' arrivato dopo la scadenza non vale.
            scaduto = tempo.IsCancellationRequested;
            accettato &= !scaduto;
            await fineSorveglianza.CancelAsync();
            await sorveglianza;
        }
        finally { _turno.Rilascia(accettato); }

        if (!accettato) throw new ErroreHttp(403, scaduto ? "Tempo scaduto: riprova." : $"Collegamento rifiutato in {Marchio.Nome}.");

        (string Id, string Token) nuovo;
        try { nuovo = _registro.Aggiungi(nome, origine); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ErroreHttp(500, $"{Marchio.Nome} non riesce a salvare il collegamento."); }

        try { await ScriviAsync(flusso, 200, new { token = nuovo.Token }, origine); }
        catch (Exception)
        {
            // Token mai consegnato: non deve restare un browser collegato che nessuno usa.
            _registro.Togli(nuovo.Id);
            throw;
        }
    }

    /// <summary>Se l'utente chiude la pagina di collegamento, la domanda aperta nell'app non serve piu'.</summary>
    private static async Task AnnullaSeSiScollegaAsync(NetworkStream flusso, CancellationTokenSource tempo, CancellationToken fine)
    {
        try
        {
            if (await flusso.ReadAsync(new byte[1], fine) > 0) return;
        }
        catch (OperationCanceledException) { return; }
        catch (IOException) { }
        await tempo.CancelAsync();
    }

    /// <summary>Se si smette di aspettare, un errore successivo non deve restare inosservato.</summary>
    private static Task<bool> Osserva(Task<bool> compito)
    {
        _ = compito.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return compito;
    }

    /// <summary>Difesa dal DNS rebinding: un sito che punta il proprio dominio a 127.0.0.1 ha comunque il suo nome in Host.</summary>
    private void ControllaHost(RichiestaHttp richiesta)
    {
        var host = richiesta.Intestazione("Host") ?? throw new ErroreHttp(400, "Richiesta non valida.");
        if (!host.Equals($"127.0.0.1:{_porta}", StringComparison.Ordinal) && !host.Equals($"localhost:{_porta}", StringComparison.OrdinalIgnoreCase))
            throw new ErroreHttp(403, "Host non ammesso.");
    }

    private static string? OrigineAmmessa(RichiestaHttp richiesta)
    {
        if (richiesta.Intestazione("Origin") is not { } origine) return null;
        return OrigineEstensione().IsMatch(origine) ? origine : throw new ErroreHttp(403, "Origine non ammessa.");
    }

    [GeneratedRegex(@"\A(chrome-extension://[a-p]{32}|moz-extension://[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})\z", RegexOptions.CultureInvariant)]
    private static partial Regex OrigineEstensione();

    [GeneratedRegex(@"\Aapplication/json\s*(;\s*charset=""?utf-8""?\s*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TipoJson();

    private Task ScriviPreflightAsync(NetworkStream flusso, string origine, RichiestaHttp richiesta)
    {
        var extra = "Access-Control-Allow-Methods: POST\r\n"
                  + "Access-Control-Allow-Headers: authorization, content-type, x-saetta\r\n"
                  + "Access-Control-Max-Age: 600\r\n";
        if (richiesta.Intestazione("Access-Control-Request-Private-Network") == "true") extra += "Access-Control-Allow-Private-Network: true\r\n";
        return InviaAsync(flusso, 204, extra, [], origine);
    }

    private Task ScriviAsync(NetworkStream flusso, int codice, object corpo, string? origine, int? riprovaFraSecondi = null)
    {
        var extra = "Content-Type: application/json; charset=utf-8\r\n";
        if (codice == 405) extra += "Allow: POST, OPTIONS\r\n";
        if (riprovaFraSecondi is { } secondi) extra += string.Create(CultureInfo.InvariantCulture, $"Retry-After: {secondi}\r\n");
        return InviaAsync(flusso, codice, extra, JsonSerializer.SerializeToUtf8Bytes(corpo), origine);
    }

    private async Task InviaAsync(NetworkStream flusso, int codice, string extra, byte[] corpo, string? origine)
    {
        var testa = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {codice} {(HttpStatusCode)codice}\r\n")
            .Append("Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nVary: Origin\r\n")
            .Append(extra);
        // Una risposta 204 non deve dichiarare un corpo.
        if (codice != 204) testa.Append(CultureInfo.InvariantCulture, $"Content-Length: {corpo.Length}\r\n");
        if (origine is not null) testa.Append("Access-Control-Allow-Origin: ").Append(origine).Append("\r\n");
        testa.Append("\r\n");

        using var tempo = Scadenza(TempoRichiesta);
        await flusso.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(testa.ToString()), .. corpo], tempo.Token);
    }
}
