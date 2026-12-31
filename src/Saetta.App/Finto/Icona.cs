#if FINTO
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Saetta.App;

/// <summary>
/// Disegna Risorse/Icona.ico e le icone delle estensioni, sempre uguali tra loro: un fulmine che colpisce la striscia del file.
/// Nessuna lettera: il nome dell'app puo' cambiare. La versione spenta (grigia) dice che il browser non e' collegato.
/// </summary>
public static class Icona
{
    private static readonly int[] Misure = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    public static BitmapSource Disegna(int lato, bool spenta = false)
    {
        var (fondo, fatto, manca, fulmine) = spenta ? ("#5B666E", "#A3ADB3", "#77828A", "#D5DADD") : ("#122831", "#9146FF", "#3A4A63", "#FFD23D");
        var piccola = lato <= 24;
        var u = lato / 16.0;
        // Sotto i 32 pixel i bordi cadono su pixel interi, altrimenti la striscia diventa una sfumatura.
        double P(double v) => piccola ? Math.Round(v * u) : v * u;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRoundedRectangle(Pennello(fondo), null, new Rect(0, 0, lato, lato), 3.2 * u, 3.2 * u);
            double alto = P(piccola ? 12 : 11.9), basso = P(piccola ? 14 : 13.6), sinistra = P(2), destra = P(14), punta = piccola ? 7.4 * u : 7.3 * u;
            dc.DrawRectangle(Pennello(fatto), null, new Rect(sinistra, alto, punta - sinistra, basso - alto));
            dc.DrawRectangle(Pennello(manca), null, new Rect(punta, alto, destra - punta, basso - alto));
            var saetta = Geometry.Parse(piccola
                ? "M 11.6,1.2 L 6.2,1.2 L 3.8,7.6 L 7,7.6 L 6.2,12.6 L 12.6,5.6 L 9.2,5.6 Z"
                : "M 11.2,1.9 L 6.7,1.9 L 4.4,7.5 L 7.4,7.5 L 6.5,12.6 L 12.3,5.8 L 9.1,5.8 Z").Clone();
            saetta.Transform = new ScaleTransform(u, u);
            dc.DrawGeometry(Pennello(fulmine), null, saetta);
        }
        var immagine = new RenderTargetBitmap(lato, lato, 96, 96, PixelFormats.Pbgra32);
        immagine.Render(v);
        return new FormatConvertedBitmap(immagine, PixelFormats.Bgra32, null, 0);
    }

    private static SolidColorBrush Pennello(string colore) => new((Color)ColorConverter.ConvertFromString(colore));

    public static void Scrivi(string percorso)
    {
        var immagini = Misure.Select(m => m >= 128 ? Png(Disegna(m)) : Bmp(Disegna(m))).ToList();
        using var w = new BinaryWriter(File.Create(percorso));
        w.Write((short)0); w.Write((short)1); w.Write((short)Misure.Length);
        var posizione = 6 + 16 * Misure.Length;
        for (var i = 0; i < Misure.Length; i++)
        {
            w.Write((byte)(Misure[i] % 256)); w.Write((byte)(Misure[i] % 256)); w.Write((short)0);
            w.Write((short)1); w.Write((short)32); w.Write(immagini[i].Length); w.Write(posizione);
            posizione += immagini[i].Length;
        }
        foreach (var i in immagini) w.Write(i);
    }

    /// <summary>I nomi dei file sono quelli scritti nel manifest e in comune.js.</summary>
    public static void ScriviEstensione(string cartella)
    {
        foreach (var lato in (int[])[16, 32, 48, 128])
        {
            File.WriteAllBytes(Path.Combine(cartella, $"fulmine-{lato}.png"), Png(Disegna(lato)));
            File.WriteAllBytes(Path.Combine(cartella, $"spento-{lato}.png"), Png(Disegna(lato, spenta: true)));
        }
    }

    private static byte[] Png(BitmapSource immagine)
    {
        using var m = new MemoryStream();
        var c = new PngBitmapEncoder();
        c.Frames.Add(BitmapFrame.Create(immagine));
        c.Save(m);
        return m.ToArray();
    }

    /// <summary>Le misure piccole in BMP: NotifyIcon e le parti piu' vecchie di Windows leggono male i PNG dentro un .ico.</summary>
    private static byte[] Bmp(BitmapSource immagine)
    {
        int lato = immagine.PixelWidth, passo = lato * 4, passoMaschera = (lato + 31) / 32 * 4;
        var pixel = new byte[passo * lato];
        immagine.CopyPixels(pixel, passo, 0);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write(40); w.Write(lato); w.Write(lato * 2); w.Write((short)1); w.Write((short)32); w.Write(0);
        w.Write(passo * lato + passoMaschera * lato); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (var y = lato - 1; y >= 0; y--) w.Write(pixel, y * passo, passo);
        w.Write(new byte[passoMaschera * lato]);
        return m.ToArray();
    }
}
#endif
