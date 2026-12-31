using System.Buffers;
using System.Threading.Channels;
using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>Cio' che tutti i download hanno in comune.</summary>
internal sealed class Nucleo
{
    public required OpzioniMotore Opzioni { get; init; }
    public required ClientHttp Http { get; init; }
    public required Coda Coda { get; init; }
    public required Limitatore Limite { get; init; }
    public required Registro Registro { get; init; }
    public required string CartellaStati { get; init; }
    public required Func<Impostazioni> Impostazioni { get; init; }
    /// <summary>Assegna al download un nome che nessun file e nessun altro download usa.</summary>
    public required Action<Scaricamento, string> RiservaNome { get; init; }
    public required Action<VoceDownload> Pubblica { get; init; }
    public required CancellationToken Chiusura { get; init; }

    private readonly WeakReference<ArrayPool<byte>> _buffer = new(null!);

    /// <summary>
    /// Buffer di rete in comune tra i download al lavoro. Chi li usa tiene il riferimento per tutto il trasferimento: finito l'ultimo,
    /// nessuno li trattiene e la memoria torna libera. ArrayPool.Shared invece li terrebbe per minuti: con 128 connessioni sono 32 MB.
    /// </summary>
    public ArrayPool<byte> PrendiBuffer()
    {
        lock (_buffer)
        {
            if (!_buffer.TryGetTarget(out var buffer)) _buffer.SetTarget(buffer = ArrayPool<byte>.Create(Opzioni.DimensioneBuffer, 1024));
            return buffer;
        }
    }
}

/// <summary>Un sito da cui arriva il file. La principale e' una fonte come le altre, con in piu' cookie e rinnovo.</summary>
internal sealed class Fonte
{
    public required Credenziali Credenziali { get; init; }
    public bool Principale { get; init; }
    public bool Trovata { get; init; }
    public Misuratore Misura { get; }

    public Fonte(OpzioniMotore opzioni) => Misura = new Misuratore(opzioni.FinestraVelocita);

    // Protetti da Scaricamento.Blocco.
    public StatoFonte Stato;
    public string? Messaggio;
    public Risoluzione? Ris;
    /// <summary>Contenuto gia' confrontato: finche' i validatori non cambiano non serve rifarlo.</summary>
    public bool Verificata;
    public bool InVerifica;
    /// <summary>Connessioni che stanno davvero ricevendo dati.</summary>
    public int Attive;
    /// <summary>Istanti in millisecondi di Environment.TickCount64.</summary>
    public long ProssimaProva;
    public int Fallite;

    // Politica delle connessioni: la tocca solo il coordinatore del trasferimento.
    public int Lanciate;
    public int Tetto;
    public bool Limitata;
    public int LimiteNoto;
    public long NonPrimaDi, ProssimaRisalita, UltimoDimezzamento, UltimoRinnovo;
    public TimeSpan IntervalloOltre;
    public int ErroriDiFila, RinnoviInutili;
    public bool SenzaIfRange;
    public Esito? UltimoEsito;

    public void AzzeraPolitica()
    {
        Lanciate = 0;
        Tetto = 2;
        Limitata = false;
        LimiteNoto = int.MaxValue;
        NonPrimaDi = ProssimaRisalita = UltimoDimezzamento = UltimoRinnovo = 0;
        ErroriDiFila = RinnoviInutili = 0;
        SenzaIfRange = false;
        UltimoEsito = null;
    }

    public FonteVisibile Visibile() => new()
    {
        Url = Credenziali.Indirizzo,
        Principale = Principale,
        Trovata = Trovata,
        Stato = Stato,
        ConnessioniAttive = Attive,
        Velocita = Attive > 0 ? Misura.Velocita : 0,
        Messaggio = Messaggio,
    };
}

/// <summary>Posti per i download contemporanei, assegnati in ordine di richiesta.</summary>
internal sealed class Coda(int limite)
{
    private readonly Lock _blocco = new();
    private readonly LinkedList<TaskCompletionSource<IDisposable>> _attese = new();
    private int _limite = limite, _occupati;

    public int Limite
    {
        set { lock (_blocco) { _limite = value; Assegna(); } }
    }

    /// <summary>La posizione in coda si prende subito, prima del primo await.</summary>
    public async Task<IDisposable> PrendiAsync(CancellationToken ct)
    {
        var attesa = new LinkedListNode<TaskCompletionSource<IDisposable>>(new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_blocco)
        {
            _attese.AddLast(attesa);
            Assegna();
        }
        await using var rinuncia = ct.Register(() =>
        {
            lock (_blocco) if (attesa.List is not null) _attese.Remove(attesa);
            attesa.Value.TrySetCanceled(ct);
        }).ConfigureAwait(false);
        return await attesa.Value.Task.ConfigureAwait(false);
    }

    private void Assegna()
    {
        while (_occupati < _limite && _attese.First is { } primo)
        {
            _attese.RemoveFirst();
            _occupati++;
            if (!primo.Value.TrySetResult(new Posto(this))) _occupati--;
        }
    }

    private void Rilascia()
    {
        lock (_blocco) { _occupati--; Assegna(); }
    }

    private sealed class Posto(Coda coda) : IDisposable
    {
        private int _reso;
        public void Dispose() { if (Interlocked.Exchange(ref _reso, 1) == 0) coda.Rilascia(); }
    }
}

/// <summary>Consegna gli eventi uno alla volta e in ordine, fuori da ogni blocco: un ascoltatore lento o rotto non ferma il motore.</summary>
internal sealed class Postino
{
    private readonly Channel<Action> _canale = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
    private readonly Task _giro;
    private int _attesa;

    public Postino() => _giro = Task.Run(async () =>
    {
        await foreach (var consegna in _canale.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            Interlocked.Decrement(ref _attesa);
            consegna();
        }
    });

    /// <summary>true = l'ascoltatore e' rimasto indietro: conviene saltare gli aggiornamenti periodici.</summary>
    public bool Ingolfato => Volatile.Read(ref _attesa) > 200;

    public void Spedisci<T>(Action<T>? evento, T valore)
    {
        if (evento is null) return;
        Interlocked.Increment(ref _attesa);
        _canale.Writer.TryWrite(() =>
        {
            foreach (var ascoltatore in evento.GetInvocationList())
            {
                try { ((Action<T>)ascoltatore)(valore); }
                catch (Exception) { /* un errore dell'interfaccia non riguarda il download */ }
            }
        });
    }

    public async Task ChiudiAsync()
    {
        _canale.Writer.TryComplete();
        try { await _giro.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }
}
