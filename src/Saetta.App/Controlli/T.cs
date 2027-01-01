using System.Windows.Markup;

namespace Saetta.App;

/// <summary>Un testo delle finestre nella lingua scelta: Content="{l:T 'Annulla'}". Nella traduzione restano validi i tasti di scelta rapida.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string testo) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider servizi) => T(testo);
}
