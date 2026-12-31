using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Una riga del pannello Fonti, aggiornata sul posto come le voci dell'elenco.</summary>
public sealed class FonteVista : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public FonteVista(FonteVisibile fonte, bool ferma) { Url = fonte.Url; Aggiorna(fonte, ferma); }

    public string Url { get; }
    public bool Principale { get; private set; }
    public string Sito { get; private set => Metti(ref field, value); } = "";
    public string Stato { get; private set => Metti(ref field, value); } = "";
    public string Spiegazione { get; private set => Metti(ref field, value); } = "";
    public string Connessioni { get; private set => Metti(ref field, value); } = "";
    public string Velocita { get; private set => Metti(ref field, value); } = "";
    public string Descrizione { get; private set => Metti(ref field, value); } = "";

    /// <param name="ferma">Il download non sta trasferendo: una fonte pronta non e' "in uso" ne' "di riserva".</param>
    public void Aggiorna(FonteVisibile fonte, bool ferma)
    {
        Principale = fonte.Principale;
        var host = Collegamenti.Host(fonte.Url);
        Sito = fonte.Principale ? $"{host} (principale)" : fonte.Trovata ? $"{host} (indicato dal server)" : host;
        var inUso = fonte.ConnessioniAttive > 0;
        Stato = InBreve(fonte.Stato, inUso, ferma);
        Spiegazione = string.IsNullOrWhiteSpace(fonte.Messaggio) ? PerEsteso(fonte.Stato) : $"{PerEsteso(fonte.Stato)}\n{fonte.Messaggio}";
        Connessioni = inUso ? fonte.ConnessioniAttive.ToString(Formato.Italiano) : "";
        Velocita = inUso ? Formato.Velocita(fonte.Velocita) : "";
        Descrizione = string.Join(", ", new[] { Sito, Stato, Velocita }.Where(t => t.Length > 0));
    }

    public static string InBreve(StatoFonte stato, bool inUso, bool ferma = false) => stato switch
    {
        StatoFonte.DaVerificare => ferma ? "Da controllare alla ripresa" : "Controllo che sia lo stesso file",
        StatoFonte.Pronta => inUso ? "Stesso file, in uso" : ferma ? "Stesso file" : "Stesso file, pronta a subentrare",
        StatoFonte.FileDiverso => "File diverso, non la uso",
        _ => ferma ? "Non risponde" : "Non risponde, riprovo tra poco",
    };

    public static string PerEsteso(StatoFonte stato) => stato switch
    {
        StatoFonte.DaVerificare => "Prima di usare questo sito confronto la dimensione e alcuni pezzi del file con quelli che ho già.",
        StatoFonte.Pronta => "Dimensione e pezzi di prova coincidono: questo sito può fornire parti del file.",
        StatoFonte.FileDiverso => "Dimensione o contenuto non coincidono. Da questo sito non prendo nemmeno un byte, così il file resta integro.",
        _ => "Il sito non risponde o non permette di scaricare a pezzi. Lo riprovo da solo di tanto in tanto.",
    };

    /// <summary>Allinea l'elenco mostrato a quello del motore senza ricostruirlo: la riga scelta resta scelta.</summary>
    public static void Allinea(ObservableCollection<FonteVista> mostrate, VoceDownload? voce)
    {
        var attuali = voce?.Fonti ?? [];
        var ferma = voce?.Stato is not (StatoDownload.InCorso or StatoDownload.Connessione);
        for (var i = mostrate.Count - 1; i >= 0; i--)
            if (!attuali.Any(f => f.Url == mostrate[i].Url)) mostrate.RemoveAt(i);
        for (var i = 0; i < attuali.Count; i++)
        {
            var dove = -1;
            for (var j = i; j < mostrate.Count; j++) if (mostrate[j].Url == attuali[i].Url) { dove = j; break; }
            if (dove < 0) { mostrate.Insert(Math.Min(i, mostrate.Count), new FonteVista(attuali[i], ferma)); continue; }
            if (dove != i) mostrate.Move(dove, i);
            mostrate[i].Aggiorna(attuali[i], ferma);
        }
    }

    private void Metti<T>(ref T campo, T valore, [CallerMemberName] string? nome = null)
    {
        if (EqualityComparer<T>.Default.Equals(campo, valore)) return;
        campo = valore;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nome));
    }
}
