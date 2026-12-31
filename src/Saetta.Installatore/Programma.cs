using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Lo stesso codice fa da installer (con il programma dentro) e da Disinstalla.exe (senza).
///   /cartella:X    dove installare, o che cosa togliere
///   /aggiorna      lo usa il programma: aspetta che si chiuda, sostituisce e riapre
///   /portatile     solo la cartella: niente menu Start ne' elenco delle app
///   /silenzioso    nessuna finestra; esito nel codice di uscita
///   /non-aprire    non avvia il programma alla fine
///   /elimina-dati  disinstallando, toglie anche elenco dei download e impostazioni
///   /registro:X    scrive l'esito in un file
/// </summary>
static class Avvio
{
    public static bool Aggiorna, Portatile, Silenzioso, NonAprire, EliminaDati;
    public static string Cartella, Registro;

    [STAThread]
    static int Main(string[] argomenti)
    {
        bool C(string nome) => argomenti.Contains(nome, StringComparer.OrdinalIgnoreCase);
        string V(string nome) => argomenti.FirstOrDefault(a => a.StartsWith(nome, StringComparison.OrdinalIgnoreCase))?.Substring(nome.Length).Trim('"');
        (Aggiorna, Portatile, Silenzioso, NonAprire, EliminaDati) = (C("/aggiorna"), C("/portatile"), C("/silenzioso"), C("/non-aprire"), C("/elimina-dati"));
        (Cartella, Registro) = (V("/cartella:"), V("/registro:"));

        var qui = Assembly.GetExecutingAssembly().Location;
        if (!Installazione.HaContenuto && Cartella == null)
        {
            // Un programma aperto non puo' togliere se stesso: lavora una copia nella cartella temporanea.
            foreach (var vecchia in Directory.GetFiles(Path.GetTempPath(), "Disinstalla-????????????????????????????????.exe"))
            {
                try { File.Delete(vecchia); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } // Ancora al lavoro.
            }
            var copia = Path.Combine(Path.GetTempPath(), $"Disinstalla-{Guid.NewGuid():N}.exe");
            File.Copy(qui, copia);
            var resto = string.Join(" ", argomenti.Select(a => $"\"{a}\"")) + $" \"/cartella:{Path.GetDirectoryName(qui)}\"";
            // Aspettando si terrebbe aperto il file da togliere: si esce subito.
            using (Process.Start(new ProcessStartInfo(copia, resto) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })) return 0;
        }

