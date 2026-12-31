using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Saetta.Contratti;

namespace Saetta.App;

/// <summary>
/// Una sola istanza per utente. Il secondo avvio consegna i suoi link al primo con una named pipe riservata allo stesso utente e termina.
/// </summary>
public sealed class IstanzaUnica : IDisposable
{
    private const int MessaggioMassimo = 256 * 1024;
    private readonly string _nome;
    private readonly CancellationTokenSource _fine = new();
    private Mutex? _mutex;

    /// <summary>La prima istanza ha confermato di aver ricevuto il messaggio.</summary>
    public bool Consegnato { get; private set; }

    /// <summary>Arriva da un thread del pool.</summary>
    public event Action<Argomenti>? SecondoAvvio;

    public IstanzaUnica(string? suffisso = null)
    {
        using var utente = WindowsIdentity.GetCurrent();
        var impronta = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(utente.User?.Value ?? "")))[..16];
        _nome = $"{Marchio.IdTecnico}-{impronta}{suffisso}";
    }

    /// <summary>
    /// true = siamo i primi. false = la prima istanza ha ricevuto il messaggio.
    /// Se la prima sta uscendo (mutex occupato ma nessuno risponde) si aspetta che liberi il posto.
    /// </summary>
    public bool Entra(Argomenti argomenti, TimeSpan attesaMassima)
    {
        var mutex = new Mutex(false, @"Local\" + _nome);
        var scadenza = DateTime.UtcNow + attesaMassima;
        do
        {
            bool nostro;
            try { nostro = mutex.WaitOne(250); }
            catch (AbandonedMutexException) { nostro = true; } // La precedente e' stata interrotta: il posto e' libero.
            if (nostro)
            {
                _mutex = mutex;
                return true;
            }
            if (Consegnato = Consegna(argomenti)) break;
        }
        while (DateTime.UtcNow < scadenza);
        mutex.Dispose();
        return false;
    }

    private bool Consegna(Argomenti argomenti)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _nome, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            // Windows lascia passare in primo piano solo chi ne riceve il permesso dal processo appena avviato dall'utente.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var processo)) AllowSetForegroundWindow(processo);
            var corpo = JsonSerializer.SerializeToUtf8Bytes(argomenti);
            using var scrittore = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
            scrittore.Write(corpo.Length);
            scrittore.Write(corpo);
            scrittore.Flush();
            return pipe.ReadByte() == 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    public void Ascolta() => _ = Task.Run(async () =>
    {
        while (!_fine.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_nome, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_fine.Token);
                using var limite = CancellationTokenSource.CreateLinkedTokenSource(_fine.Token);
                limite.CancelAfter(TimeSpan.FromSeconds(3));
                var testa = new byte[4];
                await pipe.ReadExactlyAsync(testa, limite.Token);
                var lunghezza = BitConverter.ToInt32(testa);
                if (lunghezza is <= 0 or > MessaggioMassimo) continue;
                var corpo = new byte[lunghezza];
                await pipe.ReadExactlyAsync(corpo, limite.Token);
                var ricevuti = JsonSerializer.Deserialize<Argomenti>(corpo);
                await pipe.WriteAsync(new byte[] { 1 }, limite.Token);
                await pipe.FlushAsync(limite.Token);
                // I link si ricontrollano: il messaggio arriva comunque da un altro processo.
                if (ricevuti is not null) SecondoAvvio?.Invoke(new Argomenti(ricevuti.Ridotto, (ricevuti.Link ?? []).Where(Collegamenti.Valido).Take(100).ToList(), ricevuti.Esci));
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                if (e is IOException or UnauthorizedAccessException) await Task.Delay(200);
            }
        }
    });

    /// <summary>Da chiamare appena inizia l'uscita, cosi' un nuovo avvio aspetta il mutex invece di parlare a chi sta chiudendo.</summary>
    public void SmettiDiAscoltare() => _fine.Cancel();

    /// <summary>Va chiamato dallo stesso thread di <see cref="Entra"/>.</summary>
    public void Dispose()
    {
        _fine.Cancel();
        if (_mutex is null) return;
        try { _mutex.ReleaseMutex(); }
        catch (ApplicationException) { }
        _mutex.Dispose();
        _mutex = null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processo);
}
