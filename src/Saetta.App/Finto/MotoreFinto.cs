#if FINTO
using System.Collections.Concurrent;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Motore dimostrativo: nessuna rete, nessun file. Serve a disegnare e provare l'interfaccia.</summary>
public sealed class MotoreFinto : IMotore
{
    private const long MB = 1024 * 1024, GB = 1024 * MB;
    private readonly ConcurrentDictionary<Guid, Finto> _voci = new();
    private readonly Timer _orologio;
    private readonly Random _caso = new(7);
    private readonly Lock _blocco = new();

    public event Action<VoceDownload>? Cambiato;
    public event Action<Guid>? Rimosso;
    public Impostazioni Impostazioni { get; private set; } = new() { CartellaPredefinita = @"D:\Download" };
    /// <summary>Chiamate ricevute, per le prove.</summary>
    public ConcurrentQueue<string> Chiamate { get; } = new();
    public RichiestaDownload? UltimaRichiesta { get; private set; }

    private sealed class Finto
    {
        public required VoceDownload Voce;
        public double Passo;
        public List<(long Inizio, long Fine, long Fatti, bool Attivo)> Pezzi = [];
    }

    public MotoreFinto(int tanti = 0)
    {
        if (tanti > 0)
            for (var i = 0; i < tanti; i++)
                Crea($"archivio-{i + 1:000}.zip", 900 * MB + i * 7 * MB, 0.05 + 0.6 * i / tanti, StatoDownload.InCorso, "archivio.example", 1.5 * MB, 8, minuti: tanti - i);
        else Dimostrazione();
        _orologio = new Timer(_ => Avanza(), null, 250, 250);
    }

    private void Dimostrazione()
    {
        const string link = "https://{0}/pub/";
        Crea("foto-vacanze-2019.tar.gz", 1_840 * MB, 1, StatoDownload.Completato, "archivio.example", minuti: 900);
        Crea("manuale-lavastoviglie.pdf", 6 * MB + 240_000, 1, StatoDownload.Completato, "assistenza.example", minuti: 700);
        Crea("driver-stampante-4.12.exe", 118 * MB, 1, StatoDownload.Completato, "driver.example", minuti: 640);
        Crea("lezione-07-termodinamica.mp4", 734 * MB, 0.41, StatoDownload.Errore, "corsi.example", minuti: 500, messaggio: "Spazio insufficiente: servono ancora 1,5 GB, liberi 440 MB. I byte già scaricati sono al sicuro.");
        Crea("mappa-sentieri-alpi.zip", 412 * MB, 0.77, StatoDownload.FileCambiato, "mappe.example", minuti: 320, messaggio: "Il file sul server è cambiato da quando il download è iniziato.");
        Crea("concerto-2024-master.flac", (long)(1.62 * GB), 0.63, StatoDownload.LinkScaduto, "cdn.musica.example", minuti: 210, messaggio: "Il server rifiuta il link (403): è scaduto o serve accedere.", pagina: "https://musica.example/concerti/2024");
        Crea("backup-sito-dicembre.7z", 3_310 * MB, 0.28, StatoDownload.InPausa, "backup.example", minuti: 180);
        Crea("modello-3d-lampada.step", null, 0, StatoDownload.InCorso, "officina.example", 640 * 1024, 1, minuti: 60, scaricati: 23 * MB, riprendibile: false);
        Crea("raccolta-font-libera.zip", 96 * MB, 0, StatoDownload.InCoda, "caratteri.example", minuti: 44);
        Crea("atlante-stellare.fits", 2_250 * MB, 0.12, StatoDownload.InAttesa, "osservatorio.example", minuti: 41, messaggio: "Il server non risponde. Riprovo tra 20 s.");
        Crea("dataset-meteo-2025.parquet", (long)(2.4 * GB), 1, StatoDownload.Verifica, "dati.example", minuti: 38);
        Crea("editor-video-9.1-setup.exe", 486 * MB, 0, StatoDownload.Connessione, "software.example", minuti: 9);
        Crea("documentario-oceani-4k.mkv", (long)(7.8 * GB), 0.34, StatoDownload.InCorso, "video.example", 11.6 * MB, 16, minuti: 6);
        var iso = Crea("linux-desktop-26.04-amd64.iso", (long)(5.12 * GB), 0.62, StatoDownload.InCorso, "releases.example", 31.4 * MB, 16, minuti: 2);
        iso.Voce = iso.Voce with
        {
            Fonti =
            [
                new FonteVisibile { Url = string.Format(link, "releases.example") + iso.Voce.NomeFile, Principale = true, Stato = StatoFonte.Pronta },
                new FonteVisibile { Url = string.Format(link, "mirror.universita.example") + iso.Voce.NomeFile, Stato = StatoFonte.Pronta },
                new FonteVisibile { Url = string.Format(link, "ftp.nord.example") + iso.Voce.NomeFile, Trovata = true, Stato = StatoFonte.FileDiverso, Messaggio = "La dimensione del file è diversa." },
            ],
        };
        Ripartisci(iso);
    }

