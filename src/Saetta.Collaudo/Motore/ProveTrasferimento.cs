using System.Diagnostics;
using Saetta.Contratti;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Punti 1, 2 e 3: parallelismo, pausa e ripresa, uccisione del processo, rete che cade.</summary>
static class ProveTrasferimento
{
    private const long MiB = 1 << 20;

    // ---------- 1. parallelo ----------

    [Prova("01-parallelo-simultanee", DaSola = true)]
    static async Task Simultanee(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB + 12345);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var v = await b.CompletaAsync(await b.AggiungiAsync(r.Url, 8), c);
        var tcp = r.Richieste.Where(q => q.CorpoDelFile && q.LunghezzaPrevista > 1).Select(q => q.Connessione).Distinct().Count();
        b.Nota($"picco {r.PiccoDati} risposte insieme su {tcp} connessioni TCP, {r.Richieste.Count} richieste, inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(r.PiccoDati >= 7, $"solo {r.PiccoDati} connessioni davvero insieme su 8 richieste");
        Esigi(r.PiccoDati <= 9, $"{r.PiccoDati} connessioni insieme: piu' delle 8 chieste");
        Esigi(tcp >= 7, $"solo {tcp} connessioni TCP distinte");
        Esigi(r.ByteInviati < c.Dimensione * 1.1, $"inviati {r.ByteInviati} byte per un file di {c.Dimensione}");
        Esigi(v.Riprendibile == true, "Riprendibile non e' true con un server che accetta Range");
        Esigi(s.Richieste.All(q => q.Versione == "HTTP/1.1"), "una richiesta non e' HTTP/1.1");
        Esigi(s.Richieste.All(q => q["Accept-Encoding"] is "identity"), "Accept-Encoding non e' identity (regola 10)");
        Esigi(File.Exists(v.PercorsoFinale + ":Zone.Identifier"), "manca Zone.Identifier (regola 13)");
        var zona = File.ReadAllText(v.PercorsoFinale + ":Zone.Identifier");
        Esigi(zona.Contains("ZoneId=3") && !zona.Contains("http", StringComparison.OrdinalIgnoreCase), $"Zone.Identifier sbagliato: {zona}");
    }

    [Prova("01-parallelo-piu-veloce", DaSola = true)]
    static async Task PiuVeloce(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        async Task<double> Misura(int connessioni)
        {
            var t = Stopwatch.StartNew();
            await b.CompletaAsync(await b.AggiungiAsync(r.Url, connessioni), c);
            return t.Elapsed.TotalSeconds;
        }
        var una = await Misura(1);
        var picco = r.PiccoDati;
        var otto = await Misura(8);
        b.Nota($"1 connessione {una:0.0} s, 8 connessioni {otto:0.0} s");
        Esigi(picco == 1, $"con Connessioni=1 il server ne ha viste {picco}");
        Esigi(otto < una / 3, $"8 connessioni in {otto:0.0} s contro {una:0.0} s di una sola");
    }

