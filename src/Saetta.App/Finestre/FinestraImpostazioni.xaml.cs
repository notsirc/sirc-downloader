using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Saetta.Contratti;

namespace Saetta.App;

public partial class FinestraImpostazioni : FinestraBase
{
    private const int InsiemeMassimo = 20;
    private readonly Regia _regia;
    private readonly bool _avvioPrima;

    /// <summary>Nell'ordine dell'elenco a discesa.</summary>
    private static readonly string[] Lingue = ["Sistema", "Italiano", "English"];

    /// <param name="haBatteria">null = lo si chiede a Windows.</param>
    public FinestraImpostazioni(Regia regia, bool? haBatteria = null)
    {
        _regia = regia;
        InitializeComponent();
        var i = regia.Impostazioni;

        Cartella.ItemsSource = regia.StatoInterfaccia.CartelleRecenti.Append(Sistema.CartellaDownload()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Cartella.Text = CampiComuni.CartellaPredefinita(i);
        CampiComuni.Connessioni(Connessioni, i.ConnessioniPerFile);
        Connessioni.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => CampiComuni.NotaConnessioni(NotaConnessioni, Connessioni)));
        CampiComuni.NotaConnessioni(NotaConnessioni, Connessioni);
        Contemporanei.ItemsSource = new[] { "1", "2", "3", "5", "8" };
        Contemporanei.Text = i.DownloadContemporanei.ToString(Lingua.Cultura);
        CampiComuni.Limiti(Limite, i.LimiteBytesAlSecondo);
        CercaSpecchi.IsChecked = i.CercaSpecchi;

        Conferma.IsChecked = i.ChiediConfermaDalBrowser;
        Sorveglia.IsChecked = i.SorvegliaAppunti;
        AggiornaBrowser();

        AreaNotifica.IsChecked = i.ChiudiNellAreaDiNotifica;
        Avvisa.IsChecked = i.AvvisaAlTermine;
        AvvioWindows.IsChecked = _avvioPrima = Sistema.AvvioConWindows();
        (i.Tema switch { "Chiaro" => TemaChiaro, "Scuro" => TemaScuro, _ => TemaSistema }).IsChecked = true;
        SchedaGrafica.IsChecked = i.UsaSchedaGrafica;
        var stato = regia.StatoInterfaccia;
        ScegliLingua.SelectedIndex = Math.Max(0, Array.IndexOf(Lingue, stato.Lingua));

        TieniSveglio.IsChecked = stato.TieniSveglio;
        ABatteria.IsChecked = stato.SveglioABatteria;
        InAttesa.IsChecked = stato.SveglioInAttesa;
        if (!(haBatteria ?? Veglia.Alimentazione().HaBatteria))
        {
            ABatteria.IsEnabled = false;
            NotaBatteria.Text = T("Questo PC non ha una batteria.");
        }
        Versione.Text = $"{Marchio.Nome} {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
    }

    private void AggiornaBrowser()
    {
        var collegati = _regia.Ponte.Collegati();
        Browser.ItemsSource = collegati;
        StatoPonte.Text = _regia.ProblemaPonte
            ?? (collegati.Count == 0 ? T($"Nessuno. Installa l'estensione nel browser e premi «Collega»: {Marchio.Nome} ti chiederà conferma.") : T("Solo questi browser possono mandare download."));
    }

    private async void SuScollega(object mittente, RoutedEventArgs e)
    {
        var id = (string)((Button)mittente).Tag;
        var nome = _regia.Ponte.Collegati().FirstOrDefault(b => b.Id == id)?.Nome ?? T("il browser");
        if (Dialogo.Chiedi(this, T($"Scollegare {nome}?"), T("Non potrà più mandare download finché non lo colleghi di nuovo."), [T("Scollega"), T("Annulla")]).Scelta != 0) return;
        try { await _regia.Ponte.ScollegaAsync(id); }
        catch (Exception x) { Registro.Errore("Scollega browser", x); Annuncia(Esito, Errori.Testo(x), "Errore"); }
        AggiornaBrowser();
    }

    private void SuSfoglia(object _, RoutedEventArgs e) => CampiComuni.Sfoglia(this, Cartella);

    private async void SuSalva(object _, RoutedEventArgs e)
    {
        var cartella = Cartella.Text.Trim();
        if (cartella.Length > 0 && !Sistema.CartellaAccettabile(cartella)) { Segnala(T("La cartella non è valida: serve un percorso completo, per esempio D:\\Download."), Cartella); return; }
        if (!CampiComuni.LeggiConnessioni(Connessioni.Text, out var connessioni)) { Segnala(T("Le connessioni devono essere un numero da 1 a 256."), Connessioni); return; }
        if (!int.TryParse(Contemporanei.Text.Trim(), out var insieme) || insieme is < 1 or > InsiemeMassimo) { Segnala(T($"I download insieme devono essere un numero da 1 a {InsiemeMassimo}."), Contemporanei); return; }
        if (!Formato.LeggiLimite(Limite.Text, out var limite)) { Segnala(T("Non capisco il limite di velocità. Scrivi per esempio «2 MB/s» o «Nessun limite»."), Limite); return; }

        var nuove = _regia.Impostazioni with
        {
            // Vuota = segue la cartella Download di Windows anche se l'utente la sposta.
            CartellaPredefinita = string.Equals(cartella, Sistema.CartellaDownload(), StringComparison.OrdinalIgnoreCase) ? "" : cartella,
            ConnessioniPerFile = connessioni,
            DownloadContemporanei = insieme,
            LimiteBytesAlSecondo = limite,
            CercaSpecchi = CercaSpecchi.IsChecked == true,
            ChiediConfermaDalBrowser = Conferma.IsChecked == true,
            SorvegliaAppunti = Sorveglia.IsChecked == true,
            ChiudiNellAreaDiNotifica = AreaNotifica.IsChecked == true,
            AvvisaAlTermine = Avvisa.IsChecked == true,
            UsaSchedaGrafica = SchedaGrafica.IsChecked == true,
            Tema = TemaChiaro.IsChecked == true ? "Chiaro" : TemaScuro.IsChecked == true ? "Scuro" : "Sistema",
        };
        Salva.IsEnabled = false;
        try
        {
            await _regia.SalvaImpostazioniAsync(nuove);
            _regia.SalvaInterfaccia(Lingue[ScegliLingua.SelectedIndex], new(TieniSveglio.IsChecked == true, ABatteria.IsChecked == true, InAttesa.IsChecked == true));
            // Il registro di Windows si tocca solo se l'utente ha cambiato la casella.
            var avvio = AvvioWindows.IsChecked == true;
            if (avvio != _avvioPrima) Sistema.ImpostaAvvioConWindows(avvio);
            Close();
        }
        catch (Exception x)
        {
            Registro.Errore("Salvataggio impostazioni", x);
            Annuncia(Esito, T($"Impostazioni non salvate. {Errori.Testo(x)}"), "Errore");
            Salva.IsEnabled = true;
        }
    }

    private void Segnala(string testo, UIElement campo)
    {
        Schede.SelectedIndex = 0;
        Annuncia(Esito, testo, "Errore");
        Dispatcher.BeginInvoke(() => campo.Focus());
    }
}
