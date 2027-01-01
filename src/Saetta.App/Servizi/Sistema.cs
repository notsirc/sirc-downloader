using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Tutto cio' che l'app chiede a Windows: aprire file, cartelle e pagine, spazio libero, avvio automatico.</summary>
public static class Sistema
{
    /// <summary>L'apertura passa dalla shell, cosi' SmartScreen controlla i programmi scaricati.</summary>
    public static void ApriFile(string percorso)
    {
        if (!File.Exists(percorso)) throw new IOException(T($"Il file non è più al suo posto:\n{percorso}\nForse è stato spostato, rinominato o eliminato."));
        Lancia(new ProcessStartInfo(percorso) { UseShellExecute = true });
    }

    public static void ApriCartella(string percorsoFile)
    {
        var cartella = Path.GetDirectoryName(percorsoFile);
        if (File.Exists(percorsoFile)) Lancia(new ProcessStartInfo("explorer.exe", $"/select,\"{percorsoFile}\""));
        else if (Directory.Exists(cartella)) Lancia(new ProcessStartInfo(cartella) { UseShellExecute = true });
        else throw new IOException(T($"La cartella non esiste più:\n{cartella}"));
    }

    /// <summary>Apre nel browser predefinito. Solo http/https: un altro schema potrebbe avviare un programma.</summary>
    public static void ApriPagina(string indirizzo)
    {
        if (!Collegamenti.Valido(indirizzo)) throw new ArgumentException(T("La pagina di origine non è un indirizzo web valido."));
        Lancia(new ProcessStartInfo(new Uri(indirizzo).AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>
    /// Mai cancellazioni definitive di un file finito: l'utente potrebbe averne bisogno.
    /// Se il file non c'e' piu' non e' un errore: era gia' quello che si voleva.
    /// </summary>
    public static void SpostaNelCestino(string percorso)
    {
#if FINTO
        Prove.Annota("Cestino simulato: " + percorso);
#else
        if (!File.Exists(percorso)) return;
        var operazione = new OperazioneFile
        {
            Funzione = 3, // FO_DELETE
            Da = percorso + "\0", // L'elenco finisce con due zeri: il secondo lo aggiunge il marshalling.
            // Annullabile, senza conferma ne' avanzamento, ma con avviso se il Cestino non puo' contenerlo e il file andrebbe perso.
            Opzioni = 0x0040 | 0x0010 | 0x0004 | 0x4000,
        };
        var codice = SHFileOperation(ref operazione);
        if (operazione.Annullata) throw new OperationCanceledException();
        if (codice != 0 || File.Exists(percorso))
            throw new IOException(T($"Non riesco a spostare nel Cestino:\n{percorso}\nForse è aperto in un altro programma. Il download resta in elenco."));
#endif
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OperazioneFile
    {
        public IntPtr Finestra;
        public uint Funzione;
        public string Da;
        public string? A;
        public ushort Opzioni;
        [MarshalAs(UnmanagedType.Bool)] public bool Annullata;
        public IntPtr Nomi;
        public string? Titolo;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref OperazioneFile operazione);

    /// <summary>L'installer aspetta che questo programma si chiuda, sostituisce i file e lo riapre.</summary>
    public static void AvviaInstallatore(string installatore)
    {
        var avvio = new ProcessStartInfo(installatore);
        avvio.ArgumentList.Add("/aggiorna");
        avvio.ArgumentList.Add(Lingua.Inglese ? "/lingua:en" : "/lingua:it"); // Un installer che non la conosce la ignora.
        avvio.ArgumentList.Add("/cartella:" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        Lancia(avvio);
    }

    private static void Lancia(ProcessStartInfo avvio)
    {
#if FINTO
        // Le prove non devono aprire browser, cartelle o programmi dell'utente.
        Prove.Annota("Lancio simulato: " + avvio.FileName);
#else
        using var _ = Process.Start(avvio);
#endif
    }

    public static string CartellaDownload()
    {
#if FINTO
        return @"D:\Download";
#else
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var puntatore) == 0)
        {
            var percorso = Marshal.PtrToStringUni(puntatore);
            Marshal.FreeCoTaskMem(puntatore);
            if (!string.IsNullOrEmpty(percorso)) return percorso;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
#endif
    }

    /// <summary>Byte liberi per l'utente nel disco della cartella (anche di rete o non ancora creata); null se non si sa.</summary>
    public static long? SpazioLibero(string cartella)
    {
#if FINTO
        return cartella.StartsWith("D:", StringComparison.OrdinalIgnoreCase) ? 229_780_750_336 : null;
#else
        try
        {
            var esistente = cartella;
            while (!Directory.Exists(esistente))
            {
                esistente = Path.GetDirectoryName(esistente);
                if (string.IsNullOrEmpty(esistente)) return null;
            }
            return GetDiskFreeSpaceEx(Path.EndsInDirectorySeparator(esistente) ? esistente : esistente + '\\', out var liberi, out _, out _) ? (long)Math.Min(liberi, long.MaxValue) : null;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
#endif
    }

    public static bool CartellaAccettabile(string? cartella) =>
        !string.IsNullOrWhiteSpace(cartella)
        && Path.IsPathFullyQualified(cartella)
        && cartella.IndexOfAny(Path.GetInvalidPathChars()) < 0
        && cartella.IndexOfAny(['<', '>', '|', '?', '*', '"']) < 0;

    // ---- Avvio con Windows ----

    private const string ChiaveAvvio = @"Software\Microsoft\Windows\CurrentVersion\Run";
#if FINTO
    private static bool _avvioFinto;
    public static bool AvvioConWindows() => _avvioFinto;
    public static void ImpostaAvvioConWindows(bool attivo) => _avvioFinto = attivo;
#else
    private static string ComandoAvvio => $"\"{Environment.ProcessPath}\" --ridotto";

    /// <summary>Vero solo se la voce punta a questo eseguibile: se la cartella viene spostata la casella torna vuota.</summary>
    public static bool AvvioConWindows()
    {
        using var chiave = Registry.CurrentUser.OpenSubKey(ChiaveAvvio);
        return string.Equals(chiave?.GetValue(Marchio.IdTecnico) as string, ComandoAvvio, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Unico punto che scrive nel registro, chiamato solo quando l'utente cambia la casella.</summary>
    public static void ImpostaAvvioConWindows(bool attivo)
    {
        using var chiave = Registry.CurrentUser.CreateSubKey(ChiaveAvvio);
        if (attivo) chiave.SetValue(Marchio.IdTecnico, ComandoAvvio);
        else chiave.DeleteValue(Marchio.IdTecnico, throwOnMissingValue: false);
    }
#endif

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint opzioni, IntPtr token, out IntPtr percorso);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string cartella, out ulong liberiUtente, out ulong totali, out ulong liberi);
}
