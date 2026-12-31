using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using static Saetta.Collaudo.Banco;

namespace Saetta.Collaudo;

/// <summary>Il server dei guasti provato con un HttpClient: se sbaglia lui, le altre prove non valgono nulla.</summary>
static class ProveServer
{
    private static HttpClient Client() => new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });

    private static HttpRequestMessage Chiedi(string url, long da, long? a, string? ifRange = null)
    {
        var q = new HttpRequestMessage(HttpMethod.Get, url);
        q.Headers.Range = new RangeHeaderValue(da, a);
        if (ifRange is not null) q.Headers.TryAddWithoutValidation("If-Range", ifRange);
        return q;
    }

    [Prova("00-server-contenuto")]
    static Task Contenuto(Banco b)
    {
        var c = b.NuovoContenuto(100_003).Con(50_001, 50_017, 7);
        var tutto = c.Byte();
        for (var i = 0; i < 300; i++)
        {
            var da = b.Caso.Next(0, tutto.Length);
            var pezzo = new byte[b.Caso.Next(0, Math.Min(5000, tutto.Length - da) + 1)];
            c.Leggi(da, pezzo);
            Esigi(pezzo.AsSpan().SequenceEqual(tutto.AsSpan(da, pezzo.Length)), $"lettura non coerente da {da}, {pezzo.Length} byte");
        }
        Esigi(c.Sha256 == Convert.ToHexString(SHA256.HashData(tutto)), "impronta non coerente");
        var file = Path.Combine(b.Cartella, "x");
        File.WriteAllBytes(file, tutto);
        Esigi(c.Confronta(file) is null, "un file uguale risulta diverso");
        tutto[77_777] ^= 1;
        File.WriteAllBytes(file, tutto);
        Esigi(c.Confronta(file)?.Contains("1 byte sbagliati tra 77777 e 77777") == true, $"un byte sbagliato non viene trovato: {c.Confronta(file)}");
        return Task.CompletedTask;
    }

    [Prova("00-server-intervalli")]
    static async Task Intervalli(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(1_000_000);
        var r = s.Pubblica("/f", c);
        using var http = Client();
        var tutto = await http.GetByteArrayAsync(r.Url);
        Esigi(tutto.AsSpan().SequenceEqual(c.Byte()), "200 completo sbagliato");

        using (var p = await http.SendAsync(Chiedi(r.Url, 1000, 1999)))
        {
            Esigi(p.StatusCode == HttpStatusCode.PartialContent && p.Content.Headers.ContentRange?.ToString() == "bytes 1000-1999/1000000", $"206 sbagliato: {p}");
            Esigi((await p.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(tutto.AsSpan(1000, 1000)), "byte del 206 sbagliati");
        }
        using (var p = await http.SendAsync(Chiedi(r.Url, 1_000_000, null))) Esigi((int)p.StatusCode == 416, "416 mancante");
        using (var p = await http.SendAsync(Chiedi(r.Url, 5, 9, r.Edizione!.ETag))) Esigi((int)p.StatusCode == 206, "If-Range giusto rifiutato");
        using (var p = await http.SendAsync(Chiedi(r.Url, 5, 9, "\"altro\""))) Esigi((int)p.StatusCode == 200, "If-Range sbagliato accettato");
        using (var p = await http.GetAsync(s.BaseLocalhost + "/f")) Esigi(p.IsSuccessStatusCode, "localhost non risponde");
        using (var p = await http.GetAsync(s.Base + "/manca")) Esigi((int)p.StatusCode == 404, "404 mancante");
        Esigi(r.Richieste.Count == 6 && r.Richieste[1].Inviati == 1000 && r.Richieste[1].Range == "bytes=1000-1999", "registro delle richieste sbagliato");
    }

    [Prova("00-server-guasti")]
    static async Task Guasti(Banco b)
    {
        var s = b.NuovoServer();
        var c = b.NuovoContenuto(500_000);
        var r = s.Pubblica("/f", c);
        using var http = Client();
        async Task<bool> Cade(Action<Richiesta, Piano> guasto)
        {
            r.Modifica = guasto;
            try { return (await http.GetByteArrayAsync(r.Url)).Length != 500_000; }
            catch (Exception e) when (e is HttpRequestException or IOException) { return true; }
        }
        Esigi(await Cade((_, p) => p.TagliaDopo = 1000), "RST non arrivato");
        Esigi(await Cade((_, p) => { p.TagliaDopo = 1000; p.Brusco = false; }), "FIN anticipato non arrivato");
        Esigi(await Cade((_, p) => { p.Chunked = true; p.TagliaDopo = 1000; p.Brusco = false; }), "chunked troncato non arrivato");
        Esigi(!await Cade((_, p) => p.Chunked = true), "chunked completo sbagliato");
        Esigi(!await Cade((_, p) => p.DichiaraLunghezza = false), "risposta senza lunghezza sbagliata");
        r.Modifica = (_, p) => p.MutaDopo = 1000;
        using (var stop = new CancellationTokenSource(700))
        {
            try { await http.GetByteArrayAsync(r.Url, stop.Token); throw new ProvaFallita("la connessione muta ha risposto"); }
            catch (OperationCanceledException) { }
        }
        r.Modifica = (_, p) => p.Reindirizza("/altrove");
        using (var p = await http.GetAsync(r.Url)) Esigi((int)p.StatusCode == 302 && p.Headers.Location?.ToString() == "/altrove", "302 sbagliato");

        r.Modifica = null;
        s.Spegni();
        try { await http.GetByteArrayAsync(r.Url); throw new ProvaFallita("il server spento risponde"); } catch (HttpRequestException) { }
        s.Riaccendi();
        Esigi((await http.GetByteArrayAsync(r.Url)).AsSpan().SequenceEqual(c.Byte()), "dopo la riaccensione risponde male");
    }

    [Prova("00-server-velocita", DaSola = true)]
    static async Task Velocita(Banco b)
    {
        var s = b.NuovoServer();
        var r = s.Pubblica("/f", b.NuovoContenuto(1_000_000), velocita: 1_000_000);
        r.MassimoInsieme = 3;
        using var http = Client();
        var orologio = System.Diagnostics.Stopwatch.StartNew();
        var stati = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ => { using var p = await http.GetAsync(r.Url); return (int)p.StatusCode; }));
        var secondi = orologio.Elapsed.TotalSeconds;
        Esigi(stati.Count(x => x == 200) == 3 && stati.Count(x => x == 503) == 2, $"limite di connessioni sbagliato: {string.Join(",", stati)}");
        Esigi(secondi is > 0.8 and < 1.6, $"1 MB a 1 MB/s in {secondi:0.00} s");
        Esigi(r.PiccoDati == 3, $"picco {r.PiccoDati}");
    }
}
