using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Saetta.App;

/// <summary>
/// Finche' un download e' al lavoro chiede a Windows di non sospendere il PC per inattivita'. Lo schermo puo' spegnersi, e chi sospende
/// a mano il PC ci riesce lo stesso. La richiesta sparisce anche se il programma si chiude male: Windows la toglie con il processo.
/// </summary>
public sealed class Veglia : IDisposable
{
    /// <summary>Con le attese lunghe escluse, quanto si resta svegli senza ricevere dati.</summary>
    public static readonly TimeSpan Pazienza = TimeSpan.FromMinutes(10);

    public readonly record struct Scelte(bool Attiva, bool ABatteria, bool InAttesa);

    private readonly Func<(bool AlLavoro, bool Riceve)> _download;
    private readonly Func<Scelte> _scelte;
    private readonly Func<bool> _aBatteria;
    private readonly DispatcherTimer _ricontrolla;
    private IntPtr _richiesta = Nulla;
    private long _ultimiDati = Environment.TickCount64;
    private bool _rifiutata;

    public bool Sveglio => _richiesta != Nulla;

    /// <param name="download">AlLavoro: c'e' un download non in pausa ne' finito. Riceve: almeno uno sta davvero ricevendo o controllando dati.</param>
    public Veglia(Dispatcher dispatcher, Func<(bool AlLavoro, bool Riceve)> download, Func<Scelte> scelte, Func<bool>? aBatteria = null)
    {
        _download = download;
        _scelte = scelte;
        _aBatteria = aBatteria ?? (() => Alimentazione().ABatteria);
        // Nelle attese lunghe il motore puo' tacere per un'ora: batteria e pazienza si ricontrollano da soli.
        _ricontrolla = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(30) };
        _ricontrolla.Tick += (_, _) => Aggiorna();
    }

    public static bool Serve(Scelte scelte, bool alLavoro, bool aBatteria, TimeSpan senzaDati) =>
        scelte.Attiva && alLavoro && (scelte.ABatteria || !aBatteria) && (scelte.InAttesa || senzaDati < Pazienza);

    /// <summary>L'utente ha avviato qualcosa: la pazienza ricomincia da capo.</summary>
    public void Ricomincia() => _ultimiDati = Environment.TickCount64;

    /// <summary>Da chiamare a ogni passaggio dell'elenco e quando cambiano le impostazioni.</summary>
    public void Aggiorna()
    {
        var (alLavoro, riceve) = _download();
        var scelte = _scelte();
        if (riceve || !alLavoro) Ricomincia();
        var serve = Serve(scelte, alLavoro, scelte is { Attiva: true, ABatteria: false } && alLavoro && _aBatteria(), TimeSpan.FromMilliseconds(Environment.TickCount64 - _ultimiDati));
        if (serve != Sveglio) { if (serve) Chiedi(); else Lascia(); }
        // Se tutte le scelte sono accese non c'e' nulla che possa cambiare da solo.
        var daRicontrollare = alLavoro && scelte.Attiva && !(scelte.ABatteria && scelte.InAttesa);
        if (daRicontrollare != _ricontrolla.IsEnabled) _ricontrolla.IsEnabled = daRicontrollare;
    }

    private void Chiedi()
    {
        if (_rifiutata) return;
        var motivo = new Motivo { Opzioni = 1 /* testo semplice */, Testo = T($"{Contratti.Marchio.Nome}: download in corso") };
        var richiesta = PowerCreateRequest(ref motivo);
        if (richiesta != Nulla && PowerSetRequest(richiesta, SistemaSveglio)) { _richiesta = richiesta; return; }
        Registro.Errore("PC sveglio", new Win32Exception());
        if (richiesta != Nulla) CloseHandle(richiesta);
        _rifiutata = true; // Riprovare a ogni passaggio riempirebbe il registro.
    }

    private void Lascia()
    {
        if (!Sveglio) return;
        PowerClearRequest(_richiesta, SistemaSveglio);
        CloseHandle(_richiesta);
        _richiesta = Nulla;
    }

    public void Dispose()
    {
        _ricontrolla.Stop();
        Lascia();
    }

    /// <summary>Com'e' alimentato il PC in questo momento.</summary>
    public static (bool ABatteria, bool HaBatteria) Alimentazione() =>
        GetSystemPowerStatus(out var s) ? (s.Rete == 0, s.Batteria == 255 /* non si sa */ || (s.Batteria & 128) == 0) : (false, true);

    private static readonly IntPtr Nulla = new(-1);
    private const int SistemaSveglio = 1; // PowerRequestSystemRequired: solo il PC, non lo schermo.

    [StructLayout(LayoutKind.Sequential)]
    private struct Motivo
    {
        public uint Versione, Opzioni;
        [MarshalAs(UnmanagedType.LPWStr)] public string Testo;
        // Nella struttura di Windows il testo divide lo spazio con una forma piu' lunga.
        private readonly IntPtr _resto1, _resto2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StatoAlimentazione
    {
        public byte Rete, Batteria, Carica, Risparmio;
        public int Residuo, Totale;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref Motivo motivo);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(IntPtr richiesta, int tipo);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(IntPtr richiesta, int tipo);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out StatoAlimentazione stato);
}
