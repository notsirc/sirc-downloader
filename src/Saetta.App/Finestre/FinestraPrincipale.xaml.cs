using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Saetta.Contratti;

namespace Saetta.App;

public partial class FinestraPrincipale : FinestraBase
{
    private readonly Regia _regia;
    private readonly ElencoVista _elenco;
    private bool _chiusuraVera;

    /// <summary>Cio' che si ritrova riaprendo la finestra, oltre a posizione e filtro che stanno gia' altrove.</summary>
    /// <param name="Larghezza">Larghezza dell'elenco a cui valgono le colonne.</param>
    /// <param name="Dettagli">Altezza dei dettagli, se l'ha scelta l'utente.</param>
    public sealed record Aspetto(IReadOnlyList<Guid> Scelte, IReadOnlyList<double> Colonne, double Larghezza, GridLength? Dettagli);
    private Aspetto? _daRimettere;

    public FinestraPrincipale(Regia regia, Aspetto? prima = null)
    {
        _regia = regia;
        _elenco = regia.Elenco;
        InitializeComponent();
        Title = Marchio.Nome;
        Dettagli.Regia = regia;
        Elenco.ItemsSource = _elenco.Vista;
        _elenco.Aggiornato += SuAggiornato;
        if (prima is not null) Rimetti(prima);

        InputBindings.Add(new KeyBinding(new Comando(() => _regia.ApriAggiungi()), Key.N, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Comando(IncollaLink), Key.V, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Comando(_regia.ApriInformazioni), Key.F1, ModifierKeys.None));
        DragOver += SuTrascina;
        Drop += SuRilascio;
        SuAggiornato();
    }

    private void Rimetti(Aspetto prima)
    {
        _daRimettere = prima;
        foreach (var filtro in Filtri.Children.OfType<RadioButton>())
            if ((string)filtro.Tag == _elenco.Filtro.ToString()) filtro.IsChecked = true;
        // La prima colonna si adatta alla finestra: la rimette SuLarghezza.
        for (var i = 1; i < prima.Colonne.Count; i++) Colonne.Columns[i].Width = prima.Colonne[i];
        if (prima.Dettagli is { } altezza) { RigaDettagli.Height = altezza; _altezzaScelta = true; }
        var scelte = prima.Scelte.Select(_elenco.Trova).OfType<VoceVista>().Where(v => _elenco.Vista.Contains(v)).ToList();
        foreach (var v in scelte) Elenco.SelectedItems.Add(v);
        if (scelte.Count > 0) Loaded += (_, _) => Elenco.ScrollIntoView(scelte[0]);
    }

    private List<VoceVista> Scelte => Elenco.SelectedItems.Cast<VoceVista>().ToList();

    // ---- Aggiornamento ----

    private void SuAggiornato()
    {
        TestoFiltro(FiltroTutti, "Tutti", Filtro.Tutti);
        TestoFiltro(FiltroInCorso, "In corso", Filtro.InCorso);
        TestoFiltro(FiltroCompletati, "Completati", Filtro.Completati);
        TestoFiltro(FiltroDaSistemare, "Da sistemare", Filtro.DaSistemare);

        var attivi = _elenco.Quanti(StatoDownload.InCorso);
        Velocita.Text = Formato.Velocita(_elenco.VelocitaTotale);
        var parti = new List<string>();
        if (attivi > 0) parti.Add($"{attivi} al lavoro");
        if (_elenco.Quanti(StatoDownload.InCoda) is > 0 and var coda) parti.Add($"{coda} in coda");
        if (_elenco.Quanti(StatoDownload.InPausa) is > 0 and var pausa) parti.Add($"{pausa} in pausa");
        if (_elenco.Quanti(Filtro.DaSistemare) is > 0 and var sistemare) parti.Add($"{sistemare} da sistemare");
        Riepilogo.Text = _regia.ProblemaPonte ?? (parti.Count > 0 ? string.Join(", ", parti) : "Nessun download attivo");
        var limite = _regia.Impostazioni.LimiteBytesAlSecondo;
        LimiteTotale.Content = limite > 0 ? $"Limite totale: {Formato.Velocita(limite)}" : "Nessun limite totale";

        AggiornaVuoto();
        AggiornaPulsanti();
        Dettagli.Aggiorna();
    }

    /// <summary>Per i cambi che non arrivano dal motore, come il limite totale.</summary>
    public void Riepiloga() => SuAggiornato();

    private void TestoFiltro(RadioButton filtro, string nome, Filtro quale)
    {
        var testo = $"{nome}  {_elenco.Quanti(quale)}";
        if (!Equals(filtro.Content, testo)) filtro.Content = testo;
    }

