#if FINTO
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Strumenti presenti solo nella versione FINTO:
///   --icona file.ico       disegna l'icona dell'app
///   --icone cartella       disegna le icone delle estensioni
///   --cattura cartella     disegna le finestre in PNG, fuori dallo schermo
///   --prove file.txt       prove automatiche dell'interfaccia, fuori dallo schermo
/// </summary>
public static class Prove
{
    public static bool InProva { get; private set; }
    public static string? AppuntiFinti { get; set; } = "https://releases.example/pub/linux-desktop-26.04-amd64.iso";
    public static Func<string, string, string[], (int, bool)>? RispondiAlDialogo { get; set; }
    public static Action? UltimaAzione { get; set; }
    private static readonly ConcurrentQueue<string> Note = new();
    public static void Annota(string testo) => Note.Enqueue(testo);

    private static readonly List<string> Righe = [];
    private static int _fallite;

    /// <summary>true = era un comando di prova, l'app non deve avviarsi.</summary>
    public static async Task<bool> Esegui(string[] argomenti)
    {
        if (argomenti is not [var comando, var percorso, ..] || comando is not ("--icona" or "--icone" or "--cattura" or "--prove")) return false;
        var codice = 0;
        try
        {
            if (comando == "--icona") Icona.Scrivi(percorso);
            else if (comando == "--icone") Icona.ScriviEstensione(percorso);
            else
            {
                InProva = true;
                if (comando == "--cattura") await Cattura.TutteAsync(percorso);
                else
                {
                    await TutteAsync();
                    Righe.Add(_fallite == 0 ? $"TUTTE RIUSCITE: {Righe.Count}" : $"FALLITE: {_fallite} su {Righe.Count}");
                    File.WriteAllLines(percorso, Righe);
                    codice = _fallite == 0 ? 0 : 1;
                }
            }
        }
        catch (Exception e)
        {
            File.WriteAllText(comando == "--cattura" ? Path.Combine(percorso, "errore.txt") : percorso + ".errore.txt", string.Join("\r\n", Righe) + "\r\n" + e);
            codice = 2;
        }
        Tema.Ferma();
        Application.Current.Shutdown(codice);
        return true;
    }

    private static void Verifica(string nome, bool bene, string? dettaglio = null)
    {
        if (!bene) _fallite++;
        Righe.Add($"{(bene ? "ok     " : "FALLITA")}  {nome}{(dettaglio is null ? "" : $"  [{dettaglio}]")}");
    }

    private static void Uguale<T>(string nome, T atteso, T avuto) =>
        Verifica(nome, EqualityComparer<T>.Default.Equals(atteso, avuto), EqualityComparer<T>.Default.Equals(atteso, avuto) ? null : $"atteso «{atteso}», avuto «{avuto}»");

