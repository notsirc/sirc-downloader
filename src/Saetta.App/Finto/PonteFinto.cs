#if FINTO
using Saetta.Contratti;

namespace Saetta.App;

public sealed class PonteFinto : IPonte
{
    private readonly List<BrowserCollegato> _collegati =
    [
        new("a1", "Chrome", new DateTimeOffset(2026, 11, 3, 18, 20, 0, TimeSpan.FromHours(1))),
        new("b2", "Edge", new DateTimeOffset(2026, 12, 12, 9, 5, 0, TimeSpan.FromHours(1))),
    ];

    public int Porta { get; private set; }
    public Task AvviaAsync(CancellationToken ct = default) { Porta = 47615; return Task.CompletedTask; }
    public IReadOnlyList<BrowserCollegato> Collegati() => _collegati.ToList();
    public Task ScollegaAsync(string id) { _collegati.RemoveAll(b => b.Id == id); return Task.CompletedTask; }
    public Func<string, string, CancellationToken, Task<bool>>? ChiediCollegamento { get; set; }
    public Func<DownloadDalBrowser, Task<bool>>? RiceviDownload { get; set; }
    public ValueTask DisposeAsync() { Porta = 0; return ValueTask.CompletedTask; }
}
#endif
