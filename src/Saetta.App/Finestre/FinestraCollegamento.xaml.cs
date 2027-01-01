using System.Windows;
using System.Windows.Automation;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Richiesta di abbinamento di un browser. Chiudere, premere Esc o lasciar scadere equivale a rifiutare.</summary>
public partial class FinestraCollegamento : FinestraBase
{
    private bool _collega;

    public FinestraCollegamento(string nome, string codice)
    {
        InitializeComponent();
        // Il nome lo scrive l'estensione: si mostra ripulito e corto, mai interpretato.
        var pulito = new string(nome.Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        if (pulito.Length == 0) pulito = T("un browser sconosciuto");
        Domanda.Text = T($"Collegare {pulito}?");
        Spiegazione.Text = T($"Potrà mandare i suoi download a {Marchio.Nome}. Puoi scollegarlo quando vuoi dalle impostazioni.");
        var cifre = new string(codice.Where(char.IsAsciiDigit).Take(6).ToArray());
        Codice.Text = cifre.Length == 6 ? $"{cifre[..3]} {cifre[3..]}" : T("Codice non valido");
        Collega.IsEnabled = cifre.Length == 6;
        AutomationProperties.SetName(Codice, T($"Codice: {string.Join(" ", cifre.ToCharArray())}"));
        Loaded += (_, _) => Rifiuta.Focus();
    }

    /// <summary>Va chiamato dal thread dell'interfaccia.</summary>
    public static async Task<bool> ChiediAsync(string nome, string codice, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        var finestra = new FinestraCollegamento(nome, codice);
        var chiusa = new TaskCompletionSource();
        finestra.Closed += (_, _) => chiusa.TrySetResult();
        await using var _ = ct.Register(() => finestra.Dispatcher.BeginInvoke(() => { finestra._collega = false; finestra.Close(); }));
        finestra.Show();
        finestra.Activate();
        await chiusa.Task;
        return finestra._collega && !ct.IsCancellationRequested;
    }

    private void SuCollega(object _, RoutedEventArgs e) { _collega = true; Close(); }
    private void SuRifiuta(object _, RoutedEventArgs e) => Close();
}