    private Finto Crea(string nome, long? dimensione, double quota, StatoDownload stato, string host, double velocita = 0, int connessioni = 0, int minuti = 0,
        string? messaggio = null, string? pagina = null, long scaricati = 0, bool? riprendibile = true)
    {
        var url = $"https://{host}/pub/{nome}";
        var f = new Finto
        {
            Passo = velocita / 4,
            Voce = new VoceDownload
            {
                Id = Guid.NewGuid(), Url = url, NomeFile = nome, Cartella = @"D:\Download", Dimensione = dimensione, Stato = stato, Messaggio = messaggio, PaginaOrigine = pagina,
                Velocita = velocita, ConnessioniAttive = connessioni, ConnessioniRichieste = 16, CreatoIl = DateTimeOffset.Now.AddMinutes(-minuti), Scaricati = scaricati,
                CompletatoIl = stato == StatoDownload.Completato ? DateTimeOffset.Now.AddMinutes(-minuti + 5) : null,
                Riprendibile = stato is StatoDownload.InCoda or StatoDownload.Connessione ? null : riprendibile,
                Fonti = [new FonteVisibile { Url = url, Principale = true, Stato = stato is StatoDownload.InCoda or StatoDownload.Connessione ? StatoFonte.DaVerificare : stato is StatoDownload.LinkScaduto or StatoDownload.InAttesa ? StatoFonte.NonDisponibile : StatoFonte.Pronta }],
            },
        };
        if (dimensione is { } d && quota > 0)
        {
            var quanti = Math.Max(connessioni, 9);
            for (var i = 0; i < quanti; i++)
            {
                long inizio = d / quanti * i, fine = i == quanti - 1 ? d : d / quanti * (i + 1);
                var mia = quota >= 1 ? 1 : Math.Clamp(quota + (_caso.NextDouble() - 0.5) * 0.7, 0.03, i % 5 == 2 ? 1 : 0.97);
                f.Pezzi.Add((inizio, fine, (long)((fine - inizio) * mia), connessioni > 0 && mia < 1));
            }
        }
        Fotografa(f);
        _voci[f.Voce.Id] = f;
        return f;
    }

    private static void Fotografa(Finto f)
    {
        if (f.Pezzi.Count == 0) return;
        var fatti = f.Pezzi.Sum(p => p.Fatti);
        var attive = f.Voce.Stato == StatoDownload.InCorso ? f.Pezzi.Count(p => p.Attivo) : 0;
        f.Voce = f.Voce with
        {
            Scaricati = fatti,
            ConnessioniAttive = attive,
            Segmenti = f.Pezzi.Select(p => new SegmentoVisibile(p.Inizio, p.Fine, p.Fatti, p.Attivo && f.Voce.Stato == StatoDownload.InCorso)).ToArray(),
            TempoResiduo = f.Voce.Stato == StatoDownload.InCorso && f.Voce.Velocita > 0 ? TimeSpan.FromSeconds((f.Voce.Dimensione!.Value - fatti) / f.Voce.Velocita) : null,
        };
    }

    private static void Ripartisci(Finto f)
    {
        var pronte = f.Voce.Fonti.Where(x => x.Stato == StatoFonte.Pronta).ToList();
        if (pronte.Count == 0) return;
        var attive = f.Voce.Stato == StatoDownload.InCorso ? f.Voce.ConnessioniAttive : 0;
        f.Voce = f.Voce with
        {
            Fonti = f.Voce.Fonti.Select(x =>
            {
                var i = pronte.IndexOf(x);
                if (i < 0) return x;
                var mie = attive / pronte.Count + (i < attive % pronte.Count ? 1 : 0);
                return x with { ConnessioniAttive = mie, Velocita = attive == 0 ? 0 : f.Voce.Velocita * mie / attive };
            }).ToArray(),
        };
    }

