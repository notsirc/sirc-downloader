using System.Windows;

namespace Saetta.App;

public partial class FinestraLimite : FinestraBase
{
    public long Valore { get; private set; }

    public FinestraLimite(string oggetto, long? attuale)
    {
        InitializeComponent();
        Oggetto.Text = oggetto;
        CampiComuni.Limiti(Limite, attuale);
        Loaded += (_, _) => Limite.Focus();
    }

    private void SuApplica(object _, RoutedEventArgs e)
    {
        if (!Formato.LeggiLimite(Limite.Text, out var valore))
        {
            Annuncia(Nota, T("Non capisco questo valore. Scrivi per esempio «2 MB/s», «800 KB/s» o «Nessun limite»."), "Errore");
            Limite.Focus();
            return;
        }
        Valore = valore;
        DialogResult = true;
    }
}
