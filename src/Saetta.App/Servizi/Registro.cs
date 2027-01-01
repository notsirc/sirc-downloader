using System.Diagnostics;
using System.Text;

namespace Saetta.App;

/// <summary>
/// Errori dell'interfaccia in dati/registro.log, lo stesso file del motore, a cui spetta la rotazione.
/// Scrive solo tipo di errore, codice e punto del codice: i messaggi delle eccezioni possono contenere link o percorsi personali.
/// </summary>
public static class Registro
{
    /// <summary>Ultima difesa se il motore non ruota piu' il file, per esempio perche' non e' partito.</summary>
    private const long Massimo = 2 * 1024 * 1024;
    private static readonly Lock Blocco = new();
    public static string? Percorso { get; set; }

    public static void Errore(string dove, Exception eccezione)
    {
        var riga = new StringBuilder().Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("  ").Append(dove);
        for (var e = eccezione; e is not null; e = e.InnerException)
        {
            riga.Append("\r\n  ").Append(e.GetType().FullName).Append(" 0x").Append(e.HResult.ToString("X8"));
            foreach (var passo in new StackTrace(e, fNeedFileInfo: false).GetFrames().Take(12))
                riga.Append("\r\n    ").Append(passo.GetMethod()?.DeclaringType?.FullName).Append('.').Append(passo.GetMethod()?.Name);
        }
        Scrivi(riga.Append("\r\n").ToString());
    }

    private static void Scrivi(string testo)
    {
        if (Percorso is not { } percorso) return;
        lock (Blocco)
        {
            for (var tentativo = 0; tentativo < 3; tentativo++)
            {
                try
                {
                    using var file = new FileStream(percorso, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    if (file.Length < Massimo) file.Write(Encoding.UTF8.GetBytes(testo));
                    return;
                }
                catch (IOException) { Thread.Sleep(20); } // Il motore sta scrivendo.
                catch (UnauthorizedAccessException) { return; } // Il registro non deve mai fermare l'app.
            }
        }
    }
}

public static class Errori
{
    /// <summary>
    /// Motore e ponte spiegano in italiano gli errori previsti; per tutto il resto il testo di .NET sarebbe in inglese e non aiuterebbe.
    /// </summary>
    public static string Testo(Exception e) => e switch
    {
        // Codice di Windows (0x8007xxxx): il messaggio lo da' Windows, nella lingua dell'utente.
        IOException when (e.HResult & 0xFFFF0000) == 0x80070000 => (e.HResult & 0xFFFF) switch
        {
            39 or 112 => T("Il disco è pieno. Libera spazio e riprova."),
            32 or 33 => T("Il file è in uso da un altro programma. Chiudilo e riprova."),
            var codice => System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(codice).Trim(),
        },
        ArgumentException { ParamName: { } nome } a => Messaggio(a.Message.Replace($" (Parameter '{nome}')", "")),
        ArgumentException or IOException or InvalidOperationException or TimeoutException => Messaggio(e.Message),
        UnauthorizedAccessException => T("Windows non permette di accedere a questo file o a questa cartella."),
        System.ComponentModel.Win32Exception => T("Windows non è riuscito ad aprirlo. Forse manca un programma associato a questo tipo di file."),
        _ => T("Si è verificato un problema imprevisto. I byte già scaricati restano su disco."),
    };
}
