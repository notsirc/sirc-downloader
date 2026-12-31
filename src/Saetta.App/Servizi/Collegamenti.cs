using System.Text.RegularExpressions;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>Riconosce i link http/https in un testo e ne ricava nome e host da mostrare.</summary>
public static partial class Collegamenti
{
    public sealed record Letti(IReadOnlyList<string> Link, int RigheNonValide);

    public static bool Valido(string? testo) =>
        testo is { Length: > 0 and <= 32_768 }
        && !testo.Any(char.IsWhiteSpace)
        && Uri.TryCreate(testo, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0;

    /// <summary>Un link per riga; i doppioni si contano una volta sola.</summary>
    public static Letti Leggi(string? testo)
    {
        var link = new List<string>();
        var visti = new HashSet<string>(StringComparer.Ordinal);
        var sbagliate = 0;
        foreach (var riga in (testo ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pulita = riga.Trim('<', '>', '"');
            if (!Valido(pulita)) sbagliate++;
            else if (visti.Add(pulita)) link.Add(pulita);
        }
        return new Letti(link, sbagliate);
    }

    public static string Host(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "";

    public static string? NomeDaUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var ultimo = Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/').Split('/')[^1]);
        var pulito = string.Concat(ultimo.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        return pulito.Length == 0 ? null : pulito;
    }

    private static readonly HashSet<string> Estensioni = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".xz", ".zst", ".bz2", ".tgz", ".iso", ".img", ".exe", ".msi", ".msix", ".apk", ".deb", ".rpm",
        ".appimage", ".dmg", ".pkg", ".jar", ".pdf", ".epub", ".mp4", ".mkv", ".avi", ".mov", ".webm", ".mp3", ".flac", ".wav", ".ogg",
        ".bin", ".gguf", ".safetensors", ".vhdx", ".cab", ".whl", ".nupkg",
    };

    /// <summary>Vale per la sorveglianza degli appunti: solo indirizzi che finiscono con un'estensione da scaricare.</summary>
    public static bool SembraUnFile(string url) => NomeDaUrl(url) is { } nome && Estensioni.Contains(Path.GetExtension(nome));

    [GeneratedRegex(@"\s*\(\d+\)(?=(\.[^.]*)?$)")]
    private static partial Regex Copia();

    private static string Normalizza(string nome) => Copia().Replace(nome.Trim(), "").ToLowerInvariant();

    /// <summary>Il download arrivato dal browser puo' essere il link nuovo di <paramref name="voce"/>: stessa dimensione o stesso nome.</summary>
    public static bool Compatibile(VoceDownload voce, RichiestaDownload arrivata)
    {
        if (voce.Dimensione is > 0 and var attesa && arrivata.DimensioneNota == attesa) return true;
        var nome = arrivata.NomeFile ?? NomeDaUrl(arrivata.Url);
        return !string.IsNullOrWhiteSpace(nome) && Normalizza(nome) == Normalizza(voce.NomeFile);
    }

    /// <summary>Un link incollato a mano eredita dalla voce la sola pagina di origine.</summary>
    public static RichiestaDownload DaIncollato(string url, VoceDownload voce) => new() { Url = url, PaginaOrigine = voce.PaginaOrigine, Referer = voce.PaginaOrigine };
}
