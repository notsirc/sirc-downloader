#if FINTO
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Disegna le finestre dell'app in PNG senza toccare lo schermo, e segnala i testi tagliati.</summary>
public static class Cattura
{
    private const double Scala = 1.5;
    private static readonly List<string> Tagliati = [];

    public static async Task TutteAsync(string cartella)
    {
        Directory.CreateDirectory(cartella);
        var mancanti = new SortedSet<string>();
        Lingua.SenzaTraduzione = t => mancanti.Add(t);
        // In italiano nella cartella indicata, in inglese nella sottocartella "en".
        foreach (var (lingua, dove) in new[] { ("Italiano", cartella), ("English", Path.Combine(cartella, "en")) })
        {
            App.ApplicaLingua(lingua);
            Directory.CreateDirectory(dove);
            await TutteAsync(dove, lingua);
        }
        foreach (var m in new[] { 16, 24, 32, 48, 256 }) Scrivi(Icona.Disegna(m), Path.Combine(cartella, $"icona-{m}.png"));
        File.WriteAllLines(Path.Combine(cartella, "testi-tagliati.txt"), Tagliati.Distinct().DefaultIfEmpty("Nessun testo tagliato."));
        File.WriteAllLines(Path.Combine(cartella, "senza-traduzione.txt"), mancanti.DefaultIfEmpty("Tutto tradotto."));
    }

