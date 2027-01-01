using System.Runtime;
using System.Windows;
using System.Windows.Threading;

namespace Saetta.App;

/// <summary>
/// Restituisce a Windows la memoria che non serve piu', una volta sola per ogni periodo di riposo: da 30 secondi nessun download
/// al lavoro (quelli che aspettano un server o la rete non contano) e nessuna finestra sullo schermo.
/// Da solo .NET la terrebbe per se', perche' a programma fermo non ha motivo di raccogliere.
/// </summary>
public sealed class Riposo : IDisposable
{
    private readonly DispatcherTimer _attesa;
    private readonly Func<bool> _alLavoro;

    /// <summary>Quante volte la memoria e' stata restituita. Serve alle prove.</summary>
    public int Volte { get; private set; }

    public Riposo(Dispatcher dispatcher, Func<bool> alLavoro, TimeSpan? attesa = null)
    {
        _alLavoro = alLavoro;
        _attesa = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = attesa ?? TimeSpan.FromSeconds(30) };
        _attesa.Tick += (_, _) => Prova();
    }

    /// <summary>Da chiamare quando qualcosa si muove: l'attesa ricomincia da capo.</summary>
    public void Ricomincia()
    {
        _attesa.Stop();
        _attesa.Start();
    }

    private void Prova()
    {
        // Si riguarda tra 30 secondi: un tentativo di collegarsi puo' essere in corso proprio adesso.
        if (_alLavoro() || Application.Current.Windows.OfType<Window>().Any(SulloSchermo)) return;
        _attesa.Stop();
        Volte++;
        Task.Run(() =>
        {
            Raccogli();
            GC.WaitForPendingFinalizers();
            Raccogli(); // Cio' che i finalizzatori hanno appena lasciato.
        });
    }

    /// <summary>Ridotta a icona una finestra non disegna nulla, e con lei quelle che le appartengono.</summary>
    private static bool SulloSchermo(Window w) =>
        w.IsVisible && w.WindowState != WindowState.Minimized && w.Owner is not { WindowState: WindowState.Minimized };

    private static void Raccogli()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        // Aggressive e' l'unica modalita' che restituisce a Windows anche la memoria tenuta di riserva.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    public void Dispose() => _attesa.Stop();
}
