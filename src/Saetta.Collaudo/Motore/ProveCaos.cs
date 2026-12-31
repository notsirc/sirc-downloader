using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Tutto insieme e a caso: i difetti piu' subdoli nascono dalle combinazioni. Col seme stampato si ripete.</summary>
static class ProveCaos
{
    private const long MiB = 1 << 20;

    /// <summary>Guasto casuale su circa meta' delle risposte che portano dati.</summary>
    private static Action<Richiesta, Piano> Guasti(int seme, Contenuto c)
    {
        var caso = new Random(seme);
        return (_, p) =>
        {
            if (p.File is null) return;
            lock (caso)
            {
                switch (caso.Next(p.Lunghezza > 1 ? 24 : 60))
                {
                    case 0 or 1 or 2: p.TagliaDopo = caso.Next(0, 700_000); break;
                    case 3 or 4 or 5: p.TagliaDopo = caso.Next(0, 700_000); p.Brusco = false; break;
                    case 6: p.MutaDopo = caso.Next(0, 300_000); break;
                    case 7: p.Rispondi(503); p["Retry-After"] = "1"; break;
                    case 8: p.Rispondi(429); break;
                    case 9: p.Rispondi(403); break;
                    case 10: p.Rispondi(500, "<html>errore</html>", "text/html"); break;
                    case 11: p.Ritardo = TimeSpan.FromMilliseconds(caso.Next(50, 800)); break;
                    case 12 when p.Stato == 206: p.TuttoIlFile(c); p.TagliaDopo = caso.Next(0, 3_000_000); break;
                    case 13 when p.Stato == 206 && p.Lunghezza > 5000: // intervallo diverso dal chiesto, dichiarato onestamente
                        p.Inizio += 4096;
                        p.Lunghezza -= 4096;
                        p["Content-Range"] = $"bytes {p.Inizio}-{p.Inizio + p.Lunghezza - 1}/{c.Dimensione}";
                        break;
                    case 14: p.ChiudiDopo = true; break;
                }
            }
        };
    }

    private static async Task CaosAsync(Banco b)
    {
        var c = b.NuovoContenuto(40 * MiB + b.Caso.Next(0, 100_000));
        var principale = b.NuovoServer().Pubblica("/file.bin", c, MiB);
        var buono = b.NuovoServer().Pubblica("/file.bin", c, MiB);
        // Il mirror bugiardo differisce in tutto il file: nessun suo byte deve comparire.
        var bugiardo = b.NuovoServer().Pubblica("/file.bin", b.NuovoContenuto(c.Dimensione), MiB);
        principale.Modifica = Guasti(b.Caso.Next(), c);
        buono.Modifica = Guasti(b.Caso.Next(), c);
        await b.ApriAsync();
        var id = await b.Motore.AggiungiAsync(b.Chiedi(principale.Url, 6) with { Specchi = [buono.Url, bugiardo.Url] });

        var azioni = new Dictionary<string, int>();
        var fine = b.Orologio.Elapsed + TimeSpan.FromSeconds(12);
        while (b.Orologio.Elapsed < fine && b.Voce(id).Stato != StatoDownload.Completato)
        {
            await Task.Delay(b.Caso.Next(50, 700));
            var scelta = b.Caso.Next(9);
            var nome = scelta switch { 0 or 1 => "pausa", 2 => "riavvio", 3 => "tagli", 4 => "mirror", 5 => "limite", 6 => "spento", _ => "attesa" };
            azioni[nome] = azioni.GetValueOrDefault(nome) + 1;
            switch (nome)
            {
                case "pausa":
                    await b.Motore.PausaAsync(id);
                    if (b.Voce(id) is { Stato: StatoDownload.InPausa, Scaricati: > 0 } ferma) VerificaParziale(ferma, c);
                    await b.Motore.AvviaAsync(id);
                    break;
                case "riavvio":
                    await b.ChiudiAsync();
                    await b.ApriAsync();
                    break;
                case "tagli": principale.TagliaTutte(); buono.TagliaTutte(); break;
                case "mirror":
                    await b.Motore.RimuoviSpecchioAsync(id, buono.Url);
                    await b.Motore.AggiungiSpecchioAsync(id, buono.Url);
                    break;
                case "limite": await b.Motore.CambiaLimiteAsync(id, b.Caso.Next(3) == 0 ? null : b.Caso.Next(2, 9) * MiB); break;
                case "spento":
                    b.Server[0].Spegni();
                    await Task.Delay(b.Caso.Next(100, 900));
                    b.Server[0].Riaccendi();
                    break;
            }
            if (b.Voce(id).Stato is StatoDownload.LinkScaduto or StatoDownload.Errore or StatoDownload.FileCambiato) await b.Motore.AvviaAsync(id);
        }

        // Torna il sereno: deve finire da solo, o con un solo "Riprendi" se si era fermato.
        principale.Modifica = null;
        buono.Modifica = null;
        principale.Velocita = buono.Velocita = 8 * MiB;
        await b.Motore.CambiaLimiteAsync(id, null);
        var altro = bugiardo.Edizione!.Contenuto;
        for (var i = 0; i < 2 && b.Voce(id).Stato is StatoDownload.LinkScaduto or StatoDownload.Errore or StatoDownload.FileCambiato; i++)
        {
            await b.Motore.AvviaAsync(id);
            await Task.Delay(300);
        }
        await b.CompletaAsync(id, c, 30, altro);
        var inviati = principale.ByteInviati + buono.ByteInviati;
        b.Nota($"{string.Join(", ", azioni.Select(a => $"{a.Value} {a.Key}"))}; inviati {MB(inviati)} per {MB(c.Dimensione)}, dal mirror bugiardo {bugiardo.ByteInviati / 1024} KiB");
        Esigi(Directory.GetFiles(b.Cartella).Length == 1, "file in piu' nella cartella");
    }

