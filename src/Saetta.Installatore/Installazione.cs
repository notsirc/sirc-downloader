using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using static Saetta.App.Lingua;

/// <summary>Il programma da sostituire e' aperto e non si e' chiuso: si avvisa e si riprova, non si termina mai di forza.</summary>
sealed class ProgrammaAperto : Exception
{
    public ProgrammaAperto() : base(T($"{Dati.Nome} è ancora aperto. Chiudilo dall'icona vicino all'orologio, con «Esci», poi premi Riprova.")) { }
}

/// <summary>
/// Installa, aggiorna e toglie il programma, tutto nella cartella dell'utente e senza permessi di amministratore.
/// La versione vecchia resta da parte finche' la nuova non e' al suo posto e non si e' avviata: se qualcosa va storto torna quella di prima.
/// La sottocartella "dati" (elenco dei download, impostazioni) non viene mai toccata, salvo richiesta esplicita quando si disinstalla.
/// </summary>
sealed class Installazione
{
    private const string Eseguibile = "Downloader.exe", Elenco = "file-installati.txt", CartellaDati = "dati";
    private const string ChiaveProgrammi = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Dati.IdTecnico;
    private const string ChiaveAvvio = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string Cartella { get; }
    public Action<string, double> Avanza = (_, __) => { };
    private readonly List<string> _aggiunti = new List<string>();

    private string Programma => Path.Combine(Cartella, Eseguibile);
    private string Nuovo => Path.Combine(Cartella, ".nuovo");
    private string Precedente => Path.Combine(Cartella, ".precedente");

    public Installazione(string cartella) => Cartella = Path.GetFullPath(cartella).TrimEnd('\\');

    public static bool HaContenuto => Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("contenuto.zip");