    private static async Task TutteAsync(string cartella, string lingua)
    {
        foreach (var tema in new[] { "Chiaro", "Scuro" })
        {
            Tema.Applica(tema);
            var motore = new MotoreFinto();
            await motore.SalvaImpostazioniAsync(motore.Impostazioni with { Tema = tema });
            var regia = new Regia(motore, new PonteFinto(), StatoInterfaccia.Carica(null), Application.Current.Dispatcher, () => { });
            await regia.AvviaAsync(ridotto: false, mostraIcona: false);
            var p = regia.Finestra!;
            var elenco = (ListView)p.FindName("Elenco");
            string File(string nome) => Path.Combine(cartella, $"{nome}-{tema.ToLowerInvariant()}.png");
            VoceVista Voce(StatoDownload s) => regia.Elenco.Voci.First(v => v.Stato == s);

            elenco.SelectedItem = regia.Elenco.Voci.First(v => v.Nome.StartsWith("linux-desktop"));
            await Prove.Respira(700);
            Salva(p, File("principale"));
            // Uno schermo 1920x1080 al 150% offre circa 1280x680 unita'.
            (p.Width, p.Height) = (p.MinWidth, 640);
            await Prove.Respira(300);
            Salva(p, File("principale-stretta"));
            (p.Width, p.Height) = (1080, 800);
            foreach (var (stato, nome) in new[] { (StatoDownload.LinkScaduto, "link-scaduto"), (StatoDownload.FileCambiato, "file-cambiato"), (StatoDownload.Completato, "completato"), (StatoDownload.InAttesa, "in-attesa") })
            {
                elenco.SelectedItem = Voce(stato);
                await Prove.Respira(300);
                Salva(p, File("dettagli-" + nome));
            }
            var daControllare = Voce(StatoDownload.Completato);
            elenco.SelectedItem = daControllare;
            await motore.Forza(daControllare.Id, StatoDownload.Completato, Prove.AvvisiDiFine[0].Italiano);
            elenco.ScrollIntoView(daControllare);
            await Prove.Respira(300);
            Salva(p, File("dettagli-completato-avviso"));
            elenco.ScrollIntoView(elenco.Items[0]);
            elenco.SelectedItem = regia.Elenco.Voci.First(v => v.Voce.Dimensione is null);
            await Prove.Respira(300);
            Salva(p, File("dettagli-dimensione-ignota"));

            var aggiungi = new FinestraAggiungi(regia, ["https://releases.example/pub/linux-desktop-26.04-amd64.iso"]);
            await Apri(aggiungi);
            Premi(aggiungi, "Interroga");
            await Prove.Respira(400);
            Salva(aggiungi, File("aggiungi"));
            ((TabControl)aggiungi.FindName("Schede")).SelectedIndex = 1;
            ((TextBox)aggiungi.FindName("Specchi")).Text = "https://mirror.universita.example/pub/linux-desktop-26.04-amd64.iso\r\nhttps://ftp.nord.example/linux/linux-desktop-26.04-amd64.iso";
            await Prove.Respira(150);
            Salva(aggiungi, File("aggiungi-specchi"));
            ((TabControl)aggiungi.FindName("Schede")).SelectedIndex = 2;
            await Prove.Respira(150);
            Salva(aggiungi, File("aggiungi-avanzate"));
            aggiungi.Close();
            aggiungi = new FinestraAggiungi(regia, ["https://releases.example/pub/linux-desktop-26.04-amd64.iso", "https://mirror.universita.example/pub/linux-desktop-26.04-amd64.iso", "https://ftp.nord.example/diverso/linux-desktop-26.04-amd64.iso"]);
            await Apri(aggiungi);
            Premi(aggiungi, "Interroga");
            await Prove.Respira(400);
            Salva(aggiungi, File("aggiungi-piu-righe"));
            aggiungi.MaxHeight = 640;
            await Prove.Respira(150);
            Salva(aggiungi, File("aggiungi-schermo-basso"));
            aggiungi.Close();

            var rinnovo = new FinestraRinnovo(regia, Voce(StatoDownload.LinkScaduto).Voce);
            await Apri(rinnovo);
            Salva(rinnovo, File("rinnova"));
            Premi(rinnovo, "ApriPagina");
            await Prove.Respira(200);
            Salva(rinnovo, File("rinnova-attesa"));
            ((TextBox)rinnovo.FindName("LinkNuovo")).Text = "https://cdn.musica.example/muto/concerto-2024-master.flac";
            Premi(rinnovo, "UsaLink");
            await Prove.Respira(400);
            Salva(rinnovo, File("rinnova-non-verificabile"));
            rinnovo.Close();

            await Una(new FinestraSpecchi(regia, Voce(StatoDownload.InCorso).Voce), File("mirror"));
            await Una(new FinestraImporta(regia, null), File("importa"));
            await Una(new FinestraInformazioni(regia), File("informazioni-non-pubblicato"));
            var rete = new ReteFinta();
            regia.Aggiornamenti = rete.Crea("1.1.0");
            regia.StatoInterfaccia.Lingua = lingua;
            await Una(new FinestraInformazioni(regia), File("informazioni-nuova"));
            rete.Irraggiungibile = true;
            await Una(new FinestraInformazioni(regia), File("informazioni-errore"));
            await Una(new FinestraLimite("linux-desktop-26.04-amd64.iso", 5 << 20), File("limite"));
            await Una(new FinestraCollegamento("Chrome", "482913"), File("collega"));
            var (lezione, linux) = ("lezione-07-termodinamica.mp4", "linux-desktop-26.04-amd64.iso");
            await Una(Dialogo.PerCattura(T($"Togliere «{lezione}» dall'elenco?"), T("Il file scaricato resta nella sua cartella."), [T("Rimuovi"), T("Annulla")], T("Sposta anche il file nel Cestino")), File("dialogo"));
            await Una(Avviso.PerCattura(T("Download annullato"), $"{T($"«{linux}» non verrà scaricato nemmeno dal browser.")} {T("Se ti serve, copia il link.")}", T("Copia link")), File("avviso"));
            var senzaBatteria = new FinestraImpostazioni(regia, haBatteria: false);
            await Apri(senzaBatteria);
            ((TabControl)senzaBatteria.FindName("Schede")).SelectedIndex = 2;
            await Prove.Respira(150);
            Salva(senzaBatteria, File("impostazioni-senza-batteria"));
            senzaBatteria.Close();
            var impostazioni = new FinestraImpostazioni(regia, haBatteria: true);
            await Apri(impostazioni);
            for (var i = 0; i < 4; i++)
            {
                ((TabControl)impostazioni.FindName("Schede")).SelectedIndex = i;
                await Prove.Respira(150);
                Salva(impostazioni, File($"impostazioni-{i + 1}"));
            }
            impostazioni.Close();

            elenco.SelectedItem = Voce(StatoDownload.LinkScaduto);
            Menu(elenco.ContextMenu!, File("menu"));

            foreach (var v in regia.Elenco.Voci.ToList()) await motore.RimuoviAsync(v.Id, false);
            await Prove.Respira(400);
            Salva(p, File("vuoto"));
            p.ChiudiDavvero();
            regia.Elenco.Dispose();
            await motore.DisposeAsync();
        }
    }

