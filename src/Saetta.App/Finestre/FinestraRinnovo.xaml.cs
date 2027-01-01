using System.Windows;
using System.Windows.Controls;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Rinnovo di un link scaduto. Resta aperta in attesa del download giusto dal browser, oppure prende un link incollato.
/// I byte gia' presenti non si toccano finche' il motore non ha confrontato il file nuovo.
/// </summary>
public partial class FinestraRinnovo : FinestraBase
{
    private readonly Regia _regia;
    private readonly CancellationTokenSource _fine = new();
    private RichiestaDownload? _ultima;
    /// <summary>Il browser ha gia' ceduto questo download: se la finestra si chiude senza usarlo va detto.</summary>
    public DownloadDalBrowser? Ceduto { get; private set; }
    private bool _occupata;

    public VoceDownload Voce { get; private set; }
    public bool InAttesa { get; private set; }

    public FinestraRinnovo(Regia regia, VoceDownload voce)
    {
        _regia = regia;
        Voce = voce;
        InitializeComponent();
        Nome.Text = voce.NomeFile;
        Nome.ToolTip = voce.NomeFile;
        var (prima, poi) = voce.Stato switch
        {
            StatoDownload.LinkScaduto => (T("Il sito non accetta più il vecchio indirizzo: molti link valgono solo per poche ore."), T("Con un link nuovo si continua da lì.")),
            StatoDownload.FileCambiato => (T("A quell'indirizzo ora c'è un file diverso."), T("Se trovi altrove il file originale, si continua da lì.")),
            _ => (T("Puoi sostituire l'indirizzo di questo download."), T("Si continua da lì.")),
        };
        Situazione.Text = voce.Scaricati > 0 ? $"{prima} {T($"{Formato.Dimensione(voce.Scaricati)} già scaricati restano al sicuro.")} {poi}" : $"{prima} {poi}";

        var host = Collegamenti.Host(voce.PaginaOrigine);
        var paginaNota = Collegamenti.Valido(voce.PaginaOrigine);
        ApriPagina.Content = paginaNota ? T($"_Apri {host} e aspetta") : T("_Aspetta il download dal browser");
        Istruzioni.Text = paginaNota
            ? T($"Apro la pagina da cui era partito. Lì premi di nuovo il pulsante di download: {Marchio.Nome} riconosce il file e continua.")
            : T($"Non so da quale pagina era partito. Aprila tu nel browser e premi di nuovo il pulsante di download: {Marchio.Nome} riconosce il file e continua.");
        if (regia.Ponte.Porta == 0 || regia.Ponte.Collegati().Count == 0)
            Istruzioni.Text += " " + T("Serve l'estensione collegata al browser; se non ce l'hai, copia il link e incollalo qui sotto.");
        Closed += SuChiusa;
    }

    // ---- Attesa dal browser ----

    private void SuApriPagina(object _, RoutedEventArgs e)
    {
        try { if (Collegamenti.Valido(Voce.PaginaOrigine)) Sistema.ApriPagina(Voce.PaginaOrigine!); }
        catch (Exception x) { Registro.Errore("Apertura pagina", x); Esito(T("La pagina non si è aperta"), Errori.Testo(x)); return; }
        InAttesa = true;
        Riquadro.Visibility = Visibility.Collapsed;
        ApriPagina.Content = T("Riapri la pagina");
        InAttesaRiquadro.Visibility = Visibility.Visible;
        var cosa = Voce.Dimensione is { } d ? T($"«{Voce.NomeFile}» o un file da {Formato.Dimensione(d)}") : $"«{Voce.NomeFile}»";
        Annuncia(AttesaTesto, T($"Aspetto {cosa}. Puoi lasciare aperta questa finestra e tornare al browser."));
    }

    /// <summary>Dal browser e' arrivato un download compatibile per nome o dimensione.</summary>
    public async Task Arrivato(DownloadDalBrowser download)
    {
        Ceduto = download;
        MostraDavanti();
        await Prova(download.Richiesta, forza: false);
    }

    public void ArrivatoAltro(string nome) =>
        Annuncia(AttesaTesto, T($"È arrivato un altro file, «{nome}»: lo tratto come download separato. Continuo ad aspettare «{Voce.NomeFile}»."));

    // ---- Link incollato ----

    private void SuLinkNuovo(object _, TextChangedEventArgs e) => UsaLink.IsEnabled = !_occupata && Collegamenti.Valido(LinkNuovo.Text.Trim());

    private async void SuUsaLink(object _, RoutedEventArgs e) => await Prova(Collegamenti.DaIncollato(LinkNuovo.Text.Trim(), Voce), forza: false);

    // ---- Confronto ----