    public static string CartellaPredefinita =>
        Leggi(ChiaveProgrammi, "InstallLocation") is { Length: > 0 } gia && File.Exists(Path.Combine(gia, Eseguibile)) ? gia
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Dati.Nome);

    public bool Esiste => File.Exists(Programma);

    /// <summary>null se la cartella va bene. Mai mescolarsi a file che non sono del programma.</summary>
    public string Problema()
    {
        if (Cartella.Length <= 3) return T("Scegli una cartella, non un disco intero.");
        if (File.Exists(Cartella)) return T("Qui c'è già un file con questo nome.");
        if (!Directory.Exists(Cartella) || Esiste || Directory.Exists(Precedente)) return null;
        return Directory.EnumerateFileSystemEntries(Cartella).All(v => Path.GetFileName(v) is ".nuovo" or CartellaDati) ? null
            : T("Questa cartella contiene già altri file. Scegline una vuota.");
    }

    // ---- Installa e aggiorna ----

    public void Installa(bool attendiUscita)
    {
        if (Problema() is { } problema) throw new IOException(problema);
        Avanza(T("Controllo i file"), 0);
        ControllaContenuto();
        Directory.CreateDirectory(Cartella);
        RimettiPrecedente(); // Solo se un'installazione e' stata interrotta a meta'.
        Elimina(Nuovo);
        try
        {
            Estrai();
            Avanza(T("Provo la nuova versione"), 0.8);
            Prova();
            Avanza(T("Aspetto che il programma si chiuda"), 0.85);
            Chiudi(attendiUscita);
            Avanza(T("Sostituisco i file"), 0.9);
            Scambia();
        }
        finally { Tenta(() => Elimina(Nuovo)); }
    }

    /// <summary>L'impronta e' scritta nell'installer: un download rovinato si scopre prima di toccare qualsiasi cosa.</summary>
    private static void ControllaContenuto()
    {
        using (var flusso = Contenuto())
        using (var sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(flusso)).Replace("-", "") != Dati.Impronta)
                throw new InvalidDataException(T("Questo installer è rovinato, forse il download non è finito bene. Scaricalo di nuovo."));
    }

    private static Stream Contenuto() => Assembly.GetExecutingAssembly().GetManifestResourceStream("contenuto.zip");

    private void Estrai()
    {
        using (var flusso = Contenuto())
        using (var zip = new ZipArchive(flusso))
        {
            var radice = Nuovo + "\\";
            double totale = zip.Entries.Sum(v => v.Length) + 1, fatti = 0;
            foreach (var voce in zip.Entries)
            {
                var file = Path.GetFullPath(Path.Combine(Nuovo, voce.FullName));
                if (!file.StartsWith(radice, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(T("Questo installer contiene un percorso non valido."));
                if (file.EndsWith("\\")) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                voce.ExtractToFile(file);
                fatti += voce.Length;
                Avanza(T("Copio i file"), 0.05 + 0.75 * fatti / totale);
            }
        }
    }

    /// <summary>La nuova versione si avvia davvero su questo PC? Meglio saperlo prima di togliere la vecchia.</summary>
    private void Prova()
    {
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Nuovo, Eseguibile), "--controllo") { UseShellExecute = false, WorkingDirectory = Nuovo }))
        {
            if (!p.WaitForExit(60000)) { Tenta(p.Kill); throw new IOException(T("La nuova versione non risponde su questo PC: non ho cambiato nulla.")); }
            if (p.ExitCode != 0) throw new IOException(T($"La nuova versione non si avvia su questo PC (codice {p.ExitCode}): non ho cambiato nulla."));
        }
    }

    private void Scambia()
    {
        var nuovi = Directory.EnumerateFileSystemEntries(Nuovo).Select(Path.GetFileName).ToList();
        var vecchi = Installati().Union(nuovi, StringComparer.OrdinalIgnoreCase).Where(v => Presente(Path.Combine(Cartella, v))).ToList();
        _aggiunti.Clear();
        _aggiunti.AddRange(nuovi.Except(vecchi, StringComparer.OrdinalIgnoreCase));
        Directory.CreateDirectory(Precedente);
        File.SetAttributes(Precedente, FileAttributes.Directory | FileAttributes.Hidden);
        try
        {
            foreach (var v in vecchi) Sposta(Path.Combine(Cartella, v), Path.Combine(Precedente, v));
            foreach (var v in nuovi) Sposta(Path.Combine(Nuovo, v), Path.Combine(Cartella, v));
        }
        catch
        {
            RimettiPrecedente();
            throw;
        }
    }

    /// <summary>Rimette la versione messa da parte. Si puo' ripetere: se si interrompe, la volta dopo finisce il lavoro.</summary>
    public void RimettiPrecedente()
    {
        if (!Directory.Exists(Precedente)) return;
        foreach (var v in _aggiunti) Elimina(Path.Combine(Cartella, v));
        foreach (var voce in Directory.GetFileSystemEntries(Precedente))
        {
            var posto = Path.Combine(Cartella, Path.GetFileName(voce));
            Elimina(posto);
            Sposta(voce, posto);
        }
        Elimina(Precedente);
    }

    public void DimenticaPrecedente() => Tenta(() => Elimina(Precedente));

    /// <summary>Nomi in cima alla cartella che appartengono al programma. "dati" non puo' mai farne parte.</summary>
    private IEnumerable<string> Installati()
    {
        var elenco = Path.Combine(Cartella, Elenco);
        if (!File.Exists(elenco)) return Enumerable.Empty<string>();
        return File.ReadAllLines(elenco, Encoding.UTF8).Select(r => r.Trim())
            .Where(r => r.Length > 0 && r.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && r != "." && r != ".." && !r.Equals(CartellaDati, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // ---- Programma aperto ----

    private static IEnumerable<(Process Processo, string File)> Aperti()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Eseguibile)))
        {
            string file = null;
            Tenta(() => file = p.MainModule.FileName); // Di un altro utente, o gia' uscito.
            if (file != null) yield return (p, file);
        }
    }

    private bool Aperto => Aperti().Any(a => a.File.Equals(Programma, StringComparison.OrdinalIgnoreCase));

    /// <summary>Un'altra copia dello stesso programma, in un'altra cartella: risponderebbe lei al posto di quella appena installata.</summary>
    public string AltraCopia()
    {
        foreach (var (_, file) in Aperti())
            if (!file.Equals(Programma, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(Path.GetDirectoryName(file), Dati.IdTecnico + ".Contratti.dll")))
                return Path.GetDirectoryName(file);
        return null;
    }

    private void Chiudi(bool attendiUscita)
    {
        if (attendiUscita) Aspetta(() => !Aperto, 30);
        if (!Aperto) return;
        // Dalla 1.1 il programma si chiude a richiesta, mettendo al sicuro i download. Prima di allora lo chiude l'utente.
        var info = FileVersionInfo.GetVersionInfo(Programma);
        if (new Version(info.FileMajorPart, info.FileMinorPart) >= new Version(1, 1))
        {
            using (Process.Start(new ProcessStartInfo(Programma, "--esci") { UseShellExecute = false, WorkingDirectory = Cartella })) { }
            Aspetta(() => !Aperto, 30);
        }
        if (Aperto) throw new ProgrammaAperto();
    }

    /// <summary>false se si e' chiuso subito con un errore.</summary>
    public bool Apri(int secondi)
    {
        using (var p = Process.Start(new ProcessStartInfo(Programma) { UseShellExecute = false, WorkingDirectory = Cartella }))
            return !p.WaitForExit(secondi * 1000) || p.ExitCode == 0;
    }

    // ---- Windows: menu Start, desktop, elenco delle app ----

    public bool Registrata => string.Equals(Leggi(ChiaveProgrammi, "InstallLocation")?.TrimEnd('\\'), Cartella, StringComparison.OrdinalIgnoreCase);

    public void Registra(bool collegamenti, bool desktop)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(ChiaveProgrammi))
        {
            var disinstalla = $"\"{Path.Combine(Cartella, "Disinstalla.exe")}\"";
            k.SetValue("DisplayName", Dati.Nome);
            k.SetValue("DisplayVersion", Dati.Versione);
            k.SetValue("Publisher", Dati.Autore);
            k.SetValue("DisplayIcon", Programma);
            k.SetValue("InstallLocation", Cartella);
            k.SetValue("UninstallString", disinstalla);
            k.SetValue("QuietUninstallString", disinstalla + " /silenzioso");
            if (Dati.Pagina.Length > 0) k.SetValue("URLInfoAbout", Dati.Pagina);
            k.SetValue("EstimatedSize", (int)(Installati().Sum(v => Peso(Path.Combine(Cartella, v))) / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        if (collegamenti) Collega(Environment.SpecialFolder.Programs);
        if (desktop) Collega(Environment.SpecialFolder.DesktopDirectory);
    }

    private static string FileCollegamento(Environment.SpecialFolder dove) => Path.Combine(Environment.GetFolderPath(dove), Dati.Nome + ".lnk");

    private void Collega(Environment.SpecialFolder dove) => ConCollegamento(FileCollegamento(dove), c =>
    {
        c.TargetPath = Programma;
        c.WorkingDirectory = Cartella;
        c.Save();
    });

    private static void ConCollegamento(string file, Action<dynamic> usa)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true));
        usa(shell.CreateShortcut(file));
    }

    // ---- Disinstalla ----

    public void Disinstalla(bool ancheDati)
    {
        var voci = Installati().ToList();
        if (!voci.Contains(Eseguibile, StringComparer.OrdinalIgnoreCase)) throw new IOException(T($"In questa cartella non trovo {Dati.Nome}:\n{Cartella}"));
        Avanza(T("Chiudo il programma"), 0.1);
        Chiudi(attendiUscita: false);
        Avanza(T("Tolgo i collegamenti"), 0.3);
        foreach (var dove in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
            Tenta(() =>
            {
                var file = FileCollegamento(dove);
                if (!File.Exists(file)) return;
                string punta = null;
                ConCollegamento(file, c => punta = c.TargetPath);
                if (Programma.Equals(punta, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
            });
        if (Leggi(ChiaveAvvio, Dati.IdTecnico)?.IndexOf($"\"{Programma}\"", StringComparison.OrdinalIgnoreCase) >= 0)
            using (var k = Registry.CurrentUser.OpenSubKey(ChiaveAvvio, writable: true)) k?.DeleteValue(Dati.IdTecnico, throwOnMissingValue: false);
        var registrata = Registrata;

        Avanza(T("Tolgo i file del programma"), 0.5);
        // L'elenco per ultimo: se qualcosa si interrompe, si puo' ripetere.
        foreach (var v in voci.Where(v => !v.Equals(Elenco, StringComparison.OrdinalIgnoreCase))) Elimina(Path.Combine(Cartella, v));
        Elimina(Nuovo);
        Elimina(Precedente);
        if (ancheDati) Elimina(Path.Combine(Cartella, CartellaDati));
        else Tenta(() => { foreach (var usato in Directory.GetFiles(Path.Combine(Cartella, CartellaDati, "aggiornamenti"), "Installa-*.exe")) File.Delete(usato); });
        Elimina(Path.Combine(Cartella, Elenco));
        if (registrata) Registry.CurrentUser.DeleteSubKeyTree(ChiaveProgrammi, throwOnMissingSubKey: false);
        if (!Directory.EnumerateFileSystemEntries(Cartella).Any()) Tenta(() => Directory.Delete(Cartella));
        Avanza(T("Fatto"), 1);
    }

    // ---- Attrezzi ----

    private static string Leggi(string chiave, string nome)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(chiave)) return k?.GetValue(nome) as string;
    }

    private static bool Presente(string percorso) => File.Exists(percorso) || Directory.Exists(percorso);

    private static long Peso(string percorso) =>
        File.Exists(percorso) ? new FileInfo(percorso).Length
        : Directory.Exists(percorso) ? new DirectoryInfo(percorso).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    private static void Sposta(string da, string a) => Insisti(() => Directory.Move(da, a)); // Vale anche per i file.

    private static void Elimina(string percorso) => Insisti(() =>
    {
        // Un collegamento a un'altra cartella si toglie senza seguirlo.
        if (Directory.Exists(percorso)) Directory.Delete(percorso, recursive: (File.GetAttributes(percorso) & FileAttributes.ReparsePoint) == 0);
        else if (File.Exists(percorso)) File.Delete(percorso);
    });

    /// <summary>L'antivirus tiene aperti i file nuovi per qualche istante.</summary>
    private static void Insisti(Action azione)
    {
        for (var volta = 1; ; volta++)
        {
            try { azione(); return; }
            catch (Exception e) when (volta < 20 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(250); }
        }
    }

    private static void Aspetta(Func<bool> vero, int secondi)
    {
        for (var orologio = Stopwatch.StartNew(); orologio.Elapsed.TotalSeconds < secondi && !vero();) Thread.Sleep(200);
    }

    private static void Tenta(Action azione)
    {
        try { azione(); }
        catch (Exception e) when (!(e is OutOfMemoryException)) { }
    }
}

namespace System.Runtime.CompilerServices
{
    /// <summary>Manca in .NET Framework, ma al compilatore basta trovarla: serve a T($"...") di Lingua.cs.</summary>
    [AttributeUsage(AttributeTargets.Struct)]
    sealed class InterpolatedStringHandlerAttribute : Attribute { }
}
