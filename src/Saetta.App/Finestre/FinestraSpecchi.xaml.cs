using System.Windows;
using System.Windows.Controls;
using Saetta.Contratti;

namespace Saetta.App;

public partial class FinestraSpecchi : FinestraBase
{
    private readonly Regia _regia;
    private readonly VoceDownload _voce;
    private readonly CancellationTokenSource _fine = new();

    public FinestraSpecchi(Regia regia, VoceDownload voce)
    {
        _regia = regia;
        _voce = voce;
        InitializeComponent();
        Nome.Text = voce.NomeFile;
        Loaded += (_, _) => Indirizzi.Focus();
        Closed += (_, _) => _fine.Cancel();
    }

    private void SuIndirizzi(object _, TextChangedEventArgs e) => Aggiungi.IsEnabled = Collegamenti.Leggi(Indirizzi.Text).Link.Count > 0;
    private void SuChiudi(object _, RoutedEventArgs e) => Close();

    private async void SuAggiungi(object _, RoutedEventArgs e)
    {
        var link = Collegamenti.Leggi(Indirizzi.Text).Link;
        Indirizzi.IsEnabled = Aggiungi.IsEnabled = false;
        Attesa.Visibility = Visibility.Visible;
        Annuncia(Esito, link.Count == 1 ? T($"Controllo {Collegamenti.Host(link[0])}…") : T($"Controllo {link.Count} siti…"));
        var esiti = await Task.WhenAll(link.Select(async Task<(string Link, bool Va, string Testo)> (l) =>
        {
            try
            {
                var f = await _regia.Motore.AggiungiSpecchioAsync(_voce.Id, l, _fine.Token);
                return (l, f.Stato is StatoFonte.Pronta or StatoFonte.DaVerificare, Parole(f));
            }
            catch (OperationCanceledException) { return (l, false, ""); }
            catch (Exception x) { Registro.Errore("Aggiunta mirror", x); return (l, false, $"{Collegamenti.Host(l)}: {Errori.Testo(x)}"); }
        }));
        if (_fine.IsCancellationRequested) return;
        if (esiti.All(x => x.Va)) { Close(); return; }
        Attesa.Visibility = Visibility.Collapsed;
        Indirizzi.IsEnabled = true;
        Indirizzi.Text = string.Join("\r\n", esiti.Where(x => !x.Va).Select(x => x.Link));
        Annuncia(Esito, string.Join("\n", esiti.Select(x => x.Testo)), "Attenzione");
    }

    public static string Parole(FonteVisibile f)
    {
        var host = Collegamenti.Host(f.Url);
        return f.Stato switch
        {
            StatoFonte.Pronta => T($"{host}: stesso file, aggiunto."),
            StatoFonte.DaVerificare => T($"{host}: aggiunto, lo controllo appena possibile."),
            StatoFonte.FileDiverso => T($"{host}: il file è diverso, non lo uso."),
            _ => T($"{host}: non risponde o non permette di scaricare a pezzi."),
        } + (string.IsNullOrWhiteSpace(f.Messaggio) ? "" : $" {Messaggio(f.Messaggio)}");
    }
}