    private async Task Prova(RichiestaDownload nuovo, bool forza)
    {
        if (_occupata) return;
        _occupata = true;
        _ultima = nuovo;
        Scelte.IsEnabled = false;
        Azioni.Visibility = Visibility.Collapsed;
        Esito(T("Confronto i file"), T("Chiedo al server alcuni pezzi e li confronto con quelli già su disco."), neutro: true);
        try
        {
            var esito = await _regia.Motore.SostituisciLinkAsync(Voce.Id, nuovo, forza, _fine.Token);
            if (_fine.IsCancellationRequested) return;
            if (esito == EsitoNuovoLink.Accettato)
            {
                Ceduto = null;
                _regia.Seleziona(Voce.Id);
                Close();
                return;
            }
            Spiega(esito);
        }
        catch (OperationCanceledException) { }
        catch (Exception x) { Registro.Errore("Rinnovo link", x); Esito(T("Il link non è stato cambiato"), Errori.Testo(x)); }
        finally
        {
            _occupata = false;
            Scelte.IsEnabled = true;
            UsaLink.IsEnabled = Collegamenti.Valido(LinkNuovo.Text.Trim());
        }
    }

    /// <summary>Titolo e spiegazione di ogni esito che non cambia nulla.</summary>
    public static (string Titolo, string Testo) Parole(EsitoNuovoLink esito) => esito switch
    {
        EsitoNuovoLink.Accettato => (T("È lo stesso file"), T("Il download continua da dove si era fermato.")),
        EsitoNuovoLink.FileDiverso => (T("È un file diverso"), T("Dimensione o contenuto non coincidono con la parte già scaricata. Non ho cambiato nulla: puoi cercare un altro link, oppure scaricare questo file a parte.")),
        EsitoNuovoLink.NonRaggiungibile => (T("Il link nuovo non funziona"), T("Il server non risponde o rifiuta l'indirizzo. Non ho cambiato nulla: controlla di averlo copiato tutto e riprova.")),
        _ => (T("Non posso controllare se è lo stesso file"), T("Il server non permette di leggere pezzi del file, quindi non c'è confronto. Se sei certo che sia lo stesso, continua: se invece fosse diverso, il risultato sarebbe rovinato. In dubbio, ricomincia da zero.")),
    };

    private void Spiega(EsitoNuovoLink esito)
    {
        var (titolo, testo) = Parole(esito);
        Esito(titolo, testo);
        Forza.Visibility = esito == EsitoNuovoLink.NonVerificabile ? Visibility.Visible : Visibility.Collapsed;
        Ricomincia.Visibility = esito == EsitoNuovoLink.NonVerificabile ? Visibility.Visible : Visibility.Collapsed;
        ComeNuovo.Visibility = esito == EsitoNuovoLink.FileDiverso ? Visibility.Visible : Visibility.Collapsed;
        Azioni.Visibility = esito == EsitoNuovoLink.NonRaggiungibile ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Esito(string titolo, string testo, bool neutro = false)
    {
        Riquadro.Visibility = Visibility.Visible;
        Riquadro.SetResourceReference(Border.BackgroundProperty, neutro ? "Superficie" : "AttenzioneFondo");
        Riquadro.SetResourceReference(Border.BorderBrushProperty, neutro ? "Filo" : "AttenzioneBordo");
        EsitoTitolo.Text = titolo;
        Azioni.Visibility = Visibility.Collapsed;
        Annuncia(EsitoTesto, testo, "Testo");
    }

    private async void SuForza(object _, RoutedEventArgs e) { if (_ultima is { } u) await Prova(u, forza: true); }

    private async void SuComeNuovo(object _, RoutedEventArgs e)
    {
        if (_ultima is not { } u) return;
        try
        {
            var id = await _regia.Motore.AggiungiAsync(u with { Cartella = Voce.Cartella });
            Ceduto = null;
            _regia.Seleziona(id);
            Close();
        }
        catch (Exception x) { Registro.Errore("Aggiunta dal rinnovo", x); Esito(T("Il download non è partito"), Errori.Testo(x)); }
    }

    /// <summary>
    /// Il motore riparte dall'indirizzo che ha: prima gli si passa quello nuovo, poi si butta il parziale.
    /// </summary>
    private async void SuRicomincia(object _, RoutedEventArgs e)
    {
        if (_ultima is not { } u || _regia.Elenco.Trova(Voce.Id) is not { } voce || !_regia.ConfermaRicomincia(voce)) return;
        await Prova(u, forza: true);
        if (!IsLoaded) _regia.Esegui("Ricomincia", () => _regia.Motore.RicominciaAsync(Voce.Id));
    }

    private void SuChiudi(object _, RoutedEventArgs e) => Close();

    private void SuChiusa(object? _, EventArgs e)
    {
        InAttesa = false;
        _fine.Cancel();
        if (Ceduto is { } perso) _regia.AvvisaPerso(perso);
    }
}