    private void Avanza()
    {
        var nuove = new List<VoceDownload>();
        lock (_blocco)
        {
            foreach (var f in _voci.Values)
            {
                if (f.Voce.Stato != StatoDownload.InCorso) continue;
                var velocita = f.Passo * 4 * (0.94 + _caso.NextDouble() * 0.12);
                f.Voce = f.Voce with { Velocita = velocita };
                if (f.Pezzi.Count == 0) f.Voce = f.Voce with { Scaricati = f.Voce.Scaricati + (long)f.Passo };
                else
                {
                    var attivi = f.Pezzi.Count(p => p.Attivo);
                    for (var i = 0; i < f.Pezzi.Count; i++)
                    {
                        var p = f.Pezzi[i];
                        if (!p.Attivo) continue;
                        var fatti = Math.Min(p.Fine - p.Inizio, p.Fatti + (long)(f.Passo / Math.Max(1, attivi)));
                        f.Pezzi[i] = (p.Inizio, p.Fine, fatti, fatti < p.Fine - p.Inizio);
                    }
                    if (f.Pezzi.All(p => p.Fatti >= p.Fine - p.Inizio)) f.Voce = f.Voce with { Stato = StatoDownload.Completato, CompletatoIl = DateTimeOffset.Now, Velocita = 0 };
                }
                Fotografa(f);
                Ripartisci(f);
                nuove.Add(f.Voce);
            }
        }
        foreach (var v in nuove) Cambiato?.Invoke(v);
    }

    private Task Cambia(Guid id, Func<VoceDownload, VoceDownload> come, string chiamata)
    {
        Chiamate.Enqueue(chiamata);
        VoceDownload? nuova = null;
        lock (_blocco)
            if (_voci.TryGetValue(id, out var f)) { f.Voce = come(f.Voce); Fotografa(f); Ripartisci(f); nuova = f.Voce; }
        if (nuova is not null) Cambiato?.Invoke(nuova);
        return Task.CompletedTask;
    }

