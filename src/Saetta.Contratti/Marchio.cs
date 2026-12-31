using System.Reflection;

namespace Saetta.Contratti;

/// <summary>
/// Nome visibile e identificativi tecnici. "Saetta" e' solo il nome in codice: l'utente non lo vede mai.
/// </summary>
public static class Marchio
{
    /// <summary>Nome mostrato ovunque. Viene da nome-app.txt: non scriverlo mai a mano nei testi.</summary>
    public static string Nome { get; } = Dato("NomeApp") ?? "Downloader";

    /// <summary>Tre numeri, per esempio "1.1.0".</summary>
    public static string Versione { get; } = typeof(Marchio).Assembly.GetName().Version!.ToString(3);

    /// <summary>"utente/repository" da github.txt; null finche' il programma non e' pubblicato.</summary>
    public static string? Repository { get; } = Dato("RepositoryGitHub") is { } r && !r.StartsWith("DA-DEFINIRE", StringComparison.Ordinal) ? r : null;

    /// <summary>Chi va citato: e' il nome utente GitHub.</summary>
    public static string? Autore { get; } = Repository?.Split('/')[0];

    public static string? Pagina { get; } = Repository is null ? null : "https://github.com/" + Repository;

    /// <summary>Verifica la firma degli aggiornamenti; null se non e' mai stato creato un rilascio.</summary>
    public static string? ChiavePubblica { get; } = Dato("ChiavePubblica");

    /// <summary>
    /// Identificativo fisso per mutex, pipe, protocollo e avvio automatico.
    /// Non cambia con il nome, altrimenti si perderebbero collegamenti e istanza unica.
    /// </summary>
    public const string IdTecnico = "Saetta";

    /// <summary>Estensione dei file parziali. Fissa per lo stesso motivo: un cambio di nome non deve rompere la ripresa.</summary>
    public const string EstensioneParziale = ".incompleto";

    private static string? Dato(string chiave) => typeof(Marchio).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == chiave)?.Value is { Length: > 0 } valore ? valore : null;
}