    private static void Premi(FrameworkElement dove, string nome) => ((Button)dove.FindName(nome)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static async Task Apri(Window w)
    {
        w.Show();
        await Prove.Respira(250);
    }

    private static async Task Una(Window w, string file)
    {
        await Apri(w);
        Salva(w, file);
        w.Close();
    }

    private static void Salva(Window w, string file)
    {
        w.UpdateLayout();
        var contenuto = (FrameworkElement)w.Content;
        var misura = new Size(contenuto.ActualWidth + contenuto.Margin.Left + contenuto.Margin.Right, contenuto.ActualHeight + contenuto.Margin.Top + contenuto.Margin.Bottom);
        var immagine = new RenderTargetBitmap((int)Math.Ceiling(misura.Width * Scala), (int)Math.Ceiling(misura.Height * Scala), 96 * Scala, 96 * Scala, PixelFormats.Pbgra32);
        immagine.Render(w);
        Scrivi(immagine, file);
        CercaTagliati(w, $"{Path.GetFileNameWithoutExtension(file)} {Cultura.TwoLetterISOLanguageName}");
    }

    private static void Menu(ContextMenu menu, string file)
    {
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        menu.Measure(new Size(500, 900));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var immagine = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * Scala), (int)Math.Ceiling(menu.ActualHeight * Scala), 96 * Scala, 96 * Scala, PixelFormats.Pbgra32);
        immagine.Render(menu);
        Scrivi(immagine, file);
    }

    private static void Scrivi(BitmapSource immagine, string file)
    {
        var c = new PngBitmapEncoder();
        c.Frames.Add(BitmapFrame.Create(immagine));
        using var s = System.IO.File.Create(file);
        c.Save(s);
    }

    /// <summary>Un testo e' tagliato se gli serve piu' spazio di quello ricevuto e non e' previsto che si abbrevi con i puntini.</summary>
    private static void CercaTagliati(Window w, string dove)
    {
        foreach (var t in Prove.Discendenti<TextBlock>(w))
        {
            if (!t.IsVisible || t.Text.Length == 0) continue;
            var testo = new FormattedText(t.Text, Lingua.Cultura, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(t), Scala);
            var abbreviato = t.TextTrimming != TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap;
            if (t.TextWrapping == TextWrapping.NoWrap && testo.WidthIncludingTrailingWhitespace > t.ActualWidth + 1.5)
                Tagliati.Add($"{(abbreviato ? "abbreviato" : "TAGLIATO")}  {dove}: {t.Text}");
            else if (LayoutInformation.GetLayoutClip(t) is { } ritaglio && (ritaglio.Bounds.Height < t.ActualHeight - 1.5 || ritaglio.Bounds.Width < t.ActualWidth - 1.5))
                Tagliati.Add($"TAGLIATO  {dove}: {t.Text}");
        }
        foreach (var b in Prove.Discendenti<Button>(w))
            if (b.IsVisible && LayoutInformation.GetLayoutClip(b) is not null) Tagliati.Add($"TAGLIATO  {dove}: pulsante {b.Name} {b.Content}");
    }
}
#endif
