using System.Globalization;
using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punti 7, 8, 9 e 10: server senza Range, file cambiato, intestazioni bugiarde, troppe richieste.</summary>
static class ProveServerStrani
{
    private const long MiB = 1 << 20;

    // ---------- 7. senza Range, chunked ----------

    [Prova("07-ignora-range-alla-ripresa")]
    static async Task IgnoraRange(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB + 3);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 5 * MiB, c);
        r.AccettaRange = false;
        r.Velocita = 6 * MiB;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.CompletaAsync(ferma.Id, c); // il controllo continuo verifica che i byte presenti non calino
        b.Nota($"200 al posto di 206: {r.Richieste.Count(q => q.Stato == 200)} risposte complete");
    }

    [Prova("07-senza-range-con-taglio")]
    static async Task SenzaRange(Banco b)
    {
        foreach (var brusco in (bool[])[true, false])
        {
            var s = b.NuovoServer();
            var c = b.NuovoContenuto(6 * MiB + 17);
            var r = s.Pubblica(brusco ? "/rst.bin" : "/fin.bin", c, velocita: 6 * MiB);
            r.AccettaRange = false;
            var tagli = 0;
            r.Modifica = (_, p) => { if (Interlocked.Increment(ref tagli) <= 2) { p.TagliaDopo = c.Dimensione * tagli / 3; p.Brusco = brusco; } };
            if (brusco) await b.ApriAsync();
            var v = await b.CompletaAsync(await b.AggiungiAsync(r.Url), c);
            Esigi(v.Riprendibile == false, $"Riprendibile = {v.Riprendibile?.ToString() ?? "null"} con un server senza Range");
            b.Nota($"taglio {(brusco ? "RST" : "FIN")}: completato in {r.Richieste.Count} richieste");
        }
    }

    /// <summary>Molti server chiudono la connessione dopo ogni risposta: ogni segmento deve riaprirne una.</summary>
    [Prova("07-connessione-chiusa-ogni-volta")]
    static async Task ChiudeSempre(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB + 5);
        var r = s.Pubblica("/file.bin", c, velocita: 4 * MiB);
        r.Modifica = (_, p) => p.ChiudiDopo = true;
        await b.ApriAsync();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url), c);
        Esigi(r.PiccoDati >= 6, $"solo {r.PiccoDati} connessioni insieme");
    }

    [Prova("07-chunked-senza-dimensione")]
    static async Task Chunked(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(5 * MiB + 1);
        var r = s.Pubblica("/file.bin", c, etag: null);
        r.AccettaRange = false;
        r.Modifica = (_, p) => p.Chunked = true;
        var senza = s.Pubblica("/senza-lunghezza.bin", c, etag: null);
        senza.AccettaRange = false;
        senza.Modifica = (_, p) => p.DichiaraLunghezza = false;
        await b.ApriAsync();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url), c);
        await b.CompletaAsync(await b.AggiungiAsync(senza.Url), c);
    }

    /// <summary>Dimensione ignota e niente Range: pausa e riavvio non devono perdere byte ne' rovinare il file.</summary>
    [Prova("07-chunked-con-pausa-e-riavvio")]
    static async Task ChunkedPausa(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(6 * MiB + 1);
        var r = s.Pubblica("/file.bin", c, velocita: 4 * MiB);
        r.AccettaRange = false;
        r.Modifica = (_, p) => p.Chunked = true;
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 3 * MiB, c);
        await b.ChiudiAsync();
        await b.ApriAsync();
        Esigi(b.Voce(ferma.Id).Scaricati == ferma.Scaricati, $"dopo il riavvio {b.Voce(ferma.Id).Scaricati} byte invece di {ferma.Scaricati}");
        await b.Motore.AvviaAsync(ferma.Id);
        await b.CompletaAsync(ferma.Id, c);
    }

    [Prova("07-chunked-troncato")]
    static async Task ChunkedTroncato(Banco b)
    {
        foreach (var brusco in (bool[])[false, true])
        {
            var s = b.NuovoServer();
            var c = b.NuovoContenuto(4 * MiB + 9);
            var r = s.Pubblica(brusco ? "/rst.bin" : "/fin.bin", c, etag: null);
            r.AccettaRange = false;
            r.Modifica = (_, p) => { p.Chunked = true; p.TagliaDopo = c.Dimensione * 6 / 10; p.Brusco = brusco; };
            if (!brusco) await b.ApriAsync();
            var id = await b.AggiungiAsync(r.Url);
            var fine = b.Orologio.Elapsed + TimeSpan.FromSeconds(4);
            while (b.Orologio.Elapsed < fine)
            {
                var v = b.Voce(id);
                Esigi(v.Stato != StatoDownload.Completato, $"chunked troncato ({(brusco ? "RST" : "FIN")}) dichiarato Completato con {v.Scaricati} byte su {c.Dimensione}");
                await Task.Delay(20);
            }
            r.Modifica = (_, p) => p.Chunked = true;
            if (Definitivo(b.Voce(id).Stato)) await b.Motore.AvviaAsync(id);
            await b.CompletaAsync(id, c);
        }
    }

    // ---------- 8. file cambiato sul server ----------

    private static async Task CambiatoInPausaAsync(Banco b, Func<Contenuto, Edizione> nuova, Func<Edizione, Edizione>? prima = null, Action<Risorsa>? altro = null)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        if (prima is not null) r.Edizione = prima(r.Edizione!);
        altro?.Invoke(r);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 4 * MiB, c);
        r.Edizione = nuova(c);
        r.Velocita = 4 * MiB;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.AttendiAsync(() => Definitivo(b.Voce(ferma.Id).Stato), 25, "una conclusione");
        var v = b.Voce(ferma.Id);
        if (v.Stato == StatoDownload.Completato) VerificaFinito(v, r.Edizione!.Contenuto, c);
        Esigi(v.Stato == StatoDownload.FileCambiato, $"file cambiato sul server: stato {v.Stato} invece di FileCambiato");
        Esigi(v.Scaricati == ferma.Scaricati, $"byte presenti passati da {ferma.Scaricati} a {v.Scaricati}");
        VerificaParziale(v, c);
        // L'utente sceglie Ricomincia: deve arrivare il file nuovo, intero.
        b.AmmettiRegresso(v.Id);
        await b.Motore.RicominciaAsync(v.Id);
        await b.CompletaAsync(v.Id, r.Edizione!.Contenuto, altro: c);
    }

    [Prova("08-cambiato-stessa-dimensione")]
    static Task CambiatoUguale(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)) { ETag = "\"nuovo\"" });

    [Prova("08-cambiato-altra-dimensione")]
    static Task CambiatoDiverso(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione + 4321)) { ETag = "\"nuovo\"" });

    [Prova("08-cambiato-altra-dimensione-senza-etag")]
    static Task CambiatoSenzaEtag(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione - 4321)), e => e with { ETag = null });

    [Prova("08-cambiato-solo-last-modified")]
    static Task CambiatoData(Banco b)
    {
        var data = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        return CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)) { Modificato = data.AddDays(3) }, e => e with { ETag = null, Modificato = data });
    }

    /// <summary>Un ETag debole non si puo' usare in If-Range, ma se cambia dice comunque che il file e' un altro.</summary>
    [Prova("08-cambiato-etag-debole")]
    static Task CambiatoDebole(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)) { ETag = "W/\"due\"" }, e => e with { ETag = "W/\"uno\"" });

    /// <summary>Il server non capisce If-Range e risponde 206 col file nuovo: l'ETag della risposta lo dice comunque.</summary>
    [Prova("08-cambiato-if-range-ignorato")]
    static Task CambiatoSciocco(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)) { ETag = "\"nuovo\"" }, altro: r => r.RispettaIfRange = false);

    [Prova("08-cambiato-senza-range")]
    static Task CambiatoSenzaRange(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)) { ETag = "\"nuovo\"" }, altro: r => r.Modifica = (_, p) =>
    {
        if (r.Edizione!.ETag == "\"nuovo\"") { p.TuttoIlFile(r.Edizione!.Contenuto); p["ETag"] = r.Edizione!.ETag; }
    });

    /// <summary>
    /// Ne' Range ne' ETag ne' data, stessa dimensione: l'unico indizio sono i byte riletti da zero, da confrontare con quelli su disco.
    /// La regola 5 permette di scartarli solo "se il file e' lo stesso".
    /// </summary>
    [Prova("08-cambiato-senza-range-ne-validatori")]
    static Task CambiatoSenzaNulla(Banco b) => CambiatoInPausaAsync(b, c => new Edizione(b.NuovoContenuto(c.Dimensione)), e => e with { ETag = null }, r => r.AccettaRange = false);

    /// <summary>Con Range ma senza alcun validatore il cambio e' invisibile al protocollo: si misura soltanto.</summary>
    [Prova("08-cambiato-senza-validatori-misura")]
    static async Task CambiatoInvisibile(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var nuovo = b.NuovoContenuto(12 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB, etag: null);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 4 * MiB, c);
        r.Edizione = new Edizione(nuovo);
        r.Velocita = 4 * MiB;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.AttendiAsync(() => Definitivo(b.Voce(ferma.Id).Stato), 25, "una conclusione");
        var v = b.Voce(ferma.Id);
        var misto = v.Stato == StatoDownload.Completato && c.Confronta(v.PercorsoFinale) is not null && nuovo.Confronta(v.PercorsoFinale) is not null;
        b.Nota(misto ? "LIMITE: Completato con un misto dei due file (nessun ETag ne' Last-Modified, dimensione uguale)" : $"riconosciuto: {v.Stato}");
    }

    [Prova("08-cambiato-durante")]
    static async Task CambiatoDurante(Banco b)
    {
        for (var giro = 0; giro < 6; giro++)
        {
            var s = b.NuovoServer();
            var c = b.NuovoContenuto(4 * MiB);
            var nuovo = b.NuovoContenuto(4 * MiB);
            var r = s.Pubblica($"/file{giro}.bin", c, velocita: MiB);
            if (giro == 0) await b.ApriAsync();
            // I giri 0 e 1 cambiano il file subito dopo la sonda, prima che partano le altre connessioni.
            var viste = 0;
            var soglia = giro < 2 ? 1 : b.Caso.Next(2, 9);
            r.Modifica = (_, _) => { if (Interlocked.Increment(ref viste) == soglia) r.Edizione = new Edizione(nuovo) { ETag = "\"nuovo\"" }; };
            var id = await b.AggiungiAsync(r.Url, 6);
            await Task.Delay(b.Caso.Next(100, 500));
            r.Edizione = new Edizione(nuovo) { ETag = "\"nuovo\"" };
            r.TagliaTutte();
            await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 25, "una conclusione");
            var v = b.Voce(id);
            if (v.Stato == StatoDownload.Completato)
            {
                var (daVecchio, daNuovo) = (c.Confronta(v.PercorsoFinale, nuovo), nuovo.Confronta(v.PercorsoFinale, c));
                Esigi(daVecchio is null || daNuovo is null, $"MISTO di due file in stato Completato: {daVecchio}");
            }
            else
            {
                Esigi(v.Stato == StatoDownload.FileCambiato, $"stato {v.Stato} (\"{v.Messaggio}\")");
                if (v.Scaricati > 0) VerificaParziale(v, c);
            }
            b.Nota($"giro {giro}: {v.Stato} con {MB(v.Scaricati)}");
        }
    }

    // ---------- 9. intestazioni bugiarde ----------

    /// <summary>Le prime risposte sono false, poi il server torna normale: il file deve risultare perfetto.</summary>
    private static async Task BugiardoAsync(Banco b, Action<Richiesta, Piano, Contenuto> bugia, int quante = 6)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB + 13);
        var r = s.Pubblica("/file.bin", c, velocita: 4 * MiB);
        var dette = 0;
        r.Modifica = (q, p) => { if (p.Stato == 206 && p.Lunghezza > 1 && Interlocked.Increment(ref dette) <= quante) bugia(q, p, c); };
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url, 4);
        await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 40, "una conclusione");
        var v = b.Voce(id);
        b.Nota($"dopo {Math.Min(dette, quante)} risposte false: {v.Stato} con {MB(v.Scaricati)}, {r.Richieste.Count} richieste");
        if (v.Stato != StatoDownload.Completato)
        {
            // Fermarsi e' prudente; quello che conta e' non aver salvato byte falsi e poter continuare.
            if (v.Scaricati > 0) VerificaParziale(v, c);
            r.Modifica = null;
            await b.Motore.AvviaAsync(id);
        }
        await b.CompletaAsync(id, c);
    }

    [Prova("09-content-range-spostato")]
    static Task Spostato(Banco b) => BugiardoAsync(b, (_, p, c) =>
    {
        p.Inizio += 1000;
        p.Lunghezza -= 1000;
        p["Content-Range"] = $"bytes {p.Inizio}-{p.Inizio + p.Lunghezza - 1}/{c.Dimensione}";
    });

    [Prova("09-content-range-assente")]
    static Task Assente(Banco b) => BugiardoAsync(b, (_, p, _) => { p.Inizio = 0; p["Content-Range"] = null; });

    /// <summary>Un 206 che finisce prima del richiesto (lecito per RFC 9110, ma la regola 4 lo scarta o lo usa solo per cio' che dichiara).</summary>
    [Prova("09-content-range-piu-corto")]
    static Task Corto(Banco b) => BugiardoAsync(b, (_, p, c) =>
    {
        p.Lunghezza = Math.Max(2, p.Lunghezza / 2);
        p["Content-Range"] = $"bytes {p.Inizio}-{p.Inizio + p.Lunghezza - 1}/{c.Dimensione}";
    });

    [Prova("09-totale-incoerente")]
    static Task Totale(Banco b) => BugiardoAsync(b, (_, p, c) => p["Content-Range"] = $"bytes {p.Inizio}-{p.Inizio + p.Lunghezza - 1}/{c.Dimensione + 100}");

    /// <summary>"bytes a-b/*": il server non dice la dimensione, ma un download semplice funzionerebbe.</summary>
    [Prova("09-totale-sconosciuto")]
    static async Task TotaleIgnoto(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(4 * MiB + 3);
        var r = s.Pubblica("/file.bin", c);
        r.Modifica = (_, p) => { if (p.Stato == 206) p["Content-Range"] = $"bytes {p.Inizio}-{p.Inizio + p.Lunghezza - 1}/*"; };
        await b.ApriAsync();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url), c, 20);
        b.Nota($"{r.Richieste.Count} richieste");
    }

    [Prova("09-206-piu-lungo-del-dichiarato")]
    static Task PiuLungo(Banco b) => BugiardoAsync(b, (q, p, c) =>
    {
        // Content-Range giusto ma corpo piu' lungo: i byte in piu' non devono finire sul segmento seguente.
        if (q.Intervallo?.A is not { } ultimo) return;
        p.Lunghezza = Math.Min(c.Dimensione - p.Inizio, p.Lunghezza + 5000);
        p.File = c.Con(ultimo + 1, c.Dimensione, 5);
    });

    [Prova("09-416-alla-ripresa")]
    static async Task QuattroUnoSei(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(10 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 4 * MiB, c);
        r.Modifica = (_, p) => { p.Rispondi(416); p["Content-Range"] = "bytes */0"; };
        await b.Motore.AvviaAsync(ferma.Id);
        await Task.Delay(2500);
        var v = b.Voce(ferma.Id);
        b.Nota($"con 416 fisso: {v.Stato}, {r.Richieste.Count} richieste");
        Esigi(v.Stato != StatoDownload.Completato, "Completato con un server che risponde solo 416");
        Esigi(v.Scaricati == ferma.Scaricati, $"byte presenti passati da {ferma.Scaricati} a {v.Scaricati}");
        VerificaParziale(v, c);
        r.Modifica = null;
        await b.Motore.AvviaAsync(v.Id);
        await b.CompletaAsync(v.Id, c);
    }

    [Prova("09-etag-debole")]
    static async Task Debole(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(10 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        r.Edizione = r.Edizione! with { ETag = "W/\"debole\"", Modificato = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero) };
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 4 * MiB, c);
        var momento = s.Adesso;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.CompletaAsync(ferma.Id, c);
        b.ControllaRipresa(r, momento, ferma, c);
        var data = r.Edizione!.Modificato!.Value.ToString("R", CultureInfo.InvariantCulture);
        var sbagliata = r.Richieste.FirstOrDefault(q => q.IfRange is { } i && i != data);
        Esigi(sbagliata is null, $"con ETag debole If-Range deve portare Last-Modified, non {sbagliata?.IfRange} (regola 4)");
        Esigi(r.Richieste.Any(q => q.IfRange == data), "nessuna richiesta usa If-Range con Last-Modified");
    }

    // ---------- 10. troppe richieste ----------

    [Prova("10-503-oltre-tre-connessioni")]
    static async Task Troppe503(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        r.MassimoInsieme = 3;
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url, 16);
        await b.CompletaAsync(id, c, 50);
        var rifiuti = r.Richieste.Count(q => q.Stato == 503);
        b.Nota($"{rifiuti} rifiuti 503 su {r.Richieste.Count} richieste, picco utile {r.PiccoDati}, stati {b.Storia(id)}");
        Esigi(r.PiccoDati == 3, $"con 3 connessioni permesse ne usa al massimo {r.PiccoDati}");
        Esigi(rifiuti <= 40, $"{rifiuti} richieste rifiutate: il server viene martellato");
        Esigi(!b.Passato(id, StatoDownload.LinkScaduto) && !b.Passato(id, StatoDownload.Errore), $"stati attraversati: {b.Storia(id)}");
    }

    [Prova("10-429-con-retry-after")]
    static async Task Troppe429(Banco b)
    {
        foreach (var comeData in (bool[])[false, true])
        {
            var s = b.NuovoServer();
            var c = b.NuovoContenuto(10 * MiB);
            var r = s.Pubblica(comeData ? "/data.bin" : "/secondi.bin", c, velocita: MiB);
            if (!comeData) await b.ApriAsync();
            var id = await b.AggiungiAsync(r.Url);
            await b.AttendiByteAsync(id, 3 * MiB);
            r.Modifica = (_, p) =>
            {
                p.Rispondi(429, "piano");
                // In forma di data la precisione e' di un secondo: +3 garantisce almeno 2 secondi pieni.
                p["Retry-After"] = comeData ? DateTimeOffset.UtcNow.AddSeconds(3).ToString("R", CultureInfo.InvariantCulture) : "2";
            };
            r.TagliaTutte();
            await b.AttendiAsync(() => r.Richieste.Any(q => q.Stato == 429), 10, "un 429");
            await Task.Delay(4500);
            var rifiuti = r.Richieste.Where(q => q.Stato == 429).Select(q => q.Quando).ToList();
            var primo = rifiuti[0];
            var troppoPresto = rifiuti.Count(t => t > primo + 0.5 && t < primo + 1.9);
            r.Modifica = null;
            await b.CompletaAsync(id, c);
            b.Nota($"Retry-After {(comeData ? "come data" : "2 s")}: {rifiuti.Count} richieste durante il blocco, a {string.Join(" ", rifiuti.Select(t => (t - primo).ToString("0.0")))} s dalla prima");
            Esigi(troppoPresto == 0, $"{troppoPresto} richieste prima della fine di Retry-After");
            Esigi(rifiuti.Count <= 16, $"{rifiuti.Count} richieste durante il blocco: il server viene martellato");
            Esigi(!b.Passato(id, StatoDownload.LinkScaduto) && !b.Passato(id, StatoDownload.Errore), $"stati attraversati: {b.Storia(id)}");
        }
    }

    [Prova("10-500-temporaneo")]
    static async Task Cinquecento(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(10 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 3 * MiB);
        r.Modifica = (_, p) => p.Rispondi(502, "<html>Bad gateway</html>", "text/html");
        r.TagliaTutte();
        var v = await b.AttendiStatoAsync(id, 15, StatoDownload.InAttesa);
        await Task.Delay(1500);
        r.Modifica = null;
        await b.CompletaAsync(id, c);
        b.Nota($"502 per 1,5 s con {MB(v.Scaricati)} presenti: {r.Richieste.Count(q => q.Stato == 502)} richieste rifiutate");
    }
}
