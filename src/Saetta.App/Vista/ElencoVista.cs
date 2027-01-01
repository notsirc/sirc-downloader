using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using Saetta.Contratti;

namespace Saetta.App;

public enum Filtro { Tutti, InCorso, Completati, DaSistemare }

/// <summary>
/// Specchio dell'elenco del motore sul thread dell'interfaccia. Gli eventi (fino a 4 al secondo per download, da thread qualsiasi)
/// segnano solo quali voci sono cambiate; un passaggio ogni 150 ms al massimo (uno al secondo senza finestra sullo schermo) legge la fotografia piu' recente di ognuna.
/// </summary>
public sealed class ElencoVista : IDisposable
{
    private const int Ritmo = 150, RitmoCalmo = 1000;
    private readonly IMotore _motore;
    private readonly Dispatcher _dispatcher;
    private readonly ConcurrentDictionary<Guid, byte> _cambiati = new();
    private readonly Dictionary<Guid, VoceVista> _perId = [];
    private int _programmato;
    private bool _caricato;
    private volatile bool _inVista;

    public ObservableCollection<VoceVista> Voci { get; } = [];
    public ListCollectionView Vista { get; }
    public Filtro Filtro { get; private set; } = Filtro.Tutti;

    /// <summary>
    /// false = nessuno guarda l'elenco (finestra chiusa o ridotta a icona): basta un passaggio al secondo, per icone e notifiche.
    /// Tornando in vista l'elenco si aggiorna subito, senza aspettare il passaggio gia' in programma.
    /// </summary>
    public bool InVista
    {
        get => _inVista;
        set
        {
            if (_inVista == value) return;
            _inVista = value;
            if (value) Passaggio();
        }
    }

    /// <summary>Dopo ogni passaggio: totali e dettagli vanno ridisegnati una volta sola.</summary>
    public event Action? Aggiornato;
    /// <summary>Un download e' passato a uno stato nuovo (non durante il caricamento iniziale).</summary>
    public event Action<VoceVista, StatoDownload?>? CambioStato;

    public ElencoVista(IMotore motore, Dispatcher dispatcher)
    {
        _motore = motore;
        _dispatcher = dispatcher;
        Vista = new ListCollectionView(Voci) { Filter = o => Passa((VoceVista)o, Filtro) };
        Vista.LiveFilteringProperties.Add(nameof(VoceVista.Stato));
        Vista.IsLiveFiltering = true;
        motore.Cambiato += SuCambiato;
        motore.Rimosso += SuRimosso;
    }

    public void Carica()
    {
        foreach (var voce in _motore.Elenco().OrderBy(v => v.CreatoIl)) Metti(voce);
        _caricato = true;
        Aggiornato?.Invoke();
    }

    public VoceVista? Trova(Guid id) => _perId.GetValueOrDefault(id);

    public void Filtra(Filtro filtro)
    {
        Filtro = filtro;
        Vista.Refresh();
    }

    public int Quanti(Filtro filtro) => filtro == Filtro.Tutti ? Voci.Count : Voci.Count(v => Passa(v, filtro));
    public int Quanti(StatoDownload stato) => Voci.Count(v => v.Stato == stato);
    public double VelocitaTotale => Voci.Sum(v => v.Stato == StatoDownload.InCorso ? v.Voce.Velocita : 0);

    private static bool Passa(VoceVista v, Filtro filtro) => filtro switch
    {
        Filtro.InCorso => !v.Finito && !v.DaSistemare,
        Filtro.Completati => v.Finito,
        Filtro.DaSistemare => v.DaSistemare,
        _ => true,
    };

    private void SuCambiato(VoceDownload voce) => Segna(voce.Id);
    private void SuRimosso(Guid id) => Segna(id);

    private void Segna(Guid id)
    {
        _cambiati[id] = 0;
        if (Interlocked.Exchange(ref _programmato, 1) == 0)
            _ = Task.Delay(_inVista ? Ritmo : RitmoCalmo).ContinueWith(_ => _dispatcher.BeginInvoke(DispatcherPriority.Background, Passaggio), TaskScheduler.Default);
    }

    /// <summary>
    /// Chiede al motore la fotografia attuale invece di usare quella dell'evento: gli eventi arrivano da thread diversi
    /// e una fotografia vecchia arrivata tardi lascerebbe la riga ferma su uno stato superato.
    /// </summary>
    public void Passaggio()
    {
        Volatile.Write(ref _programmato, 0);
        if (_cambiati.IsEmpty) return;
        foreach (var id in _cambiati.Keys)
        {
            if (!_cambiati.TryRemove(id, out _)) continue;
            if (_motore.Trova(id) is { } voce) Metti(voce);
            else if (_perId.Remove(id, out var tolta)) Voci.Remove(tolta);
        }
        Aggiornato?.Invoke();
    }

    private void Metti(VoceDownload voce)
    {
        if (_perId.TryGetValue(voce.Id, out var vista))
        {
            var prima = vista.Stato;
            vista.Aggiorna(voce);
            if (prima != voce.Stato && _caricato) CambioStato?.Invoke(vista, prima);
            return;
        }
        vista = new VoceVista(voce);
        _perId[voce.Id] = vista;
        Voci.Insert(0, vista); // I piu' recenti in alto.
        if (_caricato) CambioStato?.Invoke(vista, null);
    }

    public void Dispose()
    {
        _motore.Cambiato -= SuCambiato;
        _motore.Rimosso -= SuRimosso;
    }
}
