// Solo per prove.ps1: si comporta come Downloader.exe visto dall'installer, con i guasti decisi alla compilazione.
using System;
using System.IO;
using System.Threading;

static class ProgrammaFinto
{
    static int Main(string[] a)
    {
        var qui = AppDomain.CurrentDomain.BaseDirectory;
        if (a.Length > 0 && a[0] == "--controllo") return Guasti.Controllo;
        using (var esci = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\finto-" + qui.ToLowerInvariant().Replace('\\', '/')))
        {
            if (a.Length > 0 && a[0] == "--esci") { if (Guasti.CapisceEsci) esci.Set(); return 0; }
            Directory.CreateDirectory(Path.Combine(qui, "dati"));
            File.AppendAllText(Path.Combine(qui, "dati", "avvii.txt"), Guasti.Versione + "\n");
            if (Guasti.Avvio != 0) return Guasti.Avvio;
            esci.WaitOne(TimeSpan.FromMinutes(3));
            return 0;
        }
    }
}
