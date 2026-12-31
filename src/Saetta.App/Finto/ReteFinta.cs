#if FINTO
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Saetta.App;

/// <summary>GitHub finto: un rilascio firmato con una chiave creata al momento. Nessuna richiesta esce dal PC.</summary>
public sealed class ReteFinta : HttpMessageHandler
{
    private readonly ECDsa _chiave = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public List<HttpRequestMessage> Richieste { get; } = [];
    public string Versione { get; set; } = "v1.2.0";
    public string? Novita { get; set; } = "- Ripresa più **rapida** dopo una caduta di rete\n- Nuovo pulsante `?`";
    public byte[] Programma { get; set; } = [1, 2, 3];
    public byte[]? Firma { get; set; }
    public bool SenzaFile { get; set; }
    public HttpStatusCode Stato { get; set; } = HttpStatusCode.OK;
    public string? Corpo { get; set; }
    public bool Irraggiungibile { get; set; }

    public Aggiornamenti Crea(string installata) =>
        new("esempio/progetto", Convert.ToBase64String(_chiave.ExportSubjectPublicKeyInfo()), this) { Installata = Version.Parse(installata) };

    public byte[] Firmato(byte[] dati) => _chiave.SignData(dati, HashAlgorithmName.SHA256);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage richiesta, CancellationToken ct)
    {
        Richieste.Add(richiesta);
        if (Irraggiungibile) throw new HttpRequestException("No such host is known.");
        var indirizzo = richiesta.RequestUri!.AbsoluteUri;
        HttpContent contenuto = indirizzo.EndsWith(".firma") ? new StringContent(Convert.ToBase64String(Firma ?? Firmato(Programma)))
            : indirizzo.EndsWith(".exe") ? new ByteArrayContent(Programma)
            : new StringContent(Corpo ?? Rilascio(), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        return Task.FromResult(new HttpResponseMessage(indirizzo.Contains("api.github.com") ? Stato : HttpStatusCode.OK) { Content = contenuto, RequestMessage = richiesta });
    }

    private string Rilascio()
    {
        const string cartella = "https://github.com/esempio/progetto/releases/download/x/";
        string[] nomi = SenzaFile ? ["Sorgenti.zip"] : ["Sorgenti.zip", "Installa-Prova.exe", "Installa-Prova.exe.firma"];
        return JsonSerializer.Serialize(new { tag_name = Versione, body = Novita, assets = nomi.Select(n => new { name = n, browser_download_url = cartella + n }) });
    }
}
#endif
