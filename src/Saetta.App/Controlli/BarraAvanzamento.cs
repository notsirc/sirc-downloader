using System.Windows;
using System.Windows.Media;

namespace Saetta.App;

/// <summary>Barra sottile per le righe dell'elenco: un solo elemento disegnato, senza controlli interni.</summary>
public sealed class BarraAvanzamento : FrameworkElement
{
    private static DependencyProperty Registra<T>(string nome, T? iniziale) =>
        DependencyProperty.Register(nome, typeof(T), typeof(BarraAvanzamento), new FrameworkPropertyMetadata(iniziale, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty QuotaProperty = Registra(nameof(Quota), 0.0);
    public static readonly DependencyProperty PienoProperty = Registra<Brush>(nameof(Pieno), null);
    public static readonly DependencyProperty VuotoProperty = Registra<Brush>(nameof(Vuoto), null);

    public double Quota { get => (double)GetValue(QuotaProperty); set => SetValue(QuotaProperty, value); }
    public Brush? Pieno { get => (Brush?)GetValue(PienoProperty); set => SetValue(PienoProperty, value); }
    public Brush? Vuoto { get => (Brush?)GetValue(VuotoProperty); set => SetValue(VuotoProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Vuoto, null, new Rect(0, 0, w, h));
        if (!double.IsNaN(Quota) && Quota > 0) dc.DrawRectangle(Pieno, null, new Rect(0, 0, Math.Max(1, w * Math.Min(1, Quota)), h));
    }
}
