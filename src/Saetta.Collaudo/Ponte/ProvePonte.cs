using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Saetta.Contratti;
using Saetta.Ponte;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punto 16: il ponte locale visto da un sito ostile, da un altro programma e dall'estensione vera. Richieste scritte a mano su TCP.</summary>
static class ProvePonte
{
    private const string Estensione = "chrome-extension://abcdefghijklmnopabcdefghijklmnop";
    private const string AltraEstensione = "chrome-extension://ponmlkjihgfedcbaponmlkjihgfedcba";

    private sealed record Risposta(int Stato, string Testa, string Corpo)
    {
        public string? this[string nome] => Testa.Split("\r\n").Skip(1).Select(r => r.Split(':', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim().Equals(nome, StringComparison.OrdinalIgnoreCase))?[1].Trim();
        public bool Errore => Stato is >= 400 and < 500;
        public JsonElement Json => JsonDocument.Parse(Corpo).RootElement;
        public bool Accettato => Stato == 200 && Json.GetProperty("accettato").GetBoolean();
    }

    /// <summary>Invia byte grezzi e legge fino alla chiusura o a Content-Length. Stato 0 = connessione chiusa senza risposta.</summary>
    private static async Task<Risposta> GrezzaAsync(int porta, byte[] dati, double secondi = 10)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(secondi));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, porta, stop.Token);
        var flusso = tcp.GetStream();
        try { await flusso.WriteAsync(dati, stop.Token); } catch (IOException) { } // il ponte puo' chiudere prima di aver letto tutto
        return await LeggiAsync(flusso, stop.Token);
    }

    private static async Task<Risposta> LeggiAsync(NetworkStream flusso, CancellationToken ct)
    {
        var letti = new MemoryStream();
        var blocco = new byte[8192];
        while (true)
        {
            var testo = Encoding.UTF8.GetString(letti.ToArray());
            var fine = testo.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var r = fine < 0 ? new Risposta(0, "", "") : new Risposta(int.Parse(testo.Split(' ')[1]), testo[..fine], testo[(fine + 4)..]);
            if (r.Stato == 204 || (int.TryParse(r["Content-Length"], out var lunghezza) && Encoding.UTF8.GetByteCount(r.Corpo) >= lunghezza)) return r;
            int n;
            try { n = await flusso.ReadAsync(blocco, ct); } catch (IOException) { n = 0; }
            if (n == 0) return r;
            letti.Write(blocco, 0, n);
        }
    }

    private static byte[] Componi(int porta, string percorso, string corpo, string? origine = Estensione, string? token = null, string metodo = "POST",
        string? host = "", string? tipo = "application/json", string? saetta = "1", string altre = "")
    {
        var t = new StringBuilder($"{metodo} {percorso} HTTP/1.1\r\n");
        if (host is not null) t.Append($"Host: {(host.Length == 0 ? $"127.0.0.1:{porta}" : host)}\r\n");
        if (origine is not null) t.Append($"Origin: {origine}\r\n");
        if (tipo is not null) t.Append($"Content-Type: {tipo}\r\n");
        if (saetta is not null) t.Append($"X-Saetta: {saetta}\r\n");
        if (token is not null) t.Append($"Authorization: Bearer {token}\r\n");
        t.Append(altre).Append($"Content-Length: {Encoding.UTF8.GetByteCount(corpo)}\r\n\r\n").Append(corpo);
        return Encoding.UTF8.GetBytes(t.ToString());
    }

    private static int PortaLibera()
    {
        // Mai 47615-47617: potrebbero essere dell'app vera dell'utente.
        for (var i = 0; ; i++)
        {
            var porta = Random.Shared.Next(20000, 45000);
            try { using var a = new TcpListener(IPAddress.Loopback, porta); a.Start(); return porta; }
            catch (SocketException) when (i < 50) { }
        }
    }

    private static async Task<(PonteLocale P, ConcurrentQueue<DownloadDalBrowser> Ricevuti)> ApriAsync(Banco b, bool accetta = true)
    {
        var p = b.AllaFine(new PonteLocale(b.Dati, PortaLibera()));
        var ricevuti = new ConcurrentQueue<DownloadDalBrowser>();
        p.ChiediCollegamento = (_, _, _) => Task.FromResult(accetta);
        p.RiceviDownload = d => { ricevuti.Enqueue(d); return Task.FromResult(true); };
        await p.AvviaAsync(b.Scadenza);
        Esigi(p.Porta != 0, "Porta e' 0 dopo AvviaAsync");
        return (p, ricevuti);
    }

    private static Task<Risposta> StatoAsync(PonteLocale p, string? token = null) => GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/stato", "{}", token: token));

    private static async Task<string> AbbinaAsync(PonteLocale p, string origine = Estensione)
    {
        var r = await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/abbina", """{"nome":"Chrome","codice":"123456"}""", origine));
        Esigi(r.Stato == 200, $"abbinamento accettato dall'utente ma risposta {r.Stato} {r.Corpo}");
        var token = r.Json.GetProperty("token").GetString()!;
        Esigi(token.Length >= 32, $"token di soli {token.Length} caratteri");
        return token;
    }

    [Prova("16-ponte-richieste-vietate")]
    static async Task Vietate(Banco b)
    {
        var (p, ricevuti) = await ApriAsync(b);
        var token = await AbbinaAsync(p);
        byte[] C(string percorso = "/v1/scarica", string corpo = """{"url":"http://127.0.0.1/x.bin"}""", string? origine = Estensione, string? t = "si", string metodo = "POST", string? host = "", string? tipo = "application/json", string? saetta = "1", string altre = "")
            => Componi(p.Porta, percorso, corpo, origine, t == "si" ? token : t, metodo, host, tipo, saetta, altre);

        (string Nome, byte[] Dati, int[]? Stati)[] casi =
        [
            ("Origin di un sito", C(origine: "https://sito.test"), [403]),
            ("Origin null", C(origine: "null"), [403]),
            ("Origin vuoto", C(origine: ""), null),
            ("Origin che contiene il prefisso", C(origine: "https://chrome-extension://abc"), [403]),
            ("Origin con prefisso simile", C(origine: "chrome-extension.sito.test"), [403]),
            ("Origin http locale", C(origine: $"http://127.0.0.1:{p.Porta}"), [403]),
            ("due Origin", C(altre: "Origin: https://sito.test\r\n"), null),
            ("Host falso", C(host: $"sito.test:{p.Porta}"), null),
            ("Host senza porta", C(host: "127.0.0.1"), null),
            ("Host con altra porta", C(host: "127.0.0.1:1"), null),
            ("Host che comincia bene", C(host: $"127.0.0.1:{p.Porta}.sito.test"), null),
            ("Host assente", C(host: null), null),
            ("due Host", C(altre: "Host: sito.test\r\n"), null),
            ("senza X-Saetta", C(saetta: null), null),
            ("X-Saetta sbagliato", C(saetta: "2"), null),
            ("Content-Type semplice", C(tipo: "text/plain"), null),
            ("Content-Type assente", C(tipo: null), null),
            ("GET", C(metodo: "GET"), null),
            ("PUT", C(metodo: "PUT"), null),
            ("senza token", C(t: null), [401]),
            ("token inventato", C(t: new string('A', token.Length)), [401]),
            ("token troncato", C(t: token[..^1]), [401]),
            ("token vuoto", C(t: ""), [401]),
            ("token di un'altra origine", C(origine: AltraEstensione), [401, 403]),
            ("token senza Origin", C(origine: null), null),
            ("percorso sconosciuto", C(percorso: "/v1/altro"), null),
            ("percorso con ..", C(percorso: "/v1/../v1/scarica"), null),
            ("JSON rotto", C(corpo: """{"url": """), null),
            ("JSON senza url", C(corpo: "{}"), null),
            ("JSON che e' un elenco", C(corpo: "[]"), null),
            ("url numerico", C(corpo: """{"url": 5}"""), null),
            ("abbina senza Origin", C("/v1/abbina", """{"nome":"X","codice":"123456"}""", origine: null), null),
            ("abbina da un sito", C("/v1/abbina", """{"nome":"X","codice":"123456"}""", origine: "https://sito.test"), [403]),
            ("abbina con codice sbagliato", C("/v1/abbina", """{"nome":"X","codice":"<b>12"}"""), null),
            ("riga di richiesta senza senso", "CIAO\r\n\r\n"u8.ToArray(), null),
            ("Content-Length negativo", Encoding.ASCII.GetBytes($"POST /v1/scarica HTTP/1.1\r\nHost: 127.0.0.1:{p.Porta}\r\nOrigin: {Estensione}\r\nContent-Type: application/json\r\nX-Saetta: 1\r\nAuthorization: Bearer {token}\r\nContent-Length: -5\r\n\r\n"), null),
            ("due Content-Length", C(altre: "Content-Length: 3\r\n"), null),
            ("Content-Length e chunked insieme", C(altre: "Transfer-Encoding: chunked\r\n"), null),
        ];
        var errori = new List<string>();
        foreach (var (nome, dati, stati) in casi)
        {
            var r = await GrezzaAsync(p.Porta, dati);
            // Chiudere senza rispondere e' un rifiuto valido, tranne dove il protocollo fissa il codice.
            var giusto = stati is null ? r.Errore || r.Stato == 0 : stati.Contains(r.Stato);
            if (!giusto) errori.Add($"{nome}: risposta {r.Stato} {r.Corpo}");
            var cors = r["Access-Control-Allow-Origin"];
            if (cors == "*" || (nome.StartsWith("Origin", StringComparison.Ordinal) && cors is not null)) errori.Add($"{nome}: CORS concesso a \"{cors}\"");
            if (r.Stato > 0 && r.Corpo.Length > 0 && !r.Corpo.Contains("errore")) errori.Add($"{nome}: corpo non nella forma {{\"errore\":...}}: {r.Corpo}");
        }
        b.Nota($"{casi.Length} richieste vietate, {ricevuti.Count} arrivate all'app");
        Esigi(errori.Count == 0, string.Join("\n", errori));
        Esigi(ricevuti.IsEmpty, "una richiesta vietata e' arrivata a RiceviDownload");
    }

    [Prova("16-ponte-richieste-giuste")]
    static async Task Giuste(Banco b)
    {
        var (p, ricevuti) = await ApriAsync(b);
        foreach (var origine in (string[])[Estensione, AltraEstensione])
        {
            var pre = await GrezzaAsync(p.Porta, Encoding.ASCII.GetBytes($"OPTIONS /v1/scarica HTTP/1.1\r\nHost: 127.0.0.1:{p.Porta}\r\nOrigin: {origine}\r\nAccess-Control-Request-Method: POST\r\nAccess-Control-Request-Headers: authorization,content-type,x-saetta\r\n\r\n"));
            var permesse = (pre["Access-Control-Allow-Headers"] ?? "").ToLowerInvariant();
            Esigi(pre.Stato is 200 or 204 && pre["Access-Control-Allow-Origin"] == origine && permesse.Contains("authorization") && permesse.Contains("x-saetta") && permesse.Contains("content-type"), $"preflight: {pre.Testa}");

            var stato = await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/stato", "{}", origine));
            Esigi(stato.Stato == 200 && stato.Json.GetProperty("app").GetString() == "Saetta" && stato.Json.GetProperty("nome").GetString() == Marchio.Nome && !stato.Json.GetProperty("collegato").GetBoolean(), $"/v1/stato: {stato.Stato} {stato.Corpo}");
            Esigi(stato["Access-Control-Allow-Origin"] == origine, "manca CORS per l'estensione");
            var token = await AbbinaAsync(p, origine);
            stato = await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/stato", "{}", origine, token, host: $"localhost:{p.Porta}"));
            Esigi(stato.Stato == 200 && stato.Json.GetProperty("collegato").GetBoolean(), $"collegato ma /v1/stato dice {stato.Corpo}");
            var r = await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/scarica", """{"url":"https://esempio.test/a.zip","nomeFile":"a.zip","dimensioneNota":123,"campoFuturo":{"x":1}}""", origine, token));
            Esigi(r.Accettato, $"/v1/scarica: {r.Stato} {r.Corpo}");
        }
        Esigi(ricevuti.Count == 2 && ricevuti.All(d => d.Richiesta is { Url: "https://esempio.test/a.zip", NomeFile: "a.zip", DimensioneNota: 123 }), "dati arrivati incompleti");
        var unSito = await GrezzaAsync(p.Porta, Encoding.ASCII.GetBytes($"OPTIONS /v1/scarica HTTP/1.1\r\nHost: 127.0.0.1:{p.Porta}\r\nOrigin: https://sito.test\r\nAccess-Control-Request-Method: POST\r\n\r\n"));
        Esigi(unSito.Stato == 403 && unSito["Access-Control-Allow-Origin"] is null, $"preflight di un sito: {unSito.Testa}");

        var ultimo = await AbbinaAsync(p);
        p.RiceviDownload = _ => Task.FromResult(false);
        var scarica = Componi(p.Porta, "/v1/scarica", """{"url":"https://esempio.test/a.zip"}""", token: ultimo);
        var no = await GrezzaAsync(p.Porta, scarica);
        Esigi(no.Stato == 200 && !no.Accettato, $"rifiuto dell'app: {no.Stato} {no.Corpo}");
        p.RiceviDownload = _ => throw new InvalidOperationException("guasto di prova");
        var guasto = await GrezzaAsync(p.Porta, scarica);
        Esigi(!(guasto.Stato == 200 && guasto.Accettato) && !guasto.Corpo.Contains("guasto di prova"), $"app in errore: {guasto.Stato} {guasto.Corpo}");
        Esigi((await StatoAsync(p)).Stato == 200, "dopo un errore dell'app il ponte non risponde piu'");
    }

    [Prova("16-ponte-corpo-enorme-e-lento")]
    static async Task EnormeLento(Banco b)
    {
        var (p, ricevuti) = await ApriAsync(b);
        var token = await AbbinaAsync(p);
        var enorme = "{\"url\":\"https://esempio.test/" + new string('a', 300 * 1024) + "\"}";
        var r = await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/scarica", enorme, token: token));
        Esigi(r.Errore || r.Stato == 0, $"corpo da 300 KB: {r.Stato}");

        // Dichiara 2 GB e non li manda: il rifiuto deve arrivare subito, senza aspettare il corpo.
        var testa = $"POST /v1/scarica HTTP/1.1\r\nHost: 127.0.0.1:{p.Porta}\r\nOrigin: {Estensione}\r\nContent-Type: application/json\r\nX-Saetta: 1\r\nAuthorization: Bearer {token}\r\n";
        var t = Stopwatch.StartNew();
        r = await GrezzaAsync(p.Porta, Encoding.ASCII.GetBytes(testa + "Content-Length: 2147483648\r\n\r\n"));
        Esigi((r.Errore || r.Stato == 0) && t.Elapsed.TotalSeconds < 2, $"2 GB dichiarati: {r.Stato} dopo {t.Elapsed.TotalSeconds:0.0} s");
        r = await GrezzaAsync(p.Porta, Encoding.ASCII.GetBytes(testa + "X-Riempi: " + new string('b', 2 * 1024 * 1024) + "\r\n\r\n"));
        Esigi(r.Errore || r.Stato == 0, $"intestazioni da 2 MB: {r.Stato}");

        // Un byte ogni 300 ms, nel corpo e poi nelle intestazioni: entro 5 s (piu' margine) si chiude, e intanto gli altri sono serviti.
        foreach (var inizio in (string[])[testa + "Content-Length: 100\r\n\r\n{", "POST /v1/scarica HTTP/1.1\r\nHost: "])
        {
            using var lento = new TcpClient();
            await lento.ConnectAsync(IPAddress.Loopback, p.Porta);
            var flusso = lento.GetStream();
            await flusso.WriteAsync(Encoding.ASCII.GetBytes(inizio));
            t.Restart();
            var risposta = LeggiAsync(flusso, b.Scadenza);
            while (!risposta.IsCompleted && t.Elapsed.TotalSeconds < 9)
            {
                try { await flusso.WriteAsync(" "u8.ToArray()); } catch (IOException) { break; }
                var altro = Stopwatch.StartNew();
                Esigi((await StatoAsync(p)).Stato == 200 && altro.Elapsed.TotalSeconds < 1, "una richiesta lenta blocca le altre");
                await Task.Delay(300);
            }
            b.Nota($"richiesta lenta {(inizio.EndsWith('{') ? "nel corpo" : "nelle intestazioni")}: chiusa dopo {t.Elapsed.TotalSeconds:0.0} s");
            Esigi(t.Elapsed.TotalSeconds < 8, "la richiesta lenta resta aperta oltre 5 s");
        }
        Esigi(ricevuti.IsEmpty, "una richiesta enorme o lenta e' arrivata all'app");

        // Tante connessioni aperte e zitte non devono togliere il servizio all'estensione.
        var zitte = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 80; i++)
            {
                var z = new TcpClient();
                zitte.Add(z);
                try { await z.ConnectAsync(IPAddress.Loopback, p.Porta).WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception e) when (e is SocketException or TimeoutException) { }
            }
            // Rifiutare subito e' lecito (il browser continua da solo), ma entro il tempo massimo di 5 s il servizio deve tornare.
            r = await StatoAsync(p);
            t.Restart();
            var primo = r.Stato;
            while (r.Stato != 200 && t.Elapsed.TotalSeconds < 8) { await Task.Delay(250); r = await StatoAsync(p); }
            b.Nota($"con 80 connessioni zitte: prima risposta {primo}, servizio regolare dopo {t.Elapsed.TotalSeconds:0.0} s");
            Esigi(r.Stato == 200, "80 connessioni zitte bloccano il ponte oltre 8 s");
        }
        finally { foreach (var z in zitte) z.Dispose(); }
    }

    [Prova("16-ponte-abbinamento", Secondi = 100)]
    static async Task Abbinamento(Banco b)
    {
        var (p, _) = await ApriAsync(b, accetta: false);
        var domanda = Componi(p.Porta, "/v1/abbina", """{"nome":"Chrome","codice":"123456"}""");
        Esigi((await GrezzaAsync(p.Porta, domanda)).Stato == 403, "rifiutato dall'utente ma non 403");
        p.ChiediCollegamento = null;
        Esigi((await GrezzaAsync(p.Porta, domanda)).Stato == 403, "senza finestra di conferma ogni richiesta va rifiutata");
        Esigi(p.Collegati().Count == 0, "browser collegato senza consenso");

        (string Nome, string Codice)? visto = null;
        p.ChiediCollegamento = (n, c, _) => { visto = (n, c); return Task.FromResult(true); };
        var token = await AbbinaAsync(p);
        Esigi(visto == ("Chrome", "123456"), $"all'utente arriva {visto}");
        var collegato = p.Collegati().Single();
        foreach (var f in Directory.GetFiles(b.Dati, "*", SearchOption.AllDirectories))
            Esigi(!File.ReadAllText(f).Contains(token, StringComparison.Ordinal), $"token in chiaro in {Path.GetFileName(f)}");

        // Il collegamento sopravvive al riavvio dell'app.
        await p.DisposeAsync();
        var secondo = b.AllaFine(new PonteLocale(b.Dati, PortaLibera()));
        await secondo.AvviaAsync();
        Esigi((await StatoAsync(secondo, token)).Json.GetProperty("collegato").GetBoolean(), "dopo il riavvio il token non vale piu'");
        await secondo.ScollegaAsync(collegato.Id);
        Esigi(!(await StatoAsync(secondo, token)).Json.GetProperty("collegato").GetBoolean(), "dopo ScollegaAsync il token vale ancora");
        Esigi((await GrezzaAsync(secondo.Porta, Componi(secondo.Porta, "/v1/scarica", """{"url":"https://esempio.test/a"}""", token: token))).Stato == 401, "dopo ScollegaAsync /v1/scarica non da' 401");

        // L'utente non risponde: scade dopo 60 s; intanto una seconda domanda riceve 429.
        var annullato = false;
        secondo.ChiediCollegamento = async (_, _, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { annullato = true; }
            return true; // anche un consenso arrivato tardi non deve valere
        };
        var t = Stopwatch.StartNew();
        var attesa = GrezzaAsync(secondo.Porta, Componi(secondo.Porta, "/v1/abbina", """{"nome":"Chrome","codice":"654321"}"""), 80);
        await Task.Delay(500);
        var doppia = await GrezzaAsync(secondo.Porta, Componi(secondo.Porta, "/v1/abbina", """{"nome":"Chrome","codice":"111111"}"""));
        Esigi(doppia.Stato == 429, $"seconda domanda insieme alla prima: {doppia.Stato}");
        Esigi((await StatoAsync(secondo)).Stato == 200, "durante l'attesa il ponte non risponde ad altro");
        var scaduta = await attesa;
        b.Nota($"abbinamento senza risposta: {scaduta.Stato} dopo {t.Elapsed.TotalSeconds:0} s");
        Esigi(scaduta.Stato == 403 && t.Elapsed.TotalSeconds is > 50 and < 70, $"scadenza: {scaduta.Stato} dopo {t.Elapsed.TotalSeconds:0} s");
        await b.AttendiAsync(() => annullato, 3, "annullamento della finestra di conferma");
        Esigi(secondo.Collegati().Count == 0, "collegato dopo la scadenza");
    }

    [Prova("16-ponte-errori-tradotti")]
    static async Task ErroriTradotti(Banco b)
    {
        // L'estensione mostra questi errori all'utente: devono passare dal traduttore del programma, senza cambiare codice ne' forma.
        var p = b.AllaFine(new PonteLocale(b.Dati, PortaLibera()) { Traduci = t => $"[{t}]" });
        p.ChiediCollegamento = (_, _, _) => Task.FromResult(false);
        await p.AvviaAsync(b.Scadenza);
        foreach (var (percorso, corpo, codice) in new[] { ("/v1/abbina", """{"nome":"Chrome","codice":"123456"}""", 403), ("/v1/scarica", """{"url":"http://127.0.0.1/a.zip"}""", 401), ("/v1/altro", "{}", 404) })
        {
            var r = await GrezzaAsync(p.Porta, Componi(p.Porta, percorso, corpo));
            var errore = r.Json.GetProperty("errore").GetString()!;
            Esigi(r.Stato == codice && errore.Length > 4 && errore[0] == '[' && errore[^1] == ']' && errore[1] != '[', $"{percorso}: {r.Stato} {r.Corpo}");
        }
    }

    [Prova("16-ponte-porte")]
    static async Task Porte(Banco b)
    {
        var prima = PortaLibera();
        var occupate = new List<TcpListener>();
        void Occupa(int porta) { var a = new TcpListener(IPAddress.Loopback, porta) { ExclusiveAddressUse = true }; a.Start(); occupate.Add(a); }
        try
        {
            Occupa(prima);
            var p = b.AllaFine(new PonteLocale(b.Dati, prima));
            await p.AvviaAsync();
            Esigi(p.Porta == prima + 1, $"prima porta occupata: usa {p.Porta} invece di {prima + 1}");
            var ascolti = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == p.Porta).ToList();
            Esigi(ascolti.Count > 0 && ascolti.All(e => IPAddress.IsLoopback(e.Address)), $"raggiungibile da fuori: in ascolto su {string.Join(", ", ascolti)}");
            await p.DisposeAsync();
            Occupa(prima + 1);
            Occupa(prima + 2);
            var q = b.AllaFine(new PonteLocale(b.Dati, prima));
            try { await q.AvviaAsync(); throw new ProvaFallita($"tutte le porte occupate ma usa {q.Porta}"); }
            catch (IOException e) { b.Nota($"tutte occupate: \"{e.Message}\""); }
        }
        finally { foreach (var a in occupate) a.Stop(); }
    }

    [Prova("16-ponte-fino-al-file")]
    static async Task FinoAlFile(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(5 << 20);
        var r = s.Pubblica("/scarica/file.zip", c);
        await b.ApriAsync();
        var (p, _) = await ApriAsync(b);
        var aggiunti = new ConcurrentQueue<Guid>();
        p.RiceviDownload = async d =>
        {
            try { aggiunti.Enqueue(await b.Motore.AggiungiAsync(d.Richiesta with { Cartella = b.Cartella })); return true; }
            catch (ArgumentException) { return false; }
        };
        var token = await AbbinaAsync(p);
        async Task<Risposta> Scarica(object corpo) => await GrezzaAsync(p.Porta, Componi(p.Porta, "/v1/scarica", JsonSerializer.Serialize(corpo), token: token));

        var ok = await Scarica(new { url = r.Url, cookie = "a=1; b=2", referer = s.Base + "/pagina", userAgent = "ProvaBrowser/2.0", intestazioni = new { Authorization = "Bearer xyz" }, nomeFile = @"..\..\perché.zip", dimensioneNota = c.Dimensione });
        Esigi(ok.Accettato, $"{ok.Stato} {ok.Corpo}");
        await b.AttendiAsync(() => aggiunti.Count == 1, 5, "download aggiunto");
        var v = await b.CompletaAsync(aggiunti.Single(), c);
        Esigi(v.NomeFile.EndsWith("perché.zip", StringComparison.Ordinal), $"nome {v.NomeFile}");
        Esigi(s.Richieste.All(q => q.Cookie == "a=1; b=2" && q["Referer"] == s.Base + "/pagina" && q["User-Agent"] == "ProvaBrowser/2.0" && q["Authorization"] == "Bearer xyz"), "cookie, referer, User-Agent o Authorization non arrivano al sito");

        // A capo nei valori: o si rifiuta o si ripulisce, ma mai un'intestazione in piu' verso il sito.
        object[] iniezioni =
        [
            new { url = r.Url, cookie = "a=1\r\nX-Iniettata: 1" },
            new { url = r.Url, referer = "http://x.test/\r\nX-Iniettata: 1" },
            new { url = r.Url, userAgent = "a\nX-Iniettata: 1" },
            new { url = r.Url, intestazioni = new Dictionary<string, string> { ["X-A"] = "1\r\nX-Iniettata: 1" } },
            new { url = r.Url, intestazioni = new Dictionary<string, string> { ["X-A: 1\r\nX-Iniettata"] = "1" } },
            new { url = r.Url + "\r\nX-Iniettata: 1" },
            new { url = r.Url, nomeFile = "a\r\nb.zip" },
        ];
        var esiti = new List<string>();
        foreach (var x in iniezioni)
        {
            var prima = aggiunti.Count;
            var e = await Scarica(x);
            esiti.Add(e.Stato == 200 ? (e.Accettato ? "accettata" : "non accettata") : e.Stato.ToString());
            if (aggiunti.Count > prima) await b.AttendiAsync(() => Definitivo(b.Voce(aggiunti.Last()).Stato), 15, "una conclusione");
        }
        b.Nota($"sette richieste con a capo: {string.Join(", ", esiti)}");
        Esigi(s.Richieste.All(q => q["X-Iniettata"] is null), "CRLF: un valore ha creato un'intestazione verso il sito");

        foreach (var url in (string[])["file:///C:/Windows/win.ini", "ftp://esempio.test/a", "javascript:alert(1)", "data:text/plain,ciao", "non un indirizzo"])
        {
            var e = await Scarica(new { url });
            Esigi(e.Errore || (e.Stato == 200 && !e.Accettato), $"url {url}: {e.Stato} {e.Corpo}");
        }
    }
}
