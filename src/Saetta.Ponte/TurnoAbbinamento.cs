namespace Saetta.Ponte;

/// <summary>Un solo abbinamento alla volta e, dopo rifiuti ripetuti, una pausa che raddoppia: nessuno deve poter insistere finche' l'utente clicca.</summary>
internal sealed class TurnoAbbinamento
{
    private const int PausaIniziale = 10;
    private const int PausaMassima = 600;
    private static readonly TimeSpan Dimentica = TimeSpan.FromHours(1);

    private readonly Lock _blocco = new();
    private bool _occupato;
    private int _rifiuti;
    private long _ultimoRifiuto;
    private int _pausa;

    /// <summary>Lancia 429 se c'e' gia' una domanda aperta o se la pausa non e' finita.</summary>
    public void Prendi()
    {
        lock (_blocco)
        {
            if (_occupato) throw new ErroreHttp(429, "C'è già una richiesta di collegamento aperta nell'app.", 5);
            if (_rifiuti > 0)
            {
                var trascorsi = Environment.TickCount64 - _ultimoRifiuto;
                if (trascorsi > Dimentica.TotalMilliseconds) _rifiuti = _pausa = 0;
                var mancano = (int)Math.Ceiling(_pausa - trascorsi / 1000.0);
                if (mancano > 0) throw new ErroreHttp(429, $"Troppi tentativi rifiutati: riprova tra {mancano} secondi.", mancano);
            }
            _occupato = true;
        }
    }

    public void Rilascia(bool accettato)
    {
        lock (_blocco)
        {
            _occupato = false;
            _rifiuti = accettato ? 0 : _rifiuti + 1;
            _ultimoRifiuto = Environment.TickCount64;
            // Il primo rifiuto puo' essere una svista: si riprova subito.
            _pausa = _rifiuti < 2 ? 0 : Math.Min(PausaMassima, PausaIniziale << Math.Min(_rifiuti - 2, 6));
        }
    }
}
