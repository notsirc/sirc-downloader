using System.Windows;
using System.Windows.Media;

namespace Saetta.App;

/// <summary>Proprieta' allegate usate dagli stili.</summary>
public static class Extra
{
    /// <summary>Testo d'esempio mostrato nei campi vuoti.</summary>
    public static readonly DependencyProperty SegnapostoProperty =
        DependencyProperty.RegisterAttached("Segnaposto", typeof(string), typeof(Extra), new PropertyMetadata(""));
    public static string GetSegnaposto(DependencyObject o) => (string)o.GetValue(SegnapostoProperty);
    public static void SetSegnaposto(DependencyObject o, string valore) => o.SetValue(SegnapostoProperty, valore);

    /// <summary>Icona a sinistra del testo di un pulsante o di una voce di menu.</summary>
    public static readonly DependencyProperty IconaProperty =
        DependencyProperty.RegisterAttached("Icona", typeof(Geometry), typeof(Extra), new PropertyMetadata(null));
    public static Geometry? GetIcona(DependencyObject o) => (Geometry?)o.GetValue(IconaProperty);
    public static void SetIcona(DependencyObject o, Geometry? valore) => o.SetValue(IconaProperty, valore);
}
