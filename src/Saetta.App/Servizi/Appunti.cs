using System.Runtime.InteropServices;
using System.Windows;

namespace Saetta.App;

public static class Appunti
{
    /// <summary>Formato con cui i gestori di password chiedono ai programmi di non leggere gli appunti.</summary>
    private const string NonLeggere = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>I link copiati, solo se negli appunti non c'e' altro testo.</summary>
    public static IReadOnlyList<string> Link()
    {
        var letti = Collegamenti.Leggi(Testo());
        return letti.RigheNonValide == 0 ? letti.Link : [];
    }

    private static string? Testo()
    {
#if FINTO
        return Prove.AppuntiFinti;
#else
        try
        {
            if (Clipboard.ContainsData(NonLeggere) || !Clipboard.ContainsText()) return null;
            var testo = Clipboard.GetText();
            return testo.Length <= 200_000 ? testo : null;
        }
        catch (ExternalException) { return null; } // Appunti occupati da un altro programma.
#endif
    }

    public static bool Copia(string testo)
    {
#if FINTO
        Prove.AppuntiFinti = testo;
        return true;
#else
        try { Clipboard.SetText(testo); return true; }
        catch (ExternalException) { return false; }
#endif
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    public const int MessaggioAppunti = 0x031D; // WM_CLIPBOARDUPDATE
}