    private void AggiornaVuoto()
    {
        var vuoto = _elenco.Vista.Count == 0;
        ElencoVuoto.Visibility = vuoto ? Visibility.Visible : Visibility.Collapsed;
        if (!vuoto) return;
        (VuotoTitolo.Text, VuotoTesto.Text) = _elenco.Filtro switch
        {
            Filtro.InCorso => ("Nessun download in corso", "Qui trovi quelli attivi, in coda e in pausa."),
            Filtro.Completati => ("Ancora nessun file completato", "I download finiti restano elencati qui finché non li togli."),
            Filtro.DaSistemare => ("Niente da sistemare", "Qui compaiono i download con il link scaduto o con un errore."),
            _ => ("Nessun download", "Trascina qui un link, oppure copialo e premi Ctrl+V."),
        };
    }

    private void AggiornaPulsanti()
    {
        var scelte = Scelte;
        Avvia.IsEnabled = scelte.Any(v => v.Avviabile);
        Pausa.IsEnabled = scelte.Any(v => v.InMoto);
        Rimuovi.IsEnabled = scelte.Count > 0;
    }

    private void SuFiltro(object mittente, RoutedEventArgs e)
    {
        if (_elenco is null || !IsInitialized) return;
        _elenco.Filtra(Enum.Parse<Filtro>((string)((RadioButton)mittente).Tag));
        AggiornaVuoto();
    }

    public void SelezionaVoce(Guid id)
    {
        if (_elenco.Trova(id) is not { } voce) return;
        if (!_elenco.Vista.Contains(voce)) FiltroTutti.IsChecked = true;
        Elenco.SelectedItem = voce;
        Elenco.ScrollIntoView(voce);
    }

    private void SuSelezione(object _, SelectionChangedEventArgs e)
    {
        Dettagli.Mostra(Elenco.SelectedItems.Count == 1 ? (VoceVista)Elenco.SelectedItem : null);
        AggiornaPulsanti();
    }

    // ---- Altezza dei dettagli: segue la finestra finche' l'utente non la sceglie ----

    private bool _altezzaScelta;

    private void SuDivisore(object _, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => _altezzaScelta = true;
    private void SuDivisoreTasto(object _, KeyEventArgs e) => _altezzaScelta |= e.Key is Key.Up or Key.Down;

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (info.HeightChanged && !_altezzaScelta) RigaDettagli.Height = new GridLength(Math.Clamp(ActualHeight * 0.4, 244, 316));
    }

    /// <summary>La colonna Nome prende lo spazio lasciato dalle altre.</summary>
    private void SuLarghezza(object _, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        if (_daRimettere is { Colonne: [var nome, ..], Larghezza: var larghezza } && Math.Abs(larghezza - Elenco.ActualWidth) < 1)
        {
            Colonne.Columns[0].Width = nome;
            _daRimettere = null;
            return;
        }
        var altre = Colonne.Columns.Skip(1).Sum(c => c.Width);
        Colonne.Columns[0].Width = Math.Max(180, Elenco.ActualWidth - altre - 18);
    }

    // ---- Comandi ----

    private void SuAggiungi(object _, RoutedEventArgs e) => _regia.ApriAggiungi();
    private void SuImporta(object _, RoutedEventArgs e) => _regia.ApriImporta();
    private void SuImpostazioni(object _, RoutedEventArgs e) => _regia.ApriImpostazioni();
    private void SuInformazioni(object _, RoutedEventArgs e) => _regia.ApriInformazioni();
    private void SuAvvia(object _, RoutedEventArgs e) => _regia.Avvia(Scelte);
    private void SuPausa(object _, RoutedEventArgs e) => _regia.Pausa(Scelte);
    private void SuRimuovi(object _, RoutedEventArgs e) => _regia.Rimuovi(Scelte);
    private void SuApri(object _, RoutedEventArgs e) { if (Scelte is [var v]) _regia.ApriFile(v); }
    private void SuApriCartella(object _, RoutedEventArgs e) { if (Scelte is [var v, ..]) _regia.ApriCartella(v); }
    private void SuCopiaLink(object _, RoutedEventArgs e) => _regia.CopiaLink(string.Join("\r\n", Scelte.Select(v => v.Voce.Url)));
    private void SuRinnova(object _, RoutedEventArgs e) { if (Scelte is [var v]) _regia.ApriRinnovo(v); }
    private void SuSpecchio(object _, RoutedEventArgs e) { if (Scelte is [var v]) _regia.ApriSpecchi(v); }
    private void SuLimite(object _, RoutedEventArgs e) => _regia.CambiaLimite(Scelte);
    private void SuLimiteTotale(object _, RoutedEventArgs e) => _regia.CambiaLimiteTotale();
    private void SuRicomincia(object _, RoutedEventArgs e) { if (Scelte is [var v]) _regia.Ricomincia(v); }

