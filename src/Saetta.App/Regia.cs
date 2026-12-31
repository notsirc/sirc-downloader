using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Collega motore, ponte e finestre. Ogni metodo gira sul thread dell'interfaccia, tranne i due gestori del ponte
/// che rispondono subito e rimandano il lavoro.
/// </summary>
public sealed class Regia
{
    private readonly Dispatcher _dispatcher;
    private readonly AreaNotifica _area;
    private readonly Action _primaDiUscire;
    private readonly Riposo _riposo;
    private readonly Dictionary<Guid, FinestraRinnovo> _rinnovi = [];
    /// <summary>
    /// Accettati dal ponte e non ancora visti dall'interfaccia. Dal momento in cui il browser riceve "true" il download e' nostro:
    /// deve stare in una coda che l'uscita sa salvare, non solo in un messaggio del Dispatcher. Protetta da lock insieme a <see cref="_inUscita"/>.
    /// </summary>
    private readonly Queue<DownloadDalBrowser> _arrivati = new();
    private readonly Queue<DownloadDalBrowser> _codaBrowser = new();
    private readonly List<VoceVista> _finiti = [];
    private FinestraAggiungi? _aggiungi, _conferma;
    private FinestraImporta? _importa;
    private FinestraImpostazioni? _impostazioni;
    private FinestraInformazioni? _informazioni;
    private string? _copiatoDaNoi, _ultimoProposto;
    private OrecchioAppunti? _orecchio;
    private FinestraPrincipale.Aspetto? _aspetto;
    private volatile bool _inUscita;

    public IMotore Motore { get; }
    public IPonte Ponte { get; }
    public ElencoVista Elenco { get; }
    public StatoInterfaccia StatoInterfaccia { get; }
    public Impostazioni Impostazioni => Motore.Impostazioni;
    /// <summary>Spiegazione da mostrare se i browser non possono collegarsi; null se va tutto bene.</summary>
    public string? ProblemaPonte { get; private set; }
    /// <summary>null quando il programma sta solo vicino all'orologio: chiudendola si distrugge, per non occupare memoria.</summary>
    public FinestraPrincipale? Finestra { get; private set; }
    /// <summary>null finche' il programma non e' pubblicato.</summary>
    public Aggiornamenti? Aggiornamenti { get; internal set; } =
        Marchio.Repository is { } repository && Marchio.ChiavePubblica is { } chiave ? new(repository, chiave) : null;
    public string CartellaAggiornamenti { get; internal set; } = Path.Combine(AppContext.BaseDirectory, "dati", "aggiornamenti");

    public Regia(IMotore motore, IPonte ponte, StatoInterfaccia stato, Dispatcher dispatcher, Action primaDiUscire)
    {
        Motore = motore;
        Ponte = ponte;
        StatoInterfaccia = stato;
        _dispatcher = dispatcher;
        _primaDiUscire = primaDiUscire;
        Elenco = new ElencoVista(motore, dispatcher);
        _riposo = new Riposo(dispatcher, () => Elenco.Voci.Any(v => v.InMoto));
        FinestraBase.UnaChiusa += _riposo.Ricomincia;
        Elenco.CambioStato += SuCambioStato;
        Elenco.Aggiornato += SuAggiornato;
        _area = new AreaNotifica(MostraFinestra, () => ApriAggiungi(Appunti.Link()), PausaTutti, RiprendiTutti, () => _ = EsciAsync());
    }

    /// <param name="mostraIcona">false solo nelle catture dimostrative.</param>
    public async Task AvviaAsync(bool ridotto, bool mostraIcona = true)
    {
        // Il ponte si accende per ultimo: un download dal browser deve trovare il motore gia' pronto.
        await Motore.CaricaAsync();
        ApplicaDisegno();
        Tema.Applica(Impostazioni.Tema);
        Elenco.Carica();
        AggiornaSorveglianza();
        if (mostraIcona) _area.Mostra();
        if (!ridotto) CreaFinestra().Show();

        Ponte.ChiediCollegamento = (nome, codice, ct) =>
            _inUscita ? Task.FromResult(false) : _dispatcher.InvokeAsync(() => FinestraCollegamento.ChiediAsync(nome, codice, ct)).Task.Unwrap();
        Ponte.RiceviDownload = download =>
        {
            if (!Collegamenti.Valido(download.Richiesta.Url)) return Task.FromResult(false);
            lock (_arrivati)
            {
                if (_inUscita) return Task.FromResult(false);
                _arrivati.Enqueue(download);
            }
            _dispatcher.BeginInvoke(SuArrivati);
            return Task.FromResult(true);
        };
        try { await Ponte.AvviaAsync(); }
        catch (Exception e)
        {
            Registro.Errore("Avvio ponte", e);
            ProblemaPonte = "I browser non possono collegarsi. " + Errori.Testo(e);
        }
        SuAggiornato();
    }

