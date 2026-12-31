namespace Saetta.Motore;

/// <summary>
/// Tempi e soglie interne del motore. L'app usa i valori predefiniti; le prove li riducono per non aspettare minuti:
/// <c>new MotoreDownload(cartella, OpzioniMotore.PerProve())</c> oppure
/// <c>new MotoreDownload(cartella, new OpzioniMotore { AttesaLettura = TimeSpan.FromMilliseconds(500) })</c>.
///
/// Attese di rete
///   AttesaConnessione        tempo massimo per aprire una connessione TCP+TLS.
///   AttesaIntestazioni       tempo massimo tra l'invio della richiesta e le intestazioni della risposta (per ogni salto).
///   AttesaLettura            silenzio massimo durante il trasferimento: oltre, la connessione muta viene chiusa
///                            e il suo segmento riparte dal punto in cui era.
///
/// Nuovi tentativi (stato InAttesa)
///   AttesaRiprovaMinima      prima attesa dopo un errore di rete o del server; raddoppia a ogni tentativo senza progressi
///                            (piu' o meno 20% casuale) e torna al minimo appena arrivano byte nuovi.
///   AttesaRiprovaMassima     tetto dell'attesa crescente. I tentativi non hanno limite.
///   AttesaRetryAfterMassima  tetto applicato a un Retry-After esagerato.
///   IntervalloRiprovaFonte   ogni quanto si riprova una fonte NonDisponibile mentre altre lavorano (raddoppia fino a 8 volte).
///
/// Numero di connessioni (contato per ogni fonte)
///   IntervalloRisalita       dopo un rifiuto (429, 503, 403, reset mentre altre lavorano) le connessioni si dimezzano;
///                            passato questo tempo se ne aggiunge una, e cosi' via. Oltre il numero che il server
///                            aveva gia' rifiutato l'intervallo e' piu' lungo (6 volte, poi raddoppia).
///   EtaMinimaRinnovo         se un link risolto piu' vecchio di cosi' viene rifiutato mentre altre connessioni lavorano,
///                            si prova prima a rinnovarlo dall'indirizzo iniziale; se e' piu' giovane e' un limite.
///   IntervalloRiequilibrio   ogni quanto si puo' spostare una connessione da una fonte lenta a una piu' veloce.
///   SegmentoMinimo           un segmento non si divide in parti piu' corte di cosi' (per file piccoli la soglia scende).
///   SegmentoMinimoAssoluto   limite inferiore della riduzione per file piccoli.
///
/// Disco
///   IntervalloSalvataggio    ogni quanto si fa flush dei dati e poi si salva lo stato: e' il massimo che un crash fa riscaricare.
///   MargineDisco             durante il download, se lo spazio libero scende sotto questa soglia e non basta per finire,
///                            ci si ferma in Errore prima che il disco sia pieno del tutto (cosi' lo stato si salva ancora).
///   SpazioLibero             sostituisce la lettura dello spazio libero: riceve la cartella, restituisce i byte liberi.
///                            Serve a simulare il disco pieno. null = valore vero di Windows.
///
/// Altro
///   IntervalloEventi         distanza minima tra due eventi Cambiato durante il trasferimento, per download.
///                            I cambi di stato si segnalano sempre subito.
///   FinestraVelocita         ampiezza della media mobile della velocita'.
///   DimensioneBuffer         byte letti al massimo in una volta da ogni connessione.
///   DimensioneCampione       grandezza dei campioni confrontati quando cambia il link o si verifica un mirror.
///   MassimoReindirizzamenti  salti seguiti per ogni richiesta.
///   UsaProxySistema          false = connessione sempre diretta.
///   AttesaChiusura           quanto DisposeAsync aspetta al massimo che ogni download metta i dati al sicuro.
/// </summary>
public sealed class OpzioniMotore
{
    public TimeSpan AttesaConnessione { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan AttesaIntestazioni { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan AttesaLettura { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan AttesaRiprovaMinima { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan AttesaRiprovaMassima { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan AttesaRetryAfterMassima { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan IntervalloRiprovaFonte { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan IntervalloRisalita { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan EtaMinimaRinnovo { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan IntervalloRiequilibrio { get; init; } = TimeSpan.FromSeconds(2);
    public long SegmentoMinimo { get; init; } = 1024 * 1024;
    public long SegmentoMinimoAssoluto { get; init; } = 64 * 1024;

    public TimeSpan IntervalloSalvataggio { get; init; } = TimeSpan.FromSeconds(2);
    public long MargineDisco { get; init; } = 16 * 1024 * 1024;
    public Func<string, long>? SpazioLibero { get; init; }

    public TimeSpan IntervalloEventi { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan FinestraVelocita { get; init; } = TimeSpan.FromSeconds(5);
    public int DimensioneBuffer { get; init; } = 256 * 1024;
    public int DimensioneCampione { get; init; } = 64 * 1024;
    public int MassimoReindirizzamenti { get; init; } = 20;
    public bool UsaProxySistema { get; init; } = true;
    public TimeSpan AttesaChiusura { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Attese brevi adatte a un server locale. Le soglie sui byte e gli eventi restano quelli veri.</summary>
    public static OpzioniMotore PerProve() => new()
    {
        AttesaConnessione = TimeSpan.FromSeconds(2),
        AttesaIntestazioni = TimeSpan.FromSeconds(2),
        AttesaLettura = TimeSpan.FromSeconds(1),
        AttesaRiprovaMinima = TimeSpan.FromMilliseconds(100),
        AttesaRiprovaMassima = TimeSpan.FromSeconds(1),
        AttesaRetryAfterMassima = TimeSpan.FromSeconds(3),
        IntervalloRiprovaFonte = TimeSpan.FromMilliseconds(500),
        IntervalloRisalita = TimeSpan.FromMilliseconds(300),
        EtaMinimaRinnovo = TimeSpan.FromMilliseconds(300),
        IntervalloRiequilibrio = TimeSpan.FromMilliseconds(500),
        IntervalloSalvataggio = TimeSpan.FromMilliseconds(250),
        UsaProxySistema = false,
    };
}