    [Prova("18-caos-1", Secondi = 90)] static Task Uno(Banco b) => CaosAsync(b);
    [Prova("18-caos-2", Secondi = 90)] static Task Due(Banco b) => CaosAsync(b);
    [Prova("18-caos-3", Secondi = 90)] static Task Tre(Banco b) => CaosAsync(b);

    [Prova("18-caos-con-uccisioni", Secondi = 90)]
    static async Task Ucciso(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(24 * MiB + 77);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        r.Modifica = Guasti(b.Caso.Next(), c);
        var uccisioni = 0;
        for (; uccisioni < 10; uccisioni++)
        {
            var f = new Figlio(b, b.Dati, b.Cartella, r.Url, 6);
            await Task.WhenAny(Task.Delay(b.Caso.Next(200, 1400)), f.FinisciAsync(30));
            if (f.Finito && f.Righe.Any(x => x.StartsWith("Completato", StringComparison.Ordinal))) break;
            f.Uccidi();
        }
        r.Modifica = null;
        await b.ApriAsync();
        var id = b.Motore.Elenco().Single().Id;
        await Task.Delay(300);
        if (b.Voce(id).Stato is StatoDownload.LinkScaduto or StatoDownload.Errore or StatoDownload.FileCambiato) await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c, 30);
        b.Nota($"{uccisioni} uccisioni tra i guasti, inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(Directory.GetFiles(b.Cartella).Length == 1, "file in piu' nella cartella");
    }

    [Prova("14-duecento-file")]
    static async Task Molti(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync(i => i with { DownloadContemporanei = 8 });
        var contenuti = Enumerable.Range(0, 200).Select(_ => b.NuovoContenuto(b.Caso.Next(0, 60_000))).ToList();
        var id = await Task.WhenAll(contenuti.Select((c, i) => b.AggiungiAsync(s.Pubblica($"/{i}/uguale.bin", c).Url, 4)));
        for (var i = 0; i < id.Length; i++) await b.CompletaAsync(id[i], contenuti[i], 40);
        await b.ChiudiAsync();
        var t = System.Diagnostics.Stopwatch.StartNew();
        await b.ApriAsync();
        b.Nota($"200 file con lo stesso nome, elenco ricaricato in {t.ElapsedMilliseconds} ms");
        Esigi(b.Motore.Elenco().Count == 200 && b.Motore.Elenco().All(v => v.Stato == StatoDownload.Completato), "dopo il riavvio l'elenco non e' completo");
    }
}
