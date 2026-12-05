using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Avancement de l'installation d'une version publiée sur GitHub (demande de Roddy, 01/12 : sans retour visible, une
/// installation longue passait pour un échec et était relancée, et la deuxième se heurtait aux fichiers de la première).
/// Étape en cours, barre de progression du téléchargement (Mo reçus sur le total du manifeste), puis le résultat.
/// Les mises à jour se font depuis le fil de l'interface (<see cref="Step"/>, <see cref="Bytes"/>, <see cref="Done"/>).
/// </summary>
internal sealed class UpdateProgressForm : Form
{
    private readonly Label _step = new() { Dock = DockStyle.Top, Height = 30, Padding = new Padding(0, 6, 0, 0), Font = Theme.Bold };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 22, Minimum = 0, Maximum = 1000 };
    private readonly Label _detail = new() { Dock = DockStyle.Top, Height = 44, Padding = new Padding(0, 6, 0, 0), ForeColor = Theme.Muted };
    private readonly Button _close = new() { Text = T("Masquer", "Hide"), AutoSize = true, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
    private bool _finished;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Core.Text.RemainingTime _eta = new();

    public UpdateProgressForm(string version)
    {
        Text = T($"Algosafe — installation de la version {version}", $"Algosafe — installing version {version}");
        Icon = AppIcons.Main;
        Width = 520; Height = 210;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Padding = new Padding(14);
        Font = Theme.Body;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(_close);
        Controls.Add(_detail);
        Controls.Add(_bar);
        Controls.Add(_step);
        Controls.Add(buttons);
        _close.Click += (_, _) => Close();
        // Fermer la fenêtre pendant l'installation la masque seulement : l'installation continue (menu « Rechercher une mise à jour » pour la revoir).
        FormClosing += (_, e) => { if (!_finished && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        _detail.Text = T("Vous pouvez masquer cette fenêtre : l'installation continue.", "You can hide this window: the installation goes on.");
    }

    public void Step(string text, bool marquee = false)
    {
        _step.Text = text;
        _bar.Style = marquee ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
    }

    public void Bytes(long done, long total)
    {
        _bar.Style = ProgressBarStyle.Continuous;
        _bar.Value = total <= 0 ? 0 : (int)Math.Clamp(done * 1000 / total, 0, 1000);
        var left = Core.Text.ProgressText.Remaining(_eta.Update(done, total, _clock.Elapsed));
        _detail.Text = T($"{Mo(done)} sur {Mo(total)} Mo reçus, {left}. Vous pouvez masquer cette fenêtre : l'installation continue.",
                         $"{Mo(done)} of {Mo(total)} MB received, {left}. You can hide this window: the installation goes on.");
    }

    /// <summary>Fin : réussite (barre pleine) ou échec (message), bouton « Fermer ».</summary>
    public void Done(string text, bool ok)
    {
        _finished = true;
        _bar.Style = ProgressBarStyle.Continuous;
        _bar.Value = ok ? 1000 : _bar.Value;
        _step.Text = ok ? T("Terminé", "Done") : T("Échec", "Failed");
        _step.ForeColor = ok ? Theme.Ok : Theme.Danger;
        _detail.Text = text;
        _detail.Height = 60;
        Height = 230;
        _close.Text = T("Fermer", "Close");
        Show();
        Activate();
    }

    private static string Mo(long bytes) => (bytes / 1048576.0).ToString("0.0");
}
