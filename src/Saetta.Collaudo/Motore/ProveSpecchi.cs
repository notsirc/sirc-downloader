using System.Diagnostics;
using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punto 17: piu' siti con lo stesso file. Un mirror sbagliato non deve fornire nemmeno un byte.</summary>
static class ProveSpecchi
{
    private const long MiB = 1 << 20;

    private static List<Risorsa> Siti(Banco b, int quanti, Contenuto c, long velocita, string percorso = "/file.bin") =>
        [.. Enumerable.Range(0, quanti).Select(_ => b.NuovoServer().Pubblica(percorso, c, velocita))];

    private static FonteVisibile? Fonte(VoceDownload v, string url) => v.Fonti.FirstOrDefault(f => f.Url == url);

    private static async Task<FonteVisibile> AttendiFonteAsync(Banco b, Guid id, string url, StatoFonte stato, double secondi = 15)
    {
        await b.AttendiAsync(() => Fonte(b.Voce(id), url)?.Stato == stato, secondi, $"fonte {url} in stato {stato}");
        return Fonte(b.Voce(id), url)!;
    }

    /// <summary>Un mirror rifiutato puo' aver inviato solo sonda e campioni.</summary>
    private static void SoloCampioni(Risorsa specchio)
    {
        var grande = specchio.Richieste.FirstOrDefault(q => q.CorpoDelFile && q.Inviati > 128 * 1024);
        Esigi(grande is null, $"il mirror diverso ha fornito un segmento: {grande}");
        Esigi(specchio.ByteInviati <= 2 * MiB, $"il mirror diverso ha inviato {specchio.ByteInviati} byte");
    }

