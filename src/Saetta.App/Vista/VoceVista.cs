using System.ComponentModel;
using System.Runtime.CompilerServices;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Una riga dell'elenco. Si aggiorna sul posto e notifica solo i testi davvero cambiati:
/// e' questo che tiene leggero l'elenco con centinaia di download attivi.
/// </summary>
public sealed class VoceVista : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public VoceVista(VoceDownload voce)
    {
        Id = voce.Id;
        Voce = voce;
        Aggiorna(voce);
    }

    public Guid Id { get; }
    public VoceDownload Voce { get; private set; }

    public string Nome { get; private set => Metti(ref field, value); } = "";
    public string Sotto { get; private set => Metti(ref field, value); } = "";
    public string Dimensione { get; private set => Metti(ref field, value); } = "";
    public string Percentuale { get; private set => Metti(ref field, value); } = "";
    public string Velocita { get; private set => Metti(ref field, value); } = "";
    public string Residuo { get; private set => Metti(ref field, value); } = "";
    public string Connessioni { get; private set => Metti(ref field, value); } = "";
    public string StatoTesto { get; private set => Metti(ref field, value); } = "";
    public StatoDownload Stato { get; private set => Metti(ref field, value); } = (StatoDownload)(-1);
    /// <summary>Da 0 a 1; NaN se la dimensione non e' nota.</summary>
    public double Quota { get; private set => Metti(ref field, value); }
    /// <summary>Frase completa per i lettori di schermo.</summary>
    public string Descrizione { get; private set => Metti(ref field, value); } = "";

    public bool InMoto => Stato is StatoDownload.InCoda or StatoDownload.Connessione or StatoDownload.InCorso or StatoDownload.InAttesa or StatoDownload.Verifica;
    public bool DaSistemare => EDaSistemare(Stato);
    public bool Finito => Stato == StatoDownload.Completato;
    public bool Avviabile => Stato is StatoDownload.InPausa or StatoDownload.Errore;

    public static bool EDaSistemare(StatoDownload stato) => stato is StatoDownload.LinkScaduto or StatoDownload.FileCambiato or StatoDownload.Errore;

    public void Aggiorna(VoceDownload voce)
    {
        Voce = voce;
        var inCorso = voce.Stato == StatoDownload.InCorso;
        Nome = voce.NomeFile;
        StatoTesto = Formato.Stato(voce.Stato);
        Sotto = !string.IsNullOrWhiteSpace(voce.Messaggio) && voce.Stato is not (StatoDownload.InCorso or StatoDownload.Completato)
            ? voce.Messaggio
            : Collegamenti.Host(voce.Url);
        Dimensione = voce.Dimensione is null && voce.Scaricati > 0 ? Formato.Dimensione(voce.Scaricati) : Formato.Dimensione(voce.Dimensione);
        Percentuale = Formato.Percentuale(voce);
        Quota = Formato.Quota(voce) ?? double.NaN;
        Velocita = inCorso ? Formato.Velocita(voce.Velocita) : "";
        Residuo = inCorso ? Formato.Tempo(voce.TempoResiduo) : "";
        Connessioni = inCorso ? voce.ConnessioniAttive.ToString(Formato.Italiano) : "";
        Descrizione = string.Join(", ", new[] { Nome, StatoTesto, Percentuale }.Where(t => t.Length > 0));
        // Per ultimo: e' la proprieta' su cui si basano filtro e pulsanti, che cosi' trovano il resto gia' aggiornato.
        Stato = voce.Stato;
    }

    private void Metti<T>(ref T campo, T valore, [CallerMemberName] string? nome = null)
    {
        if (EqualityComparer<T>.Default.Equals(campo, valore)) return;
        campo = valore;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nome));
    }
}
