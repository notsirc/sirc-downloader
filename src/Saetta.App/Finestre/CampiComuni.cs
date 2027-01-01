using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Campi che si ripetono in piu' finestre: cartella, connessioni e limite.</summary>
public static class CampiComuni
{
    public static string CartellaPredefinita(Impostazioni i) => string.IsNullOrWhiteSpace(i.CartellaPredefinita) ? Sistema.CartellaDownload() : i.CartellaPredefinita;

    public static void Cartelle(ComboBox campo, Regia regia)
    {
        var predefinita = CartellaPredefinita(regia.Impostazioni);
        campo.ItemsSource = regia.StatoInterfaccia.CartelleRecenti.Append(predefinita).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        campo.Text = regia.StatoInterfaccia.CartelleRecenti.FirstOrDefault() ?? predefinita;
    }

    public static void Connessioni(ComboBox campo, int valore)
    {
        campo.ItemsSource = new[] { "1", "2", "4", "8", "16", "32", "64", "128", "256" };
        campo.Text = valore.ToString(Lingua.Cultura);
    }

    public static void Limiti(ComboBox campo, long? valore = null)
    {
        campo.ItemsSource = new[] { T("Nessun limite"), "512 KB/s", "1 MB/s", "2 MB/s", "5 MB/s", "10 MB/s", "25 MB/s" };
        campo.Text = Formato.Limite(valore);
    }

    public static bool LeggiConnessioni(string testo, out int valore) =>
        int.TryParse(testo.Trim(), out valore) && valore is >= Impostazioni.ConnessioniMinime and <= Impostazioni.ConnessioniMassime;

    public static void NotaConnessioni(TextBlock nota, ComboBox campo)
    {
        var valide = LeggiConnessioni(campo.Text, out var quante);
        nota.Text = !valide ? T("Da 1 a 256.")
            : quante > 32 ? T("Oltre 32 serve di rado, e alcuni server bloccano o rallentano chi ne apre così tante. Se succede, scendo da solo.")
            : T("Da 8 a 16 vanno bene quasi sempre. Oltre 32 serve di rado e alcuni server bloccano.");
        nota.SetResourceReference(TextBlock.ForegroundProperty, !valide || quante > 32 ? "Attenzione" : "TestoTenue");
    }

    public static void Sfoglia(Window proprietario, ComboBox campo)
    {
        var scelta = new OpenFolderDialog { Title = T("Scegli la cartella di destinazione") };
        if (Directory.Exists(campo.Text)) scelta.InitialDirectory = campo.Text;
        if (scelta.ShowDialog(proprietario) == true) campo.Text = scelta.FolderName;
    }
}