    [Prova("17-due-e-tre-siti", DaSola = true, Secondi = 90)]
    static async Task PiuSiti(Banco b)
    {
        await b.ApriAsync();
        var tempi = new List<double>();
        foreach (var quanti in (int[])[1, 2, 3])
        {
            var c = b.NuovoContenuto(16 * MiB + quanti);
            var siti = Siti(b, quanti, c, MiB / 2, $"/file{quanti}.bin");
            foreach (var r in siti) r.MassimoInsieme = 4; // ogni sito concede 4 connessioni da 0,5 MiB/s
            var t = Stopwatch.StartNew();
            var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 12) with { Specchi = [.. siti.Skip(1).Select(r => r.Url)] });
            var v = await b.CompletaAsync(id, c);
            tempi.Add(t.Elapsed.TotalSeconds);
            b.Nota($"{quanti} siti: {tempi[^1]:0.0} s, byte da ciascuno {string.Join(" + ", siti.Select(r => MB(r.ByteInviati)))}");
            Esigi(v.Fonti.Count == quanti && v.Fonti[0].Principale && v.Fonti[0].Url == siti[0].Url, "Fonti non elenca i siti con la principale per prima");
            Esigi(siti.All(r => r.ByteInviati > c.Dimensione / 10), "un sito non ha dato un contributo vero");
        }
        Esigi(tempi[1] < tempi[0] * 0.75, $"con due siti {tempi[1]:0.0} s contro {tempi[0]:0.0} s di uno");
        Esigi(tempi[2] < tempi[1], $"con tre siti {tempi[2]:0.0} s contro {tempi[1]:0.0} s di due");
    }

    [Prova("17-specchio-diverso", Secondi = 90)]
    static async Task Diverso(Banco b)
    {
        await b.ApriAsync();
        (string Come, Func<Contenuto, Contenuto> Altro)[] modi =
        [
            ("altra dimensione", c => new Contenuto(c.Seme, c.Dimensione + 1)),
            ("tutto diverso", c => new Contenuto(c.Seme + 1, c.Dimensione)),
            ("16 byte diversi all'inizio", c => c.Con(1000, 1016, 3)),
            ("16 byte diversi alla fine", c => c.Con(c.Dimensione - 500, c.Dimensione - 484, 3)),
        ];
        var errori = new List<string>();
        for (var i = 0; i < modi.Length * 2; i++)
        {
            var (come, altro) = modi[i / 2];
            var dopo = i % 2 == 1;
            var c = b.NuovoContenuto(8 * MiB + i);
            var principale = b.NuovoServer().Pubblica($"/file{i}.bin", c, MiB);
            var specchio = b.NuovoServer().Pubblica($"/file{i}.bin", altro(c), 0);
            var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url, 4) with { Specchi = dopo ? null : [specchio.Url] });
            try
            {
                if (dopo)
                {
                    await b.AttendiByteAsync(id, 2 * MiB);
                    var esito = await b.Motore.AggiungiSpecchioAsync(id, specchio.Url);
                    Esigi(esito.Stato == StatoFonte.FileDiverso, $"AggiungiSpecchioAsync risponde {esito.Stato}");
                }
                else await AttendiFonteAsync(b, id, specchio.Url, StatoFonte.FileDiverso);
                await b.CompletaAsync(id, c, altro: altro(c));
                SoloCampioni(specchio);
            }
            catch (ProvaFallita e) { errori.Add($"{come}, {(dopo ? "aggiunto dopo" : "dall'inizio")}: {e.Message}"); }
        }
        b.Nota($"{modi.Length} tipi di mirror sbagliato, ciascuno dall'inizio e a meta'");
        Esigi(errori.Count == 0, string.Join("\n", errori));
    }

    /// <summary>
    /// Limite dichiarato del campionamento: un blocco diverso lontano dai campioni puo' sfuggire. Con ImprontaAttesa
    /// il file sbagliato non deve comunque mai risultare Completato. Senza impronta si misura soltanto.
    /// </summary>
    [Prova("17-blocco-diverso-lontano-dai-campioni", Secondi = 120)]
    static async Task BloccoLontano(Banco b)
    {
        await b.ApriAsync();
        var (rovinati, giri) = (0, 4);
        for (var i = 0; i < giri * 2; i++)
        {
            var conImpronta = i < giri;
            var c = b.NuovoContenuto(96 * MiB + i);
            var da = b.Caso.NextInt64(8 * MiB, 80 * MiB);
            var principale = b.NuovoServer().Pubblica($"/file{i}.bin", c, 4 * MiB);
            var specchio = b.NuovoServer().Pubblica($"/file{i}.bin", c.Con(da, da + MiB, 8), 32 * MiB);
            var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url) with { Specchi = [specchio.Url], ImprontaAttesa = conImpronta ? c.Sha256 : null });
            await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 25, "una conclusione");
            var v = b.Voce(id);
            var giusto = v.Stato == StatoDownload.Completato && c.Confronta(v.PercorsoFinale) is null;
            if (conImpronta)
            {
                Esigi(giusto || v.Stato != StatoDownload.Completato, "FILE ROVINATO in stato Completato nonostante ImprontaAttesa");
                b.Nota($"con impronta, giro {i}: {v.Stato} \"{v.Messaggio}\", mirror {Fonte(v, specchio.Url)?.Stato}");
            }
            else if (!giusto && v.Stato == StatoDownload.Completato) rovinati++;
            b.AmmettiRegresso(id);
            await b.Motore.RimuoviAsync(id, true);
        }
        b.Nota($"LIMITE senza impronta: {rovinati} file rovinati su {giri} con 1 MiB diverso su 96 MiB nel mirror");
    }

    [Prova("17-principale-cade-a-meta", Secondi = 90)]
    static async Task PrincipaleCade(Banco b)
    {
        await b.ApriAsync();
        foreach (var guasto in (string[])["spenta", "403", "html"])
        {
            var c = b.NuovoContenuto(16 * MiB);
            var siti = Siti(b, 2, c, MiB / 2, $"/{guasto}.bin");
            var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 8) with { Specchi = [siti[1].Url] });
            await AttendiFonteAsync(b, id, siti[1].Url, StatoFonte.Pronta);
            await b.AttendiByteAsync(id, 4 * MiB);
            if (guasto == "spenta") Server(b, siti[0]).Spegni();
            else
            {
                siti[0].Modifica = (_, p) => { if (guasto == "403") p.Rispondi(403); else p.Rispondi(200, "<html>PAGINA-DI-LOGIN</html>", "text/html"); };
                siti[0].TagliaTutte();
            }
            siti[1].Velocita = 2 * MiB;
            await b.CompletaAsync(id, c, 30);
            b.Nota($"principale {guasto}: {MB(siti[0].ByteInviati)} dalla principale, {MB(siti[1].ByteInviati)} dal mirror; stati {b.Storia(id)}");
            Esigi(!b.Passato(id, StatoDownload.LinkScaduto), $"passato da LinkScaduto con un mirror funzionante: {b.Storia(id)}");
        }
    }

    [Prova("17-principale-giu-dall-inizio", Secondi = 60)]
    static async Task GiuDallInizio(Banco b)
    {
        await b.ApriAsync();
        // Zero byte su disco e link principale che non risponde: un mirror da solo potrebbe dare un altro file, e nessuno se ne accorgerebbe.
        foreach (var caso in (string[])["solo-sbagliato", "discordi"])
        {
            var c = b.NuovoContenuto(12 * MiB);
            var principale = Siti(b, 1, c, 4 * MiB, $"/{caso}.bin")[0];
            var sbagliato = Siti(b, 1, b.NuovoContenuto(c.Dimensione), 4 * MiB, $"/{caso}.bin")[0];
            var buono = Siti(b, 1, c, 4 * MiB, $"/{caso}.bin")[0];
            Server(b, principale).Spegni();
            var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url, 6) with { Specchi = caso == "discordi" ? [sbagliato.Url, buono.Url] : [sbagliato.Url] });
            await b.AttendiStatoAsync(id, 15, StatoDownload.InAttesa);
            await Task.Delay(1500); // Diversi tentativi.
            Esigi(b.Voce(id).Scaricati == 0, $"{caso}: {b.Voce(id).Scaricati} byte presi da un mirror mai confrontato");
            await b.AttendiAsync(() => b.Voce(id).Messaggio?.Contains("Rinnova link") == true, 5, $"{caso}: spiegazione di che cosa si puo' fare");
            Server(b, principale).Riaccendi();
            await b.CompletaAsync(id, c, 30);
            SoloCampioni(sbagliato);
            Esigi(Fonte(b.Voce(id), sbagliato.Url)?.Stato == StatoFonte.FileDiverso, $"{caso}: il mirror sbagliato risulta {Fonte(b.Voce(id), sbagliato.Url)?.Stato}");
        }

        // Due mirror che danno lo stesso file si confermano a vicenda: non serve aspettare.
        {
            var c = b.NuovoContenuto(12 * MiB);
            var siti = Siti(b, 3, c, 4 * MiB, "/concordi.bin");
            var sbagliato = Siti(b, 1, b.NuovoContenuto(c.Dimensione), 4 * MiB, "/concordi.bin")[0];
            Server(b, siti[0]).Spegni();
            var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 6) with { Specchi = [siti[1].Url, sbagliato.Url, siti[2].Url] });
            await b.CompletaAsync(id, c, 30);
            SoloCampioni(sbagliato);
            b.Nota($"principale spenta: {MB(siti[1].ByteInviati)} + {MB(siti[2].ByteInviati)} dai due mirror concordi");
        }

        // Link principale morto e un solo mirror: lo si puo' usare, ma lo decide l'utente.
        {
            var c = b.NuovoContenuto(12 * MiB);
            var siti = Siti(b, 2, c, 4 * MiB, "/scelto.bin");
            siti[0].Modifica = (_, p) => p.Rispondi(404);
            var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 6) with { Specchi = [siti[1].Url] });
            var v = await b.AttendiStatoAsync(id, 15, StatoDownload.LinkScaduto);
            Esigi(v.Scaricati == 0 && v.Messaggio?.Contains("Rinnova link") == true, $"messaggio: {v.Messaggio}");
            Esigi(await b.Motore.SostituisciLinkAsync(id, b.Chiedi(siti[1].Url)) == EsitoNuovoLink.Accettato, "il mirror scelto dall'utente viene rifiutato");
            await b.CompletaAsync(id, c, 30);
            Esigi(b.Voce(id).Fonti.Count == 1, $"il mirror promosso e' rimasto doppio: {b.Voce(id).Fonti.Count} fonti");
        }
    }

    private static ServerGuasti Server(Banco b, Risorsa r) => b.Server.Single(s => r.Url.StartsWith(s.Base + "/", StringComparison.Ordinal));

    [Prova("17-tutte-le-fonti-giu", Secondi = 90)]
    static async Task TutteGiu(Banco b)
    {
        await b.ApriAsync();
        foreach (var spente in (bool[])[true, false])
        {
            var c = b.NuovoContenuto(16 * MiB);
            var siti = Siti(b, 3, c, MiB / 2, spente ? "/spente.bin" : "/scadute.bin");
            var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 9) with { Specchi = [siti[1].Url, siti[2].Url] });
            await b.AttendiByteAsync(id, 5 * MiB);
            foreach (var r in siti)
            {
                if (spente) Server(b, r).Spegni();
                else { r.Modifica = (_, p) => p.Rispondi(403); r.TagliaTutte(); }
            }
            var v = await b.AttendiStatoAsync(id, 25, spente ? StatoDownload.InAttesa : StatoDownload.LinkScaduto);
            b.Nota($"{(spente ? "spente" : "scadute")}: {v.Stato} \"{v.Messaggio}\" con {MB(v.Scaricati)}");
            if (spente)
            {
                await b.Motore.PausaAsync(id);
                VerificaParziale(b.Voce(id), c);
                Server(b, siti[2]).Riaccendi(); // ne torna una sola, e non e' la principale
            }
            else
            {
                await Task.Delay(300);
                VerificaParziale(b.Voce(id), c);
                siti[2].Modifica = null;
            }
            siti[2].Velocita = 4 * MiB;
            await b.Motore.AvviaAsync(id);
            await b.CompletaAsync(id, c, 30);
        }
    }

    [Prova("17-specchio-aggiunto-e-rimosso")]
    static async Task AggiuntoRimosso(Banco b)
    {
        // Il mirror rende il quadruplo: "favorendo le piu' veloci", quindi deve ricevere molto lavoro.
        var c = b.NuovoContenuto(32 * MiB);
        var siti = Siti(b, 2, c, MiB / 2);
        siti[1].Velocita = 2 * MiB;
        await b.ApriAsync();
        var id = await b.AggiungiAsync(siti[0].Url, 8);
        await b.AttendiByteAsync(id, 2 * MiB);
        var f = await b.Motore.AggiungiSpecchioAsync(id, siti[1].Url);
        Esigi(f.Stato == StatoFonte.Pronta && !f.Principale && !f.Trovata, $"mirror buono: {f}");
        await b.AttendiAsync(() => siti[1].ByteInviati > 3 * MiB, 20, "3 MiB dal mirror aggiunto");
        await b.Motore.RimuoviSpecchioAsync(id, siti[1].Url);
        await Task.Delay(400);
        var (inviati, richieste) = (siti[1].ByteInviati, siti[1].Richieste.Count);
        Esigi(Fonte(b.Voce(id), siti[1].Url) is null, "il mirror rimosso e' ancora nell'elenco");
        await Task.Delay(1200);
        Esigi(siti[1].ByteInviati == inviati && siti[1].Richieste.Count == richieste, "il mirror rimosso riceve ancora richieste");
        siti[0].Velocita = 2 * MiB;
        await b.CompletaAsync(id, c);
        b.Nota($"dal mirror {MB(inviati)} mentre era attivo");
        try { await b.Motore.AggiungiSpecchioAsync(id, "ftp://esempio.test/x"); throw new ProvaFallita("AggiungiSpecchioAsync accetta ftp://"); } catch (ArgumentException) { }
    }

    /// <summary>Un mirror otto volte piu' veloce scoperto a meta' deve accorciare davvero l'attesa.</summary>
    [Prova("17-mirror-veloce-aggiunto-a-meta", DaSola = true)]
    static async Task Veloce(Banco b)
    {
        var c = b.NuovoContenuto(48 * MiB);
        var siti = Siti(b, 2, c, MiB / 4);
        siti[1].Velocita = 2 * MiB;
        await b.ApriAsync();
        var id = await b.AggiungiAsync(siti[0].Url, 8);
        await b.AttendiByteAsync(id, 4 * MiB);
        var t = Stopwatch.StartNew();
        await b.Motore.AggiungiSpecchioAsync(id, siti[1].Url);
        await b.CompletaAsync(id, c);
        b.Nota($"44 MiB restanti in {t.Elapsed.TotalSeconds:0.0} s (22 s senza mirror); {MB(siti[1].ByteInviati)} dal mirror");
        Esigi(t.Elapsed.TotalSeconds < 12, $"{t.Elapsed.TotalSeconds:0.0} s: il mirror veloce viene usato troppo poco");
    }

    [Prova("17-specchio-inutilizzabile")]
    static async Task Inutilizzabile(Banco b)
    {
        var c = b.NuovoContenuto(12 * MiB);
        var principale = b.NuovoServer().Pubblica("/file.bin", c, MiB / 2);
        var senzaRange = b.NuovoServer().Pubblica("/file.bin", c);
        senzaRange.AccettaRange = false;
        var spento = b.NuovoServer().Pubblica("/file.bin", c);
        Server(b, spento).Spegni();
        var pagina = b.NuovoServer().Risorsa("/file.bin");
        pagina.Modifica = (_, p) => p.Rispondi(200, "<html>PAGINA-DI-LOGIN</html>", "text/html");
        var manca = b.NuovoServer().Risorsa("/file.bin");
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url) with { Specchi = [senzaRange.Url, spento.Url] });
        await b.AttendiByteAsync(id, MiB);
        foreach (var r in (Risorsa[])[pagina, manca])
        {
            var f = await b.Motore.AggiungiSpecchioAsync(id, r.Url);
            Esigi(f.Stato is StatoFonte.NonDisponibile or StatoFonte.FileDiverso, $"mirror senza file: {f.Stato}");
        }
        await AttendiFonteAsync(b, id, senzaRange.Url, StatoFonte.NonDisponibile);
        await AttendiFonteAsync(b, id, spento.Url, StatoFonte.NonDisponibile);
        principale.Velocita = 2 * MiB;
        await b.CompletaAsync(id, c);
        Esigi(!b.Passato(id, StatoDownload.InAttesa) && !b.Passato(id, StatoDownload.Errore), $"un mirror guasto disturba il download: {b.Storia(id)}");
        b.Nota($"dal mirror senza Range {MB(senzaRange.ByteInviati)} (scartati)");
    }

    [Prova("17-credenziali-mai-ai-mirror")]
    static async Task Credenziali(Banco b)
    {
        var c = b.NuovoContenuto(12 * MiB);
        var siti = Siti(b, 3, c, MiB / 2);
        siti[0].MassimoInsieme = 3; // la principale non basta: i mirror devono lavorare
        await b.ApriAsync();
        // Un mirror ha un altro nome host, l'altro solo un'altra porta: per la regola nessuno dei due riceve nulla.
        var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 9) with
        {
            Specchi = [siti[1].UrlLocalhost, siti[2].Url], Cookie = "a=BISCOTTO-SEGRETO", Referer = "http://127.0.0.1/pagina-SEGRETA",
            Intestazioni = new Dictionary<string, string> { ["Authorization"] = "Bearer GETTONE-SEGRETO" },
        });
        await b.CompletaAsync(id, c);
        Esigi(siti.Skip(1).All(r => r.ByteInviati > MiB), "i mirror non hanno lavorato: prova non significativa");
        Esigi(siti[0].Richieste.All(q => q.Cookie == "a=BISCOTTO-SEGRETO"), "alla principale manca il cookie");
        ProveCredenzialiNomi.SenzaSegreti(b.Server[1], "il mirror su un altro host");
        ProveCredenzialiNomi.SenzaSegreti(b.Server[2], "il mirror su un'altra porta");
        Esigi(b.Server.Skip(1).All(s => s.Richieste.All(q => q["Referer"] is null)), "un mirror riceve un Referer");
    }

    /// <summary>Tra una sessione e l'altra il mirror pubblica un file diverso, di pari dimensione: con o senza ETag non deve fornire byte.</summary>
    [Prova("17-riavvio-e-mirror-cambiato", Secondi = 90)]
    static async Task Riavvio(Banco b)
    {
        foreach (var modo in (string[])["uguale", "con-etag", "senza-etag"])
        {
            var c = b.NuovoContenuto(16 * MiB);
            var principale = b.NuovoServer().Pubblica($"/{modo}.bin", c, MiB / 2);
            var specchio = b.NuovoServer().Pubblica($"/{modo}.bin", c, MiB, etag: modo == "senza-etag" ? null : "auto");
            await b.ApriAsync();
            var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url, 8) with { Specchi = [specchio.Url] });
            await AttendiFonteAsync(b, id, specchio.Url, StatoFonte.Pronta);
            await b.AttendiByteAsync(id, 5 * MiB);
            await b.Motore.PausaAsync(id);
            var ferma = b.Voce(id);
            await b.ChiudiAsync();

            var altro = b.NuovoContenuto(c.Dimensione);
            if (modo != "uguale") specchio.Edizione = new Edizione(altro) { ETag = modo == "con-etag" ? "\"nuovo\"" : null };
            specchio.Velocita = 8 * MiB;
            var momento = Server(b, specchio).Adesso;
            await b.ApriAsync();
            Esigi(Fonte(b.Voce(id), specchio.Url) is not null, "dopo il riavvio il mirror non c'e' piu'");
            Esigi(b.Voce(id).Scaricati == ferma.Scaricati, $"dopo il riavvio {b.Voce(id).Scaricati} byte invece di {ferma.Scaricati}");
            principale.Velocita = 2 * MiB;
            await b.Motore.AvviaAsync(id);
            var v = await b.CompletaAsync(id, c, altro: altro);
            var inviati = specchio.Richieste.Where(q => q.Quando > momento && q.CorpoDelFile).Sum(q => q.Inviati);
            b.Nota($"mirror {modo}: dopo il riavvio {Fonte(v, specchio.Url)?.Stato}, ha inviato {MB(inviati)}");
            if (modo == "uguale") Esigi(inviati > MiB, "dopo il riavvio il mirror buono non viene piu' usato");
            else Esigi(Fonte(v, specchio.Url)?.Stato == StatoFonte.FileDiverso, $"mirror cambiato in stato {Fonte(v, specchio.Url)?.Stato}");
            await b.ChiudiAsync();
        }
    }

    [Prova("17-mirror-cambia-durante")]
    static async Task CambiaDurante(Banco b)
    {
        var c = b.NuovoContenuto(24 * MiB);
        var altro = b.NuovoContenuto(c.Dimensione);
        var siti = Siti(b, 2, c, MiB / 2);
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(siti[0].Url, 8) with { Specchi = [siti[1].Url] });
        await AttendiFonteAsync(b, id, siti[1].Url, StatoFonte.Pronta);
        await b.AttendiByteAsync(id, 6 * MiB);
        siti[1].Edizione = new Edizione(altro) { ETag = "\"nuovo\"" };
        siti[1].TagliaTutte();
        siti[0].Velocita = 2 * MiB;
        var v = await b.CompletaAsync(id, c, altro: altro);
        b.Nota($"mirror cambiato a meta': {Fonte(v, siti[1].Url)?.Stato}, stati {b.Storia(id)}");
    }

    // ---------- Link: rel=duplicate ----------

    [Prova("17-link-duplicate")]
    static async Task LinkDuplicate(Banco b)
    {
        foreach (var cerca in (bool[])[true, false])
        {
            var c = b.NuovoContenuto(12 * MiB);
            var siti = Siti(b, 3, c, MiB / 2, $"/link-{cerca}.bin");
            if (cerca) siti[0].MassimoInsieme = 3; // la principale non basta: i mirror devono lavorare
            siti[0].Modifica = (_, p) => p.Intestazioni.AddRange(
            [
                new("Link", $"<{siti[1].Url}>; rel=duplicate; pri=1, <{siti[2].Url}>; rel=\"duplicate\"; geo=it"),
                new("Link", $"<{b.Server[0].Base}/non-e-un-mirror>; rel=describedby; type=\"application/metalink4+xml\""),
            ]);
            await b.ApriAsync(i => i with { CercaSpecchi = cerca });
            var id = await b.AggiungiAsync(siti[0].Url, 9);
            var v = await b.CompletaAsync(id, c);
            b.Nota($"CercaSpecchi {(cerca ? "acceso" : "spento")}: {v.Fonti.Count} fonti, dai mirror {string.Join(" + ", siti.Skip(1).Select(r => MB(r.ByteInviati)))}");
            if (cerca)
            {
                Esigi(v.Fonti.Count == 3 && v.Fonti.Skip(1).All(f => f.Trovata && !f.Principale && f.Stato == StatoFonte.Pronta), $"fonti: {string.Join("; ", v.Fonti)}");
                Esigi(siti.Skip(1).All(r => r.ByteInviati > MiB), "i mirror trovati non hanno lavorato");
            }
            else
            {
                Esigi(v.Fonti.Count == 1, $"CercaSpecchi spento ma {v.Fonti.Count} fonti");
                Esigi(siti.Skip(1).All(r => r.Richieste.Count == 0), "CercaSpecchi spento ma i mirror ricevono richieste");
            }
            await b.ChiudiAsync();
        }
    }

    [Prova("17-link-duplicate-ostili")]
    static async Task LinkOstili(Banco b)
    {
        var c = b.NuovoContenuto(8 * MiB);
        var principale = b.NuovoServer().Pubblica("/file.bin", c, MiB);
        var altri = b.NuovoServer();
        var molti = Enumerable.Range(0, 25).Select(i => altri.Pubblica($"/specchio{i}.bin", c, MiB)).ToList();
        string[] vietati = ["ftp://127.0.0.1/x.bin", "file:///C:/Windows/win.ini", "javascript:alert(1)", @"\\127.0.0.1\c$\x.bin", "data:text/plain,x", "http://", "http://[rotto"];
        principale.Modifica = (_, p) =>
        {
            foreach (var x in vietati) p.Intestazioni.Add(new("Link", $"<{x}>; rel=duplicate"));
            p.Intestazioni.Add(new("Link", "<<<;;;,,, rel=duplicate \"aperta"));
            p.Intestazioni.Add(new("Link", string.Join(", ", molti.Select(r => $"<{r.Url}>; rel=duplicate"))));
        };
        await b.ApriAsync();
        var id = await b.AggiungiAsync(principale.Url, 8);
        var v = await b.CompletaAsync(id, c);
        var contattati = molti.Count(r => r.Richieste.Count > 0);
        b.Nota($"{v.Fonti.Count - 1} mirror accettati su {molti.Count} validi e {vietati.Length} vietati, {contattati} contattati");
        Esigi(v.Fonti.Count - 1 <= 10 && contattati <= 10, $"piu' di 10 mirror: {v.Fonti.Count - 1} in elenco, {contattati} contattati");
        Esigi(v.Fonti.All(f => f.Url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)), $"fonti non http: {string.Join(", ", v.Fonti.Select(f => f.Url))}");
        Esigi(v.Fonti.Count - 1 >= 1, "nessun mirror valido accettato");
    }
}
