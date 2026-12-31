using System.ComponentModel;
using WF = System.Windows.Forms;

namespace Saetta.App;

/// <summary>
/// Finestra di soli messaggi, invisibile, che Windows avvisa quando cambiano gli appunti. Non e' WPF apposta:
/// deve restare viva anche quando la finestra principale non esiste, senza costare nulla.
/// </summary>
public sealed class OrecchioAppunti : WF.NativeWindow, IDisposable
{
    private static readonly IntPtr SoloMessaggi = new(-3); // HWND_MESSAGE
    private readonly Action _cambiati;

    public OrecchioAppunti(Action cambiati)
    {
        _cambiati = cambiati;
        CreateHandle(new WF.CreateParams { Parent = SoloMessaggi });
        if (!Appunti.AddClipboardFormatListener(Handle)) Registro.Errore("Sorveglianza degli appunti", new Win32Exception());
    }

    protected override void WndProc(ref WF.Message m)
    {
        if (m.Msg == Appunti.MessaggioAppunti) _cambiati();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        Appunti.RemoveClipboardFormatListener(Handle);
        DestroyHandle();
    }
}
