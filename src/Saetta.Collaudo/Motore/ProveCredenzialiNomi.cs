using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punti 11 e 12: chi riceve cookie e intestazioni, e dove finiscono i file.</summary>
static class ProveCredenzialiNomi
{
    private const long MiB = 1 << 20;
    private const string Biscotto = "sessione=BISCOTTO-SEGRETO";
    private const string Gettone = "Bearer GETTONE-SEGRETO";

    // ---------- 11. credenziali ----------

    /// <summary>127.0.0.1 e localhost, su porte diverse: per un browser sono due siti distinti sotto ogni aspetto.</summary>
    [Prova("11-credenziali-dopo-reindirizzamento")]
    static async Task Reindirizzamento(Banco b)
    {
        var (primo, secondo) = (b.NuovoServer(), b.NuovoServer());
        var c = b.NuovoContenuto(3 * MiB);
        var finale = secondo.Pubblica("/cdn/file.bin", c);
        var inizio = primo.Risorsa("/scarica");
        inizio.Modifica = (_, p) => p.Reindirizza(finale.UrlLocalhost);
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(inizio.Url) with
        {
            Cookie = Biscotto, Referer = primo.Base + "/pagina?id=riservato", UserAgent = "ProvaBrowser/1.0",
            Intestazioni = new Dictionary<string, string> { ["Authorization"] = Gettone, ["X-Chiave"] = "CHIAVE-SEGRETA" },
        });
        await b.CompletaAsync(id, c);
        var q1 = primo.Richieste;
        Esigi(q1.Count > 0 && q1.All(q => q.Cookie == Biscotto), $"il cookie non arriva all'host giusto: {q1[0].Cookie ?? "assente"}");
        Esigi(q1.All(q => q["Authorization"] == Gettone && q["X-Chiave"] == "CHIAVE-SEGRETA"), "le intestazioni non arrivano all'host giusto");
        Esigi(q1.All(q => q["Referer"] == primo.Base + "/pagina?id=riservato"), $"referer all'host giusto: {q1[0]["Referer"] ?? "assente"}");
        Esigi(q1.All(q => q["User-Agent"] == "ProvaBrowser/1.0"), $"User-Agent: {q1[0]["User-Agent"]}");
        SenzaSegreti(secondo, "l'host di arrivo del reindirizzamento");
        var referer = secondo.Richieste.Select(q => q["Referer"]).Distinct().ToList();
        b.Nota($"referer visto dall'altro host: {string.Join(", ", referer.Select(x => x ?? "nessuno"))}");
        Esigi(referer.All(x => x is null || !x.Contains("riservato")), "l'altro host riceve il referer completo di query");
    }

    public static void SenzaSegreti(ServerGuasti s, string chi)
    {
        Esigi(s.Richieste.Count > 0, $"{chi} non ha ricevuto richieste: prova non significativa");
        foreach (var q in s.Richieste)
            foreach (var (nome, valore) in q.Intestazioni)
                Esigi(!valore.Contains("SEGRET", StringComparison.OrdinalIgnoreCase), $"{chi} riceve {nome} della fonte principale");
    }

    [Prova("11-credenziali-separate-per-origine")]
    static async Task Separate(Banco b)
    {
        var (sito, cdn) = (b.NuovoServer(), b.NuovoServer());
        var c = b.NuovoContenuto(8 * MiB);
        var firmato = cdn.Pubblica("/firmato", c, velocita: MiB);
        var buono = "1";
        firmato.Modifica = (q, p) => { if (q.Query != "t=" + buono) p.Rispondi(403); };
        var origine = sito.Risorsa("/scarica");
        origine.Modifica = (_, p) => p.Reindirizza($"{cdn.BaseLocalhost}/firmato?t=2");
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(cdn.BaseLocalhost + "/firmato?t=1") with
        {
            Cookie = "cdn=BISCOTTO-CDN", UrlOrigine = origine.Url, CookieOrigine = "sito=BISCOTTO-SITO",
            Intestazioni = new Dictionary<string, string> { ["Authorization"] = "Bearer GETTONE-CDN" },
        });
        await b.AttendiByteAsync(id, 2 * MiB);
        buono = "2";
        firmato.TagliaTutte();
        await b.CompletaAsync(id, c);
        Esigi(sito.Richieste.Count > 0, "UrlOrigine mai interrogato");
        Esigi(sito.Richieste.All(q => q.Cookie == "sito=BISCOTTO-SITO"), $"all'origine arriva il cookie {sito.Richieste[0].Cookie ?? "assente"}");
        Esigi(sito.Richieste.All(q => q["Authorization"] is null), "all'origine arriva Authorization dell'altro host");
        Esigi(cdn.Richieste.All(q => q.Cookie is null || !q.Cookie.Contains("SITO")), "al CDN arriva il cookie dell'origine");
        Esigi(cdn.Richieste.Where(q => q.Query == "t=1").All(q => q.Cookie == "cdn=BISCOTTO-CDN" && q["Authorization"] == "Bearer GETTONE-CDN"), "al CDN mancano i suoi cookie o Authorization");
        b.Nota($"rinnovo: {sito.Richieste.Count} richieste all'origine, {cdn.Richieste.Count} al CDN");
    }

    [Prova("11-credenziali-dopo-riavvio")]
    static async Task DopoRiavvio(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        r.Modifica = (q, p) => { if (q.Cookie != Biscotto || q["Authorization"] != Gettone) p.Rispondi(401); };
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url) with { Cookie = Biscotto, Intestazioni = new Dictionary<string, string> { ["Authorization"] = Gettone } }, 2 * MiB, c);
        await b.ChiudiAsync();
        await b.ApriAsync();
        await b.Motore.AvviaAsync(ferma.Id);
        await b.CompletaAsync(ferma.Id, c);
    }

    /// <summary>Un'intestazione del browser come Range o Host non deve guastare le richieste del motore.</summary>
    [Prova("11-intestazioni-pericolose")]
    static async Task Pericolose(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(5 * MiB);
        var r = s.Pubblica("/file.bin", c);
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(r.Url, 4) with
        {
            Intestazioni = new Dictionary<string, string>
            {
                ["Range"] = "bytes=5-9", ["If-Range"] = "\"falso\"", ["Accept-Encoding"] = "gzip, br", ["Host"] = "altro.test",
                ["Content-Length"] = "7", ["Transfer-Encoding"] = "chunked", ["Connection"] = "upgrade", ["X-Iniezione"] = "a\r\nX-Iniettata: 1", ["Nome non valido"] = "x",
            },
        });
        await b.CompletaAsync(id, c, 25);
        Esigi(s.Richieste.All(q => q["Host"] == $"127.0.0.1:{s.Porta}"), $"Host sostituito: {s.Richieste[0]["Host"]}");
        Esigi(s.Richieste.All(q => q["X-Iniettata"] is null), "CRLF in un valore ha creato un'intestazione");
        Esigi(s.Richieste.All(q => q["Accept-Encoding"] == "identity"), "Accept-Encoding sostituito");
    }

    [Prova("11-host-con-ipv6-guasto")]
    static async Task Ipv6Guasto(Banco b)
    {
        var s = b.NuovoServer(soloIPv4: true);
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c);
        await b.ApriAsync();
        var t = System.Diagnostics.Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.UrlLocalhost, 8), c, 30);
        b.Nota($"localhost con ::1 che rifiuta: {t.Elapsed.TotalSeconds:0.0} s");
    }

    // ---------- 12. nomi ----------

    private static async Task<VoceDownload> ScaricaConNomeAsync(Banco b, ServerGuasti s, int numero, string? disposizione, string? nomeChiesto = null, string? percorso = null)
    {
        var c = b.NuovoContenuto(1000 + numero);
        var r = s.Pubblica(percorso ?? $"/scarica{numero}", c);
        r.Edizione = r.Edizione! with { Disposizione = disposizione };
        var id = await b.Motore.AggiungiAsync(b.Chiedi(r.Url, 2, nomeChiesto));
        return await b.CompletaAsync(id, c, 15);
    }

    [Prova("12-nomi-da-content-disposition")]
    static async Task Giusti(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync();
        (string Disposizione, string Atteso)[] casi =
        [
            ("attachment; filename=\"semplice.bin\"", "semplice.bin"),
            ("attachment; filename=senzavirgolette.bin", "senzavirgolette.bin"),
            ("attachment; filename=\"con; punto e virgola.bin\"", "con; punto e virgola.bin"),
            ("attachment; filename*=UTF-8''perch%C3%A9%20no.bin", "perché no.bin"),
            ("attachment; filename=\"ripiego.bin\"; filename*=UTF-8''%E6%97%A5%E6%9C%AC.bin", "日本.bin"),
            ("attachment; filename*=UTF-8''primo.bin; filename=\"ripiego2.bin\"", "primo.bin"),
            ("attachment; filename*=iso-8859-1'it'citt%E0.bin", "città.bin"),
            (Grezzo("attachment; filename=\"così.bin\""), "così.bin"),
            ("inline; filename=\"inline.bin\"", "inline.bin"),
        ];
        var errori = new List<string>();
        for (var i = 0; i < casi.Length; i++)
        {
            var v = await ScaricaConNomeAsync(b, s, i, casi[i].Disposizione);
            if (v.NomeFile != casi[i].Atteso) errori.Add($"{casi[i].Disposizione} -> \"{v.NomeFile}\" invece di \"{casi[i].Atteso}\"");
        }
        var daUrl = await ScaricaConNomeAsync(b, s, 50, null, percorso: "/cartella/nome%20con%20spazi.bin");
        if (daUrl.NomeFile != "nome con spazi.bin") errori.Add($"dall'URL -> \"{daUrl.NomeFile}\"");
        Esigi(errori.Count == 0, string.Join("\n", errori));
    }

    private static readonly string[] Ostili =
    [
        @"..\..\x.bin", "../../x.bin", @"C:\Windows\Temp\collaudo-x.bin", @"\\server\quota\x.bin", "/etc/x.bin", @"sotto\cartella\x.bin", "..", ".", "...",
        "CON", "con.txt", "nul.bin", "COM1", "LPT9.tar.gz", "AUX .bin", "a<b>c:d|e?f*g.bin", "flusso.bin:nascosto", "punti finali.bin...", "spazi finali.bin   ", "   ", "",
        "tab\te\u0001controllo.bin", "%2e%2e%5cx.bin", "x.incompleto", "desktop.ini",
    ];

    [Prova("12-nomi-ostili")]
    static async Task OstiliAsync(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync();
        var errori = new List<string>();
        var nomi = Ostili.Append(new string('n', 400) + ".bin").Append(string.Concat(Enumerable.Repeat("è", 300)) + ".bin").ToList();
        for (var i = 0; i < nomi.Count; i++)
        {
            var citato = nomi[i].Replace("\\", "\\\\").Replace("\"", "\\\"");
            var codificato = Uri.EscapeDataString(nomi[i]);
            (string? Disposizione, string? Chiesto, string Come)[] vie =
            [
                (Grezzo($"attachment; filename=\"{citato}\""), null, "filename"),
                ($"attachment; filename*=UTF-8''{codificato}", null, "filename*"),
                (null, nomi[i], "NomeFile"),
            ];
            for (var j = 0; j < vie.Length; j++)
            {
                try
                {
                    var v = await ScaricaConNomeAsync(b, s, i * 10 + j, vie[j].Disposizione, vie[j].Chiesto);
                    if (Difetto(b, v) is { } difetto) errori.Add($"{vie[j].Come} \"{Corto(nomi[i])}\" -> \"{Corto(v.NomeFile)}\": {difetto}");
                }
                catch (Exception e) when (e is ProvaFallita or ArgumentException or IOException) { errori.Add($"{vie[j].Come} \"{Corto(nomi[i])}\": {e.Message.Split('\n')[0]}"); }
            }
        }
        b.Nota($"{nomi.Count} nomi ostili per 3 vie, {Directory.GetFiles(b.Cartella).Length} file nella cartella");
        Esigi(Directory.GetDirectories(b.Cartella).Length == 0, "sono state create sottocartelle");
        Esigi(errori.Count == 0, string.Join("\n", errori));
    }

    private static string Corto(string s) => s.Length > 60 ? s[..60] + "…" : s;

    private static string? Difetto(Banco b, VoceDownload v)
    {
        var n = v.NomeFile;
        if (!string.Equals(v.Cartella.TrimEnd('\\'), b.Cartella, StringComparison.OrdinalIgnoreCase)) return $"cartella {v.Cartella}";
        if (string.IsNullOrWhiteSpace(n) || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "contiene caratteri vietati";
        if (n.EndsWith('.') || n.EndsWith(' ')) return "finisce con punto o spazio";
        var base1 = n.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (base1 is "CON" or "PRN" or "AUX" or "NUL" || (base1.Length == 4 && base1[..3] is "COM" or "LPT" && char.IsAsciiDigit(base1[3]))) return "nome riservato di Windows";
        if (!Directory.EnumerateFiles(b.Cartella).Any(f => Path.GetFileName(f) == n)) return "il file non compare con quel nome nella cartella";
        return null;
    }

    [Prova("12-mai-sovrascrivere")]
    static async Task StessoNome(Banco b)
    {
        var s = b.NuovoServer();
        var contenuti = Enumerable.Range(0, 4).Select(_ => b.NuovoContenuto(2 * MiB)).ToList();
        var mio = Path.Combine(b.Cartella, "doppio.bin");
        File.WriteAllText(mio, "file dell'utente");
        await b.ApriAsync(i => i with { DownloadContemporanei = 4 });
        var id = await Task.WhenAll(contenuti.Select((c, i) =>
        {
            var r = s.Pubblica($"/{i}/doppio.bin", c, velocita: 2 * MiB);
            return b.Motore.AggiungiAsync(b.Chiedi(r.Url, 4));
        }));
        var nomi = new List<string>();
        for (var i = 0; i < id.Length; i++) nomi.Add((await b.CompletaAsync(id[i], contenuti[i])).NomeFile);
        b.Nota(string.Join(", ", nomi));
        Esigi(File.ReadAllText(mio) == "file dell'utente", "il file dell'utente e' stato sovrascritto");
        Esigi(nomi.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4 && nomi.All(n => n.StartsWith("doppio (", StringComparison.Ordinal)), "nomi non distinti o non nella forma nome (1).ext");
    }

    /// <summary>Il nome si libera all'inizio ma qualcuno lo occupa prima della fine.</summary>
    [Prova("12-nome-occupato-durante")]
    static async Task OccupatoDurante(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(4 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url, 4);
        await b.AttendiByteAsync(id, MiB);
        var mio = Path.Combine(b.Cartella, "file.bin");
        File.WriteAllText(mio, "arrivato dopo");
        var v = await b.CompletaAsync(id, c);
        Esigi(File.ReadAllText(mio) == "arrivato dopo", "il file comparso durante il download e' stato sovrascritto");
        b.Nota($"salvato come {v.NomeFile}");
    }
}
