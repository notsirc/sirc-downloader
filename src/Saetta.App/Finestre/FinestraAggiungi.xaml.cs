using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using Saetta.Contratti;

namespace Saetta.App;

public partial class FinestraAggiungi : FinestraBase
{
    private readonly Regia _regia;
    private readonly DownloadDalBrowser? _dalBrowser;
    private CancellationTokenSource? _domanda;
    private Collegamenti.Letti _link = new([], 0);
    private Collegamenti.Letti _specchi = new([], 0);
    private bool _nomeScelto, _scrivoIo, _bivioScelto;
    private long? _dimensione;
    private int _giroSpazio;

    /// <summary>true se il download e' passato al motore. Resta false se l'utente annulla.</summary>
    public bool Confermato { get; private set; }
    public DownloadDalBrowser? DalBrowser => _dalBrowser;

    public FinestraAggiungi(Regia regia, IReadOnlyList<string> link, DownloadDalBrowser? dalBrowser = null, string? avviso = null)
    {
        _regia = regia;
        _dalBrowser = dalBrowser;
        InitializeComponent();

        CampiComuni.Cartelle(Cartella, regia);
        CampiComuni.Connessioni(Connessioni, regia.Impostazioni.ConnessioniPerFile);
        CampiComuni.Limiti(Limite);
        Cartella.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => AggiornaSpazio()));
        Connessioni.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => AggiornaNotaConnessioni()));

        if (dalBrowser is { Richiesta: var r })
        {
            Title = T($"Download da {Pulito(dalBrowser.Browser)}");
            Avanzate.DalBrowser(r);
            _dimensione = r.DimensioneNota;
            if (!string.IsNullOrWhiteSpace(r.NomeFile)) Nome.Text = r.NomeFile;
            if (r.DimensioneNota is > 0) Rispondi(T($"Il browser indica {Formato.Dimensione(r.DimensioneNota)}."), "TestoTenue");
        }
        Indirizzo.Text = string.Join("\r\n", link);
        AggiornaLink();
        AggiornaSpazio();
        AggiornaNotaConnessioni();
        if (avviso is not null) Annuncia(Esito, avviso, "Attenzione");
        Loaded += (_, _) => { if (_link.Link.Count == 0) Indirizzo.Focus(); else Scarica.Focus(); };
        Closed += (_, _) => _domanda?.Cancel();
    }

    private static string Pulito(string nome) => new(nome.Where(c => !char.IsControl(c)).Take(40).ToArray());

    public void AggiungiLink(IEnumerable<string> altri)
    {
        var insieme = _link.Link.Concat(altri).Distinct();
        Indirizzo.Text = string.Join("\r\n", insieme);
    }

    public void MostraCoda(int altri)
    {
        InCoda.Visibility = altri > 0 ? Visibility.Visible : Visibility.Collapsed;
        InCoda.Text = altri == 1 ? T("Ne aspetta un altro dal browser") : T($"Ne aspettano altri {altri} dal browser");
    }

    // ---- Indirizzi: uno, piu' file, o lo stesso file su piu' siti ----

    private bool UnFileSolo => _link.Link.Count == 1 || StessoFile.IsChecked == true;

    private void SuIndirizzo(object _, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _domanda?.Cancel();
        if (Indirizzo.IsKeyboardFocused) { Risposta.Visibility = Visibility.Collapsed; Annuncia(Esito, ""); }
        AggiornaLink();
    }

    private void AggiornaLink()
    {
        _link = Collegamenti.Leggi(Indirizzo.Text);
        var quanti = _link.Link.Count;

        var note = new List<string>();
        if (_link.RigheNonValide > 0) note.Add(_link.RigheNonValide == 1 ? T("1 riga non è un indirizzo http o https e viene ignorata.") : T($"{_link.RigheNonValide} righe non sono indirizzi http o https e vengono ignorate."));
        if (_link.Link.Count(l => _regia.Elenco.Voci.Any(v => v.Voce.Url == l)) is > 0 and var doppi) note.Add(doppi == 1 && quanti == 1 ? T("Questo indirizzo è già nell'elenco.") : doppi == 1 ? T("Uno di questi indirizzi è già nell'elenco.") : T($"{doppi} di questi indirizzi sono già nell'elenco."));
        Conteggio.Text = string.Join(" ", note);
        Conteggio.Visibility = note.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Bivio.Visibility = quanti > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (quanti > 1)
        {
            BivioTitolo.Text = T($"Hai messo {quanti} indirizzi. Che cosa sono?");
            FileDiversiTesto.Text = T($"File diversi: aggiungo {quanti} download separati.");
            StessoFileTesto.Text = T($"Lo stesso file su {quanti} siti: faccio un download solo e uso tutti i siti insieme (mirror).");
            // Stesso nome su siti diversi: quasi certamente mirror. E' solo una proposta, visibile e modificabile.
            if (!_bivioScelto) (SembranoSpecchi(_link.Link) ? StessoFile : FileDiversi).IsChecked = true;
        }
        AggiornaModo();
    }

    public static bool SembranoSpecchi(IReadOnlyList<string> link) =>
        link.Count > 1
        && Collegamenti.NomeDaUrl(link[0]) is { } nome && Path.HasExtension(nome)
        && link.All(l => string.Equals(Collegamenti.NomeDaUrl(l), nome, StringComparison.OrdinalIgnoreCase))
        && link.Select(Collegamenti.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count() == link.Count;

    private void SuBivio(object mittente, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (((RadioButton)mittente).IsKeyboardFocusWithin || ((RadioButton)mittente).IsMouseOver) _bivioScelto = true;
        Risposta.Visibility = Visibility.Collapsed;
        AggiornaModo();
    }

    private void AggiornaModo()
    {
        var quanti = _link.Link.Count;
        var diversi = quanti > 1 && !UnFileSolo;
        Nome.IsEnabled = !diversi;
        Extra.SetSegnaposto(Nome, diversi ? T("Con più file ogni nome lo decide il suo server") : T("Lo decide il server"));
        Specchi.IsEnabled = !diversi;
        SpecchiSpiegazione.Text = diversi
            ? T("Con più file diversi i mirror si aggiungono dopo, uno per uno, dal riquadro «Fonti».")
            : T("I mirror sono altri siti che ospitano lo stesso identico file. Li uso insieme a quello principale: se uno rallenta o cade, si continua dagli altri. Prima controllo che il file sia davvero lo stesso.");
        Scarica.Content = diversi ? T($"_Scarica {quanti} file") : T("_Scarica");
        Scarica.IsEnabled = InPausa.IsEnabled = Interroga.IsEnabled = quanti > 0;
        AggiornaConteggioSpecchi();
    }

    private void SuSpecchi(object _, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _specchi = Collegamenti.Leggi(Specchi.Text);
        AggiornaConteggioSpecchi();
    }

    private void AggiornaConteggioSpecchi()
    {
        var tutti = TuttiGliSpecchi().Count;
        var note = new List<string>();
        if (tutti > 0) note.Add(tutti == 1 ? T("1 mirror oltre all'indirizzo principale.") : T($"{tutti} mirror oltre all'indirizzo principale."));
        if (_specchi.RigheNonValide is > 0 and var sbagliate) note.Add(sbagliate == 1 ? T("1 riga non è valida e non verrà usata.") : T($"{sbagliate} righe non sono valide e non verranno usate."));
        SpecchiConteggio.Text = string.Join(" ", note);
    }

    private List<string> TuttiGliSpecchi() => !UnFileSolo || _link.Link.Count == 0 ? []
        : _link.Link.Skip(1).Concat(_specchi.Link).Where(l => l != _link.Link[0]).Distinct().ToList();

    // ---- Interroga ----

    private async void SuInterroga(object _, RoutedEventArgs e)
    {
        _domanda?.Cancel();
        var domanda = _domanda = new CancellationTokenSource();
        Annuncia(Esito, "");
        Risposta.Visibility = Attesa.Visibility = Visibility.Visible;
        Interroga.IsEnabled = false;
        try
        {
            var richieste = UnFileSolo
                ? [Avanzate.Applica(Partenza(_link.Link[0])), .. TuttiGliSpecchi().Select(s => new RichiestaDownload { Url = s })]
                : _link.Link.Select(l => Avanzate.Applica(Partenza(l), cookie: StessoHost(l), impronta: false)).ToList();
            Annuncia(RispostaTesto, richieste.Count == 1 ? T($"Chiedo a {Collegamenti.Host(richieste[0].Url)}…") : T($"Chiedo a {richieste.Count} indirizzi…"));
            using var insieme = new SemaphoreSlim(4);
            var risposte = await Task.WhenAll(richieste.Select(async r =>
            {
                await insieme.WaitAsync(domanda.Token);
                try { return (r.Url, Info: await _regia.Motore.InterrogaAsync(r, domanda.Token)); }
                finally { insieme.Release(); }
            }));
            if (domanda.IsCancellationRequested) return;
            if (risposte.Length == 1 || UnFileSolo) MostraRisposta(risposte[0].Info, risposte.Skip(1).ToList());
            else MostraRiassunto(risposte);
            AggiornaSpazio();
        }
        catch (OperationCanceledException) { if (domanda == _domanda) Risposta.Visibility = Visibility.Collapsed; }
        catch (Exception x) when (x is ArgumentException or IOException or HttpRequestException or InvalidOperationException) { Rispondi(Errori.Testo(x), "Errore"); }
        finally
        {
            if (domanda == _domanda) { Attesa.Visibility = Visibility.Collapsed; Interroga.IsEnabled = _link.Link.Count > 0; }
        }
    }

    private void MostraRisposta(InfoLink info, List<(string Url, InfoLink Info)> specchi)
    {
        if (!info.Raggiungibile)
        {
            Rispondi($"{T("Il server non dà il file.")} {Messaggio(info.Messaggio ?? "")}".Trim(), "Errore");
            return;
        }
        _dimensione = info.Dimensione;
        if (!_nomeScelto && !string.IsNullOrWhiteSpace(info.NomeFile))
        {
            _scrivoIo = true;
            Nome.Text = info.NomeFile;
            _scrivoIo = false;
        }
        var dimensione = info.Dimensione is null ? T("Il server non dichiara la dimensione") : Formato.Dimensione(info.Dimensione);
        var testo = info.Riprendibile ? T($"{dimensione}. Si può interrompere e riprendere.") : T($"{dimensione}. Attenzione: il server non permette di riprendere, una sola connessione.");
        var colore = info.Riprendibile ? "Testo" : "Attenzione";
        if (specchi.Count > 0)
        {
            var giusti = specchi.Count(s => s.Info.Raggiungibile && s.Info.Dimensione == info.Dimensione && info.Dimensione is not null);
            var diversi = specchi.Where(s => s.Info.Raggiungibile && s.Info.Dimensione != info.Dimensione).Select(s => Collegamenti.Host(s.Url)).ToList();
            var muti = specchi.Where(s => !s.Info.Raggiungibile).Select(s => Collegamenti.Host(s.Url)).ToList();
            testo += "\n" + T($"Mirror con la stessa dimensione: {giusti} su {specchi.Count}.");
            if (diversi.Count > 0) { testo += " " + T($"Dimensione diversa, non lo userò: {string.Join(", ", diversi)}."); colore = "Attenzione"; }
            if (muti.Count > 0) { testo += " " + T($"Non risponde: {string.Join(", ", muti)}."); colore = "Attenzione"; }
        }
        Rispondi(testo, colore);
    }

    private void MostraRiassunto((string Url, InfoLink Info)[] risposte)
    {
        var buone = risposte.Where(r => r.Info.Raggiungibile).ToList();
        var noti = buone.Where(r => r.Info.Dimensione is not null).ToList();
        _dimensione = noti.Count > 0 ? noti.Sum(r => r.Info.Dimensione!.Value) : null;
        var testo = buone.Count == risposte.Length ? T($"Rispondono tutti e {risposte.Length}.") : T($"Rispondono {buone.Count} indirizzi su {risposte.Length}.");
        if (_dimensione is not null) testo += " " + T($"In tutto {Formato.Dimensione(_dimensione)}.");
        var muti = risposte.Where(r => !r.Info.Raggiungibile).Select(r => Collegamenti.NomeDaUrl(r.Url) ?? Collegamenti.Host(r.Url)).Take(4).ToList();
        if (muti.Count > 0) testo += " " + T($"Senza risposta: {string.Join(", ", muti)}.");
        Rispondi(testo, muti.Count > 0 ? "Attenzione" : "Testo");
    }

    private void Rispondi(string testo, string colore)
    {
        Risposta.Visibility = Visibility.Visible;
        Annuncia(RispostaTesto, testo, colore);
    }

    // ---- Campi ----

    private void SuNome(object _, TextChangedEventArgs e) { if (IsInitialized && !_scrivoIo) _nomeScelto = Nome.Text.Length > 0; }

    private void SuSfoglia(object _, RoutedEventArgs e) => CampiComuni.Sfoglia(this, Cartella);

    private async void AggiornaSpazio()
    {
        var giro = ++_giroSpazio;
        var cartella = Cartella.Text.Trim();
        if (!Sistema.CartellaAccettabile(cartella)) { Spazio.Text = T("Scrivi un percorso completo, per esempio D:\\Download."); return; }
        // Un disco di rete spento puo' far aspettare diversi secondi.
        var liberi = await Task.Run(() => Sistema.SpazioLibero(cartella));
        if (giro != _giroSpazio) return;
        var poco = liberi is not null && _dimensione > liberi;
        Spazio.Text = liberi is null ? T("Spazio libero non disponibile per questa cartella.")
            : poco ? T($"Liberi {Formato.Dimensione(liberi)}: non bastano, il file occupa {Formato.Dimensione(_dimensione)}.")
            : T($"Liberi {Formato.Dimensione(liberi)} su {Path.GetPathRoot(cartella)}");
        Spazio.SetResourceReference(TextBlock.ForegroundProperty, poco ? "Errore" : "TestoTenue");
    }

    private void AggiornaNotaConnessioni() => CampiComuni.NotaConnessioni(NotaConnessioni, Connessioni);

    private void SuTastoIndirizzo(object _, KeyEventArgs e)
    {
        // Invio conferma come nelle altre finestre; Maiusc+Invio va a capo.
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !Scarica.IsEnabled) return;
        e.Handled = true;
        SuScarica(this, new RoutedEventArgs());
    }

    // ---- Conferma ----

    /// <summary>Cookie e intestazioni del browser valgono solo per l'indirizzo che ha mandato lui.</summary>
    private RichiestaDownload Partenza(string link) =>
        _dalBrowser is { Richiesta: var r } && r.Url == link ? r : new RichiestaDownload { Url = link };

    private bool StessoHost(string link) => string.Equals(Collegamenti.Host(link), Collegamenti.Host(_link.Link[0]), StringComparison.OrdinalIgnoreCase);

    private void SuScarica(object _, RoutedEventArgs e) => Conferma(avvia: true);
    private void SuInPausa(object _, RoutedEventArgs e) => Conferma(avvia: false);
    private void SuAnnulla(object _, RoutedEventArgs e) => Close();

    private async void Conferma(bool avvia)
    {
        if (_link.Link.Count == 0) { Segnala(T("Scrivi almeno un indirizzo http o https."), 0, Indirizzo); return; }
        var cartella = Cartella.Text.Trim();
        if (!Sistema.CartellaAccettabile(cartella)) { Segnala(T("La cartella non è valida: serve un percorso completo, per esempio D:\\Download."), 0, Cartella); return; }
        if (!CampiComuni.LeggiConnessioni(Connessioni.Text, out var connessioni)) { Segnala(T("Le connessioni devono essere un numero da 1 a 256."), 0, Connessioni); return; }
        if (!Formato.LeggiLimite(Limite.Text, out var limite)) { Segnala(T("Non capisco il limite di velocità. Scrivi per esempio «2 MB/s» o «800 KB/s»."), 0, Limite); return; }
        if (UnFileSolo && Avanzate.Problema() is { } problema) { Segnala(problema, 2, Avanzate.Impronta); return; }

        RichiestaDownload Completa(RichiestaDownload r) => r with
        {
            Cartella = cartella,
            Connessioni = connessioni == _regia.Impostazioni.ConnessioniPerFile ? null : connessioni,
            LimiteBytesAlSecondo = limite > 0 ? limite : null,
            AvviaSubito = avvia,
        };
        var specchi = TuttiGliSpecchi();
        List<RichiestaDownload> richieste = UnFileSolo
            ? [Completa(Avanzate.Applica(Partenza(_link.Link[0]))) with { NomeFile = Nome.Text.Trim() is { Length: > 0 } nome ? nome : null, Specchi = specchi.Count > 0 ? specchi : null }]
            : _link.Link.Select(l => Completa(Avanzate.Applica(Partenza(l), cookie: StessoHost(l), impronta: false)) with { NomeFile = null }).ToList();

        IsEnabled = false;
        var rimasti = new List<string>();
        string? errore = null;
        Guid? primo = null;
        foreach (var r in richieste)
        {
            try
            {
                var nuovo = await _regia.Motore.AggiungiAsync(r);
                primo ??= nuovo;
                if (r.Url == _dalBrowser?.Richiesta.Url) Confermato = true;
            }
            catch (Exception x) when (x is not OutOfMemoryException)
            {
                rimasti.Add(r.Url);
                errore ??= Errori.Testo(x);
                Registro.Errore("Aggiunta", x);
            }
        }
        IsEnabled = true;
        _regia.StatoInterfaccia.RicordaCartella(cartella);
        if (errore is not null)
        {
            // Restano nel campo solo gli indirizzi non accettati, cosi' riprovare non crea doppioni.
            if (rimasti.Count < richieste.Count) Indirizzo.Text = string.Join("\r\n", rimasti);
            Segnala(rimasti.Count == 1 ? errore : T($"{rimasti.Count} indirizzi non sono stati aggiunti. {errore}"), 0, Indirizzo);
            return;
        }
        Confermato = true;
        Close();
        if (primo is { } id) _regia.Seleziona(id);
    }

    private void Segnala(string testo, int scheda, UIElement campo)
    {
        Schede.SelectedIndex = scheda;
        Annuncia(Esito, testo, "Errore");
        Dispatcher.BeginInvoke(() => campo.Focus());
    }
}
