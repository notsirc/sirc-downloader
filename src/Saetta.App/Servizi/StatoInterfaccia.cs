using System.Text.Json;
using System.Windows;

namespace Saetta.App;

/// <summary>Cose che riguardano solo le finestre, non il motore: dati/interfaccia.json.</summary>
public sealed class StatoInterfaccia
{
    public List<string> CartelleRecenti { get; set; } = [];
    public bool AvvisoChiusuraMostrato { get; set; }
    public double Sinistra { get; set; } = double.NaN;
    public double Alto { get; set; } = double.NaN;
    public double Larghezza { get; set; } = 1080;
    public double Altezza { get; set; } = 800;
    public bool Ingrandita { get; set; }
    /// <summary>"Sistema", "Italiano" o "English". Sta qui e non tra le impostazioni del motore perche' serve prima che il motore si carichi.</summary>
    public string Lingua { get; set; } = "Sistema";
    /// <summary>Il PC non si sospende mentre un download e' al lavoro. Le altre due valgono solo se questa e' accesa.</summary>
    public bool TieniSveglio { get; set; } = true;
    public bool SveglioABatteria { get; set; } = true;
    public bool SveglioInAttesa { get; set; } = true;

    private string? _percorso;
    private static readonly JsonSerializerOptions Opzioni = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static StatoInterfaccia Carica(string? percorso)
    {
        StatoInterfaccia? stato = null;
        try { if (percorso is not null && File.Exists(percorso)) stato = JsonSerializer.Deserialize<StatoInterfaccia>(File.ReadAllText(percorso), Opzioni); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { } // Si riparte dai valori iniziali.
        stato ??= new StatoInterfaccia();
        stato.CartelleRecenti ??= [];
        stato._percorso = percorso;
        return stato;
    }

    public void Salva()
    {
        if (_percorso is null) return;
        try
        {
            File.WriteAllText(_percorso + ".tmp", JsonSerializer.Serialize(this, Opzioni));
            File.Move(_percorso + ".tmp", _percorso, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Registro.Errore("Salvataggio interfaccia", e); }
    }

    /// <summary>Rimette la finestra dov'era, se quel punto e' ancora su uno schermo.</summary>
    public void Ripristina(Window finestra)
    {
        var schermi = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        finestra.Width = Math.Clamp(double.IsNormal(Larghezza) ? Larghezza : 1080, finestra.MinWidth, Math.Max(finestra.MinWidth, schermi.Width));
        finestra.Height = Math.Clamp(double.IsNormal(Altezza) ? Altezza : 800, finestra.MinHeight, Math.Max(finestra.MinHeight, SystemParameters.WorkArea.Height));
        if (double.IsFinite(Sinistra) && double.IsFinite(Alto) && schermi.Contains(new Rect(Sinistra, Alto, 200, 40)))
        {
            finestra.Left = Sinistra;
            finestra.Top = Alto;
        }
        else
        {
            finestra.Left = SystemParameters.WorkArea.Left + Math.Max(0, (SystemParameters.WorkArea.Width - finestra.Width) / 2);
            finestra.Top = SystemParameters.WorkArea.Top + Math.Max(0, (SystemParameters.WorkArea.Height - finestra.Height) / 2);
        }
        if (Ingrandita) finestra.WindowState = WindowState.Maximized;
    }

    public void Ricorda(Window finestra)
    {
        var r = finestra.RestoreBounds;
        if (r.IsEmpty) return;
        (Sinistra, Alto, Larghezza, Altezza) = (r.Left, r.Top, r.Width, r.Height);
        Ingrandita = finestra.WindowState == WindowState.Maximized;
        Salva();
    }

    public void RicordaCartella(string cartella)
    {
        CartelleRecenti.RemoveAll(c => string.Equals(c, cartella, StringComparison.OrdinalIgnoreCase));
        CartelleRecenti.Insert(0, cartella);
        if (CartelleRecenti.Count > 10) CartelleRecenti.RemoveRange(10, CartelleRecenti.Count - 10);
        Salva();
    }
}
