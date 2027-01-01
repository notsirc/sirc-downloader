using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Saetta.Contratti;

namespace Saetta.App;

public partial class App : Application
{
    private IstanzaUnica? _istanza;
    private Regia? _regia;
    private bool _messaggioAperto;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Disegna il processore: aprire la scheda grafica costa circa 60 MB, che non tornano nemmeno chiudendo tutte le finestre.
        // Durante un download il consumo misurato e' lo stesso. Chi la vuole la accende nelle impostazioni.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        ApplicaLingua(StatoInterfaccia.Carica(FileInterfaccia).Lingua);
        DispatcherUnhandledException += SuErrore;
        TaskScheduler.UnobservedTaskException += (_, x) => { Registro.Errore("Attività in sottofondo", x.Exception); x.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => { if (x.ExceptionObject is Exception errore) Registro.Errore("Errore fatale", errore); };

#if FINTO
        if (await Prove.Esegui(e.Args)) return;
#endif
        // L'installer prova cosi' la versione nuova prima di sostituire la vecchia: se arriva qui, su questo PC si avvia.
        if (e.Args is ["--controllo"]) { Shutdown(0); return; }

        var argomenti = Argomenti.Leggi(e.Args);
        Tema.Applica("Sistema");

#if FINTO
        _istanza = new IstanzaUnica("-finto");
#else
        _istanza = new IstanzaUnica();
#endif
        if (!_istanza.Entra(argomenti, TimeSpan.FromSeconds(15)))
        {
            if (!_istanza.Consegnato) Dialogo.Avvisa(null, T("Un momento"), T($"{Marchio.Nome} è già aperto ma non risponde, forse sta ancora chiudendo. Riprova tra poco."));
            Shutdown();
            return;
        }

        if (argomenti.Esci) { Shutdown(); return; } // Non c'era nulla da chiudere.

        try
        {
            var (motore, ponte, stato) = CreaServizi();
            var regia = new Regia(motore, ponte, stato, Dispatcher, _istanza.SmettiDiAscoltare);
            _regia = regia;
            _istanza.SecondoAvvio += a => Dispatcher.BeginInvoke(() => regia.SecondoAvvio(a));
            await regia.AvviaAsync(argomenti.Ridotto);
            // Solo adesso: un link passato da un secondo avvio deve trovare elenco e impostazioni.
            _istanza.Ascolta();
            if (argomenti.Link.Count > 0) regia.ApriAggiungi(argomenti.Link);
            // L'installer dell'ultimo aggiornamento potrebbe essere ancora aperto: si toglie con calma.
            await Task.Delay(TimeSpan.FromSeconds(60));
            Aggiornamenti.Pulisci(regia.CartellaAggiornamenti);
        }
        catch (CartellaDatiException x) { Fine(T("Non posso salvare i dati"), x.Message); }
        catch (Exception x)
        {
            Registro.Errore("Avvio", x);
            Fine(T($"{Marchio.Nome} non si è avviato"), T($"{Errori.Testo(x)}\n\nI dettagli tecnici sono in «registro.log», nella cartella «dati»."));
        }
    }

    /// <summary>La lingua di Windows, letta prima che la scelta dell'utente prenda il suo posto.</summary>
    private static readonly (CultureInfo Testi, CultureInfo Formati) DiWindows = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
    private static string FileInterfaccia => Path.Combine(AppContext.BaseDirectory, "dati", "interfaccia.json");

    /// <summary>Vale per i testi scritti da qui in poi: le finestre gia' aperte vanno ricreate.</summary>
    public static void ApplicaLingua(string scelta)
    {
        Lingua.Imposta(scelta, DiWindows.Testi, DiWindows.Formati);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = Lingua.Cultura;
    }

    private void Fine(string titolo, string testo)
    {
        Dialogo.Chiedi(null, titolo, testo, [T("Chiudi")]);
        Shutdown(1);
    }

    private static (IMotore, IPonte, StatoInterfaccia) CreaServizi()
    {
#if FINTO
        return (new MotoreFinto(), new PonteFinto(), StatoInterfaccia.Carica(null));
#else
        var dati = Path.Combine(AppContext.BaseDirectory, "dati");
        try
        {
            Directory.CreateDirectory(dati);
            var prova = Path.Combine(dati, $"prova-{Guid.NewGuid():N}.tmp");
            using (new FileStream(prova, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CartellaDatiException(T($"{Marchio.Nome} tiene i suoi dati accanto al programma, ma in questa cartella Windows non permette di scrivere:\n{dati}\n\nSposta la cartella del programma in un posto tuo, per esempio in Documenti, e riaprilo."));
        }
        Registro.Percorso = Path.Combine(dati, "registro.log");
        return (new Saetta.Motore.MotoreDownload(dati), new Saetta.Ponte.PonteLocale(dati) { Traduci = Lingua.Messaggio }, StatoInterfaccia.Carica(FileInterfaccia));
#endif
    }

    private void SuErrore(object _, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Registro.Errore("Interfaccia", e.Exception);
        // Un errore che si ripete a ogni ridisegno non deve aprire cento finestre.
        if (_messaggioAperto) return;
        _messaggioAperto = true;
        try { Dialogo.Avvisa(_regia?.Finestra, T("Qualcosa non ha funzionato"), T("I download non sono stati toccati e puoi continuare a usare il programma. Se succede ancora, in «dati\\registro.log» trovi i dettagli tecnici, senza link né dati personali.")); }
        finally { _messaggioAperto = false; }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        _regia?.ChiudiPerSpegnimento();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _istanza?.Dispose();
        base.OnExit(e);
    }

    private sealed class CartellaDatiException(string messaggio) : Exception(messaggio);
}
