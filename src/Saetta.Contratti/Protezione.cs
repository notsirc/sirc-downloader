using System.Runtime.InteropServices;

namespace Saetta.Contratti;

/// <summary>
/// Cifra con DPAPI cookie, intestazioni e token salvati su disco: li legge solo lo stesso utente Windows su questo PC.
/// </summary>
public static class Protezione
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Lunghezza; public IntPtr Dati; }

    private const int SenzaInterfaccia = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob dentro, string? descrizione, IntPtr entropia, IntPtr riservato, IntPtr prompt, int opzioni, out Blob fuori);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob dentro, IntPtr descrizione, IntPtr entropia, IntPtr riservato, IntPtr prompt, int opzioni, out Blob fuori);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memoria);

    public static string Cifra(string testo) =>
        Convert.ToBase64String(Trasforma(System.Text.Encoding.UTF8.GetBytes(testo), cifra: true));

    /// <summary>null se il dato e' rovinato o appartiene a un altro utente o PC.</summary>
    public static string? Decifra(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try { return System.Text.Encoding.UTF8.GetString(Trasforma(Convert.FromBase64String(base64), cifra: false)); }
        catch (Exception e) when (e is FormatException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static byte[] Trasforma(byte[] dati, bool cifra)
    {
        var maniglia = GCHandle.Alloc(dati, GCHandleType.Pinned);
        try
        {
            var dentro = new Blob { Lunghezza = dati.Length, Dati = maniglia.AddrOfPinnedObject() };
            var riuscito = cifra
                ? CryptProtectData(ref dentro, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, SenzaInterfaccia, out var fuori)
                : CryptUnprotectData(ref dentro, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, SenzaInterfaccia, out fuori);
            if (!riuscito) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var risultato = new byte[fuori.Lunghezza];
                Marshal.Copy(fuori.Dati, risultato, 0, fuori.Lunghezza);
                return risultato;
            }
            finally { LocalFree(fuori.Dati); }
        }
        finally { maniglia.Free(); }
    }
}
