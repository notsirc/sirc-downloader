using Saetta.Contratti;

namespace Saetta.Motore;

/// <summary>
/// Un tratto del file. I byte da Inizio a Posizione sono gia' scritti; quelli tra Posizione e Prenotato
/// li sta scrivendo la connessione che lo possiede. Si legge e si modifica solo dentro <see cref="MappaSegmenti"/>.
/// </summary>
internal sealed class Segmento
{
    public long Inizio, Fine, Posizione, Prenotato;
    public bool Attivo;
    public Misuratore? Misura;
    /// <summary>Quante volte la sua connessione e' stata cambiata perche' troppo lenta.</summary>
    public int Sostituzioni;
}

/// <summary>
/// Che cosa c'e' e che cosa manca. Un solo blocco protegge divisione, scrittura e fotografia per lo stato:
/// - prima di scrivere una connessione PRENOTA i byte, e puo' prenotare solo fino alla fine attuale del segmento;
/// - chi ruba lavoro taglia solo OLTRE i byte prenotati, quindi due connessioni non scrivono mai la stessa zona;
/// - la posizione avanza solo dopo che la scrittura e' finita, quindi la fotografia non dichiara mai byte non scritti.
/// </summary>
internal sealed class MappaSegmenti
{
    public const long FineIgnota = long.MaxValue;
    private const long Allineamento = 64 * 1024;

    private readonly Lock _blocco = new();
    private readonly List<Segmento> _segmenti = [];
    private long _presenti;

    public MappaSegmenti(long? dimensione)
    {
        if (dimensione != 0) _segmenti.Add(new Segmento { Fine = dimensione ?? FineIgnota });
    }

    private MappaSegmenti() { }

    /// <summary>Ricostruisce la mappa salvata (inizio, fine, posizione); fine -1 = ignota. null se non e' coerente.</summary>
    public static MappaSegmenti? Da(IReadOnlyList<long[]> salvati, long? dimensione)
    {
        var mappa = new MappaSegmenti();
        long atteso = 0;
        foreach (var t in salvati)
        {
            if (t is not { Length: 3 }) return null;
            var fine = t[1] == -1 ? FineIgnota : t[1];
            if (t[0] != atteso || fine <= t[0] || t[2] < t[0] || t[2] > fine) return null;
            mappa._segmenti.Add(new Segmento { Inizio = t[0], Fine = fine, Posizione = t[2], Prenotato = t[2] });
            mappa._presenti += t[2] - t[0];
            atteso = fine;
        }
        return atteso == (dimensione ?? FineIgnota) ? mappa : null;
    }

    /// <summary>Costruisce una mappa in cui sono presenti solo le zone indicate, ordinate e senza sovrapposizioni.</summary>
    public static MappaSegmenti DaZone(IEnumerable<(long Da, long A)> zone, long dimensione)
    {
        var mappa = new MappaSegmenti();
        long inizio = 0, posizione = 0;
        foreach (var (da, a) in zone)
        {
            if (da > posizione)
            {
                mappa.Accoda(inizio, da, posizione);
                inizio = da;
            }
            posizione = a;
        }
        if (dimensione > inizio) mappa.Accoda(inizio, dimensione, posizione);
        return mappa;
    }

    private void Accoda(long inizio, long fine, long posizione)
    {
        _segmenti.Add(new Segmento { Inizio = inizio, Fine = fine, Posizione = posizione, Prenotato = posizione });
        _presenti += posizione - inizio;
    }

    public long Presenti { get { lock (_blocco) return _presenti; } }

    public bool Completa { get { lock (_blocco) return _segmenti.TrueForAll(s => s.Posizione == s.Fine); } }

    /// <summary>Primo byte oltre l'ultimo dichiarato presente: il parziale deve essere lungo almeno cosi'.</summary>
    public long UltimoPresente
    {
        get { lock (_blocco) return _segmenti.Where(s => s.Posizione > s.Inizio).Select(s => s.Posizione).DefaultIfEmpty(0).Max(); }
    }

    public List<long[]> Salvabile()
    {
        lock (_blocco) return _segmenti.ConvertAll(s => new[] { s.Inizio, s.Fine == FineIgnota ? -1 : s.Fine, s.Posizione });
    }

    public List<SegmentoVisibile> Visibili()
    {
        lock (_blocco) return _segmenti.ConvertAll(s => new SegmentoVisibile(s.Inizio, s.Fine == FineIgnota ? Math.Max(s.Posizione, s.Inizio) : s.Fine, s.Posizione - s.Inizio, s.Attivo));
    }

    public List<(long Da, long A)> ZonePresenti()
    {
        lock (_blocco)
        {
            var zone = new List<(long Da, long A)>();
            foreach (var s in _segmenti)
            {
                if (s.Posizione == s.Inizio) continue;
                if (zone.Count > 0 && zone[^1].A == s.Inizio) zone[^1] = (zone[^1].Da, s.Posizione);
                else zone.Add((s.Inizio, s.Posizione));
            }
            return zone;
        }
    }

