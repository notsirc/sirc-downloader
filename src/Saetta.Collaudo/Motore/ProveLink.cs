using System.Security.Cryptography;
using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punti 4, 5 e 6: link scaduto, sostituzione, rinnovo automatico, pagina di login al posto del file.</summary>
static class ProveLink
{
    private const long MiB = 1 << 20;
    private const string Login = "<!DOCTYPE html><html><head><title>Accedi</title></head><body>PAGINA-DI-LOGIN sessione scaduta</body></html>";

    private static string ImprontaFile(string percorso)
    {
        using var f = new FileStream(percorso, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    /// <summary>Scarica una parte, poi il link smette di valere. Restituisce la voce ferma in LinkScaduto col parziale controllato.</summary>
    private static async Task<(ServerGuasti S, Contenuto C, VoceDownload V)> ScadutoAsync(Banco b, int stato = 403, long dimensione = 16 * MiB + 11)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(dimensione);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 5 * MiB);
        r.Modifica = (_, p) => p.Rispondi(stato, "scaduto");
        r.TagliaTutte();
        var v = await b.AttendiStatoAsync(id, 20, StatoDownload.LinkScaduto);
        await Task.Delay(200);
        v = b.Voce(id);
        Esigi(v.Scaricati >= 5 * MiB, $"link scaduto: restano {v.Scaricati} byte su almeno {5 * MiB}");
        VerificaParziale(v, c);
        return (s, c, v);
    }

    [Prova("04-scaduto-401-403-404-410", Secondi = 90)]
    static async Task Scaduto(Banco b)
    {
        foreach (var stato in (int[])[401, 403, 404, 410])
        {
            var (s, _, v) = await ScadutoAsync(b, stato, 12 * MiB);
            var richieste = s.Richieste.Count;
            await Task.Delay(1200);
            Esigi(s.Richieste.Count - richieste <= 1, $"con {stato} definitivo continua a chiedere: {s.Richieste.Count - richieste} richieste in 1,2 s");
            Esigi(!string.IsNullOrWhiteSpace(v.Messaggio), "manca la spiegazione per l'utente");
            b.Nota($"{stato}: LinkScaduto con {MB(v.Scaricati)} intatti, {richieste} richieste in tutto");
            await b.ChiudiAsync();
            Directory.Delete(b.Dati, true);
            Directory.CreateDirectory(b.Dati);
            foreach (var f in Directory.GetFiles(b.Cartella)) File.Delete(f);
        }
    }

