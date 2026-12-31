using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Saetta.App;

/// <summary>Tema chiaro, scuro o di sistema, compresa la barra del titolo.</summary>
public static class Tema
{
    private static ResourceDictionary? _colori;
    private static string _scelta = "Sistema";
    private static bool _inAscolto;

    public static bool Scuro { get; private set; }
    public static event Action? Cambiato;

    public static void Applica(string scelta)
    {
        _scelta = scelta;
        if (!_inAscolto)
        {
            _inAscolto = true;
            SystemEvents.UserPreferenceChanged += SuPreferenze;
        }
        Aggiorna();
    }

    /// <summary>SystemEvents tiene vivo il gestore: va tolto prima di uscire.</summary>
    public static void Ferma()
    {
        if (_inAscolto) SystemEvents.UserPreferenceChanged -= SuPreferenze;
        _inAscolto = false;
    }

    private static void SuPreferenze(object? _, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
            Application.Current?.Dispatcher.BeginInvoke(Aggiorna);
    }

    private static void Aggiorna()
    {
        Scuro = _scelta switch { "Chiaro" => false, "Scuro" => true, _ => SistemaScuro() };
        var nuovi = SystemParameters.HighContrast ? Tavolozza.CreaContrastoElevato() : Tavolozza.Crea(Scuro);
        var uniti = Application.Current.Resources.MergedDictionaries;
        uniti.Add(nuovi);
        if (_colori is not null) uniti.Remove(_colori);
        _colori = nuovi;
        Cambiato?.Invoke();
    }

    private static bool SistemaScuro()
    {
        using var chiave = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return chiave?.GetValue("AppsUseLightTheme") is 0;
    }

    public static void ColoraBarra(Window finestra)
    {
        var hwnd = new WindowInteropHelper(finestra).Handle;
        if (hwnd == IntPtr.Zero) return;
        var scura = Scuro && !SystemParameters.HighContrast ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref scura, sizeof(int));
        var colore = -1; // DWMWA_COLOR_DEFAULT
        if (!SystemParameters.HighContrast && Application.Current.TryFindResource("Fondo") is SolidColorBrush { Color: var c })
            colore = c.R | c.G << 8 | c.B << 16;
        _ = DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, ref colore, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attributo, ref int valore, int dimensione);
}