        using (var unico = new Mutex(false, @"Local\" + Dati.IdTecnico + "-installer"))
        {
            bool nostro;
            try { nostro = unico.WaitOne(Silenzioso ? 60000 : 0); }
            catch (AbandonedMutexException) { nostro = true; }
            if (!nostro) { MessageBox.Show("È già aperta un'altra finestra di installazione.", Dati.Nome); return 1; }
            try
            {
                if (!Silenzioso) return new Application().Run(new Finestra());
                try
                {
                    var i = new Installazione(Cartella ?? Installazione.CartellaPredefinita);
                    Annota(Esegui(i, false) ?? "Fatto.");
                    return 0;
                }
                catch (Exception e) { Annota(e.Message); return 1; }
            }
            finally { unico.ReleaseMutex(); }
        }
    }

    public static void Annota(string testo)
    {
        if (Registro == null) return;
        try { File.AppendAllText(Registro, testo + Environment.NewLine); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
    }

    /// <summary>Tutto il lavoro, uguale con e senza finestra. Restituisce un avviso da mostrare, o null.</summary>
    public static string Esegui(Installazione i, bool desktop)
    {
        if (!Installazione.HaContenuto) { i.Disinstalla(EliminaDati); return null; }

        i.Installa(attendiUscita: Aggiorna);
        string avviso = null;
        if (!NonAprire)
        {
            i.Avanza("Apro il programma", 0.95);
            if (i.AltraCopia() is { } altra)
                avviso = $"Installato. È però aperta un'altra copia del programma, in:\n{altra}\n\nChiudila («Esci» dall'icona vicino all'orologio), poi apri questa dal menu Start.";
            else if (!i.Apri(8))
            {
                i.RimettiPrecedente();
                if (!i.Esiste) throw new IOException("Il programma si è chiuso subito con un errore. I dettagli sono in «dati\\registro.log», nella cartella di installazione.");
                i.Apri(0);
                throw new IOException("La nuova versione si è chiusa subito con un errore: ho rimesso e riaperto quella di prima.");
            }
        }
        i.DimenticaPrecedente();
        // Un aggiornamento non ricrea i collegamenti che l'utente ha tolto, e non registra una copia portatile.
        if (Aggiorna ? i.Registrata : !Portatile) i.Registra(collegamenti: !Aggiorna, desktop: desktop);
        i.Avanza("Fatto", 1);
        return avviso;
    }
}

/// <summary>Una finestra sola, scritta in codice: i passi sono scelta, lavoro, esito.</summary>
sealed class Finestra : Window
{
    private static readonly Brush Testo = Pennello("#1A2B32"), Tenue = Pennello("#51636B"), Accento = Pennello("#175F78"), Rosso = Pennello("#A1291D");
    private readonly StackPanel _corpo = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
    private readonly WrapPanel _pulsanti = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
    private readonly bool _disinstalla = !Installazione.HaContenuto;
    private TextBox _cartella;
    private CheckBox _desktop, _dati;
    private bool _alLavoro;

    public Finestra()
    {
        (Title, Width, SizeToContent, ResizeMode) = ((_disinstalla ? "Disinstalla " : Avvio.Aggiorna ? "Aggiorna " : "Installa ") + Dati.Nome, 500, SizeToContent.Height, ResizeMode.CanMinimize);
        (WindowStartupLocation, Background, Foreground) = (WindowStartupLocation.CenterScreen, Pennello("#EDF1F2"), Testo);
        (FontFamily, FontSize, UseLayoutRounding) = (new FontFamily("Segoe UI"), 14, true);
        var testata = new DockPanel();
        using (var icona = Assembly.GetExecutingAssembly().GetManifestResourceStream("icona.ico"))
        {
            var misure = new IconBitmapDecoder(icona, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
            Icon = misure.OrderBy(f => Math.Abs(f.PixelWidth - 32)).First();
            var simbolo = new Image { Source = misure.OrderBy(f => Math.Abs(f.PixelWidth - 96)).First(), Width = 48, Height = 48, Margin = new Thickness(0, 0, 16, 0) };
            testata.Children.Add(simbolo);
        }
        testata.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = Dati.Nome, FontSize = 20 }, Scritta($"Versione {Dati.Versione}" + (Dati.Autore.Length > 0 ? $", creato da {Dati.Autore}" : ""), Tenue, 0) },
        });
        Content = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Children = { testata, _corpo, _pulsanti } };
        Closing += (_, e) => e.Cancel = _alLavoro; // A meta' non si interrompe.
        if (Avvio.Aggiorna) Loaded += (_, __) => Lavora();
        else if (_disinstalla) ChiediDisinstalla();
        else ChiediInstalla();
    }

    private void ChiediInstalla()
    {
        _cartella = new TextBox { Text = Avvio.Cartella ?? Installazione.CartellaPredefinita, Padding = new Thickness(6, 5, 6, 5) };
        AutomationProperties.SetName(_cartella, "Cartella di installazione");
        _desktop = new CheckBox { Content = "Aggiungi un collegamento sul desktop", Margin = new Thickness(0, 14, 0, 0) };
        var esiste = new Installazione(_cartella.Text).Esiste;
        _corpo.Children.Add(Scritta(esiste
            ? "È già installato: sostituisco i file del programma. Elenco dei download e impostazioni restano come sono."
            : "Si installa solo per te, senza permessi di amministratore. Puoi toglierlo quando vuoi dalle impostazioni di Windows, in «App installate».", Testo, 0));
        _corpo.Children.Add(Scritta("Cartella", Tenue, 14));
        _corpo.Children.Add(_cartella);
        _corpo.Children.Add(_desktop);
        _corpo.Children.Add(Scritta("Software libero con licenza GNU GPL versione 3, senza alcuna garanzia. Il testo è nel file LICENSE della cartella di installazione.", Tenue, 14, 12));
        Pulsante(esiste ? "A_ggiorna" : "_Installa", true, Lavora);
        Pulsante("Annulla", false, Close);
    }

    private void ChiediDisinstalla()
    {
        _corpo.Children.Add(Scritta("Tolgo il programma e i suoi collegamenti. I file che hai scaricato, anche quelli a metà, restano dove sono.", Testo, 0));
        _dati = new CheckBox { Content = Scritta("Elimina anche l'elenco dei download, le impostazioni e i browser collegati. Senza elenco, i file a metà non si possono più riprendere.", Testo, 0), Margin = new Thickness(0, 14, 0, 0) };
        _corpo.Children.Add(_dati);
        Pulsante("_Disinstalla", false, Lavora);
        Pulsante("Annulla", true, Close);
    }

    private async void Lavora()
    {
        Installazione i;
        try
        {
            i = new Installazione(_cartella?.Text ?? Avvio.Cartella ?? Installazione.CartellaPredefinita);
            if (!_disinstalla && i.Problema() is { } problema) throw new IOException(problema);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e is IOException ? e.Message : "Questa cartella non è valida.", Dati.Nome);
            return;
        }
        var desktop = _desktop?.IsChecked == true;
        Avvio.EliminaDati = _dati?.IsChecked == true;

        var fase = Scritta(Avvio.Aggiorna ? "Aggiorno" : "Preparo", Testo, 0);
        AutomationProperties.SetLiveSetting(fase, AutomationLiveSetting.Polite);
        var barra = new ProgressBar { Height = 8, Maximum = 1, Margin = new Thickness(0, 10, 0, 0), Foreground = Accento, BorderThickness = new Thickness(0) };
        Mostra(fase, barra);
        i.Avanza = (testo, quanto) => Dispatcher.BeginInvoke((Action)(() => { fase.Text = testo + "…"; barra.Value = quanto; }));
        _alLavoro = true;
        try
        {
            var avviso = await Task.Run(() => Avvio.Esegui(i, desktop));
            _alLavoro = false;
            Avvio.Annota(avviso ?? "Fatto.");
            if (avviso == null && !_disinstalla) { Close(); return; } // Il programma e' gia' aperto davanti all'utente.
            Mostra(Scritta(avviso ?? $"{Dati.Nome} è stato tolto.", Testo, 0));
            Pulsante("Chiudi", true, Close);
        }
        catch (Exception e)
        {
            _alLavoro = false;
            Avvio.Annota(e.ToString());
            Mostra(Scritta(e is UnauthorizedAccessException ? "Windows non permette di scrivere in questa cartella." : e.Message, Rosso, 0));
            Pulsante("_Riprova", true, Lavora);
            Pulsante("Chiudi", false, () =>
            {
                // Dopo un aggiornamento non riuscito i download devono poter continuare con la versione di prima.
                if (Avvio.Aggiorna && i.Esiste && i.AltraCopia() == null) i.Apri(0);
                Close();
            });
        }
    }

    private void Mostra(params UIElement[] elementi)
    {
        _corpo.Children.Clear();
        _pulsanti.Children.Clear();
        foreach (var e in elementi) _corpo.Children.Add(e);
    }

    private void Pulsante(string testo, bool primario, Action azione)
    {
        var b = new Button { Content = testo, MinWidth = 96, Padding = new Thickness(14, 6, 14, 7), Margin = new Thickness(8, 0, 0, 0), IsDefault = primario, IsCancel = testo == "Annulla" || testo == "Chiudi" };
        if (primario) (b.Background, b.Foreground, b.BorderBrush) = (Accento, Brushes.White, Accento);
        b.Click += (_, __) => azione();
        _pulsanti.Children.Add(b);
        if (primario) b.Loaded += (_, __) => b.Focus();
    }

    private static TextBlock Scritta(string testo, Brush colore, double sopra, double misura = 14) =>
        new TextBlock { Text = testo, Foreground = colore, FontSize = misura, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, sopra, 0, sopra > 0 ? 4 : 0) };

    private static SolidColorBrush Pennello(string colore)
    {
        var p = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colore));
        p.Freeze();
        return p;
    }
}
