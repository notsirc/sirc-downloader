using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Saetta.Motore;

/// <summary>Le poche funzioni di Windows che .NET non espone.</summary>
internal static class Disco
{
    private const uint ImpostaSparse = 0x000900C4;
    private static readonly Guid CartellaDownload = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint codice, byte[]? dentro, int lunghezzaDentro, IntPtr fuori, int lunghezzaFuori, out int scritti, IntPtr sovrapposto);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string cartella, out ulong disponibili, IntPtr totali, IntPtr liberi);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string file, out uint alta);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(in Guid cartella, uint opzioni, IntPtr token, out IntPtr percorso);

    /// <summary>Un file sparse occupa solo i blocchi scritti e non viene azzerato quando si scrive lontano dall'inizio.</summary>
    public static bool RendiSparse(SafeFileHandle file, bool attivo) =>
        DeviceIoControl(file, ImpostaSparse, [attivo ? (byte)1 : (byte)0], 1, IntPtr.Zero, 0, out _, IntPtr.Zero);

    /// <summary>null se Windows non sa rispondere (certe unita' di rete).</summary>
    public static long? SpazioLibero(string cartella)
    {
        // La cartella puo' non esistere ancora: conta il primo antenato che c'e'.
        string? esistente = cartella;
        while (esistente is not null && !Directory.Exists(esistente)) esistente = Path.GetDirectoryName(esistente);
        if (esistente is null) return null;
        if (!esistente.EndsWith('\\')) esistente += '\\';
        return GetDiskFreeSpaceExW(esistente, out var liberi, IntPtr.Zero, IntPtr.Zero) ? (long)Math.Min(liberi, long.MaxValue) : null;
    }

    /// <summary>Byte davvero occupati su disco; per un file sparse sono meno della lunghezza.</summary>
    public static long Occupati(string file)
    {
        var bassa = GetCompressedFileSizeW(file, out var alta);
        if (bassa == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return 0;
        return ((long)alta << 32) | bassa;
    }

    public static string CartellaDownloadUtente()
    {
        if (SHGetKnownFolderPath(CartellaDownload, 0, IntPtr.Zero, out var testo) == 0)
        {
            try { if (Marshal.PtrToStringUni(testo) is { Length: > 0 } percorso) return percorso; }
            finally { Marshal.FreeCoTaskMem(testo); }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>I messaggi del motore restano in italiano, virgola compresa, qualunque sia la lingua dell'interfaccia.</summary>
    public static readonly CultureInfo Italiano = CultureInfo.GetCultureInfo("it-IT");

    public static string Quantita(long b) => b switch
    {
        >= 1L << 30 => string.Create(Italiano, $"{b / (double)(1L << 30):0.0} GB"),
        >= 1L << 20 => $"{b / (double)(1L << 20):0} MB",
        _ => $"{Math.Max(1, b >> 10)} KB",
    };

    /// <summary>Antivirus e indicizzatore aprono i file appena creati: un rifiuto breve non e' un errore.</summary>
    public static void ConPazienza(Action azione)
    {
        for (var tentativo = 0; ; tentativo++)
        {
            try { azione(); return; }
            catch (Exception e) when (tentativo < 8 && e is UnauthorizedAccessException or IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) or unchecked((int)0x80070005) })
            {
                Thread.Sleep(25 * (tentativo + 1));
            }
        }
    }
}

/// <summary>File parziale: scritture su offset da molte connessioni, senza posizione condivisa.</summary>
internal sealed class FileParziale : IDisposable
{
    private readonly SafeFileHandle _file;

    private FileParziale(SafeFileHandle file) => _file = file;

    /// <summary>Crea il file vuoto; IOException "esiste gia'" se il nome e' occupato.</summary>
    public static void Crea(string percorso, long? dimensione)
    {
        using var file = File.OpenHandle(percorso, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Disco.RendiSparse(file, true); // exFAT e FAT32 rifiutano: si prosegue con un file normale
        if (dimensione is > 0) RandomAccess.SetLength(file, dimensione.Value);
    }

    public static FileParziale Apri(string percorso)
    {
        try
        {
            SafeFileHandle? file = null;
            Disco.ConPazienza(() => file = File.OpenHandle(percorso, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous));
            return new FileParziale(file!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    public long Lunghezza => RandomAccess.GetLength(_file);

    public void ImpostaLunghezza(long lunghezza)
    {
        try { RandomAccess.SetLength(_file, lunghezza); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { throw ErroreDisco.Da(e); }
    }

    /// <summary>Senza annullamento: una scrittura iniziata deve finire prima che la mappa cambi.</summary>
    public async ValueTask ScriviAsync(ReadOnlyMemory<byte> dati, long posizione)
    {
        try { await RandomAccess.WriteAsync(_file, dati, posizione).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    public async ValueTask<int> LeggiAsync(Memory<byte> dove, long posizione)
    {
        try { return await LeggiTuttoAsync(_file, dove, posizione).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    public static async ValueTask<int> LeggiTuttoAsync(SafeFileHandle file, Memory<byte> dove, long posizione)
    {
        var letti = 0;
        while (letti < dove.Length)
        {
            var n = await RandomAccess.ReadAsync(file, dove[letti..], posizione + letti).ConfigureAwait(false);
            if (n == 0) break;
            letti += n;
        }
        return letti;
    }

    public void Flush()
    {
        try { RandomAccess.FlushToDisk(_file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw ErroreDisco.Da(e); }
    }

    public void Dispose() => _file.Dispose();
}
