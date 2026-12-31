using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Saetta.Contratti;
using Saetta.Motore;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punti 13, 14 e 15: stato su disco rovinato, limiti, impronte, casi limite, importazione di parziali.</summary>
static class ProveDisco
{
    private const long MiB = 1 << 20;

    // ---------- 13. stato su disco ----------

    private static async Task<(Risorsa R, Contenuto C, VoceDownload V)> PreparaAsync(Banco b, long quanti = 5 * MiB, long velocita = MiB)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB + 7);
        var r = s.Pubblica("/file.bin", c, velocita);
        await b.ApriAsync();
        var v = await b.FinoAPausaAsync(b.Chiedi(r.Url), quanti, c);
        await b.ChiudiAsync();
        r.Velocita = 4 * MiB;
        return (r, c, v);
    }

    private static string FileStato(Banco b, Guid id) => Directory.GetFiles(Path.Combine(b.Dati, "download"), "*.json").Single(f => Path.GetFileName(f).Replace("-", "").Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase));

    [Prova("13-json-rovinato", Secondi = 120)]
    static async Task JsonRovinato(Banco b)
    {
        (string Come, Action<string> Guasta)[] modi =
        [
            ("troncato a meta'", f => { using var x = File.OpenWrite(f); x.SetLength(x.Length / 2); }),
            ("vuoto", f => File.WriteAllBytes(f, [])),
            ("tutto a zero", f => File.WriteAllBytes(f, new byte[new FileInfo(f).Length])),
            ("cancellato", File.Delete),
            // Resta JSON valido: solo il checksum puo' accorgersene.
            ("una cifra cambiata", f =>
            {
                var t = File.ReadAllText(f);
                var i = Enumerable.Range(0, t.Length).Last(k => char.IsAsciiDigit(t[k]) && k > 0 && (char.IsAsciiDigit(t[k - 1]) || t[k - 1] is ':' or ' '));
                File.WriteAllText(f, t[..i] + (t[i] == '9' ? '1' : (char)(t[i] + 1)) + t[(i + 1)..]);
            }),
        ];
        var errori = new List<string>();
        foreach (var (come, guasta) in modi)
        {
            try
            {
                var (_, c, v) = await PreparaAsync(b, velocita: MiB / 4); // 2 MiB/s in tutto
                var file = FileStato(b, v.Id);
                Esigi(File.Exists(file + ".bak"), "manca la copia .bak");
                guasta(file);
                await b.ApriAsync();
                var ritrovata = b.Motore.Trova(v.Id) ?? throw new ProvaFallita("il download e' sparito");
                // Il .bak puo' essere il salvataggio precedente (0,25 s nelle prove): costa al massimo 1 s di traffico, mai byte sbagliati.
                Esigi(ritrovata.Scaricati >= v.Scaricati - 2 * MiB, $"ritrovati solo {ritrovata.Scaricati} byte su {v.Scaricati}");
                VerificaParziale(ritrovata, c);
                b.Nota($"{come}: ritrovati {MB(ritrovata.Scaricati)} su {MB(v.Scaricati)}");
                await b.Motore.AvviaAsync(v.Id);
                await b.CompletaAsync(v.Id, c, 20);
            }
            catch (ProvaFallita e) { errori.Add($"{come}: {e.Message}"); }
            await RipulisciAsync(b);
        }
        Esigi(errori.Count == 0, string.Join("\n", errori));
    }

    private static async Task RipulisciAsync(Banco b)
    {
        try { await b.ChiudiAsync(); } catch (InvalidOperationException) { }
        foreach (var f in Directory.GetFiles(b.Cartella)) File.Delete(f);
        Directory.Delete(b.Dati, true);
        Directory.CreateDirectory(b.Dati);
    }

    [Prova("13-tutto-lo-stato-rovinato")]
    static async Task TuttoRovinato(Banco b)
    {
        var (r, c, v) = await PreparaAsync(b);
        var file = FileStato(b, v.Id);
        File.WriteAllText(file, "{ rovinato");
        File.WriteAllText(file + ".bak", "");
        File.WriteAllText(Path.Combine(b.Dati, "impostazioni.json"), "{ \"CartellaPredefinita\": ");
        await b.ApriAsync();
        Esigi(File.Exists(Parziale(v)), "con lo stato illeggibile il parziale e' stato cancellato");
        // Il motore deve restare utilizzabile e non riusare ciecamente quel parziale.
        await b.CompletaAsync(await b.AggiungiAsync(r.Url), c);
        Esigi(File.Exists(Parziale(v)), "un nuovo download ha preso o cancellato il parziale orfano");
    }

    [Prova("13-parziale-cancellato-o-accorciato")]
    static async Task ParzialeRovinato(Banco b)
    {
        (string Come, Action<string> Guasta)[] modi =
        [
            ("cancellato", File.Delete),
            ("accorciato a meta'", f => { using var x = File.OpenWrite(f); x.SetLength(x.Length / 2); }),
            ("accorciato a zero", f => { using var x = File.OpenWrite(f); x.SetLength(0); }),
        ];
        foreach (var (come, guasta) in modi)
        {
            var (_, c, v) = await PreparaAsync(b);
            guasta(Parziale(v));
            await b.ApriAsync();
            b.AmmettiRegresso(v.Id);
            await b.Motore.AvviaAsync(v.Id);
            await b.AttendiAsync(() => Definitivo(b.Voce(v.Id).Stato), 25, $"una conclusione col parziale {come}");
            var esito = b.Voce(v.Id);
            b.Nota($"{come}: {esito.Stato} \"{esito.Messaggio}\"");
            if (esito.Stato != StatoDownload.Completato)
            {
                Esigi(esito.Stato == StatoDownload.Errore, $"stato {esito.Stato}");
                await b.Motore.RicominciaAsync(v.Id);
            }
            await b.CompletaAsync(v.Id, c);
            await RipulisciAsync(b);
        }
    }

    [Prova("13-disco-pieno")]
    static async Task DiscoPieno(Banco b)
    {
        long libero = 100 * MiB;
        b.Opzioni = new OpzioniMotore
        {
            AttesaLettura = b.Opzioni.AttesaLettura, AttesaRiprovaMinima = b.Opzioni.AttesaRiprovaMinima, AttesaRiprovaMassima = b.Opzioni.AttesaRiprovaMassima,
            IntervalloSalvataggio = b.Opzioni.IntervalloSalvataggio, UsaProxySistema = false, SpazioLibero = _ => Interlocked.Read(ref libero),
        };
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(40 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 4 * MiB);
        Interlocked.Exchange(ref libero, MiB);
        var v = await b.AttendiStatoAsync(id, 15, StatoDownload.Errore);
        b.Nota($"disco pieno: \"{v.Messaggio}\" con {MB(v.Scaricati)}");
        VerificaParziale(v, c);
        Interlocked.Exchange(ref libero, 100 * MiB);
        r.Velocita = 8 * MiB;
        await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c);
    }

    /// <summary>Antivirus o indicizzatore tengono aperto il parziale proprio mentre va rinominato.</summary>
    [Prova("13-parziale-aperto-da-altri")]
    static async Task ParzialeAperto(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(6 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 2 * MiB);
        StatoDownload durante;
        // Senza FileShare.Delete la rinomina e' impossibile finche' questo resta aperto.
        using (new FileStream(Parziale(b.Voce(id)), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await b.AttendiAsync(() => b.Voce(id).Scaricati == c.Dimensione, 15, "tutti i byte");
            await Task.Delay(4000);
            durante = b.Voce(id).Stato;
            Esigi(durante != StatoDownload.Completato, "Completato mentre la rinomina era impossibile");
        }
        var inviati = r.ByteInviati;
        if (Definitivo(b.Voce(id).Stato)) await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c, 25);
        b.Nota($"file bloccato 4 s: stato {durante}, poi completato riscaricando {r.ByteInviati - inviati} byte");
        Esigi(r.ByteInviati - inviati <= 256 * 1024, "dopo il blocco ha riscaricato il file");
    }

    [Prova("13-segreti-mai-in-chiaro")]
    static async Task Segreti(Banco b)
    {
        string[] segreti = ["BISCOTTOSEGRETO", "GETTONESEGRETO", "FIRMASEGRETA", "ORIGINESEGRETA", "CHIAVESEGRETA"];
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(10 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        var messaggi = new List<string>();
        await b.ApriAsync();
        b.Motore.Cambiato += v => { lock (messaggi) messaggi.Add(v.Messaggio + " " + string.Join(" ", v.Fonti.Select(f => f.Messaggio))); };
        var id = await b.Motore.AggiungiAsync(b.Chiedi(r.Url + "?firma=FIRMASEGRETA") with
        {
            Cookie = "a=BISCOTTOSEGRETO", CookieOrigine = "b=ORIGINESEGRETA", UrlOrigine = s.Base + "/origine?chiave=CHIAVESEGRETA",
            Intestazioni = new Dictionary<string, string> { ["Authorization"] = "Bearer GETTONESEGRETO" },
        });
        await b.AttendiByteAsync(id, 2 * MiB);
        Cerca("durante");
        // Anche gli errori finiscono nel registro: se ne provocano di diversi.
        r.TagliaTutte();
        r.Modifica = (_, p) => p.Rispondi(503);
        await Task.Delay(400);
        r.Modifica = (_, p) => p.Rispondi(403);
        s.Risorsa("/origine").Modifica = (_, p) => p.Rispondi(403);
        await b.AttendiStatoAsync(id, 20, StatoDownload.LinkScaduto);
        Cerca("a link scaduto");
        r.Modifica = null;
        await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c);
        await b.ChiudiAsync();
        var trovati = Cerca("alla fine");
        var registro = Path.Combine(b.Dati, "registro.log");
        Esigi(File.Exists(registro), "manca registro.log");
        b.Nota($"{trovati} file controllati, registro di {new FileInfo(registro).Length} byte");
        lock (messaggi) foreach (var x in segreti) Esigi(!messaggi.Any(m => m.Contains(x)), $"{x} in un messaggio per l'utente");

        int Cerca(string quando)
        {
            var file = Directory.GetFiles(b.Dati, "*", SearchOption.AllDirectories);
            foreach (var f in file)
            {
                byte[] dati;
                try
                {
                    using var x = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    dati = new byte[x.Length];
                    dati = dati[..x.ReadAtLeast(dati, dati.Length, false)];
                }
                catch (FileNotFoundException) { continue; } // file temporaneo appena rinominato
                foreach (var segreto in segreti)
                    foreach (var forma in (byte[][])[Encoding.UTF8.GetBytes(segreto), Encoding.Unicode.GetBytes(segreto), .. Base64(segreto)])
                        Esigi(dati.AsSpan().IndexOf(forma) < 0, $"{segreto} leggibile {quando} in {Path.GetRelativePath(b.Dati, f)}");
            }
            return file.Length;
        }

        // Base64 non cifrato: secondo la posizione nel testo il segreto ha tre aspetti possibili.
        static IEnumerable<byte[]> Base64(string testo) => Enumerable.Range(0, 3).Select(n =>
        {
            var codice = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(' ', n) + testo));
            return Encoding.ASCII.GetBytes(codice[4..^4]);
        });
    }

    // ---------- 14. limiti, coda, impronte, casi limite ----------

    [Prova("14-limite-per-file", DaSola = true)]
    static async Task LimiteFile(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(5 * MiB);
        var r = s.Pubblica("/file.bin", c);
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.Motore.AggiungiAsync(b.Chiedi(r.Url) with { LimiteBytesAlSecondo = MiB }), c);
        b.Nota($"5 MiB a 1 MiB/s in {t.Elapsed.TotalSeconds:0.0} s");
        Esigi(t.Elapsed.TotalSeconds is > 3.5 and < 8, $"{t.Elapsed.TotalSeconds:0.0} s invece di circa 5");
    }

    [Prova("14-limite-complessivo-e-cambio", DaSola = true)]
    static async Task LimiteTotale(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync(i => i with { LimiteBytesAlSecondo = MiB });
        var due = new[] { b.NuovoContenuto(2 * MiB), b.NuovoContenuto(2 * MiB) };
        var t = Stopwatch.StartNew();
        var id = new List<Guid>();
        foreach (var c in due) id.Add(await b.AggiungiAsync(s.Pubblica($"/{id.Count}.bin", c).Url, 4));
        for (var i = 0; i < 2; i++) await b.CompletaAsync(id[i], due[i]);
        b.Nota($"due file, 4 MiB in tutto a 1 MiB/s: {t.Elapsed.TotalSeconds:0.0} s");
        Esigi(t.Elapsed.TotalSeconds is > 2.8 and < 7, $"{t.Elapsed.TotalSeconds:0.0} s invece di circa 4");

        await b.Motore.SalvaImpostazioniAsync(b.Motore.Impostazioni with { LimiteBytesAlSecondo = 0 });
        var grande = b.NuovoContenuto(20 * MiB);
        var lento = await b.Motore.AggiungiAsync(b.Chiedi(s.Pubblica("/grande.bin", grande).Url) with { LimiteBytesAlSecondo = MiB / 2 });
        await Task.Delay(1500);
        Esigi(b.Voce(lento).Scaricati < 3 * MiB, $"limite di 0,5 MiB/s ignorato: {MB(b.Voce(lento).Scaricati)} in 1,5 s");
        t.Restart();
        await b.Motore.CambiaLimiteAsync(lento, null);
        await b.CompletaAsync(lento, grande);
        b.Nota($"tolto il limite, il resto dei 20 MiB in {t.Elapsed.TotalSeconds:0.0} s");
        Esigi(t.Elapsed.TotalSeconds < 5, $"tolto il limite servono ancora {t.Elapsed.TotalSeconds:0.0} s");
    }

    [Prova("14-coda")]
    static async Task Coda(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync(i => i with { DownloadContemporanei = 2 });
        var contenuti = Enumerable.Range(0, 6).Select(_ => b.NuovoContenuto(2 * MiB)).ToList();
        var id = new List<Guid>();
        foreach (var c in contenuti) id.Add(await b.AggiungiAsync(s.Pubblica($"/{id.Count}.bin", c, velocita: MiB).Url, 2));
        await Task.Delay(400);
        var inCoda = id.Count(x => b.Voce(x).Stato == StatoDownload.InCoda);
        for (var i = 0; i < id.Count; i++) await b.CompletaAsync(id[i], contenuti[i]);
        b.Nota($"{inCoda} in coda all'inizio, al massimo {b.PiccoAttivi} attivi insieme");
        Esigi(inCoda == 4, $"{inCoda} in coda invece di 4");
        Esigi(b.PiccoAttivi == 2, $"{b.PiccoAttivi} attivi insieme invece di 2");
    }

    [Prova("14-domanda-e-indirizzi-sbagliati")]
    static async Task Domanda(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(3 * MiB);
        var r = s.Pubblica("/x", c);
        r.Edizione = r.Edizione! with { Disposizione = "attachment; filename=\"vero.bin\"" };
        await b.ApriAsync();
        var info = await b.Motore.InterrogaAsync(b.Chiedi(r.Url));
        Esigi(info is { Raggiungibile: true, NomeFile: "vero.bin", Riprendibile: true } && info.Dimensione == c.Dimensione, $"risposta alla domanda: {info}");
        Esigi(r.ByteInviati < 256 * 1024, $"la domanda ha scaricato {r.ByteInviati} byte");
        var spento = b.NuovoServer();
        spento.Spegni();
        foreach (var url in (string[])[s.Base + "/manca", spento.Base + "/x"])
        {
            var no = await b.Motore.InterrogaAsync(b.Chiedi(url));
            Esigi(!no.Raggiungibile && !string.IsNullOrWhiteSpace(no.Messaggio), $"{url}: {no}");
        }
        foreach (var url in (string[])["", "file:///C:/Windows/win.ini", "ftp://127.0.0.1/x", "javascript:alert(1)", "non un indirizzo", "/solo/percorso", @"\\127.0.0.1\c$\x"])
        {
            try { await b.Motore.AggiungiAsync(b.Chiedi(url)); throw new ProvaFallita($"AggiungiAsync accetta \"{url}\""); }
            catch (ArgumentException) { }
        }
        Esigi(b.Motore.Elenco().Count == 0, "la domanda o un indirizzo sbagliato hanno lasciato voci in elenco");
    }

    [Prova("14-impronta-attesa")]
    static async Task Impronta(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync();
        var n = 0;
        foreach (var algoritmo in (HashAlgorithmName[])[HashAlgorithmName.MD5, HashAlgorithmName.SHA1, HashAlgorithmName.SHA256, HashAlgorithmName.SHA512])
        {
            var c = b.NuovoContenuto(MiB + n);
            var testo = Convert.ToHexString(c.Impronta(algoritmo));
            var r = s.Pubblica($"/giusta{n++}.bin", c);
            await b.CompletaAsync(await b.Motore.AggiungiAsync(b.Chiedi(r.Url) with { ImprontaAttesa = n % 2 == 0 ? testo : testo.ToLowerInvariant() }), c, 15);
        }
        var d = b.NuovoContenuto(MiB);
        var sbagliata = await b.Motore.AggiungiAsync(b.Chiedi(s.Pubblica("/sbagliata.bin", d).Url) with { ImprontaAttesa = new string('a', 64) });
        await b.AttendiAsync(() => Definitivo(b.Voce(sbagliata).Stato), 15, "una conclusione");
        var v = b.Voce(sbagliata);
        b.Nota($"impronta sbagliata: {v.Stato} \"{v.Messaggio}\"");
        Esigi(v.Stato == StatoDownload.Errore, $"impronta sbagliata ma stato {v.Stato}");
        Esigi(!File.Exists(v.PercorsoFinale), "impronta sbagliata ma il file ha gia' il nome definitivo");
        Esigi(File.Exists(Parziale(v)), "impronta sbagliata: il parziale e' stato buttato (regola 1)");
    }

    [Prova("14-file-vuoto-e-da-un-byte")]
    static async Task Piccoli(Banco b)
    {
        var s = b.NuovoServer();
        await b.ApriAsync();
        // Su un file vuoto Range da' 416; molti server rispondono invece 200 con lunghezza 0.
        var vuoto = b.NuovoContenuto(0);
        await b.CompletaAsync(await b.AggiungiAsync(s.Pubblica("/vuoto416.bin", vuoto).Url), vuoto, 15);
        var senza = s.Pubblica("/vuoto200.bin", vuoto);
        senza.AccettaRange = false;
        await b.CompletaAsync(await b.AggiungiAsync(senza.Url), vuoto, 15);
        foreach (var n in (long[])[1, 2, 7, 65_535, 65_536, 65_537])
        {
            var c = b.NuovoContenuto(n);
            await b.CompletaAsync(await b.AggiungiAsync(s.Pubblica($"/da{n}.bin", c).Url, 16), c, 15);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string nome, out uint alta);

    /// <summary>File da 9 GiB di cui si scaricano solo pochi MiB: meta' delle connessioni lavora oltre i 4 GiB, su un parziale sparse.</summary>
    [Prova("14-posizioni-oltre-4-gib")]
    static async Task Oltre4(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(9 * 1024 * MiB + 12345);
        var r = s.Pubblica("/enorme.bin", c, velocita: MiB);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 8 * MiB, c);
        var oltre = Presenti(ferma).Where(p => p.Da > uint.MaxValue).Sum(p => p.A - p.Da);
        Esigi(oltre > MiB, $"solo {oltre} byte oltre i 4 GiB: prova non significativa");
        var bassa = GetCompressedFileSizeW(Parziale(ferma), out var alta);
        var occupati = ((long)alta << 32) | bassa;
        Esigi(occupati < 200 * MiB, $"il parziale occupa {MB(occupati)}: non e' sparse");

        await b.ChiudiAsync();
        await b.ApriAsync();
        Esigi(b.Voce(ferma.Id).Scaricati == ferma.Scaricati, "dopo il riavvio i byte presenti cambiano");
        var momento = s.Adesso;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.AttendiByteAsync(ferma.Id, ferma.Scaricati + 8 * MiB);
        await b.Motore.PausaAsync(ferma.Id);
        var dopo = b.Voce(ferma.Id);
        VerificaParziale(dopo, c);
        b.ControllaRipresa(r, momento, ferma, c);
        b.Nota($"{MB(oltre)} controllati oltre i 4 GiB, parziale di {MB(occupati)} su disco");
        await b.Motore.RimuoviAsync(ferma.Id, false);
        Esigi(!File.Exists(Parziale(ferma)), "RimuoviAsync lascia il parziale di un download incompleto");
    }

    [Prova("14-file-intero-oltre-4-gib", DaSola = true, Secondi = 400)]
    static async Task Oltre4Intero(Banco b)
    {
        const long dimensione = (4L << 30) + 5 * MiB + 1;
        if (!Programma.Grandi) { b.Nota("saltata: richiede --grandi (scrive 4 GiB su disco)"); return; }
        Esigi(new DriveInfo(Path.GetPathRoot(b.Radice)!).AvailableFreeSpace > 2 * dimensione, "spazio libero insufficiente");
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(dimensione);
        var r = s.Pubblica("/enorme.bin", c);
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 16), c, 380);
        b.Nota($"{MB(dimensione)} scaricati e verificati in {t.Elapsed.TotalSeconds:0} s");
    }

    // ---------- 15. importazione di un parziale altrui ----------

    private static async Task ImportaAsync(Banco b, Action<byte[]> rovina, double quota = 0.6, long inPiu = 0, bool range = true, long buoniMinimi = 0)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(24 * MiB + 55);
        var r = s.Pubblica("/archivio.zip", c, velocita: 8 * MiB);
        r.AccettaRange = range;
        var parziale = c.Byte()[..(int)(c.Dimensione * quota)];
        rovina(parziale);
        if (inPiu > 0) parziale = [.. parziale, .. b.NuovoContenuto(inPiu).Byte()];
        // Fuori da Cartella: l'utente lo ha dove l'altro programma lo ha lasciato.
        var originale = Path.Combine(Directory.CreateDirectory(Path.Combine(b.Radice, "libera")).FullName, "archivio.zip.crdownload");
        File.WriteAllBytes(originale, parziale);
        var prima = Convert.ToHexString(SHA256.HashData(parziale));
        await b.ApriAsync();
        var id = await b.Motore.ImportaParzialeAsync(originale, b.Chiedi(r.Url));
        var v = await b.CompletaAsync(id, c);
        var ora = File.Exists(originale) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(originale))) : "assente";
        Esigi(ora == prima, "il parziale originale e' stato modificato o cancellato");
        b.Nota($"importati {MB(parziale.Length)} di {MB(c.Dimensione)}, inviati dal server {MB(r.ByteInviati)}");
        if (buoniMinimi > 0) Esigi(r.ByteInviati <= c.Dimensione - buoniMinimi, $"inviati {r.ByteInviati} byte: i blocchi buoni ({MB(buoniMinimi)} almeno) non sono stati riusati");
    }

    [Prova("15-importa-intatto")]
    static Task ImportaIntatto(Banco b) => ImportaAsync(b, _ => { }, buoniMinimi: 8 * MiB);

    [Prova("15-importa-con-buchi-a-zero")]
    static Task ImportaBuchi(Banco b) => ImportaAsync(b, p =>
    {
        p.AsSpan(3_000_001, 2_000_003).Clear();   // buco grande non allineato
        p.AsSpan(7_340_032, 4096).Clear();        // una sola pagina
        p.AsSpan(p.Length - 700_000).Clear();     // coda preallocata e mai scritta
    }, buoniMinimi: 4 * MiB);

    [Prova("15-importa-con-blocchi-rovinati")]
    static Task ImportaRovinati(Banco b) => ImportaAsync(b, p =>
    {
        b.Caso.NextBytes(p.AsSpan(2_500_000, 3_000_000));
        b.Caso.NextBytes(p.AsSpan(10_000_000, 1_000_000));
    });

    /// <summary>"Zone a zero o diverse vengono riscaricate": vale anche per un buco piccolo che non copre una pagina intera.</summary>
    [Prova("15-importa-buco-piccolo")]
    static Task ImportaBucoPiccolo(Banco b) => ImportaAsync(b, p => p.AsSpan(9_500_100, 5000).Clear());

    /// <summary>
    /// Limite deciso nel contratto: 4 KB rovinati in mezzo a un blocco possono sfuggire ai campioni, perche' controllare tutto
    /// equivale a riscaricare. Ma allora l'utente deve saperlo: un file rovinato non puo' risultare Completato senza avviso.
    /// </summary>
    [Prova("15-importa-rovina-piccola-mai-in-silenzio")]
    static async Task ImportaPiccola(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(24 * MiB + 55);
        var r = s.Pubblica("/archivio.zip", c);
        var parziale = c.Byte()[..(int)(14 * MiB)];
        foreach (var da in (int[])[1_500_000, 4_700_000, 8_300_000, 11_900_000]) b.Caso.NextBytes(parziale.AsSpan(da, 4096));
        var originale = Path.Combine(Directory.CreateDirectory(Path.Combine(b.Radice, "libera")).FullName, "archivio.zip.crdownload");
        File.WriteAllBytes(originale, parziale);
        await b.ApriAsync();
        var id = await b.Motore.ImportaParzialeAsync(originale, b.Chiedi(r.Url));
        await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 30, "una conclusione");
        var v = b.Voce(id);
        b.Nota($"{v.Stato} \"{v.Messaggio}\", file {(c.Confronta(v.PercorsoFinale) is null ? "giusto" : "rovinato")}");
        Esigi(v.Messaggio?.Contains("campioni") == true, "importazione non verificata per intero ma nessun avviso");
        // L'avviso deve restare anche dopo un riavvio: l'utente potrebbe guardare il giorno dopo.
        await b.ChiudiAsync();
        await b.ApriAsync();
        Esigi(b.Voce(id).Messaggio?.Contains("campioni") == true, "l'avviso sparisce dopo un riavvio");
    }

    /// <summary>Con l'impronta attesa un'importazione rovinata non deve mai risultare Completata.</summary>
    [Prova("15-importa-rovina-con-impronta")]
    static async Task ImportaImpronta(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(24 * MiB + 55);
        var r = s.Pubblica("/archivio.zip", c);
        var parziale = c.Byte()[..(int)(14 * MiB)];
        b.Caso.NextBytes(parziale.AsSpan(4_700_000, 4096));
        var originale = Path.Combine(Directory.CreateDirectory(Path.Combine(b.Radice, "libera")).FullName, "archivio.zip.crdownload");
        File.WriteAllBytes(originale, parziale);
        await b.ApriAsync();
        var id = await b.Motore.ImportaParzialeAsync(originale, b.Chiedi(r.Url) with { ImprontaAttesa = c.Sha256 });
        await b.AttendiAsync(() => Definitivo(b.Voce(id).Stato), 30, "una conclusione");
        var v = b.Voce(id);
        b.Nota($"{v.Stato} \"{v.Messaggio}\"");
        if (v.Stato == StatoDownload.Completato) VerificaFinito(v, c);
        else Esigi(!File.Exists(v.PercorsoFinale), "impronta sbagliata ma il file ha il nome definitivo");
    }

    [Prova("15-importa-piu-lungo-del-file")]
    static Task ImportaLungo(Banco b) => ImportaAsync(b, _ => { }, quota: 1, inPiu: 500_000);

    /// <summary>Senza Range non si puo' riscontrare nulla: rifiutare con una spiegazione va bene, accettare alla cieca no.</summary>
    [Prova("15-importa-da-server-senza-range")]
    static async Task ImportaSenzaRange(Banco b)
    {
        try { await ImportaAsync(b, p => p.AsSpan(1_000_000, 500_000).Clear(), range: false); }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException)
        {
            b.Nota($"rifiutata: \"{e.Message}\"");
            Esigi(Directory.GetFiles(Path.Combine(b.Radice, "libera")).Length == 1, "importazione rifiutata ma l'originale e' sparito");
            Esigi(Directory.GetFiles(b.Cartella).Length == 0 && b.Motore.Elenco().Count == 0, "importazione rifiutata ma restano file o voci");
        }
    }
}
