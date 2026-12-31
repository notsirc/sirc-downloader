using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Saetta.Collaudo;

/// <summary>
/// File finto calcolato al volo: ogni byte dipende solo da seme e posizione, quindi si puo' leggere da qualunque punto
/// (anche oltre 4 GB) senza tenerlo in memoria. Non contiene mai lunghe zone a zero.
/// </summary>
sealed class Contenuto(ulong seme, long dimensione)
{
    private readonly List<(long Da, long A, ulong Seme)> _varianti = [];

    public ulong Seme { get; } = seme;
    public long Dimensione { get; } = dimensione;

    /// <summary>Copia con gli stessi byte tranne l'intervallo indicato.</summary>
    public Contenuto Con(long da, long a, ulong altroSeme)
    {
        var copia = new Contenuto(Seme, Dimensione);
        copia._varianti.AddRange(_varianti);
        copia._varianti.Add((da, a, altroSeme));
        return copia;
    }

    public void Leggi(long posizione, Span<byte> dove)
    {
        Genera(Seme, posizione, dove);
        foreach (var (da, a, altro) in _varianti)
        {
            var inizio = Math.Max(da, posizione);
            var fine = Math.Min(a, posizione + dove.Length);
            if (inizio < fine) Genera(altro, inizio, dove[(int)(inizio - posizione)..(int)(fine - posizione)]);
        }
    }

    private static void Genera(ulong seme, long posizione, Span<byte> dove)
    {
        var indice = (ulong)(posizione >> 3);
        var sfasamento = (int)(posizione & 7);
        Span<byte> parola = stackalloc byte[8];
        if (sfasamento != 0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(parola, Parola(seme, indice++));
            var n = Math.Min(8 - sfasamento, dove.Length);
            parola.Slice(sfasamento, n).CopyTo(dove);
            dove = dove[n..];
        }
        var parole = MemoryMarshal.Cast<byte, ulong>(dove);
        for (var i = 0; i < parole.Length; i++) parole[i] = Parola(seme, indice++);
        var resto = dove[(parole.Length * 8)..];
        if (resto.Length > 0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(parola, Parola(seme, indice));
            parola[..resto.Length].CopyTo(resto);
        }
    }

    private static ulong Parola(ulong seme, ulong indice)
    {
        var z = seme * 0xD1342543DE82EF95UL + (indice + 1) * 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public byte[] Impronta(HashAlgorithmName algoritmo)
    {
        using var calcolo = IncrementalHash.CreateHash(algoritmo);
        var blocco = new byte[1 << 20];
        for (long p = 0; p < Dimensione; p += blocco.Length)
        {
            var n = (int)Math.Min(blocco.Length, Dimensione - p);
            Leggi(p, blocco.AsSpan(0, n));
            calcolo.AppendData(blocco, 0, n);
        }
        return calcolo.GetHashAndReset();
    }

    public string Sha256 => Convert.ToHexString(Impronta(HashAlgorithmName.SHA256));

    public byte[] Byte()
    {
        var tutto = new byte[Dimensione];
        Leggi(0, tutto);
        return tutto;
    }

    /// <summary>null se il file e' identico (SHA-256), altrimenti dove e come differisce.</summary>
    public string? Confronta(string percorso, Contenuto? altro = null)
    {
        using var file = Apri(percorso);
        var impronta = Convert.ToHexString(SHA256.HashData(file));
        if (file.Length == Dimensione && impronta == Sha256) return null;

        var problemi = new List<string>();
        if (file.Length != Dimensione) problemi.Add($"lunghezza {file.Length} invece di {Dimensione}");
        var diverse = Differenze(file, 0, Math.Min(file.Length, Dimensione), altro);
        if (diverse is not null) problemi.Add(diverse);
        return "SHA-256 diverso: " + string.Join("; ", problemi);
    }

    /// <summary>Controlla solo un intervallo di un file parziale; null se uguale.</summary>
    public string? ConfrontaTratto(string percorso, long da, long a)
    {
        using var file = Apri(percorso);
        if (file.Length < a) return $"il file e' lungo {file.Length}, ma dovrebbe contenere i byte fino a {a}";
        return Differenze(file, da, a, null);
    }

    private static FileStream Apri(string percorso) =>
        new(percorso, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    private string? Differenze(FileStream file, long da, long a, Contenuto? altro)
    {
        var letti = new byte[1 << 16];
        var attesi = new byte[1 << 16];
        long prima = -1, ultima = -1, quanti = 0, zeri = 0, delAltro = 0;
        file.Position = da;
        for (var p = da; p < a;)
        {
            var n = file.ReadAtLeast(letti.AsSpan(0, (int)Math.Min(letti.Length, a - p)), 1, false);
            if (n == 0) break;
            Leggi(p, attesi.AsSpan(0, n));
            if (!letti.AsSpan(0, n).SequenceEqual(attesi.AsSpan(0, n)))
            {
                var diAltro = new byte[n];
                altro?.Leggi(p, diAltro);
                for (var i = 0; i < n; i++)
                {
                    if (letti[i] == attesi[i]) continue;
                    if (prima < 0) prima = p + i;
                    ultima = p + i;
                    quanti++;
                    if (letti[i] == 0) zeri++;
                    if (altro is not null && letti[i] == diAltro[i]) delAltro++;
                }
            }
            p += n;
        }
        if (quanti == 0) return null;
        var testo = $"{quanti} byte sbagliati tra {prima} e {ultima}, di cui {zeri} a zero";
        return altro is null ? testo : testo + $" e {delAltro} appartenenti all'altro file";
    }
}
