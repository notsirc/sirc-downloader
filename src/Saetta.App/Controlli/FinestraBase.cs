using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Saetta.App;

/// <summary>Base di tutte le finestre: stile, barra del titolo del tema, altezza che entra sempre nello schermo.</summary>
public class FinestraBase : Window
{
    private static BitmapFrame? _icona;

    /// <summary>Una finestra qualsiasi si e' chiusa: forse e' il momento di restituire la memoria.</summary>
    public static event Action? UnaChiusa;

    public FinestraBase()
    {
        SetResourceReference(StyleProperty, "StileFinestra");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Lingua.Cultura.IetfLanguageTag); // Date e numeri scritti dai binding.
#if FINTO
        if (Prove.InProva) ShowActivated = ShowInTaskbar = false; // Le prove non disturbano chi sta usando il PC.
#endif
        try { Icon = _icona ??= BitmapFrame.Create(new Uri("pack://application:,,,/Risorse/Icona.ico")); }
        catch (IOException) { } // Resta l'icona di Windows.
        SourceInitialized += (_, _) =>
        {
            Tema.ColoraBarra(this);
#if FINTO
            if (Prove.InProva) { Left = -20000; Top = -20000; }
#endif
            if (SizeToContent != SizeToContent.Manual) MaxHeight = AltezzaDisponibile();
        };
        Tema.Cambiato += SuTema;
        Closed += (_, _) => { Tema.Cambiato -= SuTema; UnaChiusa?.Invoke(); };
    }

    private void SuTema() => Tema.ColoraBarra(this);

    /// <summary>Altezza dell'area di lavoro del monitor della finestra (o del proprietario), in unita' WPF.</summary>
    private double AltezzaDisponibile()
    {
        var hwnd = new WindowInteropHelper(Owner ?? this).Handle;
        var info = new InfoMonitor { Dimensione = Marshal.SizeOf<InfoMonitor>() };
        if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* il piu' vicino */), ref info)) return SystemParameters.WorkArea.Height;
        var scala = HwndSource.FromHwnd(hwnd)?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        return (info.LavoroBasso - info.LavoroAlto) / scala;
    }

    /// <summary>
    /// Porta la finestra davanti senza rubare la tastiera al programma in uso: Windows non lo permette a chi e' in secondo piano,
    /// e sarebbe invadente.
    /// </summary>
    public void MostraDavanti()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
#if FINTO
        if (Prove.InProva) return;
#endif
        if (!Topmost) { Topmost = true; Topmost = false; }
        Activate();
    }

    /// <summary>Aggiorna un testo di esito e lo fa leggere ai lettori di schermo.</summary>
    protected static void Annuncia(TextBlock testo, string messaggio, string colore = "TestoTenue")
    {
        testo.Text = messaggio;
        testo.SetResourceReference(TextBlock.ForegroundProperty, colore);
        testo.Visibility = messaggio.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetLiveSetting(testo, AutomationLiveSetting.Polite);
        if (messaggio.Length > 0) UIElementAutomationPeer.FromElement(testo)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InfoMonitor
    {
        public int Dimensione;
        public int Sinistra, Alto, Destra, Basso;
        public int LavoroSinistra, LavoroAlto, LavoroDestra, LavoroBasso;
        public int Opzioni;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int opzioni);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref InfoMonitor info);
}