    /// <summary>
    /// Lavoro per una connessione libera: un tratto senza padrone, altrimenti meta' del segmento con piu' tempo residuo.
    /// </summary>
    public Segmento? Prendi(long minimo)
    {
        lock (_blocco)
        {
            foreach (var s in _segmenti)
            {
                if (s.Attivo || s.Posizione == s.Fine) continue;
                s.Attivo = true;
                s.Misura = null;
                return s;
            }

            var note = _segmenti.Where(s => s is { Attivo: true, Misura: not null }).Select(s => s.Misura!.Velocita).Where(v => v > 0).DefaultIfEmpty(1).Average();
            Segmento? vittima = null;
            double tempoVittima = 0;
            foreach (var s in _segmenti)
            {
                var resto = s.Fine - s.Prenotato;
                if (!s.Attivo || resto < 2 * minimo) continue;
                // Una connessione appena partita non ha ancora una velocita': si suppone nella media.
                var tempo = resto / (s.Misura is null ? note : Math.Max(1, s.Misura.Velocita));
                if (tempo <= tempoVittima) continue;
                (vittima, tempoVittima) = (s, tempo);
            }
            if (vittima is null) return null;

            var taglio = vittima.Prenotato + (vittima.Fine - vittima.Prenotato) / 2;
            var allineato = (taglio + Allineamento - 1) / Allineamento * Allineamento;
            if (allineato <= vittima.Fine - minimo) taglio = allineato;
            var nuovo = new Segmento { Inizio = taglio, Fine = vittima.Fine, Posizione = taglio, Prenotato = taglio, Attivo = true };
            vittima.Fine = taglio;
            _segmenti.Insert(_segmenti.IndexOf(vittima) + 1, nuovo);
            return nuovo;
        }
    }

    public void Occupa(Segmento s) { lock (_blocco) s.Attivo = true; }

    public (long Posizione, long Fine) Limiti(Segmento s) { lock (_blocco) return (s.Posizione, s.Fine); }

    public void Misura(Segmento s, Misuratore m) { lock (_blocco) s.Misura = m; }

    /// <summary>Riserva fino a <paramref name="n"/> byte da scrivere alla posizione attuale. Meno di n = il segmento e' stato accorciato.</summary>
    public (long Posizione, int Lunghezza) Prenota(Segmento s, int n)
    {
        lock (_blocco)
        {
            var utili = (int)Math.Min(n, s.Fine - s.Posizione);
            s.Prenotato = s.Posizione + utili;
            return (s.Posizione, utili);
        }
    }

    public void Conferma(Segmento s)
    {
        lock (_blocco)
        {
            _presenti += s.Prenotato - s.Posizione;
            s.Posizione = s.Prenotato;
        }
    }

    /// <summary>La connessione lascia il segmento; i pezzi finiti si fondono con il successivo, cosi' l'elenco resta corto.</summary>
    public void Libera(Segmento s)
    {
        lock (_blocco)
        {
            s.Attivo = false;
            s.Misura = null;
            s.Prenotato = s.Posizione;
            for (var i = _segmenti.Count - 2; i >= 0; i--)
            {
                var (a, b) = (_segmenti[i], _segmenti[i + 1]);
                if (a.Attivo || a.Posizione != a.Fine) continue;
                b.Inizio = a.Inizio;
                _segmenti.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Per la lettura da zero di un server senza Range: dice se il byte e' gia' presente e per quanti byte vale la risposta.
    /// Se manca, restituisce il segmento la cui Posizione coincide con <paramref name="posizione"/>.
    /// </summary>
    public (bool Presente, long Lunghezza, Segmento? Segmento) Classifica(long posizione)
    {
        lock (_blocco)
        {
            foreach (var s in _segmenti)
            {
                if (posizione >= s.Fine) continue;
                return posizione < s.Posizione ? (true, s.Posizione - posizione, s) : (false, s.Fine - posizione, s);
            }
            return (false, 0, null);
        }
    }

    /// <summary>La dimensione, prima ignota, ora si conosce. false se ci sono gia' byte oltre la fine.</summary>
    public bool FissaFine(long dimensione)
    {
        lock (_blocco)
        {
            if (_segmenti is not [.., { Fine: FineIgnota } ultimo]) return _segmenti.Count == 0 ? dimensione == 0 : _segmenti[^1].Fine == dimensione;
            if (ultimo.Posizione > dimensione || ultimo.Inizio > dimensione) return false;
            ultimo.Fine = dimensione;
            if (ultimo.Inizio == dimensione) _segmenti.RemoveAt(_segmenti.Count - 1);
            return true;
        }
    }

    /// <summary>Copia in cui e' presente solo cio' che sta entro la lunghezza vera del parziale.</summary>
    public MappaSegmenti Entro(long lunghezza)
    {
        lock (_blocco)
        {
            var mappa = new MappaSegmenti();
            foreach (var s in _segmenti) mappa.Accoda(s.Inizio, s.Fine, Math.Clamp(s.Posizione, s.Inizio, Math.Max(s.Inizio, lunghezza)));
            return mappa;
        }
    }
}
