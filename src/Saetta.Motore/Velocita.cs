using System.Diagnostics;

namespace Saetta.Motore;

/// <summary>Media mobile dei byte al secondo sugli ultimi istanti.</summary>
internal sealed class Misuratore(TimeSpan finestra)
{
    private const int Caselle = 20;
    private readonly Lock _blocco = new();
    private readonly long[] _byte = new long[Caselle];
    private readonly long[] _indice = new long[Caselle];
    private readonly long _casella = Math.Max(1, (long)(finestra.TotalMilliseconds / Caselle));
    private long _inizio = -1, _ultimo;

    public void Aggiungi(long n)
    {
        var ora = Environment.TickCount64;
        var i = ora / _casella;
        lock (_blocco)
        {
            // Dopo una pausa lunga la media riparte: altrimenti il silenzio la terrebbe bassa.
            if (_inizio < 0 || ora - _ultimo > _casella * Caselle) _inizio = ora;
            _ultimo = ora;
            var c = i % Caselle;
            if (_indice[c] != i) (_indice[c], _byte[c]) = (i, 0);
            _byte[c] += n;
        }
    }

    public double Velocita
    {
        get
        {
            var ora = Environment.TickCount64;
            var i = ora / _casella;
            lock (_blocco)
            {
                if (_inizio < 0) return 0;
                long somma = 0;
                for (var c = 0; c < Caselle; c++) if (i - _indice[c] < Caselle) somma += _byte[c];
                var durata = Math.Clamp(ora - _inizio, Math.Min(500, _casella * Caselle), _casella * Caselle);
                return somma * 1000.0 / durata;
            }
        }
    }

    public void Azzera()
    {
        lock (_blocco) { _inizio = -1; Array.Clear(_byte); }
    }
}

/// <summary>
/// Limite di velocita': ogni lettura sposta in avanti l'istante in cui si potra' leggere di nuovo.
/// Le connessioni si mettono cosi' in fila da sole e nessuna resta senza banda.
/// </summary>
internal sealed class Limitatore
{
    private readonly Lock _blocco = new();
    private long _limite;
    private double _prossimo;
    private TaskCompletionSource _cambio = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public long Limite
    {
        get => Interlocked.Read(ref _limite);
        set
        {
            TaskCompletionSource vecchio;
            lock (_blocco)
            {
                value = Math.Max(0, value);
                if (_limite == value) return;
                _limite = value;
                _prossimo = 0;
                (vecchio, _cambio) = (_cambio, new(TaskCreationOptions.RunContinuationsAsynchronously));
            }
            vecchio.TrySetResult();
        }
    }

    /// <summary>Con un limite basso si legge a piccoli morsi, altrimenti la velocita' andrebbe a scatti di secondi.</summary>
    public int Porzione(int massimo) => Limite is > 0 and var l ? (int)Math.Clamp(l / 20, Math.Min(4096, massimo), massimo) : massimo;

    public async ValueTask AttendiAsync(int n, CancellationToken ct)
    {
        double attesa;
        Task cambio;
        lock (_blocco)
        {
            if (_limite == 0) return;
            var ora = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            _prossimo = Math.Max(_prossimo, ora - 0.05) + n / (double)_limite;
            attesa = _prossimo - ora;
            cambio = _cambio.Task;
        }
        if (attesa <= 0.001) return;
        using var fine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(attesa), fine.Token), cambio).ConfigureAwait(false);
        await fine.CancelAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
}
