using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// La mappa del file, dal primo all'ultimo byte. Chiaro = presente su disco; ogni connessione al lavoro e' una saetta
/// che colpisce il punto in cui sta scrivendo. Tutto in un solo OnRender: il costo dipende dalla larghezza, non dal numero di segmenti.
/// </summary>
public sealed class MappaSegmenti : FrameworkElement
{
    /// <summary>Margine del riquadro attorno alla striscia del file.</summary>
    private const double Lato = 10;
    /// <summary>Altezza del cielo sopra la striscia.</summary>
    private const double Cielo = 24;
    private const double PassoMinimo = 9;
    private const int Livelli = 6;

    private static DependencyProperty Registra<T>(string nome) =>
        DependencyProperty.Register(nome, typeof(T), typeof(MappaSegmenti), new FrameworkPropertyMetadata(default(T), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VoceProperty = Registra<VoceDownload>(nameof(Voce));
    public static readonly DependencyProperty FondoProperty = Registra<Brush>(nameof(Fondo));
    public static readonly DependencyProperty MancaProperty = Registra<Brush>(nameof(Manca));
    public static readonly DependencyProperty AssegnataProperty = Registra<Brush>(nameof(Assegnata));
    public static readonly DependencyProperty PresenteProperty = Registra<Brush>(nameof(Presente));
    public static readonly DependencyProperty ScintillaProperty = Registra<Brush>(nameof(Scintilla));
    public static readonly DependencyProperty TestoProperty = Registra<Brush>(nameof(Testo));

    public VoceDownload? Voce { get => (VoceDownload?)GetValue(VoceProperty); set => SetValue(VoceProperty, value); }
    public Brush? Fondo { get => (Brush?)GetValue(FondoProperty); set => SetValue(FondoProperty, value); }
    public Brush? Manca { get => (Brush?)GetValue(MancaProperty); set => SetValue(MancaProperty, value); }
    public Brush? Assegnata { get => (Brush?)GetValue(AssegnataProperty); set => SetValue(AssegnataProperty, value); }
    public Brush? Presente { get => (Brush?)GetValue(PresenteProperty); set => SetValue(PresenteProperty, value); }
    public Brush? Scintilla { get => (Brush?)GetValue(ScintillaProperty); set => SetValue(ScintillaProperty, value); }
    public Brush? Testo { get => (Brush?)GetValue(TestoProperty); set => SetValue(TestoProperty, value); }

    /// <summary>Punta in (0, 17): va appoggiata al bordo alto della striscia.</summary>
    private static readonly Geometry Saetta = CreaSaetta();

    private static Geometry CreaSaetta()
    {
        var g = Geometry.Parse("M 2.6,1 L -2.8,9.6 L -0.2,9.6 L -1.4,17 L 3.6,7.4 L 0.9,7.4 L 4.4,1 Z");
        g.Freeze();
        return g;
    }

    private float[] _copertura = [];
    private Brush[] _sfumature = [];
    private Brush? _sfumatureDi;

    protected override Size MeasureOverride(Size disponibile) =>
        new(double.IsInfinity(disponibile.Width) ? 400 : disponibile.Width, double.IsInfinity(disponibile.Height) ? Cielo + 40 : disponibile.Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = Math.Floor(ActualWidth - 2 * Lato), h = ActualHeight - Cielo - Lato;
        if (w < 10 || h < 4) return;
        dc.DrawRoundedRectangle(Fondo, null, new Rect(0, 0, ActualWidth, ActualHeight), 4, 4);
        if (Voce is not { } voce) return;

        if (voce.Dimensione is not > 0 && voce.Stato != StatoDownload.Completato)
        {
            Scritta(dc, voce.Stato is StatoDownload.InCoda or StatoDownload.Connessione
                ? T("La mappa compare appena il server risponde.")
                : T("Il server non dichiara la dimensione: niente mappa, ma i byte arrivano lo stesso."));
            return;
        }

        var scala = w / Math.Max(1, voce.Dimensione ?? 1);
        var finito = voce.Stato == StatoDownload.Completato;
        // Da qui in poi x = 0 e' il primo byte del file, y = 0 il bordo alto della striscia.
        dc.PushTransform(new TranslateTransform(Lato, Cielo));
        dc.DrawRectangle(Manca, null, new Rect(0, 0, w, h));
        if (!finito)
            foreach (var s in voce.Segmenti)
                if (s.Attivo && s.Fine > s.Inizio)
                    dc.DrawRectangle(Assegnata, null, new Rect(s.Inizio * scala, 0, Math.Max(1, (s.Fine - s.Inizio) * scala), h));
        DisegnaPresenti(dc, voce, finito, (int)w, scala, h);
        if (!finito) DisegnaSaette(dc, voce, w, scala, h);
        dc.Pop();
    }

    private void DisegnaPresenti(DrawingContext dc, VoceDownload voce, bool finito, int colonne, double scala, double h)
    {
        if (_copertura.Length < colonne) _copertura = new float[colonne];
        var copertura = _copertura.AsSpan(0, colonne);
        copertura.Clear();
        if (finito) copertura.Fill(1);
        else if (voce.Segmenti.Count == 0) Copri(copertura, 0, voce.Scaricati * scala);
        else foreach (var s in voce.Segmenti) Copri(copertura, s.Inizio * scala, (s.Inizio + s.Scaricati) * scala);

        var pennelli = Sfumature();
        for (var i = 0; i < colonne;)
        {
            var livello = Livello(copertura[i]);
            var j = i + 1;
            while (j < colonne && Livello(copertura[j]) == livello) j++;
            if (livello > 0) dc.DrawRectangle(pennelli[livello - 1], null, new Rect(i, 0, j - i, h));
            i = j;
        }
    }

    private static void Copri(Span<float> copertura, double da, double a)
    {
        a = Math.Min(a, copertura.Length);
        if (a <= da) return;
        int prima = (int)da, ultima = Math.Min((int)a, copertura.Length - 1);
        for (var i = Math.Max(0, prima); i <= ultima; i++)
            copertura[i] += (float)(Math.Min(a, i + 1) - Math.Max(da, i));
    }

    /// <summary>Pieno solo se non manca nulla: un buco minuscolo deve restare visibile come colonna piu' scura.</summary>
    private static int Livello(float c) => c >= 0.999f ? Livelli : c <= 0.001f ? 0 : 1 + (int)(c * (Livelli - 1));

    private Brush[] Sfumature()
    {
        if (ReferenceEquals(_sfumatureDi, Presente) && _sfumature.Length > 0) return _sfumature;
        _sfumatureDi = Presente;
        _sfumature = new Brush[Livelli];
        for (var i = 0; i < Livelli; i++)
        {
            var p = (Presente ?? Brushes.SteelBlue).Clone();
            p.Opacity = i == Livelli - 1 ? 1 : 0.25 + 0.1 * i;
            p.Freeze();
            _sfumature[i] = p;
        }
        return _sfumature;
    }

    private void DisegnaSaette(DrawingContext dc, VoceDownload voce, double w, double scala, double h)
    {
        var ultima = double.NegativeInfinity;
        foreach (var s in voce.Segmenti)
        {
            if (!s.Attivo) continue;
            var x = Math.Clamp(Math.Round((s.Inizio + s.Scaricati) * scala), 1, w - 1);
            dc.DrawRectangle(Scintilla, null, new Rect(x - 1, 0, 2, h));
            // Con tante connessioni le saette si coprirebbero: restano le linee, tutte.
            if (x - ultima < PassoMinimo) continue;
            ultima = x;
            dc.PushTransform(new TranslateTransform(x, -17));
            dc.DrawGeometry(Scintilla, null, Saetta);
            dc.Pop();
        }
    }

    private void Scritta(DrawingContext dc, string testo)
    {
        var scritta = new FormattedText(testo, Lingua.Cultura, FlowDirection.LeftToRight,
            new Typeface((FontFamily?)TryFindResource("CarattereTesto") ?? SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            13, Testo, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(20, ActualWidth - 32), MaxLineCount = 2, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(scritta, new Point(16, (ActualHeight - scritta.Height) / 2));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var testo = Descrivi(e.GetPosition(this).X);
        if (ToolTip is ToolTip t) { t.Content = testo; t.Visibility = testo is null ? Visibility.Collapsed : Visibility.Visible; }
        else if (testo is not null) ToolTip = new ToolTip { Content = testo };
    }

    private string? Descrivi(double x)
    {
        if (Voce is not { Dimensione: > 0 and var dimensione } voce || voce.Stato == StatoDownload.Completato || ActualWidth <= 2 * Lato) return null;
        var qui = (long)(dimensione * Math.Clamp((x - Lato) / (ActualWidth - 2 * Lato), 0, 0.999999));
        foreach (var s in voce.Segmenti)
        {
            if (qui < s.Inizio || qui >= s.Fine) continue;
            var (da, a) = (Formato.Dimensione(s.Inizio), Formato.Dimensione(s.Fine));
            var totale = Math.Max(1, s.Fine - s.Inizio);
            return s.Scaricati >= totale ? T($"Da {da} a {a}: presente")
                : s.Attivo ? T($"Da {da} a {a}: in arrivo, {s.Scaricati * 100 / totale}%")
                : s.Scaricati > 0 ? T($"Da {da} a {a}: ferma al {s.Scaricati * 100 / totale}%")
                : T($"Da {da} a {a}: manca");
        }
        return null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Nominata(this);

    private sealed class Nominata(MappaSegmenti mappa) : FrameworkElementAutomationPeer(mappa)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override string GetNameCore()
        {
            var voce = ((MappaSegmenti)Owner).Voce;
            if (voce is null) return T("Mappa del file");
            var percento = Formato.Percentuale(voce);
            var attive = Formato.Plurale(voce.Segmenti.Count(s => s.Attivo), T("connessione attiva"), T("connessioni attive"));
            return percento.Length > 0 ? T($"Mappa del file: {percento} presente, {attive}") : T($"Mappa del file: dimensione sconosciuta, {attive}");
        }
    }
}