    [Prova("04-sostituisci-stesso-file")]
    static async Task Stesso(Banco b)
    {
        var (s, c, v) = await ScadutoAsync(b);
        var nuovo = s.Pubblica("/nuovo-indirizzo", c, velocita: MiB, etag: "\"altro-etag\"");
        var momento = s.Adesso;
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(nuovo.Url + "?firma=2"));
        Esigi(esito == EsitoNuovoLink.Accettato, $"stesso file, ma esito {esito}");
        var fine = await b.CompletaAsync(v.Id, c);
        Esigi(fine.NomeFile == "file.bin", $"il nome e' cambiato in {fine.NomeFile}");
        b.ControllaRipresa(nuovo, momento, v, c, soglia: 2 * MiB);
    }

    [Prova("04-sostituisci-dopo-riavvio")]
    static async Task DopoRiavvio(Banco b)
    {
        var (s, c, v) = await ScadutoAsync(b);
        await b.ChiudiAsync();
        await b.ApriAsync();
        await b.AttendiStatoAsync(v.Id, 15, StatoDownload.LinkScaduto);
        Esigi(b.Voce(v.Id).Scaricati == v.Scaricati, $"dopo il riavvio {b.Voce(v.Id).Scaricati} byte invece di {v.Scaricati}");
        var nuovo = s.Pubblica("/nuovo", c, velocita: 2 * MiB);
        var momento = s.Adesso;
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(nuovo.Url));
        Esigi(esito == EsitoNuovoLink.Accettato, $"stesso file, ma esito {esito}");
        await b.CompletaAsync(v.Id, c);
        b.ControllaRipresa(nuovo, momento, v, c, soglia: 2 * MiB);
    }

    /// <summary>Un link rifiutato non deve cambiare nulla: parziale identico, stato identico, e il link giusto dopo funziona ancora.</summary>
    private static async Task RifiutaAsync(Banco b, Func<ServerGuasti, Contenuto, string> prepara, bool forza, params EsitoNuovoLink[] attesi)
    {
        var (s, c, v) = await ScadutoAsync(b);
        var prima = ImprontaFile(Parziale(v));
        var url = prepara(s, c);
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(url), forza);
        Esigi(attesi.Contains(esito), $"esito {esito} invece di {string.Join("/", attesi)}");
        await Task.Delay(500);
        var dopo = b.Voce(v.Id);
        Esigi(dopo.Stato == StatoDownload.LinkScaduto && dopo.Scaricati == v.Scaricati && dopo.Url == v.Url && dopo.Dimensione == v.Dimensione && dopo.NomeFile == v.NomeFile,
            $"link rifiutato ma il download e' cambiato: {dopo.Stato}, {dopo.Scaricati}/{dopo.Dimensione}, {dopo.Url}, {dopo.NomeFile}");
        Esigi(ImprontaFile(Parziale(v)) == prima, "link rifiutato ma il parziale su disco e' cambiato");
        var buono = s.Pubblica("/buono", c, velocita: 4 * MiB);
        esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(buono.Url));
        Esigi(esito == EsitoNuovoLink.Accettato, $"dopo un link rifiutato quello giusto da' {esito}");
        await b.CompletaAsync(v.Id, c);
    }

    [Prova("04-sostituisci-contenuto-diverso")]
    static Task Diverso(Banco b) => RifiutaAsync(b, (s, c) => s.Pubblica("/altro", b.NuovoContenuto(c.Dimensione)).Url, false, EsitoNuovoLink.FileDiverso);

    [Prova("04-sostituisci-diverso-con-forza")]
    static Task DiversoForzato(Banco b) => RifiutaAsync(b, (s, c) => s.Pubblica("/altro", b.NuovoContenuto(c.Dimensione)).Url, true, EsitoNuovoLink.FileDiverso);

    [Prova("04-sostituisci-dimensione-diversa")]
    static Task Dimensione(Banco b) => RifiutaAsync(b, (s, c) => s.Pubblica("/altro", new Contenuto(c.Seme, c.Dimensione + 1)).Url, false, EsitoNuovoLink.FileDiverso);

    /// <summary>Stessa testata e stessa dimensione, diverso dal 40% in poi: come una nuova versione dello stesso archivio.</summary>
    [Prova("04-sostituisci-diverso-in-coda")]
    static Task DiversoInCoda(Banco b) => RifiutaAsync(b, (s, c) => s.Pubblica("/altro", c.Con(c.Dimensione * 4 / 10, c.Dimensione, 99)).Url, false, EsitoNuovoLink.FileDiverso);

    [Prova("04-sostituisci-rifiutato")]
    static Task Rifiutato(Banco b) => RifiutaAsync(b, (s, _) => s.Base + "/non-esiste", false, EsitoNuovoLink.NonRaggiungibile);

    [Prova("04-sostituisci-pagina-html")]
    static Task Pagina(Banco b) => RifiutaAsync(b, (s, _) =>
    {
        var r = s.Risorsa("/login");
        r.Modifica = (_, p) => p.Rispondi(200, Login, "text/html; charset=utf-8");
        return r.Url;
    }, false, EsitoNuovoLink.NonRaggiungibile, EsitoNuovoLink.FileDiverso);

    [Prova("04-sostituisci-senza-range")]
    static async Task NonVerificabile(Banco b)
    {
        var (s, c, v) = await ScadutoAsync(b);
        var nuovo = s.Pubblica("/senza-range", c, velocita: 16 * MiB);
        nuovo.AccettaRange = false;
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(nuovo.Url));
        b.Nota($"senza forza: {esito}");
        Esigi(esito is EsitoNuovoLink.NonVerificabile or EsitoNuovoLink.Accettato, $"esito {esito}");
        if (esito == EsitoNuovoLink.NonVerificabile)
        {
            Esigi(b.Voce(v.Id).Stato == StatoDownload.LinkScaduto, "NonVerificabile ma il download e' cambiato");
            esito = await b.Motore.SostituisciLinkAsync(v.Id, b.Chiedi(nuovo.Url), forza: true);
            Esigi(esito == EsitoNuovoLink.Accettato, $"con forza: {esito}");
        }
        await b.CompletaAsync(v.Id, c);
    }

    /// <summary>L'utente cambia link mentre il download corre: prima con quello di un altro file, poi con uno buono.</summary>
    [Prova("04-sostituisci-in-corso")]
    static async Task InCorso(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(20 * MiB);
        var vecchio = s.Pubblica("/vecchio.bin", c, velocita: MiB / 2);
        var sbagliato = s.Pubblica("/sbagliato.bin", b.NuovoContenuto(c.Dimensione));
        var nuovo = s.Pubblica("/nuovo.bin", c, velocita: 2 * MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(vecchio.Url);
        await b.AttendiByteAsync(id, 3 * MiB);
        var esito = await b.Motore.SostituisciLinkAsync(id, b.Chiedi(sbagliato.Url));
        Esigi(esito == EsitoNuovoLink.FileDiverso, $"file diverso: {esito}");
        await b.AttendiByteAsync(id, b.Voce(id).Scaricati + MiB, 10); // continua col link di prima
        esito = await b.Motore.SostituisciLinkAsync(id, b.Chiedi(nuovo.Url));
        Esigi(esito == EsitoNuovoLink.Accettato, $"stesso file: {esito}");
        await b.CompletaAsync(id, c);
        var inviati = vecchio.ByteInviati + nuovo.ByteInviati;
        b.Nota($"{MB(vecchio.ByteInviati)} dal vecchio link, {MB(nuovo.ByteInviati)} dal nuovo");
        Esigi(inviati < c.Dimensione + 3 * MiB, $"inviati {inviati} byte per {c.Dimensione}");
    }

    /// <summary>Regola 6: 403 solo oltre la seconda connessione e' un limite, non un link scaduto.</summary>
    [Prova("04-403-come-limite-di-connessioni")]
    static async Task LimiteCon403(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: 3 * MiB);
        r.MassimoInsieme = 2;
        r.StatoOltre = 403;
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.CompletaAsync(id, c);
        b.Nota($"{r.Richieste.Count(q => q.Stato == 403)} rifiuti 403, picco utile {r.PiccoDati}");
        Esigi(!b.Passato(id, StatoDownload.LinkScaduto), $"passato da LinkScaduto: {b.Storia(id)}");
    }

    // ---------- 5. rinnovo automatico ----------

    /// <summary>
    /// /scarica reindirizza a /firmato?token=N. Ogni token vale per il tempo indicato: scaduto, le connessioni cadono e le nuove ricevono 403.
    /// </summary>
    private static (Risorsa Origine, Risorsa Firmato, Func<int> Rinnovi) Firmati(ServerGuasti s, Contenuto c, double durata, long velocita, Func<int, Contenuto>? perToken = null)
    {
        var emessi = new List<double>();
        var firmato = s.Pubblica("/firmato", c, velocita);
        var origine = s.Risorsa("/scarica");
        origine.Modifica = (richiesta, p) =>
        {
            int numero;
            lock (emessi) { emessi.Add(s.Adesso); numero = emessi.Count; }
            p.Reindirizza($"/firmato?token={numero}");
            if (perToken is not null) firmato.Edizione = new Edizione(perToken(numero)) { ETag = $"\"v{perToken(numero).Seme:x}\"" };
            _ = Task.Delay(TimeSpan.FromSeconds(durata)).ContinueWith(_ => firmato.TagliaTutte(), TaskScheduler.Default);
        };
        firmato.Modifica = (q, p) =>
        {
            var numero = int.TryParse(q.Query.Replace("token=", ""), out var n) ? n : 0;
            bool valido;
            lock (emessi) valido = numero >= 1 && numero <= emessi.Count && s.Adesso - emessi[numero - 1] < durata;
            if (!valido) p.Rispondi(403, "firma scaduta");
        };
        return (origine, firmato, () => { lock (emessi) return emessi.Count; });
    }

    [Prova("05-rinnovo-da-reindirizzamento")]
    static async Task RinnovoReindirizzamento(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB);
        var (origine, firmato, rinnovi) = Firmati(s, c, durata: 1.2, velocita: MiB / 2);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(origine.Url);
        await b.CompletaAsync(id, c, 50);
        b.Nota($"{rinnovi()} link firmati usati, {firmato.Richieste.Count(q => q.Stato == 403)} rifiuti, inviati {MB(firmato.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(rinnovi() >= 3, $"solo {rinnovi()} link emessi: prova non significativa");
        Esigi(!b.Passato(id, StatoDownload.LinkScaduto), $"passato da LinkScaduto: {b.Storia(id)}");
        Esigi(firmato.ByteInviati < c.Dimensione * 1.2, $"inviati {firmato.ByteInviati} byte per {c.Dimensione}");
    }

    [Prova("05-rinnovo-da-url-origine")]
    static async Task RinnovoOrigine(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var (origine, firmato, rinnovi) = Firmati(s, c, durata: 1.2, velocita: MiB / 2);
        // Il browser ha gia' seguito il reindirizzamento: al motore arrivano il link finale e quello di partenza.
        using (var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })) (await http.GetAsync(origine.Url)).Dispose();
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(firmato.Url + "?token=1") with { UrlOrigine = origine.Url });
        await b.CompletaAsync(id, c, 50);
        b.Nota($"{rinnovi() - 1} rinnovi da UrlOrigine, {firmato.Richieste.Count(q => q.Stato == 403)} rifiuti, inviati {MB(firmato.ByteInviati)}");
        Esigi(rinnovi() >= 2, "nessun rinnovo: prova non significativa");
        Esigi(!b.Passato(id, StatoDownload.LinkScaduto), $"passato da LinkScaduto: {b.Storia(id)}");
        Esigi(firmato.ByteInviati < c.Dimensione * 1.2, $"inviati {firmato.ByteInviati} byte per {c.Dimensione}");
    }

    /// <summary>Un link incollato a mano porta solo l'indirizzo: il cookie di prima serve, ma non deve finire a un altro server.</summary>
    [Prova("05-link-incollato-eredita-credenziali")]
    static async Task LinkIncollato(Banco b)
    {
        const string cookie = "sessione=finta-42", agente = "Browser di prova/1.0";
        var s = b.NuovoServer();
        var altrove = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var vecchio = s.Pubblica("/vecchio.bin", c, velocita: 2 * MiB);
        await b.ApriAsync();
        var v = await b.FinoAPausaAsync(b.Chiedi(vecchio.Url) with { Cookie = cookie, UserAgent = agente }, 3 * MiB, c);

        // Primo rinnovo su un altro server: user agent si', cookie no.
        var esterno = altrove.Pubblica("/esterno.bin", c, velocita: MiB / 4);
        vecchio.Edizione = null;
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, new RichiestaDownload { Url = esterno.Url });
        Esigi(esito == EsitoNuovoLink.Accettato, $"altro server: {esito}");
        await b.AttendiAsync(() => esterno.Richieste.Count > 3, 10, "richieste all'altro server");
        await b.Motore.PausaAsync(v.Id);
        Esigi(esterno.Richieste.All(q => q["Cookie"] is null), "il cookie e' arrivato a un altro server");
        Esigi(esterno.Richieste.All(q => q["User-Agent"] == agente), "user agent non ereditato");
    }

    [Prova("05-link-incollato-stesso-server")]
    static async Task LinkIncollatoStesso(Banco b)
    {
        const string cookie = "sessione=finta-42", agente = "Browser di prova/1.0";
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var vecchio = s.Pubblica("/vecchio.bin", c, velocita: 2 * MiB);
        await b.ApriAsync();
        var v = await b.FinoAPausaAsync(b.Chiedi(vecchio.Url) with { Cookie = cookie, UserAgent = agente }, 3 * MiB, c);
        vecchio.Edizione = null;
        var nuovo = s.Pubblica("/nuovo.bin", c);
        nuovo.Modifica = (q, piano) => { if (q["Cookie"] != cookie || q["User-Agent"] != agente) piano.Rispondi(403, "accedi"); };
        var esito = await b.Motore.SostituisciLinkAsync(v.Id, new RichiestaDownload { Url = nuovo.Url });
        Esigi(esito == EsitoNuovoLink.Accettato, $"stesso server: {esito}");
        await b.CompletaAsync(v.Id, c);
        Esigi(nuovo.ByteInviati < c.Dimensione - 2 * MiB, $"riscaricato troppo: {MB(nuovo.ByteInviati)}");
    }

    /// <summary>Il rinnovo porta a un file di pari dimensione ma diverso: meglio fermarsi che mescolare.</summary>
    [Prova("05-rinnovo-verso-file-diverso")]
    static async Task RinnovoDiverso(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB);
        var altro = b.NuovoContenuto(16 * MiB);
        var (origine, _, _) = Firmati(s, c, durata: 1.2, velocita: MiB / 2, perToken: n => n == 1 ? c : altro);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(origine.Url);
        await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 30, "una conclusione");
        var v = b.Voce(id);
        b.Nota($"stato {v.Stato} con {MB(v.Scaricati)}: \"{v.Messaggio}\"");
        if (v.Stato == StatoDownload.Completato) VerificaFinito(v, c, altro);
        Esigi(v.Stato is StatoDownload.FileCambiato or StatoDownload.LinkScaduto, $"stato {v.Stato} invece di FileCambiato");
        if (v.Scaricati > 0) VerificaParziale(v, c);
    }

    // ---------- 6. pagina HTML al posto del file ----------

    private static async Task HtmlInRipresaAsync(Banco b, bool conReindirizzamento)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB);
        var r = s.Pubblica("/file.zip", c, velocita: MiB);
        s.Risorsa("/login").Modifica = (_, p) => p.Rispondi(200, Login, "text/html; charset=utf-8");
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 5 * MiB);
        r.Modifica = (_, p) => { if (conReindirizzamento) p.Reindirizza("/login"); else p.Rispondi(200, Login, "text/html; charset=utf-8"); };
        r.TagliaTutte();
        var v = await b.AttendiStatoAsync(id, 20, StatoDownload.LinkScaduto);
        await Task.Delay(300);
        v = b.Voce(id);
        Esigi(v.Scaricati >= 5 * MiB, $"restano {v.Scaricati} byte");
        Esigi(v.NomeFile == "file.zip" && v.Dimensione == c.Dimensione, $"la pagina ha cambiato la voce: {v.NomeFile}, {v.Dimensione}");
        VerificaParziale(v, c);
        Esigi(!File.ReadAllText(Parziale(v), System.Text.Encoding.Latin1).Contains("PAGINA-DI-LOGIN"), "la pagina di login e' finita nel parziale");
        // L'utente rientra nel sito e lo stesso indirizzo torna valido.
        r.Modifica = null;
        await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c);
    }

    [Prova("06-html-di-login-in-ripresa")]
    static Task HtmlDiretto(Banco b) => HtmlInRipresaAsync(b, false);

    [Prova("06-html-di-login-dopo-reindirizzamento")]
    static Task HtmlReindirizzato(Banco b) => HtmlInRipresaAsync(b, true);

    [Prova("06-html-dal-primo-tentativo")]
    static async Task HtmlSubito(Banco b)
    {
        var s = b.NuovoServer();
        var r = s.Risorsa("/file.zip");
        r.Modifica = (_, p) => p.Rispondi(200, Login, "text/html; charset=utf-8");
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(r.Url) with { DimensioneNota = 50 * MiB, NomeFile = "file.zip" });
        await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 20, "una conclusione");
        Esigi(b.Voce(id).Stato == StatoDownload.LinkScaduto, $"una pagina di login al posto di un file da 50 MiB: stato {b.Voce(id).Stato}");
        Esigi(!File.Exists(b.Voce(id).PercorsoFinale), "la pagina di login e' stata salvata come file.zip");
    }

    /// <summary>Chi chiede una pagina HTML deve poterla scaricare.</summary>
    [Prova("06-html-voluto")]
    static async Task HtmlVoluto(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(70_000);
        var r = s.Pubblica("/manuale.html", c);
        r.Edizione = r.Edizione! with { Tipo = "text/html" };
        await b.ApriAsync();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url), c, 20);
    }
}