    private void SuDoppioClic(object _, MouseButtonEventArgs e)
    {
        // Doppio clic su barra di scorrimento o intestazione: non riguarda una voce.
        if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(Elenco, (DependencyObject)e.OriginalSource) is ListViewItem { DataContext: VoceVista v })
            _regia.ApriFile(v);
    }

    private void SuTasto(object _, KeyEventArgs e)
    {
        var scelte = Scelte;
        if (scelte.Count == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Delete: _regia.Rimuovi(scelte); break;
            case Key.Enter: if (scelte is [var v]) _regia.ApriFile(v); break;
            // Se almeno uno lavora si mettono tutti in pausa, altrimenti ripartono.
            case Key.Space: if (scelte.Any(s => s.InMoto)) _regia.Pausa(scelte); else _regia.Avvia(scelte); break;
            default: return;
        }
        e.Handled = true;
    }

    private void SuMenuAperto(object mittente, RoutedEventArgs e)
    {
        var scelte = Scelte;
        var menu = (ContextMenu)mittente;
        if (scelte.Count == 0) { menu.IsOpen = false; return; }
        var una = scelte.Count == 1 ? scelte[0] : null;
        foreach (var voce in menu.Items.OfType<MenuItem>())
        {
            voce.IsEnabled = voce.Name switch
            {
                nameof(MenuApri) => una is { Finito: true },
                nameof(MenuCartella) or nameof(MenuRicomincia) => una is not null,
                nameof(MenuAvvia) => scelte.Any(v => v.Avviabile),
                nameof(MenuPausa) => scelte.Any(v => v.InMoto),
                nameof(MenuRinnova) or nameof(MenuSpecchio) => una is { Finito: false },
                nameof(MenuLimite) => scelte.Any(v => !v.Finito),
                _ => true,
            };
        }
    }

    private void IncollaLink()
    {
        var link = Appunti.Link();
        if (link.Count > 0) _regia.ApriAggiungi(link);
        else _regia.ApriAggiungi(avviso: "Negli appunti non c'è un link http o https. Copialo dal browser e riprova.");
    }

    // ---- Trascinamento ----

    private static string? TestoTrascinato(IDataObject dati)
    {
        foreach (var formato in new[] { DataFormats.UnicodeText, DataFormats.Text })
            if (dati.GetDataPresent(formato) && dati.GetData(formato) is string testo) return testo;
        return null;
    }

    private static string? ParzialeTrascinato(IDataObject dati) =>
        dati.GetDataPresent(DataFormats.FileDrop) && dati.GetData(DataFormats.FileDrop) is string[] { Length: 1 } file && FinestraImporta.EParziale(file[0]) ? file[0] : null;

    private void SuTrascina(object _, DragEventArgs e)
    {
        var va = Collegamenti.Leggi(TestoTrascinato(e.Data)).Link.Count > 0 || ParzialeTrascinato(e.Data) is not null;
        e.Effects = !va ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void SuRilascio(object _, DragEventArgs e)
    {
        var link = Collegamenti.Leggi(TestoTrascinato(e.Data)).Link;
        var parziale = ParzialeTrascinato(e.Data);
        e.Handled = true;
        // Il browser da cui si trascina resta bloccato finche' il gestore non ritorna: la finestra si apre dopo.
        if (link.Count > 0) Dispatcher.BeginInvoke(() => _regia.ApriAggiungi(link));
        else if (parziale is not null) Dispatcher.BeginInvoke(() => _regia.ApriImporta(parziale));
    }

    // ---- Finestra ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _regia.StatoInterfaccia.Ripristina(this);
    }

    /// <summary>Chiude davvero, senza passare dall'area di notifica.</summary>
    public void ChiudiDavvero()
    {
        _chiusuraVera = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _regia.StatoInterfaccia.Ricorda(this);
        if (!_chiusuraVera) e.Cancel = !_regia.SuChiusuraFinestra();
    }

    protected override void OnClosed(EventArgs e)
    {
        var aspetto = new Aspetto(Scelte.Select(v => v.Id).ToList(), Colonne.Columns.Select(c => c.Width).ToList(), Elenco.ActualWidth, _altezzaScelta ? RigaDettagli.Height : null);
        // Tutto cio' che vive piu' della finestra deve dimenticarla, altrimenti resterebbe in memoria.
        _elenco.Aggiornato -= SuAggiornato;
        Elenco.ItemsSource = null;
        _regia.SuFinestraChiusa(aspetto);
        base.OnClosed(e);
    }

    private sealed class Comando(Action azione) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => azione();
    }
}
