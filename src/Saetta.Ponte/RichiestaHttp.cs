using System.Buffers;
using System.Text;

namespace Saetta.Ponte;

/// <summary>Richiesta da respingere, con la risposta gia' decisa. Il testo arriva all'estensione: mai dati ricevuti.</summary>
internal sealed class ErroreHttp(int codice, string testo, int? riprovaFraSecondi = null) : Exception(testo)
{
    public int Codice => codice;
    public int? RiprovaFraSecondi => riprovaFraSecondi;
}

/// <summary>
/// Lettore HTTP/1.1 ridotto al necessario. Rifiuta tutto cio' che e' ambiguo invece di interpretarlo:
/// a questo server parlano solo le nostre estensioni.
/// </summary>
internal sealed class RichiestaHttp
{
    public const int MassimoIntestazioni = 16 * 1024;
    public const int MassimoCorpo = 256 * 1024;
    private const int MassimoNumeroIntestazioni = 100;

    private static readonly SearchValues<char> CaratteriNome =
        SearchValues.Create("!#$%&'*+-.^_`|~0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private readonly Dictionary<string, string> _intestazioni;
    private readonly byte[] _inizioCorpo;

    public string Metodo { get; }
    public string Percorso { get; }

    private RichiestaHttp(string metodo, string percorso, Dictionary<string, string> intestazioni, byte[] inizioCorpo)
    {
        Metodo = metodo;
        Percorso = percorso;
        _intestazioni = intestazioni;
        _inizioCorpo = inizioCorpo;
    }

    public string? Intestazione(string nome) => _intestazioni.GetValueOrDefault(nome);

    /// <summary>null se il client chiude prima di aver finito le intestazioni (i browser aprono connessioni di prova).</summary>
    public static async Task<RichiestaHttp?> LeggiAsync(Stream flusso, CancellationToken ct)
    {
        var buffer = new byte[MassimoIntestazioni];
        var letti = 0;
        while (true)
        {
            if (letti == buffer.Length) throw new ErroreHttp(431, "Intestazioni troppo grandi.");
            int n;
            try { n = await flusso.ReadAsync(buffer.AsMemory(letti), ct); }
            catch (OperationCanceledException) when (letti > 0) { throw new ErroreHttp(408, "Richiesta troppo lenta."); }
            if (n == 0) return null;

            var daControllare = Math.Max(0, letti - 3);
            letti += n;
            var fine = buffer.AsSpan(daControllare, letti - daControllare).IndexOf("\r\n\r\n"u8);
            if (fine < 0) continue;

            fine += daControllare;
            return Interpreta(Encoding.Latin1.GetString(buffer, 0, fine), buffer[(fine + 4)..letti]);
        }
    }

    private static RichiestaHttp Interpreta(string testo, byte[] inizioCorpo)
    {
        var righe = testo.Split("\r\n");
        if (righe.Length - 1 > MassimoNumeroIntestazioni) throw new ErroreHttp(431, "Troppe intestazioni.");
        foreach (var riga in righe)
            foreach (var c in riga)
                if (char.IsControl(c) && c != '\t') throw Malformata();

        var prima = righe[0].Split(' ');
        if (prima.Length != 3 || prima[0].Length is 0 or > 16 || prima[0].AsSpan().ContainsAnyExcept(CaratteriNome)) throw Malformata();
        if (prima[2] != "HTTP/1.1") throw new ErroreHttp(prima[2].StartsWith("HTTP/", StringComparison.Ordinal) ? 505 : 400, "Serve HTTP/1.1.");
        if (!prima[1].StartsWith('/')) throw Malformata();

        var intestazioni = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var riga in righe.AsSpan(1))
        {
            var duePunti = riga.IndexOf(':');
            // Copre anche le righe "a capo" (iniziano con uno spazio) e gli spazi prima dei due punti.
            if (duePunti <= 0 || riga.AsSpan(0, duePunti).ContainsAnyExcept(CaratteriNome)) throw Malformata();
            // Un'intestazione doppia (Host, Origin, Content-Length...) si puo' leggere in due modi: si rifiuta.
            if (!intestazioni.TryAdd(riga[..duePunti], riga[(duePunti + 1)..].Trim(' ', '\t'))) throw Malformata();
        }
        return new RichiestaHttp(prima[0], prima[1], intestazioni, inizioCorpo);
    }

    /// <summary>Controlla come e' dichiarato il corpo, senza leggerlo. null = Content-Length assente.</summary>
    public int? LunghezzaCorpo()
    {
        if (Intestazione("Transfer-Encoding") is not null) throw new ErroreHttp(400, "Transfer-Encoding non ammesso.");
        if (Intestazione("Content-Length") is not { } testo) return null;
        if (testo.Length == 0 || testo.AsSpan().ContainsAnyExceptInRange('0', '9')) throw Malformata();
        if (testo.Length > 9 || int.Parse(testo) > MassimoCorpo) throw new ErroreHttp(413, "Richiesta troppo grande.");
        return int.Parse(testo);
    }

    public async Task<byte[]> LeggiCorpoAsync(Stream flusso, CancellationToken ct)
    {
        var lunghezza = LunghezzaCorpo() ?? throw new ErroreHttp(411, "Manca Content-Length.");
        // Byte oltre la lunghezza dichiarata: una seconda richiesta accodata, che qui non e' ammessa.
        if (_inizioCorpo.Length > lunghezza) throw Malformata();

        var corpo = new byte[lunghezza];
        _inizioCorpo.CopyTo(corpo, 0);
        try { await flusso.ReadExactlyAsync(corpo.AsMemory(_inizioCorpo.Length), ct); }
        catch (OperationCanceledException) { throw new ErroreHttp(408, "Richiesta troppo lenta."); }
        catch (EndOfStreamException) { throw new ErroreHttp(400, "Richiesta incompleta."); }
        return corpo;
    }

    private static ErroreHttp Malformata() => new(400, "Richiesta non valida.");
}
