using System.Windows;
using System.Windows.Media;
using Saetta.Contratti;
using D = System.Drawing;
using WF = System.Windows.Forms;

namespace Saetta.App;

/// <summary>Icona vicino all'orologio, menu e notifiche di Windows (che rispettano "Non disturbare").</summary>
public sealed class AreaNotifica : IDisposable
{
    private readonly WF.NotifyIcon _icona;
    private readonly WF.ContextMenuStrip _menu;
    private Action? _clicNotifica;

    public AreaNotifica(Action apri, Action aggiungi, Action pausaTutti, Action riprendiTutti, Action esci)
    {
        _menu = new WF.ContextMenuStrip { ShowImageMargin = false, Renderer = new Disegno(), Font = new D.Font("Segoe UI", 9.5f) };
        Voce(() => T($"Apri {Marchio.Nome}"), apri).Font = new D.Font("Segoe UI", 9.5f, D.FontStyle.Bold);
        Voce(() => T("Aggiungi download…"), aggiungi);
        _menu.Items.Add(new WF.ToolStripSeparator());
        Voce(() => T("Pausa tutti"), pausaTutti);
        Voce(() => T("Riprendi tutti"), riprendiTutti);
        _menu.Items.Add(new WF.ToolStripSeparator());
        Voce(() => T("Esci"), esci);
        Traduci();
        _menu.Opening += (_, _) => Colora();

        _icona = new WF.NotifyIcon { Icon = Carica(), Text = Marchio.Nome, ContextMenuStrip = _menu };
        _icona.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) apri(); };
        _icona.BalloonTipClicked += (_, _) => _clicNotifica?.Invoke();
    }

    public void Mostra() => _icona.Visible = true;

    /// <summary>Riscrive il menu nella lingua scelta: l'icona vive quanto il programma.</summary>
    public void Traduci()
    {
        // '&' nel nome dell'app verrebbe letto come tasto di scelta rapida.
        foreach (WF.ToolStripItem v in _menu.Items) if (v.Tag is Func<string> testo) v.Text = testo().Replace("&", "&&");
    }

    private WF.ToolStripItem Voce(Func<string> testo, Action azione)
    {
        var voce = _menu.Items.Add("");
        voce.Tag = testo;
        voce.Padding = new WF.Padding(4, 3, 4, 3);
        voce.Click += (_, _) => azione();
        return voce;
    }

    private static D.Icon Carica()
    {
        try
        {
            using var flusso = Application.GetResourceStream(new Uri("pack://application:,,,/Risorse/Icona.ico")).Stream;
            return new D.Icon(flusso, WF.SystemInformation.SmallIconSize);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NullReferenceException) { return D.SystemIcons.Application; }
    }

    public void Riepilogo(string testo)
    {
        var intero = $"{Marchio.Nome}\n{testo}";
        if (intero.Length > 127) intero = intero[..127];
        if (_icona.Text != intero) _icona.Text = intero;
    }

    public void Notifica(string titolo, string testo, Action? clic)
    {
        _clicNotifica = clic;
        if (_icona.Visible) _icona.ShowBalloonTip(6000, titolo, testo.Length > 200 ? testo[..200] + "…" : testo, WF.ToolTipIcon.None);
    }

    private static D.Color Colore(string nome) =>
        Application.Current.TryFindResource(nome) is SolidColorBrush { Color: var c } ? D.Color.FromArgb(c.R, c.G, c.B) : D.SystemColors.Control;

    private void Colora()
    {
        _menu.BackColor = Colore("Superficie");
        _menu.ForeColor = Colore("Testo");
        foreach (WF.ToolStripItem v in _menu.Items) { v.BackColor = _menu.BackColor; v.ForeColor = _menu.ForeColor; }
    }

    public void Dispose()
    {
        _icona.Visible = false;
        _icona.Dispose();
        _menu.Dispose();
    }

    private sealed class Disegno() : WF.ToolStripProfessionalRenderer(new Tinte()) { }

    private sealed class Tinte : WF.ProfessionalColorTable
    {
        public override D.Color ToolStripDropDownBackground => Colore("Superficie");
        public override D.Color MenuBorder => Colore("BordoCampo");
        public override D.Color MenuItemBorder => Colore("Selezione");
        public override D.Color MenuItemSelected => Colore("Selezione");
        public override D.Color MenuItemSelectedGradientBegin => Colore("Selezione");
        public override D.Color MenuItemSelectedGradientEnd => Colore("Selezione");
        public override D.Color SeparatorDark => Colore("Filo");
        public override D.Color SeparatorLight => Colore("Filo");
    }
}
