using System.Windows;
using System.Windows.Controls;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Domande e avvisi. L'ultima risposta e' sempre quella prudente: vale per Invio, Esc e chiusura.</summary>
public partial class Dialogo : FinestraBase
{
    private int _scelta;

    private Dialogo(Window? proprietario, string intestazione, string testo, string[] risposte, string? opzione)
    {
        InitializeComponent();
        Title = Marchio.Nome;
        Intestazione.Text = intestazione;
        Testo.Text = testo;
        _scelta = risposte.Length - 1;
        if (proprietario is { IsVisible: true }) Owner = proprietario;
        else { WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; Topmost = true; }
        if (opzione is not null)
        {
            Opzione.Content = new TextBlock { Text = opzione, TextWrapping = TextWrapping.Wrap };
            Opzione.Visibility = Visibility.Visible;
        }
        for (var i = 0; i < risposte.Length; i++)
        {
            var indice = i;
            var prudente = i == risposte.Length - 1;
            var pulsante = new Button { Content = risposte[i], Margin = new Thickness(0, 0, 8, 8), IsDefault = prudente, IsCancel = prudente, MinWidth = 88 };
            pulsante.SetResourceReference(StyleProperty, prudente ? "PulsantePrimario" : "Pulsante");
            pulsante.Click += (_, _) => { _scelta = indice; DialogResult = true; };
            Pulsanti.Children.Add(pulsante);
            if (prudente) Loaded += (_, _) => pulsante.Focus();
        }
    }

    /// <summary>Indice della risposta scelta e stato della casella facoltativa.</summary>
    public static (int Scelta, bool Opzione) Chiedi(Window? proprietario, string intestazione, string testo, string[] risposte, string? opzione = null)
    {
#if FINTO
        if (Prove.RispondiAlDialogo is { } rispondi) return rispondi(intestazione, testo, risposte);
#endif
        var d = new Dialogo(proprietario, intestazione, testo, risposte, opzione);
        d.ShowDialog();
        return (d._scelta, d.Opzione.IsChecked == true);
    }

    public static void Avvisa(Window? proprietario, string intestazione, string testo) => Chiedi(proprietario, intestazione, testo, [T("Ho capito")]);

#if FINTO
    public static Dialogo PerCattura(string intestazione, string testo, string[] risposte, string? opzione) => new(null, intestazione, testo, risposte, opzione);
#endif
}