    [Prova("01-parallelo-256", DaSola = true, Secondi = 90)]
    static async Task Massimo(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(300 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB / 4);
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, Impostazioni.ConnessioniMassime), c, 80);
        b.Nota($"picco {r.PiccoDati} connessioni, {t.Elapsed.TotalSeconds:0.0} s per 300 MiB (una sola: 1200 s)");
        Esigi(r.PiccoDati is >= 200 and <= 257, $"picco {r.PiccoDati} con 256 connessioni chieste");
    }

    /// <summary>Regola 9: chi ha finito aiuta la connessione lenta.</summary>
    [Prova("01-parallelo-segmenti-dinamici", DaSola = true)]
    static async Task Dinamici(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(64 * MiB);
        var r = s.Pubblica("/file.bin", c);
        // Lenta solo la prima connessione che porta dati: da sola terrebbe il suo quarto per 40 s.
        var lente = 0;
        r.Modifica = (_, p) => p.Velocita = p.Lunghezza > 1 && Interlocked.Increment(ref lente) == 1 ? 400 * 1024 : 16 * MiB;
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 4), c);
        b.Nota($"{t.Elapsed.TotalSeconds:0.0} s con una connessione lentissima, inviati {MB(r.ByteInviati)}");
        Esigi(t.Elapsed.TotalSeconds < 20, $"{t.Elapsed.TotalSeconds:0.0} s: la connessione lenta non viene aiutata");
        Esigi(r.ByteInviati < c.Dimensione * 1.15, $"inviati {r.ByteInviati} byte per {c.Dimensione}: i segmenti si sovrappongono");
    }

    [Prova("01-eventi-al-massimo-4-al-secondo")]
    static async Task Eventi(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(6 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB / 2);
        await b.ApriAsync();
        var momenti = new List<double>();
        b.Motore.Cambiato += v => { if (v.Stato == StatoDownload.InCorso) lock (momenti) momenti.Add(b.Orologio.Elapsed.TotalSeconds); };
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 4), c);
        lock (momenti)
        {
            Esigi(momenti.Count > 0, "nessun evento Cambiato durante il trasferimento");
            var durata = momenti[^1] - momenti[0];
            b.Nota($"{momenti.Count} eventi InCorso in {durata:0.0} s");
            Esigi(momenti.Count >= durata, $"solo {momenti.Count} eventi in {durata:0.0} s: l'interfaccia sembrerebbe ferma");
            Esigi(momenti.Count <= durata * 4 + 4, $"{momenti.Count} eventi in {durata:0.0} s: piu' di 4 al secondo");
        }
    }

    // ---------- 2. pausa, ripresa, crash ----------

    [Prova("02-pausa-e-ripresa")]
    static async Task PausaERipresa(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB + 777);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 5 * MiB, c);
        await Task.Delay(300);
        var inviati = r.ByteInviati;
        await Task.Delay(700);
        Esigi(r.ByteInviati == inviati, "in pausa il server continua a inviare");
        Esigi(b.Voce(ferma.Id).Scaricati == ferma.Scaricati, "in pausa i byte presenti cambiano");

        var momento = s.Adesso;
        await b.Motore.AvviaAsync(ferma.Id);
        await b.CompletaAsync(ferma.Id, c);
        b.ControllaRipresa(r, momento, ferma, c);
        var senza = r.Richieste.FirstOrDefault(q => q.Quando >= momento && q.LunghezzaPrevista > 1 && q.IfRange != r.Edizione!.ETag);
        Esigi(senza is null, $"dopo la ripresa manca If-Range con l'ETag forte (regola 4): {senza}, If-Range {senza?.IfRange ?? "assente"}");
    }

    [Prova("02-pausa-ripetuta")]
    static async Task PausaRipetuta(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(20 * MiB + 1);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        var pause = 0;
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(b.Caso.Next(0, 350));
            await b.Motore.PausaAsync(id);
            var v = b.Voce(id);
            if (v.Stato == StatoDownload.Completato) break;
            Esigi(v.Stato == StatoDownload.InPausa, $"dopo PausaAsync lo stato e' {v.Stato}");
            if (v.Scaricati > 0) VerificaParziale(v, c);
            pause++;
            await b.Motore.AvviaAsync(id);
        }
        await b.CompletaAsync(id, c);
        b.Nota($"{pause} pause, inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(r.ByteInviati < c.Dimensione + pause * MiB, $"inviati {r.ByteInviati} byte per {c.Dimensione} con {pause} pause");
    }

    [Prova("02-comandi-a-raffica")]
    static async Task Raffica(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        // "Tutti i metodi sono sicuri da qualunque thread".
        await Task.WhenAll(Enumerable.Range(0, 6).Select(n => Task.Run(async () =>
        {
            for (var i = 0; i < 12; i++) { if ((i + n) % 2 == 0) await b.Motore.PausaAsync(id); else await b.Motore.AvviaAsync(id); }
        })));
        await b.Motore.AvviaAsync(id);
        await b.CompletaAsync(id, c);
        b.Nota($"72 comandi insieme, picco {r.PiccoDati} connessioni, inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(Directory.GetFiles(b.Cartella).Length == 1, "sono rimasti file in piu': " + string.Join(", ", Directory.GetFiles(b.Cartella).Select(Path.GetFileName)));
    }

    [Prova("02-rimuovi-durante")]
    static async Task Rimuovi(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var rimossi = new List<Guid>();
        b.Motore.Rimosso += x => { lock (rimossi) rimossi.Add(x); };
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 2 * MiB);
        await b.Motore.RimuoviAsync(id, eliminaFile: false);
        var prima = s.Richieste.Count;
        await Task.Delay(1000);
        Esigi(b.Motore.Trova(id) is null && Directory.GetFiles(b.Cartella).Length == 0, "RimuoviAsync lascia la voce o il parziale");
        Esigi(s.Richieste.Count == prima, "un download rimosso continua a fare richieste");
        lock (rimossi) Esigi(rimossi.SequenceEqual([id]), "evento Rimosso mancante o ripetuto");
        await b.ChiudiAsync();
        await b.ApriAsync();
        Esigi(b.Motore.Elenco().Count == 0, "il download rimosso ricompare dopo il riavvio");

        // Un file finito resta, se l'utente non chiede di eliminarlo.
        var v = await b.CompletaAsync(await b.AggiungiAsync(s.Pubblica("/finito.bin", c).Url), c);
        await b.Motore.RimuoviAsync(v.Id, eliminaFile: false);
        Esigi(c.Confronta(v.PercorsoFinale) is null, "RimuoviAsync(eliminaFile: false) ha toccato il file finito");
    }

    [Prova("02-chiusura-ordinata")]
    static async Task ChiusuraOrdinata(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB + 5);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 6 * MiB);
        await b.ChiudiAsync();
        var prima = s.Richieste.Count;
        await Task.Delay(300);
        Esigi(s.Richieste.Count == prima, "dopo DisposeAsync il motore fa ancora richieste");

        // Il server trattiene le risposte finche' non si e' letto che cosa e' stato ricaricato.
        r.Modifica = (_, p) => p.Ritardo = TimeSpan.FromSeconds(0.7);
        var momento = s.Adesso;
        await b.ApriAsync();
        var ripresa = b.Voce(id);
        r.Modifica = null;
        Esigi(ripresa.Scaricati >= 6 * MiB, $"dopo la chiusura ordinata restano {ripresa.Scaricati} byte su almeno {6 * MiB}");
        await b.CompletaAsync(id, c); // riparte da solo, senza AvviaAsync
        b.ControllaRipresa(r, momento, ripresa, c);
    }

    [Prova("02-pausa-sopravvive-alla-chiusura")]
    static async Task PausaDopoChiusura(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var ferma = await b.FinoAPausaAsync(b.Chiedi(r.Url), 3 * MiB, c);
        await b.ChiudiAsync();
        var prima = s.Richieste.Count;
        await b.ApriAsync();
        await Task.Delay(800);
        var v = b.Voce(ferma.Id);
        Esigi(v.Stato == StatoDownload.InPausa, $"era in pausa, dopo la riapertura e' {v.Stato}");
        Esigi(v.Scaricati == ferma.Scaricati, $"in pausa c'erano {ferma.Scaricati} byte, dopo la riapertura {v.Scaricati}");
        Esigi(s.Richieste.Count == prima, "un download in pausa ha fatto richieste");
        VerificaParziale(v, c);
        var momento = s.Adesso;
        await b.Motore.AvviaAsync(v.Id);
        await b.CompletaAsync(v.Id, c);
        b.ControllaRipresa(r, momento, ferma, c);
    }

    /// <summary>"Al ritorno i dati e lo stato sono al sicuro su disco": quindi uccidere subito dopo non toglie nulla.</summary>
    [Prova("02-pausa-poi-ucciso")]
    static async Task PausaPoiUcciso(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(10 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        var figlio = new Figlio(b, b.Dati, b.Cartella, r.Url, 6, tempiVeri: true);
        await b.AttendiAsync(() => r.ByteInviati > 3 * MiB || figlio.Finito, 30, $"3 MiB inviati al figlio ({figlio.Ultime})");
        figlio.Comanda("pausa");
        var riga = await figlio.AttendiRigaAsync("PAUSATO", 15);
        figlio.Uccidi();
        var dichiarati = long.Parse(riga[8..]);

        await b.ApriAsync();
        var v = b.Motore.Elenco().Single();
        b.Nota($"dichiarati alla pausa {dichiarati}, ritrovati {v.Scaricati}");
        Esigi(v.Stato == StatoDownload.InPausa, $"era in pausa, ora e' {v.Stato}");
        Esigi(v.Scaricati == dichiarati, $"alla pausa {dichiarati} byte, dopo l'uccisione {v.Scaricati}");
        VerificaParziale(v, c);
        await b.Motore.AvviaAsync(v.Id);
        await b.CompletaAsync(v.Id, c);
    }

    /// <summary>Con i tempi veri dell'app: lo stato si salva ogni 2 s, quindi un'uccisione costa al massimo circa 2,5 s di traffico.</summary>
    [Prova("02-processo-ucciso", Secondi = 90)]
    static Task Ucciso(Banco b) => UccidiPiuVolte(b, volte: 4, minimo: 1500, massimo: 3500, tempiVeri: true, sogliaSecondi: 2.5);

    [Prova("02-processo-ucciso-spesso", Secondi = 90)]
    static Task UccisoSpesso(Banco b) => UccidiPiuVolte(b, volte: 12, minimo: 0, massimo: 700, tempiVeri: false, sogliaSecondi: 0.75);

    private static async Task UccidiPiuVolte(Banco b, int volte, int minimo, int massimo, bool tempiVeri, double sogliaSecondi)
    {
        const long velocita = MiB / 2;
        const int connessioni = 8;
        var s = b.NuovoServer();
        var c = b.NuovoContenuto((tempiVeri ? 48 : 24) * MiB + 321);
        var r = s.Pubblica("/file.bin", c, velocita);
        var attese = new List<int>();
        for (var i = 0; i < volte; i++)
        {
            var prima = r.ByteInviati;
            var f = new Figlio(b, b.Dati, b.Cartella, r.Url, connessioni, tempiVeri);
            await b.AttendiAsync(() => r.ByteInviati > prima + 1000 || f.Finito, 30, $"primi byte al figlio {i} ({f.Ultime})");
            Esigi(!f.Finito, $"il figlio {i} e' finito da solo: {f.Ultime}");
            attese.Add(b.Caso.Next(minimo, massimo));
            await Task.Delay(attese[^1]);
            f.Uccidi();
        }
        var ultimo = new Figlio(b, b.Dati, b.Cartella, r.Url, connessioni, tempiVeri);
        var codice = await ultimo.FinisciAsync(50);
        Esigi(codice == 0, $"il figlio finale esce con {codice}: {ultimo.Ultime}");
        var file = Directory.GetFiles(b.Cartella);
        Esigi(file.Length == 1 && Path.GetFileName(file[0]) == "file.bin", "file nella cartella: " + string.Join(", ", file.Select(Path.GetFileName)));
        var differenza = c.Confronta(file[0]);
        Esigi(differenza is null, $"FILE ROVINATO dopo {volte} uccisioni: {differenza}");

        var persi = r.ByteInviati - c.Dimensione;
        var soglia = (long)(volte * sogliaSecondi * velocita * connessioni);
        b.Nota($"{volte} uccisioni (ms {string.Join(", ", attese)}): riscaricati {MB(persi)}, cioe' {MB(persi / volte)} per volta; soglia {MB(soglia)}");
        Esigi(persi <= soglia, $"riscaricati {persi} byte, soglia {soglia}");
    }

    /// <summary>Il momento peggiore: tra l'ultimo byte, la rinomina e il salvataggio dello stato.</summary>
    [Prova("02-processo-ucciso-alla-fine", Secondi = 90)]
    static async Task UccisoAllaFine(Banco b)
    {
        var s = b.NuovoServer();
        var esiti = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var c = b.NuovoContenuto(3 * MiB + i);
            var r = s.Pubblica($"/fine{i}.bin", c);
            var dati = Path.Combine(b.Dati, i.ToString());
            var cartella = Path.Combine(b.Cartella, i.ToString());
            Directory.CreateDirectory(dati);
            Directory.CreateDirectory(cartella);
            var f = new Figlio(b, dati, cartella, r.Url, 4);
            // Una volta su due appena il figlio annuncia la verifica, altrimenti a caso.
            if (i % 2 == 0) await b.AttendiAsync(() => f.Finito || f.Righe.Any(x => x.StartsWith("Verifica", StringComparison.Ordinal) || x.StartsWith("Completato", StringComparison.Ordinal)), 30, $"annuncio della fine ({f.Ultime})");
            else
            {
                await b.AttendiAsync(() => r.ByteInviati >= c.Dimensione || f.Finito, 30, $"tutti i byte inviati ({f.Ultime})");
                await Task.Delay(b.Caso.Next(0, 60));
            }
            f.Uccidi();
            var inviati = r.ByteInviati;

            await b.ApriAsync(dati: dati);
            var elenco = b.Motore.Elenco();
            Esigi(elenco.Count == 1, $"giro {i}: elenco con {elenco.Count} voci");
            await b.CompletaAsync(elenco[0].Id, c, 20);
            await b.ChiudiAsync();
            var file = Directory.GetFiles(cartella);
            Esigi(file.Length == 1, $"giro {i}: nella cartella ci sono {string.Join(", ", file.Select(Path.GetFileName))}");
            esiti.Add($"{(r.ByteInviati - inviati) / 1024}");
        }
        b.Nota($"KiB richiesti di nuovo dopo ogni uccisione: {string.Join(", ", esiti)} (file da 3072)");
    }

    // ---------- 3. rete che cade ----------

    [Prova("03-connessioni-tagliate-a-caso")]
    static async Task Tagliate(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(12 * MiB + 99);
        var r = s.Pubblica("/file.bin", c, velocita: 4 * MiB);
        var caso = new Random(b.Caso.Next());
        var tagli = 0;
        r.Modifica = (_, p) =>
        {
            if (p.File is null || p.Lunghezza <= 1) return;
            lock (caso)
            {
                if (caso.Next(10) == 0) return;
                p.TagliaDopo = caso.Next(0, 900_000);
                p.Brusco = caso.Next(2) == 0;
                if (p.TagliaDopo < p.Lunghezza) tagli++;
            }
        };
        await b.ApriAsync();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 6), c, 55);
        b.Nota($"{tagli} tagli, inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}, {r.Richieste.Count} richieste");
        Esigi(tagli > 5, "il server non ha tagliato abbastanza: prova non significativa");
        Esigi(r.ByteInviati < c.Dimensione * 1.25, $"inviati {r.ByteInviati} byte per {c.Dimensione}: dopo un taglio si perdono byte");
    }

    [Prova("03-connessione-muta")]
    static async Task Muta(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: 2 * MiB);
        var mute = 0;
        r.Modifica = (_, p) => { if (p.File is not null && p.Lunghezza > 1 && Interlocked.Increment(ref mute) == 2) p.MutaDopo = 300_000; };
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 4), c);
        b.Nota($"{t.Elapsed.TotalSeconds:0.0} s (silenzio massimo {b.Opzioni.AttesaLettura.TotalSeconds:0.0} s), inviati {MB(r.ByteInviati)}");
        Esigi(r.ByteInviati < c.Dimensione + MiB, $"inviati {r.ByteInviati} byte per {c.Dimensione}");
    }

    [Prova("03-tutte-mute")]
    static async Task TutteMute(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(8 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: 2 * MiB);
        r.Modifica = (_, p) => { if (p.Lunghezza > 1) p.MutaDopo = 500_000; };
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url, 4);
        await b.AttendiByteAsync(id, 1_800_000);
        await Task.Delay(2500);
        r.Modifica = null;
        await b.CompletaAsync(id, c);
        b.Nota($"inviati {MB(r.ByteInviati)} per {MB(c.Dimensione)}");
        Esigi(r.ByteInviati < c.Dimensione + MiB, $"inviati {r.ByteInviati} byte per {c.Dimensione}");
    }

    [Prova("03-muta-prima-della-risposta")]
    static async Task MutaSubito(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(2 * MiB);
        var r = s.Pubblica("/file.bin", c);
        var viste = 0;
        r.Modifica = (_, p) => p.MaiRispondere = Interlocked.Increment(ref viste) <= 2;
        await b.ApriAsync();
        var t = Stopwatch.StartNew();
        await b.CompletaAsync(await b.AggiungiAsync(r.Url, 4), c);
        b.Nota($"{t.Elapsed.TotalSeconds:0.0} s con le prime due richieste senza risposta");
    }

    [Prova("03-server-spento-e-riacceso")]
    static async Task SpentoRiacceso(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(16 * MiB);
        var r = s.Pubblica("/file.bin", c, velocita: MiB);
        await b.ApriAsync();
        var id = await b.AggiungiAsync(r.Url);
        await b.AttendiByteAsync(id, 5 * MiB);
        s.Spegni();
        await b.AttendiStatoAsync(id, 25, StatoDownload.InAttesa);
        var fermo = b.Voce(id);
        Esigi(fermo.Scaricati >= 5 * MiB, $"spento il server restano {fermo.Scaricati} byte");
        Esigi(!string.IsNullOrWhiteSpace(fermo.Messaggio), "in InAttesa manca una spiegazione per l'utente");
        await Task.Delay(2500);
        Esigi(b.Voce(id).Stato is StatoDownload.InAttesa or StatoDownload.Connessione, $"con il server spento lo stato e' {b.Voce(id).Stato}");
        var momento = s.Adesso;
        s.Riaccendi();
        await b.CompletaAsync(id, c, 50);
        b.ControllaRipresa(r, momento, fermo, c);
    }
}
