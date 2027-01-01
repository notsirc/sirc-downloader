using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Dettagli del download scelto: mappa del file, dati essenziali e fonti.</summary>
public partial class PannelloDettagli : UserControl
{
    private readonly ObservableCollection<FonteVista> _fonti = [];
    private VoceVista? _voce;

    public PannelloDettagli()
    {
        InitializeComponent();
        Fonti.ItemsSource = _fonti;
        SizeChanged += (_, e) => { if (e.HeightChanged) AggiornaLegenda(); };
    }

    /// <summary>In poco spazio, o con un avviso aperto, la legenda cede il posto a fonti e dati.</summary>
    private void AggiornaLegenda() =>
        Legenda.Visibility = ActualHeight >= (Riquadro.Visibility == Visibility.Visible ? 340 : 280) && _voce is { Finito: false }
            ? Visibility.Visible : Visibility.Collapsed;

    public Regia? Regia { get; set; }

    public void Mostra(VoceVista? voce)
    {
        if (voce?.Id != _voce?.Id) _fonti.Clear();
        _voce = voce;
        Aggiorna();
    }

    /// <summary>Chiamato dopo ogni passaggio dell'elenco: riscrive solo cio' che e' cambiato.</summary>
    public void Aggiorna()
    {
        Vuoto.Visibility = _voce is null ? Visibility.Visible : Visibility.Collapsed;
        Pieno.Visibility = _voce is null ? Visibility.Collapsed : Visibility.Visible;
        if (_voce is not { Voce: var v }) { Mappa.Voce = null; return; }

        Nome.Text = v.NomeFile;
        Nome.ToolTip = v.NomeFile;
        Mappa.Voce = v;
        var finito = v.Stato == StatoDownload.Completato;

        Scaricati.Text = finito ? Formato.Dimensione(v.Dimensione ?? v.Scaricati)
            : v.Dimensione is null ? T($"{Formato.Dimensione(v.Scaricati)}, totale sconosciuto")
            : T($"{Formato.Dimensione(v.Scaricati)} di {Formato.Dimensione(v.Dimensione)}, {Formato.Percentuale(v)}");
        Connessioni.Text = finito ? T("Nessuna, download finito")
            : v.ConnessioniAttive > 0 ? T($"{v.ConnessioniAttive} al lavoro su {v.ConnessioniRichieste}")
            : T($"Nessuna al lavoro, {v.ConnessioniRichieste} previste");
        Ripresa.Text = v.Riprendibile switch
        {
            true => T("Possibile da dove si è fermato"),
            false => T("Il server non la permette"),
            _ => T("Lo saprò dalla prima risposta"),
        };
        Limite.Text = Formato.Limite(v.LimiteBytesAlSecondo);
        Percorso.Text = v.Cartella;
        Percorso.ToolTip = v.PercorsoFinale;

        Rinnova.Visibility = finito ? Visibility.Collapsed : Visibility.Visible;
        Rinnova.SetResourceReference(StyleProperty, v.Stato == StatoDownload.LinkScaduto ? "PulsantePiccoloPrimario" : "PulsantePiccolo");
        AggiungiFonte.IsEnabled = !finito;

        var spiegazione = Spiega(v);
        // Finito ma con un avviso: se il file non va bene si riscarica da qui.
        Ricomincia.Visibility = v.Stato is StatoDownload.FileCambiato or StatoDownload.Errore || finito && spiegazione.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Riquadro.Visibility = spiegazione.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Spiegazione.Text = spiegazione;
        AggiornaLegenda();

        FonteVista.Allinea(_fonti, v);
        SuFonteScelta(null, null);
    }

    /// <summary>Che cosa e' successo e che cosa puo' fare l'utente, per gli stati che aspettano una sua scelta e per i file finiti ma da controllare.</summary>
    private static string Spiega(VoceDownload v)
    {
        var messaggio = string.IsNullOrWhiteSpace(v.Messaggio) ? null : Messaggio(v.Messaggio);
        if (v.Stato == StatoDownload.Completato) return messaggio ?? "";
        var (prima, poi) = v.Stato switch
        {
            StatoDownload.LinkScaduto => (T("Il sito non accetta più questo indirizzo."), T("Premi «Rinnova link» per continuare da dove eri, oppure aggiungi un mirror.")),
            StatoDownload.FileCambiato => (T("Il file sul server non è più quello iniziato, forse è uscita una versione nuova."), T("«Rinnova link» cerca il file originale a un altro indirizzo; «Ricomincia» scarica la versione nuova da zero.")),
            StatoDownload.Errore => (messaggio ?? T("Qualcosa non ha funzionato."), T("Premi «Avvia» per riprovare.")),
            StatoDownload.InAttesa => (messaggio ?? T("Il server non risponde."), T("Riprovo da solo, non serve fare nulla.")),
            _ => ("", ""),
        };
        return prima.Length == 0 ? ""
            : v.Scaricati > 0 && v.Stato != StatoDownload.InAttesa ? $"{prima} {T($"I {Formato.Dimensione(v.Scaricati)} già scaricati restano su disco.")} {poi}"
            : $"{prima} {poi}";
    }

    private void SuRinnova(object _, RoutedEventArgs e) { if (_voce is not null) Regia?.ApriRinnovo(_voce); }
    private void SuRicomincia(object _, RoutedEventArgs e) { if (_voce is not null) Regia?.Ricomincia(_voce); }
    private void SuCartella(object _, RoutedEventArgs e) { if (_voce is not null) Regia?.ApriCartella(_voce); }
    private void SuAggiungiFonte(object _, RoutedEventArgs e) { if (_voce is not null) Regia?.ApriSpecchi(_voce); }

    private void SuRimuoviFonte(object _, RoutedEventArgs e)
    {
        if (_voce is not null && Fonti.SelectedItem is FonteVista { Principale: false } fonte) Regia?.RimuoviSpecchio(_voce, fonte.Url);
    }

    private void SuFonteScelta(object? _, SelectionChangedEventArgs? e) =>
        RimuoviFonte.IsEnabled = Fonti.SelectedItem is FonteVista { Principale: false };

    /// <summary>GridView non ha colonne elastiche: Stato e Sito si dividono lo spazio che resta.</summary>
    private void SuLarghezzaFonti(object _, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || Fonti.View is not GridView { Columns: var c }) return;
        var resto = Math.Max(240, e.NewSize.Width - c[2].Width - c[3].Width - 16);
        c[0].Width = resto * 0.46;
        c[1].Width = resto * 0.54;
    }
}