    public Task SalvaImpostazioniAsync(Impostazioni nuove) { Chiamate.Enqueue("SalvaImpostazioni"); Impostazioni = nuove; return Task.CompletedTask; }
    public Task CaricaAsync(CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<VoceDownload> Elenco() => _voci.Values.Select(f => f.Voce).ToList();
    public VoceDownload? Trova(Guid id) => _voci.TryGetValue(id, out var f) ? f.Voce : null;

    public async Task<InfoLink> InterrogaAsync(RichiestaDownload richiesta, CancellationToken ct = default)
    {
        await Task.Delay(120, ct);
        if (richiesta.Url.Contains("assente")) return new InfoLink(false, null, null, false, null, "Il file non si trova più a questo indirizzo (404): serve un link nuovo.");
        var dimensione = richiesta.Url.Contains("diverso") ? 4_980 * MB : (long)(5.12 * GB);
        return new InfoLink(true, Collegamenti.NomeDaUrl(richiesta.Url), dimensione, true, "application/octet-stream", null);
    }

    public Task<Guid> AggiungiAsync(RichiestaDownload r)
    {
        if (!Collegamenti.Valido(r.Url) || r.Url.Contains("rifiutato")) throw new ArgumentException("L'indirizzo non è valido: deve iniziare con http:// o https://.", nameof(r));
        Chiamate.Enqueue("Aggiungi");
        UltimaRichiesta = r;
        Finto f;
        lock (_blocco)
        {
            f = Crea(r.NomeFile ?? Collegamenti.NomeDaUrl(r.Url) ?? "download", r.DimensioneNota ?? 800 * MB, 0.01, r.AvviaSubito ? StatoDownload.InCorso : StatoDownload.InPausa, Collegamenti.Host(r.Url), 6 * MB, r.Connessioni ?? 16);
            f.Voce = f.Voce with
            {
                Url = r.Url, PaginaOrigine = r.PaginaOrigine, Cartella = r.Cartella ?? @"D:\Download", LimiteBytesAlSecondo = r.LimiteBytesAlSecondo,
                Fonti = [new FonteVisibile { Url = r.Url, Principale = true, Stato = StatoFonte.Pronta }, .. (r.Specchi ?? []).Select(s => new FonteVisibile { Url = s, Stato = StatoFonte.DaVerificare })],
            };
        }
        Cambiato?.Invoke(f.Voce);
        return Task.FromResult(f.Voce.Id);
    }

    public Task AvviaAsync(Guid id) => Cambia(id, v => v with { Stato = StatoDownload.InCorso, Messaggio = null, Velocita = 5 * MB }, "Avvia");
    public Task PausaAsync(Guid id) => Cambia(id, v => v with { Stato = StatoDownload.InPausa, Velocita = 0, ConnessioniAttive = 0 }, "Pausa");
    public Task RimuoviAsync(Guid id, bool eliminaFile)
    {
        Chiamate.Enqueue($"Rimuovi {eliminaFile}");
        if (_voci.TryRemove(id, out _)) Rimosso?.Invoke(id);
        return Task.CompletedTask;
    }
    public Task RicominciaAsync(Guid id)
    {
        lock (_blocco)
            if (_voci.TryGetValue(id, out var f)) f.Pezzi = f.Pezzi.Select(p => (p.Inizio, p.Fine, 0L, true)).ToList();
        return Cambia(id, v => v with { Stato = StatoDownload.InCorso, Messaggio = null, CompletatoIl = null }, "Ricomincia");
    }

    public async Task<EsitoNuovoLink> SostituisciLinkAsync(Guid id, RichiestaDownload nuovo, bool forza = false, CancellationToken ct = default)
    {
        await Task.Delay(120, ct);
        UltimaRichiesta = nuovo;
        var esito = nuovo.Url.Contains("diverso") ? EsitoNuovoLink.FileDiverso : nuovo.Url.Contains("assente") ? EsitoNuovoLink.NonRaggiungibile
            : nuovo.Url.Contains("muto") && !forza ? EsitoNuovoLink.NonVerificabile : EsitoNuovoLink.Accettato;
        Chiamate.Enqueue($"SostituisciLink {esito} forza={forza}");
        if (esito == EsitoNuovoLink.Accettato) await Cambia(id, v => v with { Stato = StatoDownload.InCorso, Messaggio = null, Url = nuovo.Url, Velocita = 5 * MB }, "Riparte");
        return esito;
    }

    public async Task<Guid> ImportaParzialeAsync(string percorsoParziale, RichiestaDownload richiesta, CancellationToken ct = default)
    {
        await Task.Delay(400, ct);
        Chiamate.Enqueue("Importa");
        return await AggiungiAsync(richiesta);
    }

    public Task CambiaLimiteAsync(Guid id, long? bytesAlSecondo) => Cambia(id, v => v with { LimiteBytesAlSecondo = bytesAlSecondo }, $"Limite {bytesAlSecondo}");

    public async Task<FonteVisibile> AggiungiSpecchioAsync(Guid id, string url, CancellationToken ct = default)
    {
        await Task.Delay(120, ct);
        var fonte = new FonteVisibile { Url = url, Stato = url.Contains("diverso") ? StatoFonte.FileDiverso : url.Contains("assente") ? StatoFonte.NonDisponibile : StatoFonte.Pronta };
        await Cambia(id, v => v with { Fonti = [.. v.Fonti, fonte] }, "AggiungiSpecchio");
        return fonte;
    }

    public Task RimuoviSpecchioAsync(Guid id, string url) => Cambia(id, v => v with { Fonti = v.Fonti.Where(f => f.Url != url).ToArray() }, "RimuoviSpecchio");

    /// <summary>Solo per le prove: porta una voce in uno stato qualsiasi.</summary>
    public Task Forza(Guid id, StatoDownload stato, string? messaggio = null) => Cambia(id, v => v with { Stato = stato, Messaggio = messaggio ?? v.Messaggio }, "Forza");

    public async ValueTask DisposeAsync() { await _orologio.DisposeAsync(); await Task.Delay(50); Chiamate.Enqueue("Dispose"); }
}
#endif
