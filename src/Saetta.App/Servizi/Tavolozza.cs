using System.Windows;
using System.Windows.Media;

namespace Saetta.App;

/// <summary>
/// Tutti i colori dell'app, chiaro e scuro affiancati. Il giallo "Scintilla" significa una cosa sola:
/// qui stanno arrivando byte. Non va usato altrove.
/// </summary>
public static class Tavolozza
{
    public static readonly (string Nome, string Chiaro, string Scuro)[] Colori =
    [
        ("Fondo",            "#EDF1F2", "#18252C"),
        ("Superficie",       "#FFFFFF", "#1F2E36"),
        ("Rialzo",           "#DFE7EA", "#2B3E48"),
        ("Premuto",          "#D0DBDF", "#354B56"),
        ("Filo",             "#C8D3D7", "#354A55"),
        ("BordoCampo",       "#74868E", "#78909B"),
        ("Testo",            "#14232B", "#E9F0F2"),
        ("TestoTenue",       "#4A5C65", "#A9BBC3"),
        ("Accento",          "#175F78", "#7CC7DF"),
        ("AccentoForte",     "#0F4A5F", "#A0D8EA"),
        ("SuAccento",        "#FFFFFF", "#0D2129"),
        ("Selezione",        "#D3E5EB", "#2A4956"),
        ("Attenzione",       "#7F4400", "#FFC977"),
        ("AttenzioneFondo",  "#FFF2DB", "#3B321F"),
        ("AttenzioneBordo",  "#DDAF66", "#77633B"),
        ("Errore",           "#A8231B", "#FFA59B"),
        ("Riuscito",         "#22683F", "#8AD6A9"),
        ("MappaFondo",       "#122831", "#0D191F"),
        ("MappaManca",       "#1E3A46", "#18303A"),
        ("MappaAssegnata",   "#2F5667", "#274A58"),
        ("MappaPresente",    "#57A9C4", "#57A9C4"),
        ("MappaTesto",       "#C9DCE3", "#C9DCE3"),
        ("Scintilla",        "#FFD23D", "#FFD23D"),
    ];

    public static ResourceDictionary Crea(bool scuro)
    {
        var d = new ResourceDictionary();
        foreach (var (nome, chiaro, scuroHex) in Colori)
            d[nome] = Pennello((Color)ColorConverter.ConvertFromString(scuro ? scuroHex : chiaro));
        // Angolo tra le due barre di scorrimento: lo disegna WPF con il grigio di sistema.
        d[SystemColors.ControlBrushKey] = d["Superficie"];
        return d;
    }

    /// <summary>Con il contrasto elevato di Windows valgono solo i colori scelti dall'utente nel sistema.</summary>
    public static ResourceDictionary CreaContrastoElevato()
    {
        var fondo = SystemColors.WindowColor;
        var testo = SystemColors.WindowTextColor;
        var evidenza = SystemColors.HighlightColor;
        var suEvidenza = SystemColors.HighlightTextColor;
        var d = new ResourceDictionary();
        foreach (var (nome, _, _) in Colori)
        {
            d[nome] = Pennello(nome switch
            {
                "Fondo" or "Superficie" or "AttenzioneFondo" or "MappaFondo" or "MappaManca" or "MappaAssegnata" => fondo,
                "Accento" or "AccentoForte" or "Scintilla" => evidenza,
                "SuAccento" => suEvidenza,
                // La riga selezionata tiene il testo normale: resta il fondo e si distingue dal bordo.
                "Selezione" or "Rialzo" or "Premuto" => fondo,
                _ => testo,
            });
        }
        return d;
    }

    private static SolidColorBrush Pennello(Color colore)
    {
        var p = new SolidColorBrush(colore);
        p.Freeze();
        return p;
    }
}
