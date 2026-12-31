using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Saetta.Contratti;

namespace Saetta.Ponte;

/// <summary>Browser collegati, salvati in browser.json. Del token resta solo l'hash SHA-256.</summary>
internal sealed class RegistroBrowser
{
    private const int MassimoBrowser = 20;
    private const int ByteToken = 32;

    public sealed record Voce(string Id, string Nome, string Origine, string ImprontaToken, DateTimeOffset CollegatoIl);

    private static readonly JsonSerializerOptions Formato = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Lock _blocco = new();
    private readonly string _percorso;
    private readonly List<Voce> _voci;

    public RegistroBrowser(string cartellaDati)
    {
        _percorso = Path.Combine(cartellaDati, "browser.json");
        _voci = Carica(_percorso);
    }

    public IReadOnlyList<BrowserCollegato> Elenco()
    {
        lock (_blocco) return [.. _voci.Select(v => new BrowserCollegato(v.Id, v.Nome, v.CollegatoIl))];
    }

    /// <summary>Restituisce il token in chiaro: e' l'unico momento in cui esiste nell'app.</summary>
    public (string Id, string Token) Aggiungi(string nome, string origine)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ByteToken));
        var voce = new Voce(Guid.NewGuid().ToString("N"), nome, origine, Convert.ToHexString(Impronta(token)), DateTimeOffset.Now);
        lock (_blocco)
        {
            // Stessa origine non vuol dire stesso browser: Chrome, Edge e i vari profili condividono l'ID dell'estensione.
            List<Voce> nuove = [.. _voci.TakeLast(MassimoBrowser - 1), voce];
            Salva(nuove);
            Sostituisci(nuove);
        }
        return (voce.Id, token);
    }

    public void Togli(string id)
    {
        lock (_blocco)
        {
            List<Voce> nuove = [.. _voci.Where(v => v.Id != id)];
            if (nuove.Count == _voci.Count) return;
            // Prima la memoria: anche se il disco da' errore, da ora il token non vale piu'.
            Sostituisci(nuove);
            Salva(nuove);
        }
    }

    /// <summary>Il browser a cui appartiene il token, solo se arriva dalla stessa origine che lo ha ottenuto.</summary>
    public Voce? Verifica(string? origine, string? autorizzazione)
    {
        const string prefisso = "Bearer ";
        if (origine is null || autorizzazione is null || !autorizzazione.StartsWith(prefisso, StringComparison.Ordinal)) return null;

        var impronta = Impronta(autorizzazione[prefisso.Length..]);
        Voce? trovata = null;
        lock (_blocco)
        {
            // Nessuna uscita anticipata: il tempo non deve dire quale voce somiglia.
            foreach (var voce in _voci)
                if (CryptographicOperations.FixedTimeEquals(impronta, Convert.FromHexString(voce.ImprontaToken)) & voce.Origine == origine)
                    trovata = voce;
        }
        return trovata;
    }

    private static byte[] Impronta(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private void Sostituisci(List<Voce> nuove)
    {
        _voci.Clear();
        _voci.AddRange(nuove);
    }

    private void Salva(List<Voce> voci)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_percorso)!);
        var temporaneo = _percorso + ".tmp";
        using (var file = new FileStream(temporaneo, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, voci, Formato);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporaneo, _percorso, overwrite: true);
    }

    private static List<Voce> Carica(string percorso)
    {
        try
        {
            if (!File.Exists(percorso)) return [];
            var voci = JsonSerializer.Deserialize<List<Voce?>>(File.ReadAllBytes(percorso), Formato) ?? [];
            return [.. voci.OfType<Voce>().Where(Valida)];
        }
        catch (JsonException)
        {
            // File rovinato: si tiene da parte e si riparte senza browser collegati.
            try { File.Move(percorso, percorso + ".rovinato", overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool Valida(Voce v) =>
        !string.IsNullOrEmpty(v.Id) && !string.IsNullOrEmpty(v.Nome) && !string.IsNullOrEmpty(v.Origine)
        && v.ImprontaToken is { Length: SHA256.HashSizeInBytes * 2 } && v.ImprontaToken.All(char.IsAsciiHexDigit);
}
