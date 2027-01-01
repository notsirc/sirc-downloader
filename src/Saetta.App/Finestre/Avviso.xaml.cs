using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Piccolo avviso con un pulsante, in basso a destra. Non prende mai la tastiera e sparisce da solo.
/// Serve dove la notifica di Windows non basta, perche' non ha pulsanti.
/// </summary>
public partial class Avviso : FinestraBase
{
    private static readonly List<Avviso> Aperti = [];
    private readonly DispatcherTimer _durata = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly Action _azione;

    private Avviso(string intestazione, string testo, string pulsante, Action azione)
    {
        InitializeComponent();
        Title = Marchio.Nome;
        Intestazione.Text = intestazione;
        Testo.Text = testo;
        Azione.Content = pulsante;
        _azione = azione;
        _durata.Tick += (_, _) => Close();
        MouseEnter += (_, _) => _durata.Stop();
        MouseLeave += (_, _) => _durata.Start();
        SourceInitialized += (_, _) =>
        {
            const int stileEsteso = -20, nonAttivabile = 0x08000000, strumento = 0x80;
            var hwnd = new WindowInteropHelper(this).Handle;
            _ = SetWindowLong(hwnd, stileEsteso, GetWindowLong(hwnd, stileEsteso) | nonAttivabile | strumento);
        };
        Closed += (_, _) => { _durata.Stop(); Aperti.Remove(this); Disponi(); };
        SizeChanged += (_, _) => Disponi();
    }

    public static void Mostra(string intestazione, string testo, string pulsante, Action azione)
    {
#if FINTO
        Prove.Annota(T($"Avviso: {intestazione}"));
        Prove.UltimaAzione = azione;
        if (Prove.InProva) return;
#endif
        // Oltre quattro coprirebbero lo schermo: esce il piu' vecchio.
        if (Aperti.Count >= 4) Aperti[0].Close();
        var avviso = new Avviso(intestazione, testo, pulsante, azione);
        Aperti.Add(avviso);
        avviso.Show();
        Disponi();
        avviso._durata.Start();
    }

    private static void Disponi()
    {
        var area = SystemParameters.WorkArea;
        var basso = area.Bottom - 12;
        foreach (var a in Aperti)
        {
            basso -= a.ActualHeight;
            a.Left = area.Right - a.ActualWidth - 12;
            a.Top = basso;
            basso -= 8;
        }
    }

    private void SuAzione(object _, RoutedEventArgs e) { Close(); _azione(); }
    private void SuChiudi(object _, RoutedEventArgs e) => Close();

#if FINTO
    public static Avviso PerCattura(string intestazione, string testo, string pulsante) => new(intestazione, testo, pulsante, () => { });
#endif

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int indice);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int indice, int valore);
}