    public static async Task Respira(int millisecondi = 60)
    {
        await Task.Delay(millisecondi);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task<bool> Finche(Func<bool> vero, int massimo = 4000)
    {
        for (var orologio = Stopwatch.StartNew(); orologio.ElapsedMilliseconds < massimo;) { if (vero()) return true; await Respira(40); }
        return vero();
    }

    /// <summary>
    /// Oltre il bordo destro di tutti gli schermi: chi usa il PC non vede le prove, e cio' che Windows riporta dentro (una finestra ridotta a icona)
    /// finisce sull'ultimo monitor e non su quello principale. Una finestra non attivabile non prende la tastiera nemmeno con un clic.
    /// </summary>
    public static void Nascondi(Window w)
    {
        const int stileEsteso = -20, nonAttivabile = 0x08000000;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        _ = SetWindowLong(hwnd, stileEsteso, GetWindowLong(hwnd, stileEsteso) | nonAttivabile);
        (w.Left, w.Top) = (SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 2000, 0);
    }

    /// <summary>Come WindowState = Normal, che pero' attiverebbe la finestra: Windows la porterebbe davanti a quella in uso.</summary>
    private static void RipristinaSenzaAttivare(Window w) => ShowWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle, 4);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr finestra, int indice);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr finestra, int indice, int valore);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr finestra, int come);

    private static void Premi(Button b)
    {
        if (!b.IsEnabled) throw new InvalidOperationException($"Pulsante disattivato: {b.Name} {b.Content}");
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // Sincrono, a differenza dell'automazione.
    }

    private static T? Aperta<T>() where T : Window => Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible);

    public static IEnumerable<T> Discendenti<T>(DependencyObject radice) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(radice); i++)
        {
            var figlio = VisualTreeHelper.GetChild(radice, i);
            if (figlio is T t) yield return t;
            foreach (var sotto in Discendenti<T>(figlio)) yield return sotto;
        }
    }

    private static async Task TutteAsync()
    {
        App.ApplicaLingua("Italiano"); // Le prove leggono i testi italiani, qualunque sia la lingua di Windows.
        ProveTesti();
        ProveLingua();
        ProveLink();
        ProveContrasto();
        await ProveIstanza();
        await ProveFlussi();
        await ProveFinestra();
        await ProveCambioLingua();
        await ProveRidotta();
        await ProveVeglia();
        await ProveRiposo();
        ProveAvvisi();
        await ProveAggiornamenti();
        await ProveFluidita();
    }

    private static void ProveTesti()
    {
        static string N(string s) => s.Replace('\u00A0', ' ');
        Uguale("dimensione byte", "512 byte", N(Formato.Dimensione(512.0)));
        Uguale("dimensione KB", "1,5 KB", N(Formato.Dimensione(1536.0)));
        Uguale("dimensione senza 1024", "1,00 MB", N(Formato.Dimensione(1024.0 * 1024 - 1)));
        Uguale("dimensione GB", "5,12 GB", N(Formato.Dimensione(5.12 * 1024 * 1024 * 1024)));
        Uguale("dimensione ignota", "Sconosciuta", Formato.Dimensione((long?)null));
        Uguale("tempo secondi", "7 s", N(Formato.Tempo(TimeSpan.FromSeconds(6.4))));
        Uguale("tempo minuti", "4 min 10 s", N(Formato.Tempo(TimeSpan.FromSeconds(250))));
        Uguale("tempo ore", "3 h 12 min", N(Formato.Tempo(TimeSpan.FromMinutes(192))));
        Uguale("tempo enorme", "Oltre un mese", Formato.Tempo(TimeSpan.FromDays(400)));
        var quasi = new VoceDownload { Id = Guid.NewGuid(), Url = "https://a.example/x", NomeFile = "x", Cartella = "D:\\", Dimensione = 1_000_000, Scaricati = 999_999, Stato = StatoDownload.InCorso };
        Uguale("mai 100% prima della fine", "99%", Formato.Percentuale(quasi));
        Uguale("100% a fine download", "100%", Formato.Percentuale(quasi with { Stato = StatoDownload.Completato }));
        foreach (var (testo, atteso) in new (string, long)[] { ("", 0), ("Nessun limite", 0), ("2 MB/s", 2 << 20), ("2,5 MB/s", 2621440), ("800 KB", 800 << 10), ("3", 3 << 20), ("1.5mb", 1572864) })
            Verifica($"limite «{testo}»", Formato.LeggiLimite(testo, out var v) && v == atteso, v.ToString());
        foreach (var testo in new[] { "veloce", "-3 MB/s", "10 byte", "1e9 GB", "5 GB/h" }) Verifica($"limite rifiutato «{testo}»", !Formato.LeggiLimite(testo, out _));
        Verifica("limite rilegge se stesso", Formato.LeggiLimite(Formato.Limite(5 << 20), out var stesso) && stesso == 5 << 20);
        foreach (var stato in Enum.GetValues<StatoDownload>()) Verifica($"nome dello stato {stato}", Formato.Stato(stato).Length > 0);
        foreach (var stato in Enum.GetValues<StatoFonte>()) Verifica($"parole per la fonte {stato}", FonteVista.InBreve(stato, false).Length > 0 && FonteVista.PerEsteso(stato).Length > 20);
        Uguale("parole diverse per ogni esito", 4, Enum.GetValues<EsitoNuovoLink>().Select(x => FinestraRinnovo.Parole(x).Titolo).Distinct().Count());
        Uguale("parametro tolto dal messaggio", "Indirizzo non valido.", Errori.Testo(new ArgumentException("Indirizzo non valido.", "url")));
        Verifica("disco pieno detto in italiano", Errori.Testo(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))).Contains("pieno"));
        Uguale("errore del motore riportato com'e'", "Tutte le porte sono occupate.", Errori.Testo(new IOException("Tutte le porte sono occupate.")));
        Verifica("errore di sistema non mostrato grezzo", !Errori.Testo(new NullReferenceException("Object reference")).Contains("Object"));
    }

    private static void ProveLingua()
    {
        var (it, en, fr, gb) = (CultureInfo.GetCultureInfo("it-IT"), CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR"), CultureInfo.GetCultureInfo("en-GB"));
        string Dopo(string scelta, CultureInfo windows, CultureInfo formati) { Lingua.Imposta(scelta, windows, formati); return $"{T("Annulla")} {Cultura.Name}"; }
        Uguale("lingua: Windows italiano", "Annulla it-IT", Dopo("Sistema", it, it));
        Uguale("lingua: Windows inglese", "Cancel en-US", Dopo("Sistema", en, en));
        Uguale("lingua: inglese con i formati britannici", "Cancel en-GB", Dopo("Sistema", en, gb));
        Uguale("lingua: le altre usano l'inglese", "Cancel en-US", Dopo("Sistema", fr, fr));
        Uguale("lingua: scelta a mano, italiano", "Annulla it-IT", Dopo("Italiano", en, en));
        Uguale("lingua: scelta a mano, inglese", "Cancel en-US", Dopo("English", it, it));
        var strano = "a {0} b.zip"; // Le graffe in un nome non devono confondere la traduzione.
        Uguale("inglese: parti variabili", "Remove “a {0} b.zip” from the list?", T($"Togliere «{strano}» dall'elenco?"));
        Uguale("inglese: numeri", "1.5 KB", Formato.Dimensione(1536.0).Replace('\u00A0', ' '));
        Uguale("inglese: tempo", "2 d 3 h", Formato.Tempo(TimeSpan.FromHours(51)).Replace('\u00A0', ' '));
        Uguale("inglese: tasti di scelta rapida", "_Add", T("A_ggiungi"));
        foreach (var testo in new[] { "No limit", "None", "Nessun limite", "0", "" }) Verifica($"inglese: limite «{testo}»", Formato.LeggiLimite(testo, out var nessuno) && nessuno == 0);
        Verifica("inglese: limite rilegge se stesso", Formato.LeggiLimite(Formato.Limite(2_621_440), out var stesso) && stesso == 2_621_440);
        foreach (var (messaggio, atteso) in new[]
        {
            ("Connessione interrotta.", "Connection lost."),
            ("Il server ha un problema temporaneo (502). Riprovo tra 8 s.", "The server has a temporary problem (502). Retrying in 8 s."),
            ("Spazio insufficiente: servono ancora 1,5 GB, liberi 440 MB. I byte già scaricati sono al sicuro.", "Not enough space: 1.5 GB more needed, 440 MB free. The bytes already downloaded are safe."),
            ("Sul server c'è un file diverso: era di 1.234.567 byte, ora è di 89.", "There is a different file on the server: it was 1,234,567 bytes, now it is 89."),
            ("Impossibile importare: Il server non risponde.", "Can't import: The server is not responding."),
            ("Connessione interrotta. Lo stato del download non si può salvare: controlla la cartella dati e lo spazio libero.", "Connection lost. The state of the download can't be saved: check the data folder and the free space."),
            ("Dati non validi: il corpo.", "Invalid data: the body."),
            ("Un testo mai visto {0}.", "Un testo mai visto {0}."),
            ("", ""),
        }) Uguale($"inglese: messaggio del motore «{messaggio}»", atteso, Messaggio(messaggio));
        Uguale("inglese: errore del motore", "The address is not valid: it must start with http:// or https://.", Errori.Testo(new ArgumentException("L'indirizzo non è valido: deve iniziare con http:// o https://.", "url")));
        const string note = "## Italiano\r\n- Una **novità**\r\n\r\n## English\r\n- Something *new*\r\n";
        Uguale("inglese: solo le novita' inglesi", "• Something *new*", Aggiornamenti.Pulite(note));
        App.ApplicaLingua("Italiano");
        Uguale("italiano: solo le novita' italiane", "• Una novità", Aggiornamenti.Pulite(note));
        Uguale("italiano: testo com'e' scritto", "Togliere 3 download dall'elenco?", T($"Togliere {3} download dall'elenco?"));
        Uguale("italiano: messaggio del motore com'e' scritto", "Connessione interrotta.", Messaggio("Connessione interrotta."));
    }

    private static void ProveLink()
    {
        foreach (var buono in new[] { "https://a.example/x.zip", "http://a.example", "https://a.example/x?y=1&z=%20" }) Verifica($"link valido {buono}", Collegamenti.Valido(buono));
        foreach (var no in new[] { "", "ftp://a.example/x", "file:///C:/x", "javascript:alert(1)", "a.example/x", "https://a b.example/", "https://", "magnet:?xt=1" }) Verifica($"link rifiutato «{no}»", !Collegamenti.Valido(no));
        var letti = Collegamenti.Leggi(" https://a.example/1 \r\n\r\nciao\nhttps://a.example/1\n<https://b.example/2>");
        Verifica("piu' righe: doppioni e righe sbagliate", letti.Link.Count == 2 && letti.RigheNonValide == 1);
        Uguale("nome dal link", "file uno.zip", Collegamenti.NomeDaUrl("https://a.example/dir/file%20uno.zip?token=1"));
        Verifica("sembra un file", Collegamenti.SembraUnFile("https://a.example/x.ISO?y=1") && !Collegamenti.SembraUnFile("https://a.example/pagina.html"));
        Verifica("riconosce i mirror", FinestraAggiungi.SembranoSpecchi(["https://a.example/x.iso", "https://b.example/pub/x.iso"]));
        Verifica("file diversi non sono mirror", !FinestraAggiungi.SembranoSpecchi(["https://a.example/x.iso", "https://b.example/y.iso"]) && !FinestraAggiungi.SembranoSpecchi(["https://a.example/1/x.iso", "https://a.example/2/x.iso"]));
        var voce = new VoceDownload { Id = Guid.NewGuid(), Url = "https://a.example/x", NomeFile = "film (1).mkv", Cartella = "D:\\", Dimensione = 1000 };
        Verifica("rinnovo: stessa dimensione", Collegamenti.Compatibile(voce, new() { Url = "https://b.example/altro", DimensioneNota = 1000 }));
        Verifica("rinnovo: stesso nome senza (1)", Collegamenti.Compatibile(voce, new() { Url = "https://b.example/Film.mkv?s=2" }));
        Verifica("rinnovo: file estraneo", !Collegamenti.Compatibile(voce, new() { Url = "https://b.example/musica.mp3", DimensioneNota = 5 }));
        var a = Argomenti.Leggi(["--ridotto", "--formatta", "https://a.example/x", "ftp://no", "C:\\x.exe"]);
        Verifica("argomenti: il resto si ignora", a.Ridotto && a.Link is ["https://a.example/x"]);
        Uguale("nome dal parziale .part", "video.mp4", FinestraImporta.NomeDaParziale(@"D:\Download\video.mp4.part"));
        Uguale("nome ignoto da Chrome", "", FinestraImporta.NomeDaParziale(@"D:\Download\Non confermato 12345.crdownload"));
        Verifica("cartelle", Sistema.CartellaAccettabile(@"D:\Download") && Sistema.CartellaAccettabile(@"\\nas\dati") && !Sistema.CartellaAccettabile("Download") && !Sistema.CartellaAccettabile(@"D:\a|b"));
    }

    private static void ProveContrasto()
    {
        static double Luce(Color c)
        {
            static double L(byte b) { var v = b / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
        }
        foreach (var scuro in new[] { false, true })
        {
            var t = Tavolozza.Crea(scuro);
            double Contrasto(string a, string b)
            {
                double x = Luce(((SolidColorBrush)t[a]).Color), y = Luce(((SolidColorBrush)t[b]).Color);
                return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
            }
            foreach (var (sopra, sotto, minimo) in new[]
            {
                ("Testo", "Fondo", 7.0), ("Testo", "Superficie", 7), ("Testo", "Selezione", 7), ("Testo", "AttenzioneFondo", 7),
                ("TestoTenue", "Fondo", 4.5), ("TestoTenue", "Superficie", 4.5), ("TestoTenue", "Selezione", 4.5),
                ("SuAccento", "Accento", 4.5), ("SuAccento", "AccentoForte", 4.5), ("Attenzione", "Superficie", 4.5), ("Attenzione", "Fondo", 4.5), ("Attenzione", "Selezione", 4.5),
                ("Errore", "Superficie", 4.5), ("Errore", "Fondo", 4.5), ("Errore", "Selezione", 4.5), ("Riuscito", "Superficie", 4.5),
                ("Accento", "Superficie", 3), ("Accento", "Fondo", 3), ("BordoCampo", "Superficie", 3), ("BordoCampo", "Fondo", 3),
                ("MappaPresente", "MappaManca", 3), ("MappaTesto", "MappaFondo", 4.5), ("Scintilla", "MappaFondo", 4.5), ("Scintilla", "MappaAssegnata", 3),
            })
                Verifica($"contrasto {(scuro ? "scuro" : "chiaro")} {sopra} su {sotto}", Contrasto(sopra, sotto) >= minimo, Contrasto(sopra, sotto).ToString("0.0"));
        }
    }

    private static async Task ProveIstanza()
    {
        var suffisso = "-prova-" + Guid.NewGuid().ToString("N")[..8];
        Argomenti? ricevuti = null;
        using var prima = new IstanzaUnica(suffisso);
        Verifica("prima istanza", prima.Entra(new Argomenti(false, []), TimeSpan.FromSeconds(2)));
        prima.SecondoAvvio += a => ricevuti = a;
        prima.Ascolta();
        // Il mutex appartiene al thread: la "seconda istanza" deve girare su un altro.
        var (entrata, consegnato) = await Task.Factory.StartNew(() =>
        {
            using var seconda = new IstanzaUnica(suffisso);
            var dentro = seconda.Entra(new Argomenti(false, ["https://a.example/x.zip", "ftp://no"]), TimeSpan.FromSeconds(5));
            return (dentro, seconda.Consegnato);
        }, TaskCreationOptions.LongRunning);
        Verifica("seconda istanza respinta e link consegnato", !entrata && consegnato);
        await Finche(() => ricevuti is not null);
        Verifica("la prima riceve solo link validi", ricevuti?.Link is ["https://a.example/x.zip"]);
        prima.Dispose();
        var libera = await Task.Factory.StartNew(() => { using var terza = new IstanzaUnica(suffisso); return terza.Entra(new Argomenti(false, []), TimeSpan.FromSeconds(3)); }, TaskCreationOptions.LongRunning);
        Verifica("uscita la prima, il posto si libera", libera);
    }

    private static async Task ProveFlussi()
    {
        Tema.Applica("Chiaro");
        var motore = new MotoreFinto();
        var ponte = new PonteFinto();
        var uscita = false;
        var regia = new Regia(motore, ponte, StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => uscita = true);
        await regia.AvviaAsync(ridotto: false, mostraIcona: false);
        var finestra = regia.Finestra!;
        var elenco = (ListView)finestra.FindName("Elenco");
        await Respira(300);
        VoceVista Voce(StatoDownload s) => regia.Elenco.Voci.First(v => v.Stato == s);
        void Dialoghi(int scelta, bool opzione = false) => RispondiAlDialogo = (titolo, _, _) => { Annota("Dialogo: " + titolo); return (scelta, opzione); };
        void Tasto(Key k) => elenco.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(finestra)!, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        bool Chiamata(string inizio) => motore.Chiamate.Any(c => c.StartsWith(inizio));

        Verifica("tutti gli stati nell'elenco", Enum.GetValues<StatoDownload>().All(s => regia.Elenco.Voci.Any(v => v.Stato == s)));
        Uguale("titolo dal marchio", Marchio.Nome, finestra.Title);
        ((RadioButton)finestra.FindName("FiltroDaSistemare")).IsChecked = true;
        Uguale("filtro Da sistemare", 3, regia.Elenco.Vista.Count);
        await motore.AvviaAsync(Voce(StatoDownload.Errore).Id);
        await Finche(() => regia.Elenco.Vista.Count == 2);
        Uguale("il filtro segue il cambio di stato", 2, regia.Elenco.Vista.Count);
        ((RadioButton)finestra.FindName("FiltroTutti")).IsChecked = true;

        // Tastiera
        var inCorso = regia.Elenco.Voci.First(v => v.Nome.StartsWith("documentario"));
        elenco.SelectedItem = inCorso;
        Tasto(Key.Space);
        Verifica("Spazio mette in pausa", await Finche(() => inCorso.Stato == StatoDownload.InPausa));
        Tasto(Key.Space);
        Verifica("Spazio riprende", await Finche(() => inCorso.Stato == StatoDownload.InCorso));
        Dialoghi(1);
        Tasto(Key.Delete);
        await Respira();
        Verifica("Canc, poi Annulla: non rimuove", !Chiamata("Rimuovi"));
        var finito = Voce(StatoDownload.Completato);
        elenco.SelectedItem = finito;
        Tasto(Key.Enter);
        await Respira();
        Verifica("Invio su un file spostato: lo dice", Note.Any(n => n == "Dialogo: Operazione non riuscita"));
        var vero = Path.GetTempFileName();
        Sistema.ApriFile(vero);
        File.Delete(vero);
        Verifica("un file presente viene aperto dalla shell", Note.Any(n => n == "Lancio simulato: " + vero));
        Dialoghi(0, opzione: true);
        Tasto(Key.Delete);
        bool NelCestino() => Note.Any(n => n == "Cestino simulato: " + finito.Voce.PercorsoFinale);
        Verifica("Canc, poi Rimuovi con file: va nel Cestino, mai cancellato", await Finche(() => regia.Elenco.Trova(finito.Id) is null) && NelCestino() && !Chiamata("Rimuovi True"));
        var incompleto = Voce(StatoDownload.InPausa);
        elenco.SelectedItem = incompleto;
        Tasto(Key.Delete);
        Verifica("incompleto: la casella non sposta nulla nel Cestino", await Finche(() => regia.Elenco.Trova(incompleto.Id) is null) && Note.Count(n => n.StartsWith("Cestino simulato")) == 1);

        // Ricomincia: sempre con conferma
        Dialoghi(1);
        regia.Ricomincia(inCorso);
        await Respira();
        Verifica("Ricomincia annullato: nessun byte buttato", !Chiamata("Ricomincia") && Note.Any(n => n.StartsWith("Dialogo: Ricominciare")));
        Dialoghi(0);
        regia.Ricomincia(inCorso);
        Verifica("Ricomincia confermato", await Finche(() => Chiamata("Ricomincia")));

        // Aggiungi: un file
        regia.ApriAggiungi(["https://releases.example/pub/linux.iso"]);
        var aggiungi = Aperta<FinestraAggiungi>()!;
        await Respira();
        T In<T>(FrameworkElement dove, string nome) where T : class => dove.FindName(nome) as T ?? throw new InvalidOperationException("Manca " + nome);
        Premi(In<Button>(aggiungi, "Interroga"));
        Verifica("Interroga riempie il nome", await Finche(() => In<TextBox>(aggiungi, "Nome").Text == "linux.iso"));
        Verifica("Interroga dice dimensione e ripresa", In<TextBlock>(aggiungi, "RispostaTesto").Text.Contains("5,12") && In<TextBlock>(aggiungi, "RispostaTesto").Text.Contains("riprendere"));
        Verifica("spazio libero", In<TextBlock>(aggiungi, "Spazio").Text.Contains("214"));
        In<ComboBox>(aggiungi, "Connessioni").Text = "300";
        Premi(In<Button>(aggiungi, "Scarica"));
        await Respira();
        Verifica("300 connessioni rifiutate", aggiungi.IsVisible && In<TextBlock>(aggiungi, "Esito").Text.Contains("256"));
        In<ComboBox>(aggiungi, "Connessioni").Text = "64";
        Verifica("nota onesta oltre 32", In<TextBlock>(aggiungi, "NotaConnessioni").Text.Contains("bloccano"));
        In<ComboBox>(aggiungi, "Limite").Text = "2 MB/s";
        In<TextBox>(aggiungi, "Specchi").Text = "https://mirror.example/linux.iso\r\nhttps://releases.example/pub/linux.iso";
        In<PannelloAvanzate>(aggiungi, "Avanzate").Cookie.Text = "a=1";
        Premi(In<Button>(aggiungi, "InPausa"));
        await Finche(() => Aperta<FinestraAggiungi>() is null);
        var r = motore.UltimaRichiesta!;
        Verifica("richiesta completa", r is { Connessioni: 64, LimiteBytesAlSecondo: 2 << 20, AvviaSubito: false, NomeFile: "linux.iso", Cookie: "a=1", Cartella: @"D:\Download" });
        Verifica("mirror senza doppioni del principale", r.Specchi is ["https://mirror.example/linux.iso"]);
        Verifica("il nuovo download viene selezionato", (elenco.SelectedItem as VoceVista)?.Nome == "linux.iso");

        // Aggiungi: piu' righe
        regia.ApriAggiungi(["https://a.example/uno.zip", "https://b.example/due.zip"]);
        aggiungi = Aperta<FinestraAggiungi>()!;
        await Respira();
        Verifica("file diversi: proposta giusta", In<RadioButton>(aggiungi, "FileDiversi").IsChecked == true && !In<TextBox>(aggiungi, "Nome").IsEnabled && !In<TextBox>(aggiungi, "Specchi").IsEnabled);
        var prima = regia.Elenco.Voci.Count;
        Premi(In<Button>(aggiungi, "Scarica"));
        Verifica("due righe, due download", await Finche(() => regia.Elenco.Voci.Count == prima + 2));
        regia.ApriAggiungi(["https://a.example/x.iso", "https://b.example/x.iso", "https://c.example/diverso/x.iso"]);
        aggiungi = Aperta<FinestraAggiungi>()!;
        await Respira();
        Verifica("stesso file su piu' siti: proposta giusta", In<RadioButton>(aggiungi, "StessoFile").IsChecked == true);
        Premi(In<Button>(aggiungi, "Interroga"));
        Verifica("Interroga segnala il mirror diverso", await Finche(() => In<TextBlock>(aggiungi, "RispostaTesto").Text.Contains("c.example")));
        prima = regia.Elenco.Voci.Count;
        Premi(In<Button>(aggiungi, "Scarica"));
        Verifica("tre righe, un download con due mirror", await Finche(() => regia.Elenco.Voci.Count == prima + 1) && motore.UltimaRichiesta!.Specchi?.Count == 2);
        regia.ApriAggiungi(["https://a.example/rifiutato.zip", "https://a.example/buono.zip"]);
        aggiungi = Aperta<FinestraAggiungi>()!;
        await Respira();
        Premi(In<Button>(aggiungi, "Scarica"));
        await Finche(() => In<TextBlock>(aggiungi, "Esito").IsVisible);
        Verifica("errore parziale: resta solo il link non accettato", In<TextBox>(aggiungi, "Indirizzo").Text == "https://a.example/rifiutato.zip" && !In<TextBlock>(aggiungi, "Esito").Text.Contains("Parameter"));
        aggiungi.Close();

        // Download dal browser
        var dalBrowser = new DownloadDalBrowser("Chrome", new RichiestaDownload { Url = "https://cdn.example/f.bin?s=1", Cookie = "segreto=1", NomeFile = "f.bin", DimensioneNota = 9_000_000 });
        var orologio = Stopwatch.StartNew();
        Verifica("risposta immediata al browser", await ponte.RiceviDownload!(dalBrowser) && orologio.ElapsedMilliseconds < 50, $"{orologio.ElapsedMilliseconds} ms");
        Verifica("indirizzo non http rifiutato: ci pensa il browser", !await ponte.RiceviDownload!(dalBrowser with { Richiesta = new() { Url = "ftp://x" } }));
        await ponte.RiceviDownload!(dalBrowser with { Richiesta = dalBrowser.Richiesta with { Url = "https://cdn.example/g.bin", NomeFile = "g.bin" } });
        await Finche(() => Aperta<FinestraAggiungi>() is not null);
        await Respira();
        Uguale("una sola finestra di conferma per volta", 1, Application.Current.Windows.OfType<FinestraAggiungi>().Count());
        aggiungi = Aperta<FinestraAggiungi>()!;
        Verifica("cookie del browser mai mostrati", !Discendenti<TextBox>(aggiungi).Any(t => t.Text.Contains("segreto")) && In<PannelloAvanzate>(aggiungi, "Avanzate").Cookie.Text == "");
        Premi(In<Button>(aggiungi, "Scarica"));
        await Finche(() => motore.UltimaRichiesta?.NomeFile == "f.bin");
        Uguale("cookie del browser passati al motore", "segreto=1", motore.UltimaRichiesta?.Cookie);
        await Finche(() => Aperta<FinestraAggiungi>()?.DalBrowser?.Richiesta.NomeFile == "g.bin");
        Aperta<FinestraAggiungi>()!.Close();
        await Respira();
        Verifica("annullato: avviso", Note.Any(n => n == "Avviso: Download annullato"));
        UltimaAzione!();
        Uguale("annullato: Copia link", "https://cdn.example/g.bin", AppuntiFinti);
        await motore.SalvaImpostazioniAsync(motore.Impostazioni with { ChiediConfermaDalBrowser = false });
        await ponte.RiceviDownload!(dalBrowser with { Richiesta = dalBrowser.Richiesta with { Url = "https://cdn.example/h.bin", NomeFile = "h.bin" } });
        Verifica("senza conferma parte subito", await Finche(() => regia.Elenco.Voci.Any(v => v.Nome == "h.bin")) && Aperta<FinestraAggiungi>() is null);

        // Rinnovo
        var scaduto = Voce(StatoDownload.LinkScaduto);
        regia.ApriRinnovo(scaduto);
        var rinnovo = Aperta<FinestraRinnovo>()!;
        await Respira();
        Premi(In<Button>(rinnovo, "ApriPagina"));
        Verifica("apre la pagina di origine", Note.Any(n => n.Contains("musica.example")) && rinnovo.InAttesa);
        prima = regia.Elenco.Voci.Count;
        await ponte.RiceviDownload!(new("Chrome", new() { Url = "https://altro.example/estraneo.zip" }));
        await Finche(() => regia.Elenco.Voci.Count == prima + 1);
        Verifica("file estraneo: download a parte e attesa che continua", regia.Elenco.Voci.Count == prima + 1 && rinnovo.InAttesa && In<TextBlock>(rinnovo, "AttesaTesto").Text.Contains("estraneo.zip"));
        async Task Incolla(string link) { In<TextBox>(rinnovo, "LinkNuovo").Text = link; Premi(In<Button>(rinnovo, "UsaLink")); await Finche(() => In<Button>(rinnovo, "UsaLink").IsEnabled); await Respira(); }
        await Incolla("https://cdn.example/diverso");
        Verifica("file diverso spiegato", In<TextBlock>(rinnovo, "EsitoTitolo").Text.Contains("diverso") && In<Button>(rinnovo, "ComeNuovo").IsVisible && !In<Button>(rinnovo, "Forza").IsVisible);
        await Incolla("https://cdn.example/assente");
        Verifica("link che non funziona spiegato", In<TextBlock>(rinnovo, "EsitoTitolo").Text.Contains("non funziona") && !In<WrapPanel>(rinnovo, "Azioni").IsVisible);
        await Incolla("https://cdn.example/muto");
        Verifica("non verificabile: serve una scelta", In<Button>(rinnovo, "Forza").IsVisible && In<Button>(rinnovo, "Ricomincia").IsVisible && scaduto.Stato == StatoDownload.LinkScaduto);
        await ponte.RiceviDownload!(new("Chrome", new() { Url = "https://cdn.example/nuovo?firma=2", NomeFile = "concerto-2024-master (1).flac", Cookie = "k=1" }));
        Verifica("dal browser: link giusto riconosciuto e ripreso", await Finche(() => scaduto.Stato == StatoDownload.InCorso) && await Finche(() => Aperta<FinestraRinnovo>() is null));
        Verifica("nessuna voce doppia dal rinnovo", regia.Elenco.Voci.Count == prima + 1 && motore.UltimaRichiesta?.Cookie == "k=1");

        // Fonti
        var iso = regia.Elenco.Voci.First(v => v.Nome.StartsWith("linux-desktop"));
        elenco.SelectedItem = iso;
        var dettagli = In<PannelloDettagli>(finestra, "Dettagli");
        await Respira(300);
        var fonti = In<ListView>(dettagli, "Fonti");
        Uguale("tre fonti nel pannello", 3, fonti.Items.Count);
        fonti.SelectedIndex = 0;
        Verifica("la fonte principale non si rimuove", !In<Button>(dettagli, "RimuoviFonte").IsEnabled);
        fonti.SelectedIndex = 2;
        var scelta = fonti.SelectedItem;
        await Respira(700);
        Verifica("la fonte scelta resta scelta durante gli aggiornamenti", ReferenceEquals(scelta, fonti.SelectedItem));
        Premi(In<Button>(dettagli, "RimuoviFonte"));
        Verifica("mirror rimosso", await Finche(() => fonti.Items.Count == 2));
        var specchi = new FinestraSpecchi(regia, iso.Voce);
        specchi.Show();
        In<TextBox>(specchi, "Indirizzi").Text = "https://buono.example/x.iso\r\nhttps://diverso.example/x.iso";
        Premi(In<Button>(specchi, "Aggiungi"));
        await Finche(() => In<TextBlock>(specchi, "Esito").Text.Contains("diverso.example"));
        Verifica("mirror a download in corso, con esito per ognuno", await Finche(() => fonti.Items.Count == 4) && In<TextBox>(specchi, "Indirizzi").Text == "https://diverso.example/x.iso");
        specchi.Close();

        // Collegamento del browser
        var domanda = ponte.ChiediCollegamento!("Chrome", "482913", CancellationToken.None);
        await Finche(() => Aperta<FinestraCollegamento>() is not null);
        var collega = Aperta<FinestraCollegamento>()!;
        Verifica("codice a 6 cifre e Rifiuta predefinito", In<TextBlock>(collega, "Codice").Text == "482 913" && In<Button>(collega, "Rifiuta") is { IsDefault: true, IsCancel: true } && !In<Button>(collega, "Collega").IsDefault);
        Premi(In<Button>(collega, "Collega"));
        Verifica("Collega", await domanda);
        domanda = ponte.ChiediCollegamento!("Chrome", "482913", CancellationToken.None);
        await Finche(() => Aperta<FinestraCollegamento>() is not null);
        Aperta<FinestraCollegamento>()!.Close();
        Verifica("chiudere la finestra equivale a rifiutare", !await domanda);
        using (var scade = new CancellationTokenSource())
        {
            domanda = ponte.ChiediCollegamento!("Chrome", "111222", scade.Token);
            await Finche(() => Aperta<FinestraCollegamento>() is not null);
            scade.Cancel();
            Verifica("scaduto il tempo si chiude da sola e rifiuta", !await domanda && await Finche(() => Aperta<FinestraCollegamento>() is null));
        }

        // Importa e impostazioni
        var importa = new FinestraImporta(regia, null);
        importa.Show();
        In<TextBox>(importa, "Parziale").Text = @"D:\non-esiste.zip.part";
        await Respira();
        Verifica("importa: nome proposto, file mancante segnalato", In<TextBox>(importa, "Nome").Text == "non-esiste.zip" && !In<Button>(importa, "Importa").IsEnabled);
        importa.Close();
        var impostazioni = new FinestraImpostazioni(regia);
        impostazioni.Show();
        await Respira();
        In<ComboBox>(impostazioni, "Contemporanei").Text = "5";
        In<CheckBox>(impostazioni, "CercaSpecchi").IsChecked = false;
        In<RadioButton>(impostazioni, "TemaScuro").IsChecked = true;
        var disegnoPrima = RenderOptions.ProcessRenderMode;
        In<CheckBox>(impostazioni, "SchedaGrafica").IsChecked = true;
        Premi(In<Button>(impostazioni, "Salva"));
        await Finche(() => motore.Impostazioni.Tema == "Scuro");
        Verifica("impostazioni salvate", motore.Impostazioni is { DownloadContemporanei: 5, CercaSpecchi: false, Tema: "Scuro", CartellaPredefinita: "" } && Tema.Scuro);
        Verifica("scheda grafica: spenta all'inizio, accesa subito se richiesta", disegnoPrima == System.Windows.Interop.RenderMode.SoftwareOnly && motore.Impostazioni.UsaSchedaGrafica && RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.Default);
        await regia.SalvaImpostazioniAsync(motore.Impostazioni with { UsaSchedaGrafica = false });
        Verifica("scheda grafica: si spegne", RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly);
        Verifica("avvio con Windows non toccato", !Sistema.AvvioConWindows());

        // Nome in codice mai mostrato
        var testi = Application.Current.Windows.OfType<Window>().SelectMany(w => Discendenti<TextBlock>(w).Select(t => t.Text).Append(w.Title));
        Verifica("il nome in codice non compare", !testi.Any(t => t.Contains("Saetta", StringComparison.OrdinalIgnoreCase)));

        // Chiusura
        await motore.SalvaImpostazioniAsync(motore.Impostazioni with { ChiediConfermaDalBrowser = true });
        finestra.Close();
        await Respira();
        Verifica("chiudere distrugge la finestra e lo dice la prima volta", regia.Finestra is null && !finestra.IsVisible && !uscita && Note.Any(n => n.StartsWith("Avviso: ") && n.Contains("ancora attivo")));
        RichiestaDownload Sospeso(string nome) => dalBrowser.Richiesta with { Url = "https://cdn.example/" + nome, NomeFile = nome };
        await ponte.RiceviDownload!(new("Chrome", Sospeso("aperto.bin")));
        await ponte.RiceviDownload!(new("Chrome", Sospeso("in-coda.bin")));
        await Finche(() => Aperta<FinestraAggiungi>() is not null);
        // Accettato un istante prima di uscire: l'interfaccia non l'ha ancora visto.
        await ponte.RiceviDownload!(new("Chrome", Sospeso("ultimo.bin")));
        regia.ChiudiPerSpegnimento();
        var salvati = motore.Elenco().Where(v => v.Stato == StatoDownload.InPausa).Select(v => v.NomeFile).ToList();
        Verifica("uscita: nessun download ceduto dal browser va perso", new[] { "aperto.bin", "in-coda.bin", "ultimo.bin" }.All(salvati.Contains), string.Join(", ", salvati));
        Verifica("dopo l'uscita il browser continua da solo", !await ponte.RiceviDownload!(new("Chrome", Sospeso("tardi.bin"))));
        Verifica("uscita: il motore viene chiuso", uscita && Chiamata("Dispose"));
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != finestra).ToList()) w.Close();
        finestra.ChiudiDavvero();
        regia.Elenco.Dispose();
        RispondiAlDialogo = null;
    }

    // Fuori dal metodo async: le sue variabili terrebbero viva la finestra che si vuole veder sparire.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UsaEChiudi(Regia regia)
    {
        var f = regia.Finestra!;
        var elenco = (ListView)f.FindName("Elenco");
        elenco.SelectedItem = elenco.Items[0];
        Tema.Applica(Tema.Scuro ? "Chiaro" : "Scuro");
        f.Close();
        return new WeakReference(f);
    }

    private static async Task ProveFinestra()
    {
        var motore = new MotoreFinto();
        var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => { });
        await regia.AvviaAsync(ridotto: true, mostraIcona: false);
        Verifica("avvio ridotto: nessuna finestra creata", regia.Finestra is null);
        T In<T>(string nome) where T : class => regia.Finestra!.FindName(nome) as T ?? throw new InvalidOperationException("Manca " + nome);

        var scelto = regia.Elenco.Voci.First(v => v.Finito);
        regia.Seleziona(scelto.Id);
        regia.MostraFinestra();
        await Respira(200);
        Verifica("scelto a finestra chiusa: si trova gia' selezionato", ReferenceEquals(In<ListView>("Elenco").SelectedItem, scelto));

        In<RadioButton>("FiltroCompletati").IsChecked = true;
        var due = regia.Elenco.Vista.Cast<VoceVista>().Take(2).ToList();
        In<ListView>("Elenco").SelectedItems.Clear();
        foreach (var v in due) In<ListView>("Elenco").SelectedItems.Add(v);
        var colonne = (GridView)In<ListView>("Elenco").View;
        colonne.Columns[0].Width = 287;
        colonne.Columns[2].Width = 133;
        regia.Finestra!.Close();
        await Respira();
        Verifica("chiusa: la finestra non esiste piu'", regia.Finestra is null && !Application.Current.Windows.OfType<FinestraPrincipale>().Any());
        var orologio = Stopwatch.StartNew();
        regia.MostraFinestra();
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var durata = orologio.ElapsedMilliseconds;
        Verifica("riaprire richiede meno di mezzo secondo", durata < 500, $"{durata} ms");
        colonne = (GridView)In<ListView>("Elenco").View;
        Verifica("riaperta: filtro ritrovato", In<RadioButton>("FiltroCompletati").IsChecked == true && regia.Elenco.Filtro == Filtro.Completati && In<ListView>("Elenco").Items.Count == regia.Elenco.Quanti(Filtro.Completati));
        Verifica("riaperta: selezione ritrovata", In<ListView>("Elenco").SelectedItems.Cast<VoceVista>().ToHashSet().SetEquals(due));
        Verifica("riaperta: colonne ritrovate", colonne.Columns[0].Width == 287 && colonne.Columns[2].Width == 133, $"{colonne.Columns[0].Width:0} e {colonne.Columns[2].Width:0}");

        // Un rinnovo in attesa del browser e un'importazione non devono morire con la finestra principale.
        In<RadioButton>("FiltroTutti").IsChecked = true;
        var scaduto = regia.Elenco.Voci.First(v => v.Stato == StatoDownload.LinkScaduto);
        regia.ApriRinnovo(scaduto);
        var rinnovo = Aperta<FinestraRinnovo>()!;
        await Respira();
        Verifica("rinnovo legato alla finestra", ReferenceEquals(rinnovo.Owner, regia.Finestra));
        Premi((Button)rinnovo.FindName("ApriPagina"));
        regia.Finestra!.Close();
        await Respira();
        Verifica("chiusa la principale, il rinnovo aspetta ancora", regia.Finestra is null && rinnovo is { IsVisible: true, InAttesa: true, Owner: null });
        regia.MostraFinestra();
        await Respira();
        Verifica("riaperta: il rinnovo torna davanti alla sua finestra", ReferenceEquals(rinnovo.Owner, regia.Finestra));
        rinnovo.Close();

        // Stato cambiato a finestra chiusa: chi riapre vede la situazione attuale.
        regia.Finestra!.Close();
        var fermo = regia.Elenco.Voci.First(v => v.Stato == StatoDownload.InPausa);
        await motore.AvviaAsync(fermo.Id);
        regia.MostraFinestra();
        Verifica("riaperta: stati aggiornati", fermo.Stato != StatoDownload.InPausa);

        var chiuse = new List<WeakReference>();
        for (var i = 0; i < 10; i++)
        {
            regia.MostraFinestra();
            await Respira(120);
            chiuse.Add(UsaEChiudi(regia));
            await Respira();
        }
        int Vive() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return chiuse.Count(w => w.IsAlive); }
        await Finche(() => Vive() == 0, 6000);
        Uguale("10 aperture e chiusure: nessuna finestra resta in memoria", 0, Vive());

        var avvisato = 0;
        using (var orecchio = new OrecchioAppunti(() => avvisato++))
        {
            PostMessage(orecchio.Handle, Appunti.MessaggioAppunti, IntPtr.Zero, IntPtr.Zero);
            await Finche(() => avvisato > 0);
        }
        Verifica("appunti sorvegliati senza la finestra", avvisato > 0);
        regia.Elenco.Dispose();
        await motore.DisposeAsync();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr finestra, int messaggio, IntPtr w, IntPtr l);

    private static async Task ProveCambioLingua()
    {
        var motore = new MotoreFinto();
        var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => { });
        await regia.AvviaAsync(ridotto: false, mostraIcona: false);
        T In<T>(Window dove, string nome) where T : class => dove.FindName(nome) as T ?? throw new InvalidOperationException("Manca " + nome);
        // Le impostazioni sono una finestra modale: si compila e si chiude da un altro turno del dispatcher.
        async Task Scegli(int lingua, Action<FinestraImpostazioni>? altro = null)
        {
            _ = Application.Current.Dispatcher.BeginInvoke(regia.ApriImpostazioni);
            await Finche(() => Aperta<FinestraImpostazioni>() is { IsLoaded: true });
            var f = Aperta<FinestraImpostazioni>()!;
            In<ComboBox>(f, "ScegliLingua").SelectedIndex = lingua;
            altro?.Invoke(f);
            Premi(In<Button>(f, "Salva"));
            await Finche(() => Aperta<FinestraImpostazioni>() is null);
            await Respira(150);
        }

        var elenco = In<ListView>(regia.Finestra!, "Elenco");
        var scelta = regia.Elenco.Voci.First(v => v.Stato == StatoDownload.InAttesa);
        elenco.SelectedItem = scelta;
        regia.ApriRinnovo(regia.Elenco.Voci.First(v => v.Stato == StatoDownload.LinkScaduto));
        var prima = regia.Finestra;
        await Scegli(2);
        Verifica("lingua: la finestra rinasce in inglese", !ReferenceEquals(prima, regia.Finestra) && Equals(In<Button>(regia.Finestra!, "Aggiungi").Content, "_Add") && Application.Current.Windows.OfType<FinestraPrincipale>().Count() == 1);
        Verifica("lingua: la selezione resta", ReferenceEquals(In<ListView>(regia.Finestra!, "Elenco").SelectedItem, scelta));
        Uguale("lingua: stati gia' in elenco tradotti", "Waiting", scelta.StatoTesto);
        Uguale("lingua: messaggi gia' in elenco tradotti", "The server is not responding. Retrying in 20 s.", scelta.Sotto);
        Verifica("lingua: le altre finestre restano aperte", Aperta<FinestraRinnovo>() is { Owner: not null });
        Uguale("lingua: scelta ricordata", "English", regia.StatoInterfaccia.Lingua);
        Aperta<FinestraRinnovo>()!.Close();
        regia.ApriInformazioni();
        Verifica("lingua: le finestre nuove nascono in inglese", Aperta<FinestraInformazioni>()!.Title.StartsWith("About "));
        Aperta<FinestraInformazioni>()!.Close();

        prima = regia.Finestra;
        await Scegli(2, f =>
        {
            Verifica("energia: tutte accese all'inizio", new[] { "TieniSveglio", "ABatteria", "InAttesa" }.All(n => In<CheckBox>(f, n).IsChecked == true));
            In<CheckBox>(f, "TieniSveglio").IsChecked = false;
            Verifica("energia: spenta la prima, le altre non si toccano", !In<CheckBox>(f, "ABatteria").IsEnabled && !In<CheckBox>(f, "InAttesa").IsEnabled);
            In<CheckBox>(f, "TieniSveglio").IsChecked = true;
            In<CheckBox>(f, "InAttesa").IsChecked = false;
        });
        Verifica("lingua non cambiata: la finestra resta la stessa", ReferenceEquals(prima, regia.Finestra));
        Verifica("energia: scelte ricordate", regia.StatoInterfaccia is { TieniSveglio: true, SveglioABatteria: true, SveglioInAttesa: false });
        foreach (var batteria in new[] { true, false })
        {
            var f = new FinestraImpostazioni(regia, batteria);
            f.Show();
            Verifica($"energia: PC {(batteria ? "con" : "senza")} batteria", In<CheckBox>(f, "ABatteria").IsEnabled == batteria && In<CheckBox>(f, "InAttesa").IsEnabled && In<TextBlock>(f, "NotaBatteria").Text.Contains("no battery") != batteria);
            f.Close();
        }
        await Scegli(1);
        Verifica("lingua: si torna in italiano", Equals(In<Button>(regia.Finestra!, "Aggiungi").Content, "A_ggiungi") && scelta.StatoTesto == "In attesa");
        regia.Finestra!.ChiudiDavvero();
        regia.Elenco.Dispose();
        await motore.DisposeAsync();
    }

    private static async Task ProveRidotta()
    {
        var motore = new MotoreFinto();
        var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => { });
        await regia.AvviaAsync(ridotto: false, mostraIcona: false);
        var f = regia.Finestra!;
        var velocita = (TextBlock)f.FindName("Velocita");
        await Respira(400);
        f.WindowState = WindowState.Minimized;
        await Respira(100);
        var passaggi = 0;
        void Conta() => passaggi++;
        regia.Elenco.Aggiornato += Conta;
        Verifica("ridotta a icona: l'elenco rallenta", !regia.Elenco.InVista);
        var ferma = velocita.Text;
        await Respira(2600);
        Verifica("ridotta a icona: circa un passaggio al secondo", passaggi is >= 1 and <= 4, $"{passaggi} in 2,6 s");
        Uguale("ridotta a icona: la finestra non si riscrive", ferma, velocita.Text);
        Verifica("ridotta a icona: l'icona nella barra va avanti", f.TaskbarItemInfo is { ProgressState: TaskbarItemProgressState.Normal, ProgressValue: > 0 });
        var fermo = regia.Elenco.Voci.First(v => v.Stato == StatoDownload.InPausa);
        await motore.AvviaAsync(fermo.Id);
        velocita.Text = "";
        RipristinaSenzaAttivare(f);
        await Finche(() => f.WindowState == WindowState.Normal);
        Verifica("ripristinata: aggiornata subito", regia.Elenco.InVista && fermo.Stato == StatoDownload.InCorso && velocita.Text.Length > 0);

        // L'icona diventa rossa solo se qualcosa si ferma mentre la finestra non e' davanti, e torna normale appena la si guarda.
        Verifica("barra: gli errori di ieri non la colorano", !regia.ServeUtente);
        // Windows puo' attivare la finestra di prova, e allora l'utente la sta gia' guardando: a icona non succede.
        f.WindowState = WindowState.Minimized;
        await Finche(() => !f.IsActive);
        await motore.Forza(fermo.Id, StatoDownload.LinkScaduto);
        await Finche(() => regia.ServeUtente);
        Verifica("barra: rossa se un download aspetta l'utente", f.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.Error);
        regia.Visto();
        f.Riepiloga();
        Verifica("barra: normale dopo aver guardato", f.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.Normal);
        regia.Elenco.Aggiornato -= Conta;
        f.ChiudiDavvero();
        regia.Elenco.Dispose();
        await motore.DisposeAsync();

        static VoceVista Voce(StatoDownload stato, long scaricati, long? dimensione) =>
            new(new VoceDownload { Id = Guid.NewGuid(), Url = "https://a.example/x", NomeFile = "x", Cartella = "D:\\", Dimensione = dimensione, Scaricati = scaricati, Stato = stato });
        Uguale("barra: niente al lavoro", (TaskbarItemProgressState.None, 0.0), FinestraPrincipale.Avanzamento([Voce(StatoDownload.InPausa, 5, 10), Voce(StatoDownload.Completato, 10, 10)], false));
        Uguale("barra: somma dei download al lavoro", (TaskbarItemProgressState.Normal, 0.25), FinestraPrincipale.Avanzamento([Voce(StatoDownload.InCorso, 100, 200), Voce(StatoDownload.InCoda, 0, 200), Voce(StatoDownload.InPausa, 90, 100), Voce(StatoDownload.InCorso, 50, null)], false));
        Uguale("barra: dimensione sconosciuta", (TaskbarItemProgressState.Indeterminate, 0.0), FinestraPrincipale.Avanzamento([Voce(StatoDownload.InCorso, 100, null)], false));
        Uguale("barra: serve l'utente, niente al lavoro", (TaskbarItemProgressState.Error, 1.0), FinestraPrincipale.Avanzamento([Voce(StatoDownload.LinkScaduto, 5, 10)], true));
        Uguale("barra: serve l'utente, altri al lavoro", (TaskbarItemProgressState.Error, 0.5), FinestraPrincipale.Avanzamento([Voce(StatoDownload.LinkScaduto, 5, 10), Voce(StatoDownload.InCorso, 5, 10)], true));
    }

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int che, IntPtr dentro, int quantoDentro, out uint fuori, int quantoFuori);

    private static async Task ProveVeglia()
    {
        var poco = TimeSpan.FromMinutes(9);
        var tanto = TimeSpan.FromMinutes(11);
        foreach (var (nome, atteso, scelte, alLavoro, batteria, senzaDati) in new (string, bool, Veglia.Scelte, bool, bool, TimeSpan)[]
        {
            ("tutto acceso, a batteria, attesa lunga", true, new(true, true, true), true, true, tanto),
            ("nessun download al lavoro", false, new(true, true, true), false, false, poco),
            ("opzione spenta", false, new(false, true, true), true, false, poco),
            ("senza batteria nelle scelte, a corrente", true, new(true, false, true), true, false, tanto),
            ("senza batteria nelle scelte, a batteria", false, new(true, false, true), true, true, poco),
            ("senza attese, pochi minuti", true, new(true, true, false), true, true, poco),
            ("senza attese, dopo dieci minuti", false, new(true, true, false), true, false, tanto),
        }) Uguale($"sveglio: {nome}", atteso, Veglia.Serve(scelte, alLavoro, batteria, senzaDati));

        var (lavora, riceve, aBatteria) = (false, false, false);
        var s = new Veglia.Scelte(true, false, true);
        using (var veglia = new Veglia(Application.Current.Dispatcher, () => (lavora, riceve), () => s, () => aBatteria))
        {
            veglia.Aggiorna();
            Verifica("sveglio: a riposo nessuna richiesta a Windows", !veglia.Sveglio);
            (lavora, riceve) = (true, true);
            veglia.Aggiorna();
            CallNtPowerInformation(16 /* SystemExecutionState */, IntPtr.Zero, 0, out var stato, 4);
            Verifica("sveglio: Windows accetta la richiesta", veglia.Sveglio && (stato & 1) != 0, $"stato {stato:X}");
            aBatteria = true;
            veglia.Aggiorna();
            Verifica("sveglio: staccato l'alimentatore la richiesta si ritira", !veglia.Sveglio);
            s = new(true, true, true);
            veglia.Aggiorna();
            Verifica("sveglio: la scelta nuova vale subito", veglia.Sveglio);
            lavora = riceve = false;
            veglia.Aggiorna();
            Verifica("sveglio: finiti i download la richiesta si ritira", !veglia.Sveglio);
            lavora = true;
            veglia.Aggiorna();
        }
        await Respira();
    }

    /// <summary>Scritti dal motore quando il file e' finito ma puo' non essere buono.</summary>
    public static readonly (string Italiano, string Inglese)[] AvvisiDiFine =
    [
        ("La parte importata da un altro programma è stata controllata solo a campioni: se il file non si apre, scegli Ricomincia.",
            "The part imported from another program was only checked by sampling: if the file does not open, choose “Start over”."),
        ("Il server non ha dichiarato la dimensione: non si può sapere se il file è intero, controllalo.",
            "The server did not state the size: there is no way to know whether the file is whole, please check it."),
    ];

    private static void ProveAvvisi()
    {
        var pannello = new PannelloDettagli();
        bool Visibile(string nome) => ((FrameworkElement)pannello.FindName(nome)).Visibility == Visibility.Visible;
        VoceVista Finita(string? messaggio) => new(new VoceDownload
        {
            Id = Guid.NewGuid(), Url = "https://a.example/x.zip", NomeFile = "x.zip", Cartella = @"D:\Download", Dimensione = 10, Scaricati = 10, Stato = StatoDownload.Completato, Messaggio = messaggio,
        });
        foreach (var (lingua, scegli) in new (string, Func<(string Italiano, string Inglese), string>)[] { ("English", a => a.Inglese), ("Italiano", a => a.Italiano) })
        {
            App.ApplicaLingua(lingua);
            foreach (var avviso in AvvisiDiFine)
            {
                var voce = Finita(avviso.Italiano);
                pannello.Mostra(voce);
                Uguale($"finito con avviso, {lingua}: nei dettagli", scegli(avviso), ((TextBlock)pannello.FindName("Spiegazione")).Text);
                Uguale($"finito con avviso, {lingua}: nell'elenco", scegli(("Finito, ma da controllare: vedi i dettagli.", "Finished, but please check it: see the details.")), voce.Sotto);
                Verifica($"finito con avviso, {lingua}: si puo' ricominciare", Visibile("Riquadro") && Visibile("Ricomincia") && !Visibile("Rinnova"));
            }
        }
        var pulita = Finita(null);
        pannello.Mostra(pulita);
        Verifica("finito senza avvisi: niente riquadro", !Visibile("Riquadro") && !Visibile("Ricomincia") && pulita.Sotto == "a.example");
    }

    private static async Task ProveRiposo()
    {
        var alLavoro = true;
        using var riposo = new Riposo(Application.Current.Dispatcher, () => alLavoro, TimeSpan.FromMilliseconds(150));
        riposo.Ricomincia();
        await Respira(500);
        Uguale("memoria: mai toccata durante un download", 0, riposo.Volte);
        alLavoro = false;
        var finestra = new FinestraLimite("prova", 0);
        finestra.Show();
        riposo.Ricomincia();
        await Respira(500);
        Uguale("memoria: mai toccata con una finestra aperta", 0, riposo.Volte);
        var occupata = Environment.WorkingSet;
        finestra.Close();
        await Finche(() => riposo.PagineRese > 0);
        var rimasta = Environment.WorkingSet;
        Verifica("memoria: a riposo la RAM occupata scende a meno di meta'", rimasta < occupata / 2, $"da {occupata >> 20} a {rimasta >> 20} MB");
        await Respira(500);
        Uguale("memoria: restituita una volta sola per riposo", (1, 1), (riposo.Volte, riposo.PagineRese));
        riposo.Ricomincia();
        alLavoro = true;
        await Respira(500);
        Uguale("memoria: un download ripartito durante l'attesa la annulla", 1, riposo.Volte);
        alLavoro = false;
        riposo.Ricomincia();
        await Finche(() => riposo.Volte > 1);
        Uguale("memoria: restituita di nuovo al riposo seguente", 2, riposo.Volte);

        // Un download che aspetta un server: i tentativi durano un attimo e non avvisano che qualcosa si muove.
        alLavoro = true;
        riposo.Ricomincia();
        await Respira(400);
        alLavoro = false;
        await Finche(() => riposo.Volte > 2);
        alLavoro = true;
        await Respira(400);
        alLavoro = false;
        await Respira(400);
        Uguale("memoria: una volta sola per attesa, non a ogni tentativo", 3, riposo.Volte);
        finestra = new FinestraLimite("prova", 0) { WindowState = WindowState.Minimized };
        finestra.Show();
        riposo.Ricomincia();
        await Finche(() => riposo.Volte > 3);
        Uguale("memoria: restituita anche con la finestra ridotta a icona", 4, riposo.Volte);
        finestra.Close();

        // Alla prima domanda e' fermo, alla seconda, dopo la raccolta, un download e' ripartito.
        var domande = 0;
        using var ripartito = new Riposo(Application.Current.Dispatcher, () => ++domande > 1, TimeSpan.FromMilliseconds(150));
        ripartito.Ricomincia();
        await Finche(() => domande > 1);
        await Respira(200);
        Uguale("memoria: le pagine restano se un download riparte durante la raccolta", (1, 0, 2), (ripartito.Volte, ripartito.PagineRese, domande));
    }

    private static async Task ProveAggiornamenti()
    {
        Uguale("versione con la v", new Version(1, 2, 0), Aggiornamenti.LeggiVersione("v1.2"));
        Uguale("versione senza senso", null, Aggiornamenti.LeggiVersione("ultima"));
        Uguale("novita' come testo semplice", "Novità\n• Una cosa nuova\n<b>resta testo</b>", Aggiornamenti.Pulite("## Novità\r\n- Una cosa **nuova**\r\n<b>resta testo</b>\r\n"));

        var cartella = Path.Combine(Path.GetTempPath(), "aggiornamenti-" + Guid.NewGuid().ToString("N"));
        var programma = File.ReadAllBytes(Environment.ProcessPath!); // Un eseguibile vero, con la versione scritta dentro.
        var questa = Marchio.Versione;
        var rete = new ReteFinta { Programma = programma, Versione = "v" + questa };
        var motore = new MotoreFinto();
        var uscita = false;
        var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => uscita = true)
            { Aggiornamenti = rete.Crea("1.0.0"), CartellaAggiornamenti = cartella };
        await regia.AvviaAsync(ridotto: false, mostraIcona: false);
        async Task<string?> Rifiuto(Action<ReteFinta> guasto)
        {
            var r = new ReteFinta { Programma = programma, Versione = "v" + questa };
            var a = r.Crea("1.0.0");
            guasto(r);
            try { await a.ScaricaAsync((await a.UltimoAsync(default))!, cartella, new Progress<double>(), default); return null; }
            catch (Exception e) { return Errori.Testo(e); }
        }
        bool Vuota() => !Directory.Exists(cartella) || !Directory.EnumerateFileSystemEntries(cartella).Any();
        try
        {
            Verifica("senza aprire «?» nessuna richiesta in rete", rete.Richieste.Count == 0);
            Uguale("firma di un altro rifiutata", true, (await Rifiuto(r => r.Firma = new ReteFinta().Firmato(programma)))?.Contains("firma") == true && Vuota());
            Uguale("file alterato rifiutato", true, (await Rifiuto(r => { r.Firma = r.Firmato(programma); r.Programma = [.. programma, 0]; }))?.Contains("firma") == true && Vuota());
            Uguale("firma illeggibile rifiutata", true, (await Rifiuto(r => r.Firma = [1, 2, 3]))?.Contains("firma") == true && Vuota());
            Uguale("installer vecchio spacciato per nuovo rifiutato", true, (await Rifiuto(r => r.Versione = "v9.0.0"))?.Contains("versione annunciata") == true && Vuota());

            T In<T>(Window dove, string nome) where T : class => dove.FindName(nome) as T ?? throw new InvalidOperationException("Manca " + nome);
            async Task<FinestraInformazioni> Apri()
            {
                Aperta<FinestraInformazioni>()?.Close();
                Premi((Button)regia.Finestra!.FindName("Informazioni"));
                var w = Aperta<FinestraInformazioni>()!;
                await Finche(() => In<TextBlock>(w, "Disponibile").Text is { Length: > 0 } t && !t.StartsWith("Controllo"));
                return w;
            }
            async Task<(string Disponibile, string Esito, bool Aggiorna, bool Riprova)> Dice(Action<ReteFinta> guasto, string installata = "1.0.0")
            {
                var r = new ReteFinta();
                guasto(r);
                regia.Aggiornamenti = r.Crea(installata);
                var w = await Apri();
                return (In<TextBlock>(w, "Disponibile").Text, In<TextBlock>(w, "Esito").Text, In<Button>(w, "Aggiorna").IsVisible, In<Button>(w, "Riprova").IsVisible);
            }
            var d = await Dice(r => r.Versione = "v1.1.0", "1.1.0");
            Verifica("stessa versione: gia' aggiornato", d.Disponibile.Contains("già aggiornato") && !d.Aggiorna, d.Disponibile);
            d = await Dice(r => r.Versione = "v1.0.9", "1.1.0");
            Verifica("versione piu' vecchia mai proposta", !d.Aggiorna);
            d = await Dice(r => r.SenzaFile = true);
            Verifica("senza installer rimanda alla pagina", !d.Aggiorna && d.Esito.Contains("pagina del progetto"));
            d = await Dice(r => r.Stato = System.Net.HttpStatusCode.NotFound);
            Verifica("nulla di pubblicato", d is { Aggiorna: false, Riprova: false } && d.Disponibile.Contains("Nessuna"));
            d = await Dice(r => r.Stato = System.Net.HttpStatusCode.Forbidden);
            Verifica("troppe richieste spiegato", d.Riprova && d.Esito.Contains("troppe"));
            d = await Dice(r => r.Irraggiungibile = true);
            Verifica("senza rete: spiegato in italiano", d.Riprova && d.Esito.Contains("raggiungere GitHub"));
            foreach (var corpo in new[] { "non json", "[]", "{}", "{\"tag_name\":7,\"assets\":[]}" })
            {
                d = await Dice(r => r.Corpo = corpo);
                Verifica($"risposta strana «{corpo}»", d.Riprova && d.Esito.Contains("non capisco"), d.Esito);
            }
            regia.Aggiornamenti = null;
            var finestra = await Apri();
            Verifica("versione installata mostrata", In<TextBlock>(finestra, "Installata").Text == questa && In<TextBlock>(finestra, "Disponibile").Text.Contains("non è ancora"));

            regia.Aggiornamenti = rete.Crea("1.0.0");
            finestra = await Apri();
            Verifica("versione nuova proposta con le novita'", In<Button>(finestra, "Aggiorna").IsVisible && In<TextBlock>(finestra, "Novita").Text.Contains("• Ripresa più rapida"));
            Verifica("a GitHub non arriva nulla del PC", rete.Richieste.All(r => r.Headers.All(h => h.Key == "User-Agent") && r.Headers.UserAgent.ToString() == "Downloader" && r.RequestUri!.Query == ""));
            Premi(In<Button>(finestra, "Aggiorna"));
            await Finche(() => uscita);
            var installer = Directory.EnumerateFiles(cartella).Single();
            Verifica("aggiornamento valido: avvia l'installer ed esce", uscita && Note.Any(n => n == "Lancio simulato: " + installer) && File.ReadAllBytes(installer).SequenceEqual(programma));
            Aggiornamenti.Pulisci(cartella);
            Verifica("installer usato tolto", Vuota());
        }
        finally
        {
            if (Directory.Exists(cartella)) Directory.Delete(cartella, true);
        }
        Verifica("prima di aggiornare il motore viene chiuso", await Finche(() => motore.Chiamate.Any(c => c.StartsWith("Dispose"))));
    }

    private static async Task ProveFluidita()
    {
        const int quanti = 200, secondi = 6;
        var motore = new MotoreFinto(quanti);
        var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => { });
        var eventi = 0;
        motore.Cambiato += _ => Interlocked.Increment(ref eventi);
        await regia.AvviaAsync(ridotto: false, mostraIcona: false);
        var elenco = (ListView)regia.Finestra!.FindName("Elenco");
        elenco.SelectedIndex = 0;
        await Respira(800);

        var ricostruzioni = 0;
        ((System.Collections.Specialized.INotifyCollectionChanged)regia.Elenco.Vista).CollectionChanged += (_, _) => ricostruzioni++;
        var occupato = TimeSpan.Zero;
        var piuLungo = TimeSpan.Zero;
        var inizio = 0L;
        var profondita = 0;
        var ganci = Application.Current.Dispatcher.Hooks;
        DispatcherHookEventHandler parte = (_, _) => { if (profondita++ == 0) inizio = Stopwatch.GetTimestamp(); };
        DispatcherHookEventHandler finisce = (_, _) =>
        {
            if (profondita == 0 || --profondita > 0) return;
            var durata = Stopwatch.GetElapsedTime(inizio);
            occupato += durata;
            if (durata > piuLungo) piuLungo = durata;
        };
        ganci.OperationStarted += parte;
        ganci.OperationCompleted += finisce;
        eventi = 0;
        var testoPrima = regia.Elenco.Voci[0].Voce.Scaricati;
        var orologio = Stopwatch.StartNew();
        await Task.Delay(secondi * 1000);
        var passati = orologio.Elapsed;
        ganci.OperationStarted -= parte;
        ganci.OperationCompleted -= finisce;

        var contenitori = Enumerable.Range(0, elenco.Items.Count).Count(i => elenco.ItemContainerGenerator.ContainerFromIndex(i) is not null);
        var quota = occupato / passati;
        Verifica($"{quanti} voci: gli eventi arrivano davvero", eventi / passati.TotalSeconds > quanti * 3, $"{eventi / passati.TotalSeconds:0} al secondo");
        Verifica("le voci si aggiornano", regia.Elenco.Voci[0].Voce.Scaricati > testoPrima);
        Verifica("l'elenco non viene mai ricostruito", ricostruzioni == 0, $"{ricostruzioni} modifiche alla raccolta");
        Verifica("elenco virtualizzato", contenitori is > 3 and < 40, $"{contenitori} righe create su {quanti}");
        Verifica("thread dell'interfaccia quasi libero", quota < 0.25, $"occupato {quota:P1}, passaggio piu' lungo {piuLungo.TotalMilliseconds:0} ms");
        Verifica("nessun blocco percepibile", piuLungo.TotalMilliseconds < 100);
        regia.Finestra!.ChiudiDavvero();
        regia.Elenco.Dispose();
        await motore.DisposeAsync();
    }
}
#endif
