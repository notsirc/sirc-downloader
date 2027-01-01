using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Saetta.Contratti;

namespace Saetta.App;

public partial class FinestraImporta : FinestraBase
{
    private static readonly string[] Estensioni = [".crdownload", ".part", ".partial", ".download", ".opdownload"];
    private readonly Regia _regia;
    private CancellationTokenSource? _lavoro;
    private string _proposto = "";

    public FinestraImporta(Regia regia, string? parziale)
    {
        _regia = regia;
        InitializeComponent();
        CampiComuni.Cartelle(Cartella, regia);
        if (Appunti.Link() is [var link]) Indirizzo.Text = link;
        if (parziale is not null) Parziale.Text = parziale;
        Closed += (_, _) => _lavoro?.Cancel();
        Loaded += (_, _) => Parziale.Focus();
    }

    public static bool EParziale(string percorso) => Estensioni.Contains(Path.GetExtension(percorso), StringComparer.OrdinalIgnoreCase);

    /// <summary>"video.mp4.part" dice il nome vero; "Non confermato 12345.crdownload" no.</summary>
    public static string NomeDaParziale(string percorso)
    {
        if (!EParziale(percorso)) return "";
        var nome = Path.GetFileNameWithoutExtension(percorso);
        return Path.HasExtension(nome) ? nome : "";
    }

    private void SuCampi(object _, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        var percorso = Parziale.Text.Trim().Trim('"');
        FileInfo? file = null;
        try { if (Path.IsPathFullyQualified(percorso)) file = new FileInfo(percorso); }
        catch (Exception x) when (x is ArgumentException or NotSupportedException or IOException) { }
        var esiste = file is { Exists: true };
        NotaFile.Text = percorso.Length == 0 ? "" : esiste ? T($"{Formato.Dimensione(file!.Length)} da controllare. Serve altrettanto spazio per la copia.") : T("Questo file non c'è.");
        if (Nome.Text == _proposto) Nome.Text = _proposto = NomeDaParziale(percorso);
        Importa.IsEnabled = esiste && Collegamenti.Valido(Indirizzo.Text.Trim());
    }

    private void SuSfogliaFile(object _, RoutedEventArgs e)
    {
        var scelta = new OpenFileDialog
        {
            Title = T("Scegli il file parziale"),
            Filter = $"{T("Download incompleti")}|{string.Join(";", Estensioni.Select(x => "*" + x))}|{T("Tutti i file")}|*.*",
        };
        if (scelta.ShowDialog(this) == true) Parziale.Text = scelta.FileName;
    }

    private void SuSfogliaCartella(object _, RoutedEventArgs e) => CampiComuni.Sfoglia(this, Cartella);
    private void SuAnnulla(object _, RoutedEventArgs e) => Close();

    private async void SuImporta(object _, RoutedEventArgs e)
    {
        var cartella = Cartella.Text.Trim();
        if (!Sistema.CartellaAccettabile(cartella)) { Annuncia(Esito, T("La cartella non è valida: serve un percorso completo, per esempio D:\\Download."), "Errore"); Cartella.Focus(); return; }
        if (Avanzate.Problema() is { } problema) { Annuncia(Esito, problema, "Errore"); return; }

        var lavoro = _lavoro = new CancellationTokenSource();
        Campi.IsEnabled = Importa.IsEnabled = false;
        Attesa.Visibility = Visibility.Visible;
        Annuncia(Esito, T("Copio il file e confronto i pezzi con il server. Con file grandi servono alcuni minuti."));
        try
        {
            var richiesta = Avanzate.Applica(new RichiestaDownload { Url = Indirizzo.Text.Trim() }) with
            {
                Cartella = cartella,
                NomeFile = Nome.Text.Trim() is { Length: > 0 } nome ? nome : null,
            };
            var id = await _regia.Motore.ImportaParzialeAsync(Parziale.Text.Trim().Trim('"'), richiesta, lavoro.Token);
            _regia.StatoInterfaccia.RicordaCartella(cartella);
            Close();
            _regia.Seleziona(id);
        }
        catch (OperationCanceledException) { }
        catch (Exception x)
        {
            Registro.Errore("Importazione", x);
            Annuncia(Esito, T($"{Errori.Testo(x)} Il file originale è intatto."), "Errore");
        }
        finally
        {
            Attesa.Visibility = Visibility.Collapsed;
            Campi.IsEnabled = Importa.IsEnabled = true;
        }
    }
}
