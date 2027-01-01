using System.Windows.Controls;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Referer, user agent, cookie e impronta: uguali per "Aggiungi" e "Importa parziale".</summary>
public partial class PannelloAvanzate : UserControl
{
    private static string NotaIniziale => T("Se conosci l'impronta, alla fine controllo che il file sia identico all'originale. Cookie e referer vanno solo al sito principale, mai ai mirror.");

    public PannelloAvanzate()
    {
        InitializeComponent();
        Nota.Text = NotaIniziale;
    }

    /// <summary>Cio' che ha mandato il browser resta valido ma non viene mostrato: i cookie equivalgono a una password.</summary>
    public void DalBrowser(RichiestaDownload richiesta)
    {
        var ricevuto = T("Già ricevuto dal browser. Scrivi qui per sostituirlo.");
        if (!string.IsNullOrEmpty(richiesta.Cookie)) Extra.SetSegnaposto(Cookie, ricevuto);
        if (!string.IsNullOrEmpty(richiesta.UserAgent)) Extra.SetSegnaposto(UserAgent, ricevuto);
        Referer.Text = richiesta.Referer ?? "";
        Impronta.Text = richiesta.ImprontaAttesa ?? "";
    }

    private static string? Pieno(TextBox campo) => string.IsNullOrWhiteSpace(campo.Text) ? null : campo.Text.Trim();

    public RichiestaDownload Applica(RichiestaDownload r, bool cookie = true, bool impronta = true) => r with
    {
        Referer = Pieno(Referer),
        UserAgent = Pieno(UserAgent) ?? r.UserAgent,
        Cookie = cookie ? Pieno(Cookie) ?? r.Cookie : r.Cookie,
        ImprontaAttesa = impronta ? Pulita(Impronta.Text) : null,
    };

    /// <summary>null se va tutto bene, altrimenti che cosa correggere.</summary>
    public string? Problema()
    {
        if (Pulita(Impronta.Text) is not { } i) return null;
        return Tipo(i) is null ? T("L'impronta non è valida: servono 32, 40, 64 o 128 caratteri tra 0-9 e a-f.") : null;
    }

    private static string? Pulita(string testo)
    {
        var dopoPrefisso = testo.Contains(':') ? testo[(testo.LastIndexOf(':') + 1)..] : testo;
        var pulita = string.Concat(dopoPrefisso.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        return pulita.Length == 0 ? null : pulita;
    }

    private static string? Tipo(string impronta) => !impronta.All(char.IsAsciiHexDigit) ? null : impronta.Length switch
    {
        32 => "MD5", 40 => "SHA-1", 64 => "SHA-256", 128 => "SHA-512", _ => null,
    };

    private void SuImpronta(object _, TextChangedEventArgs e)
    {
        var i = Pulita(Impronta.Text);
        Nota.Text = i is null ? NotaIniziale
            : Tipo(i) is { } tipo ? T($"Riconosciuta: {tipo}. A fine download controllo che coincida.")
            : T($"Non ancora valida: {i.Length} caratteri, ne servono 32, 40, 64 o 128.");
    }
}