    /// <summary>Esegue un'operazione e, se non riesce, lo dice con parole comprensibili.</summary>
    public async void Esegui(string cosa, Func<Task> azione)
    {
        try { await azione(); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Registro.Errore(cosa, e);
            Dialogo.Avvisa(Finestra, "Operazione non riuscita", Errori.Testo(e));
        }
    }

    // ---- Finestre ----

    public void MostraFinestra()
    {
        var nuova = Finestra is null;
        if (nuova && _inUscita) return;
        CreaFinestra().MostraDavanti();
        if (!nuova) return;
        // Quelle rimaste aperte da sole tornano legate alla principale, altrimenti le finirebbero dietro.
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w is FinestraAggiungi or FinestraImporta or FinestraRinnovo or FinestraInformazioni && w != _conferma && w.IsVisible && w.Owner is null).ToList())
            w.Owner = Finestra;
    }

    private FinestraPrincipale CreaFinestra()
    {
        if (Finestra is not null) return Finestra;
        Elenco.Passaggio();
        Elenco.InVista = true;
        return Finestra = new FinestraPrincipale(this, _aspetto);
    }

    public void SecondoAvvio(Argomenti argomenti)
    {
        if (_inUscita) return;
        if (argomenti.Esci) _ = EsciAsync();
        else if (argomenti.Link.Count > 0) ApriAggiungi(argomenti.Link);
        else if (!argomenti.Ridotto) MostraFinestra();
    }

    public void Seleziona(Guid id)
    {
        // L'evento del motore puo' non essere ancora arrivato all'elenco.
        Elenco.Passaggio();
        if (Finestra is not null) { Finestra.SelezionaVoce(id); return; }
        // La trovera' scelta chi riapre la finestra.
        if (Elenco.Trova(id) is not { } voce) return;
        if (!Elenco.Vista.Contains(voce)) Elenco.Filtra(Filtro.Tutti);
        _aspetto = (_aspetto ?? new([], [], 0, null)) with { Scelte = [id] };
    }

    private void Proprietario(Window finestra)
    {
        if (Finestra is { IsVisible: true }) finestra.Owner = Finestra;
        else finestra.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    public void ApriAggiungi(IReadOnlyList<string>? link = null, string? avviso = null)
    {
        if (_aggiungi is { } gia)
        {
            if (link is { Count: > 0 }) gia.AggiungiLink(link);
            gia.MostraDavanti();
            return;
        }
        _aggiungi = new FinestraAggiungi(this, link ?? (avviso is null ? Appunti.Link() : []), avviso: avviso);
        _aggiungi.Closed += (_, _) => _aggiungi = null;
        Proprietario(_aggiungi);
        _aggiungi.MostraDavanti();
    }

    public void ApriImporta(string? parziale = null)
    {
        if (_importa is null)
        {
            _importa = new FinestraImporta(this, parziale);
            _importa.Closed += (_, _) => _importa = null;
            Proprietario(_importa);
        }
        _importa.MostraDavanti();
    }

    public void ApriImpostazioni()
    {
        if (_impostazioni is not null) { _impostazioni.Activate(); return; }
        _impostazioni = new FinestraImpostazioni(this);
        Proprietario(_impostazioni);
        _impostazioni.ShowDialog();
        _impostazioni = null;
    }

    public void ApriInformazioni()
    {
        if (_informazioni is null)
        {
            _informazioni = new FinestraInformazioni(this);
            _informazioni.Closed += (_, _) => _informazioni = null;
            Proprietario(_informazioni);
        }
        _informazioni.MostraDavanti();
    }

    /// <summary>Se l'installer non parte si resta aperti: l'errore lo mostra chi chiama.</summary>
    public async Task AggiornaAsync(string installatore)
    {
        Sistema.AvviaInstallatore(installatore);
        await EsciAsync();
    }

    public void ApriRinnovo(VoceVista voce)
    {
        if (!_rinnovi.TryGetValue(voce.Id, out var finestra))
        {
            _rinnovi[voce.Id] = finestra = new FinestraRinnovo(this, voce.Voce);
            finestra.Closed += (_, _) => _rinnovi.Remove(voce.Id);
            Proprietario(finestra);
        }
        finestra.MostraDavanti();
    }

    public void ApriSpecchi(VoceVista voce)
    {
        var finestra = new FinestraSpecchi(this, voce.Voce);
        Proprietario(finestra);
        finestra.ShowDialog();
    }

    // ---- Comandi sull'elenco ----

    public void Avvia(IEnumerable<VoceVista> voci) { foreach (var v in voci.Where(v => v.Avviabile).ToList()) Esegui("Avvio", () => Motore.AvviaAsync(v.Id)); }
    public void Pausa(IEnumerable<VoceVista> voci) { foreach (var v in voci.Where(v => v.InMoto).ToList()) Esegui("Pausa", () => Motore.PausaAsync(v.Id)); }
    private void PausaTutti() => Pausa(Elenco.Voci);
    private void RiprendiTutti() => Avvia(Elenco.Voci.Where(v => v.Stato == StatoDownload.InPausa));

    public void ApriFile(VoceVista voce)
    {
        if (voce.Finito) Esegui("Apertura file", () => { Sistema.ApriFile(voce.Voce.PercorsoFinale); return Task.CompletedTask; });
        else if (voce.Stato == StatoDownload.LinkScaduto) ApriRinnovo(voce);
        else Dialogo.Avvisa(Finestra, "Il file non è ancora completo", $"«{voce.Nome}» si potrà aprire a download finito.");
    }

    public void ApriCartella(VoceVista voce) => Esegui("Apertura cartella", () =>
    {
        var finale = voce.Voce.PercorsoFinale;
        Sistema.ApriCartella(voce.Finito ? finale : finale + Marchio.EstensioneParziale);
        return Task.CompletedTask;
    });

    public void CopiaLink(string testo)
    {
        if (testo.Length == 0) return;
        _copiatoDaNoi = testo;
        if (!Appunti.Copia(testo)) Dialogo.Avvisa(Finestra, "Link non copiato", "Un altro programma sta usando gli appunti. Riprova tra un momento.");
    }

    public void Rimuovi(IReadOnlyList<VoceVista> voci)
    {
        if (voci.Count == 0) return;
        var finiti = voci.Count(v => v.Finito);
        var incompleti = voci.Where(v => !v.Finito).ToList();
        var persi = incompleti.Sum(v => v.Voce.Scaricati);
        var titolo = voci.Count == 1 ? $"Togliere «{voci[0].Nome}» dall'elenco?" : $"Togliere {voci.Count} download dall'elenco?";
        var testo = incompleti.Count == 0 ? (finiti == 1 ? "Il file scaricato resta nella sua cartella." : "I file scaricati restano nelle loro cartelle.")
            : persi == 0 ? "Non c'è ancora nulla su disco."
            : incompleti.Count == 1 && voci.Count == 1 ? $"Non è completo: i {Formato.Dimensione(persi)} già scaricati vengono eliminati."
            : $"{Formato.Plurale(incompleti.Count, "non è completo", "non sono completi")}: {Formato.Dimensione(persi)} già scaricati vengono eliminati.{(finiti > 0 ? " I file completi restano nelle loro cartelle." : "")}";
        var opzione = finiti == 0 ? null : finiti == 1 ? "Sposta anche il file nel Cestino" : $"Sposta nel Cestino anche i {finiti} file completi";
        var (scelta, elimina) = Dialogo.Chiedi(Finestra, titolo, testo, ["Rimuovi", "Annulla"], opzione);
        if (scelta != 0) return;
        foreach (var v in voci)
            Esegui("Rimozione", async () =>
            {
                // Se il Cestino non lo accetta, la voce resta in elenco e il file al suo posto.
                if (elimina && v.Finito) await Task.Run(() => Sistema.SpostaNelCestino(v.Voce.PercorsoFinale));
                await Motore.RimuoviAsync(v.Id, eliminaFile: false);
            });
    }

    public bool ConfermaRicomincia(VoceVista voce)
    {
        var testo = voce.Finito ? "Il file viene scaricato di nuovo da zero."
            : voce.Voce.Scaricati > 0 ? $"I {Formato.Dimensione(voce.Voce.Scaricati)} già scaricati vengono buttati e si riparte da zero. Non si può annullare."
            : "Il download riparte dall'inizio.";
        return Dialogo.Chiedi(Finestra, $"Ricominciare «{voce.Nome}»?", testo, ["Ricomincia da zero", "Annulla"]).Scelta == 0;
    }

    public void Ricomincia(VoceVista voce)
    {
        if (ConfermaRicomincia(voce)) Esegui("Ricomincia", () => Motore.RicominciaAsync(voce.Id));
    }

    public void RimuoviSpecchio(VoceVista voce, string url) => Esegui("Rimozione mirror", () => Motore.RimuoviSpecchioAsync(voce.Id, url));

    public void CambiaLimite(IReadOnlyList<VoceVista> voci)
    {
        var modificabili = voci.Where(v => !v.Finito).ToList();
        if (modificabili.Count == 0) return;
        var finestra = new FinestraLimite(modificabili.Count == 1 ? modificabili[0].Nome : $"{modificabili.Count} download, un limite per ciascuno", modificabili[0].Voce.LimiteBytesAlSecondo);
        Proprietario(finestra);
        if (finestra.ShowDialog() != true) return;
        long? valore = finestra.Valore > 0 ? finestra.Valore : null;
        foreach (var v in modificabili) Esegui("Limite", () => Motore.CambiaLimiteAsync(v.Id, valore));
    }

    public void CambiaLimiteTotale()
    {
        var finestra = new FinestraLimite("Tutti i download insieme", Impostazioni.LimiteBytesAlSecondo);
        Proprietario(finestra);
        if (finestra.ShowDialog() == true) Esegui("Limite totale", () => SalvaImpostazioniAsync(Impostazioni with { LimiteBytesAlSecondo = finestra.Valore }));
    }

    public async Task SalvaImpostazioniAsync(Impostazioni nuove)
    {
        await Motore.SalvaImpostazioniAsync(nuove);
        ApplicaDisegno();
        Tema.Applica(nuove.Tema);
        AggiornaSorveglianza();
        SuAggiornato();
        Finestra?.Riepiloga();
    }

    /// <summary>Spenta, la memoria della scheda grafica torna libera solo al prossimo avvio: Windows non la restituisce prima.</summary>
    private void ApplicaDisegno() => RenderOptions.ProcessRenderMode = Impostazioni.UsaSchedaGrafica ? RenderMode.Default : RenderMode.SoftwareOnly;

    // ---- Download dal browser ----

    private void SuArrivati()
    {
        while (true)
        {
            DownloadDalBrowser? download;
            lock (_arrivati) if (_inUscita || !_arrivati.TryDequeue(out download)) return;
            SuDownloadDalBrowser(download);
        }
    }

    private void SuDownloadDalBrowser(DownloadDalBrowser download)
    {
        var inAttesa = _rinnovi.Values.Where(r => r.InAttesa).ToList();
        var giusta = inAttesa.Where(r => Collegamenti.Compatibile(r.Voce, download.Richiesta))
            .OrderByDescending(r => r.Voce.Dimensione is not null && r.Voce.Dimensione == download.Richiesta.DimensioneNota).FirstOrDefault();
        if (giusta is not null) { Esegui("Rinnovo dal browser", () => giusta.Arrivato(download)); return; }
        foreach (var r in inAttesa) r.ArrivatoAltro(NomeDi(download.Richiesta));

        if (!Impostazioni.ChiediConfermaDalBrowser) { _ = AvviaDalBrowser(download); return; }
        _codaBrowser.Enqueue(download);
        ProssimaConferma();
    }

    private static string NomeDi(RichiestaDownload r) => r.NomeFile ?? Collegamenti.NomeDaUrl(r.Url) ?? Collegamenti.Host(r.Url);

    private async Task AvviaDalBrowser(DownloadDalBrowser download)
    {
        try
        {
            var id = await Motore.AggiungiAsync(download.Richiesta);
            _area.Notifica("Download avviato", NomeDi(download.Richiesta), () => { MostraFinestra(); Seleziona(id); });
        }
        catch (Exception e)
        {
            Registro.Errore("Download dal browser", e);
            AvvisaPerso(download, "Download non avviato", Errori.Testo(e));
        }
    }

    /// <summary>Una finestra alla volta: dieci download insieme non devono riempire lo schermo.</summary>
    private void ProssimaConferma()
    {
        if (_conferma is not null) { _conferma.MostraCoda(_codaBrowser.Count); return; }
        if (_inUscita || !_codaBrowser.TryDequeue(out var download)) return;
        var finestra = _conferma = new FinestraAggiungi(this, [download.Richiesta.Url], download);
        finestra.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        finestra.MostraCoda(_codaBrowser.Count);
        finestra.Closed += (_, _) =>
        {
            _conferma = null;
            if (_inUscita) return;
            if (!finestra.Confermato) AvvisaPerso(download);
            ProssimaConferma();
        };
        finestra.MostraDavanti();
    }

    /// <summary>Il browser ha gia' annullato il suo download: se qui non si fa, il link andrebbe perso.</summary>
    public void AvvisaPerso(DownloadDalBrowser download, string titolo = "Download annullato", string? motivo = null)
    {
        if (_inUscita) return; // Lo salva gia' l'uscita.
        Avviso.Mostra(titolo, $"{motivo ?? $"«{NomeDi(download.Richiesta)}» non verrà scaricato nemmeno dal browser."} Se ti serve, copia il link.", "Copia link", () => CopiaLink(download.Richiesta.Url));
    }

    // ---- Appunti ----

    private void AggiornaSorveglianza()
    {
        if (_orecchio is not null == Impostazioni.SorvegliaAppunti) return;
        _orecchio?.Dispose();
        _orecchio = Impostazioni.SorvegliaAppunti ? new OrecchioAppunti(() => _dispatcher.BeginInvoke(SuAppuntiCambiati)) : null;
    }

    private void SuAppuntiCambiati()
    {
        if (_orecchio is null || _inUscita) return;
        var link = Appunti.Link().Where(Collegamenti.SembraUnFile).ToList();
        var insieme = string.Join("\r\n", link);
        // Alcuni programmi scrivono piu' volte lo stesso testo negli appunti.
        if (link.Count == 0 || insieme == _copiatoDaNoi || insieme == _ultimoProposto) return;
        _ultimoProposto = insieme;
        Avviso.Mostra(link.Count == 1 ? "Hai copiato il link di un file" : $"Hai copiato {link.Count} link", link.Count == 1 ? $"{Collegamenti.NomeDaUrl(link[0])} da {Collegamenti.Host(link[0])}" : "Posso scaricarli tutti.",
            "Aggiungi download", () => ApriAggiungi(link));
    }

    // ---- Notifiche ----

    private void SuCambioStato(VoceVista voce, StatoDownload? prima)
    {
        if (voce.Finito || voce.DaSistemare) _finiti.Add(voce);
    }

    private void SuAggiornato()
    {
        _riposo.Ricomincia();
        var attivi = Elenco.Quanti(StatoDownload.InCorso);
        _area.Riepilogo(attivi == 0 ? "Nessun download attivo" : $"{Formato.Velocita(Elenco.VelocitaTotale)}, {attivi} in corso");
        if (_finiti.Count == 0) return;
        var nuovi = _finiti.ToList();
        _finiti.Clear();
        if (!Impostazioni.AvvisaAlTermine || _inUscita) return;

        // Piu' cose nello stesso istante = una notifica sola.
        var finiti = nuovi.Where(v => v.Finito).ToList();
        if (finiti.Count == 1) _area.Notifica("Download completato", finiti[0].Nome, () => ApriCartella(finiti[0]));
        else if (finiti.Count > 1) _area.Notifica($"{finiti.Count} download completati", string.Join(", ", finiti.Select(v => v.Nome)), MostraFinestra);
        else if (Finestra is not { IsActive: true } && nuovi.FirstOrDefault(v => v.DaSistemare) is { } fermo)
            _area.Notifica(fermo.StatoTesto, $"«{fermo.Nome}» ha bisogno di te. I byte già scaricati sono al sicuro.", () => { MostraFinestra(); Seleziona(fermo.Id); });
    }

    // ---- Chiusura ----

    /// <summary>L'utente chiude la finestra principale. true = si puo' distruggere.</summary>
    public bool SuChiusuraFinestra()
    {
        if (_inUscita) return true; // Windows si sta spegnendo.
        if (!Impostazioni.ChiudiNellAreaDiNotifica) { _ = EsciAsync(); return false; }
        // Con una domanda ancora aperta non si puo' distruggere la sua proprietaria: si nasconde soltanto.
        var distruggi = !ComponentDispatcher.IsThreadModal;
        if (!distruggi) Finestra!.Hide();
        // WPF chiude insieme alla principale anche le finestre legate a lei: un rinnovo in attesa o un'importazione devono continuare.
        else foreach (var w in Finestra!.OwnedWindows.Cast<Window>().ToList()) w.Owner = null;
        AvvisaChiusura();
        return distruggi;
    }

    public void SuFinestraChiusa(FinestraPrincipale.Aspetto aspetto)
    {
        _aspetto = aspetto;
        Finestra = null;
        Elenco.InVista = false;
    }

    private void AvvisaChiusura()
    {
        if (StatoInterfaccia.AvvisoChiusuraMostrato) return;
        StatoInterfaccia.AvvisoChiusuraMostrato = true;
        StatoInterfaccia.Salva();
        Avviso.Mostra($"{Marchio.Nome} è ancora attivo", "I download continuano. Lo trovi nell'area di notifica, vicino all'orologio: da lì puoi riaprirlo o uscire.", "Esci del tutto", () => _ = EsciAsync());
    }

    public async Task EsciAsync()
    {
        if (_inUscita) return;
        lock (_arrivati) _inUscita = true;
        FinestraBase.UnaChiusa -= _riposo.Ricomincia;
        _riposo.Dispose();
        _primaDiUscire();
        var sospesi = Sospesi();
        foreach (var finestra in Application.Current.Windows.OfType<Window>().Where(w => w != Finestra).ToList()) finestra.Close();
        Finestra?.Hide();

        var chiusura = ChiudiServiziAsync(sospesi);
        if (await Task.WhenAny(chiusura, Task.Delay(1500)) != chiusura)
            _area.Notifica("Chiusura in corso", "Metto al sicuro i download, ancora un momento.", null);
        await chiusura;

        Elenco.Dispose();
        _area.Dispose();
        _orecchio?.Dispose();
        Tema.Ferma();
        Finestra?.ChiudiDavvero();
#if FINTO
        if (Prove.InProva) return; // Le prove continuano dopo l'uscita.
#endif
        Application.Current.Shutdown();
    }

    /// <summary>Windows si spegne: niente finestre, solo mettere al sicuro i dati entro il tempo concesso.</summary>
    public void ChiudiPerSpegnimento()
    {
        if (_inUscita) return;
        lock (_arrivati) _inUscita = true;
        _primaDiUscire();
        var sospesi = Sospesi();
        Task.Run(() => ChiudiServiziAsync(sospesi)).Wait(TimeSpan.FromSeconds(4));
    }

    /// <summary>Download ceduti dal browser e non ancora confermati: uscendo restano in elenco, in pausa, e non si perdono.</summary>
    private List<DownloadDalBrowser> Sospesi()
    {
        var elenco = _rinnovi.Values.Select(r => r.Ceduto).OfType<DownloadDalBrowser>().ToList();
        if (_conferma is { Confermato: false, DalBrowser: { } aperto }) elenco.Add(aperto);
        elenco.AddRange(_codaBrowser);
        lock (_arrivati) elenco.AddRange(_arrivati);
        return elenco;
    }

    private async Task ChiudiServiziAsync(List<DownloadDalBrowser> sospesi)
    {
        try { await Ponte.DisposeAsync().AsTask().ConfigureAwait(false); }
        catch (Exception e) { Registro.Errore("Chiusura ponte", e); }
        foreach (var d in sospesi)
        {
            try { await Motore.AggiungiAsync(d.Richiesta with { AvviaSubito = false }).ConfigureAwait(false); }
            catch (Exception e) { Registro.Errore("Salvataggio download sospeso", e); }
        }
        try { await Motore.DisposeAsync().AsTask().ConfigureAwait(false); }
        catch (Exception e) { Registro.Errore("Chiusura motore", e); }
    }
}
