using System.Windows;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Versione installata, ultima disponibile, autore e licenza. Il controllo su GitHub parte solo aprendo questa finestra.</summary>
public partial class FinestraInformazioni : FinestraBase
{
    private readonly Regia _regia;
    private readonly CancellationTokenSource _fine = new();
    private Rilascio? _nuovo;

    public FinestraInformazioni(Regia regia)
    {
        _regia = regia;
        InitializeComponent();
        Title = T($"Informazioni su {Marchio.Nome}");
        Simbolo.Source = Icon;
        Nome.Text = Marchio.Nome;
        Installata.Text = Marchio.Versione;
        Autore.Text = Marchio.Autore is { } autore ? T($"Creato da {autore}") : "";
        Autore.Visibility = Marchio.Autore is null ? Visibility.Collapsed : Visibility.Visible;
        Pagina.Visibility = Marchio.Pagina is null ? Visibility.Collapsed : Visibility.Visible;
        Licenza.Text = T("Software libero con licenza GNU GPL versione 3, fornito senza alcuna garanzia. Chi lo ridistribuisce deve conservare la citazione dell'autore.");
        Loaded += async (_, _) => await ControllaAsync();
        Closed += (_, _) => _fine.Cancel();
    }

    private async Task ControllaAsync()
    {
        Riprova.Visibility = Aggiorna.Visibility = RiquadroNovita.Visibility = Visibility.Collapsed;
        Annuncia(Esito, "");
        if (_regia.Aggiornamenti is not { } aggiornamenti)
        {
            Annuncia(Disponibile, T("Il programma non è ancora stato pubblicato"));
            return;
        }
        Annuncia(Disponibile, T("Controllo su GitHub…"));
        try
        {
            var ultimo = await aggiornamenti.UltimoAsync(_fine.Token);
            if (ultimo is null) { Annuncia(Disponibile, T("Nessuna versione pubblicata")); return; }
            if (ultimo.Versione <= aggiornamenti.Installata) { Annuncia(Disponibile, T($"{ultimo.Versione}, sei già aggiornato"), "Riuscito"); return; }

            Annuncia(Disponibile, T($"{ultimo.Versione}, più recente della tua"), "Testo");
            Novita.Text = ultimo.Novita;
            RiquadroNovita.Visibility = ultimo.Novita.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (ultimo.Programma is null) { Annuncia(Esito, T("Questa versione si scarica dalla pagina del progetto.")); return; }
            _nuovo = ultimo;
            Aggiorna.Visibility = Visibility.Visible;
            Annuncia(Esito, T("Il programma si chiude, si aggiorna e si riapre. I download in corso ripartono da dove erano."));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Registro.Errore("Controllo aggiornamenti", e);
            Annuncia(Disponibile, T("Non lo so"));
            Annuncia(Esito, Errori.Testo(e), "Errore");
            Riprova.Visibility = Visibility.Visible;
        }
    }

    private async void SuRiprova(object _, RoutedEventArgs e) => await ControllaAsync();

    private async void SuAggiorna(object _, RoutedEventArgs e)
    {
        if (_nuovo is not { } nuovo || _regia.Aggiornamenti is not { } aggiornamenti) return;
        Aggiorna.IsEnabled = false;
        Avanzamento.Value = 0;
        Avanzamento.Visibility = Visibility.Visible;
        Annuncia(Esito, T("Scarico l'aggiornamento e ne controllo la firma."));
        try
        {
            var installatore = await aggiornamenti.ScaricaAsync(nuovo, _regia.CartellaAggiornamenti, new Progress<double>(v => Avanzamento.Value = v), _fine.Token);
            await _regia.AggiornaAsync(installatore);
        }
        catch (OperationCanceledException) { }
        catch (Exception x)
        {
            Registro.Errore("Aggiornamento", x);
            Annuncia(Esito, Errori.Testo(x), "Errore");
            Aggiorna.IsEnabled = true;
            Avanzamento.Visibility = Visibility.Collapsed;
        }
    }

    private void SuPagina(object _, RoutedEventArgs e) => _regia.Esegui("Apertura pagina del progetto", () => { Sistema.ApriPagina(Marchio.Pagina!); return Task.CompletedTask; });

    private void SuChiudi(object _, RoutedEventArgs e) => Close();
}
