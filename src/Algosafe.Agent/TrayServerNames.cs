using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Remplacer l'adresse IP d'un serveur par son nom (0.56.0) : dossiers reliés et, si la case est cochée, dossiers épinglés
/// dans l'Accès rapide. Proposé une fois le nom trouvé et vérifié ; aussi dans « Réglages… » et le menu du dossier.
/// </summary>
internal sealed partial class TrayApp
{
    private readonly System.Threading.Timer _serverNameTimer;
    private int _serverNameBusy;

    /// <summary>Fil de fond : propose le remplacement si un dossier relié passe par une adresse IP et que le nom est vérifié.</summary>
    private void OfferServerNames()
    {
        if (_config.ServerNameDeclined || _config.ServerNameAfter > DateTimeOffset.UtcNow) return;
        List<FolderAgent> agents;
        lock (_agents) agents = [.. _agents];
        if (!agents.Any(a => a.IsOpen && ServerName.AddressOf(ShareRedirect.ToUnc(a.Link.SharePath)) is not null)) return;
        if (Interlocked.Exchange(ref _serverNameBusy, 1) != 0) return;
        ServerNamePlan? plan = null;
        try { plan = Survey(); }
        catch (Exception ex) { _log("[Nom du serveur] " + ex); }
        if (plan is null || plan.Folders.Count == 0) { Interlocked.Exchange(ref _serverNameBusy, 0); return; }
        _ui.Post(_ =>
        {
            try
            {
                // Une autre fenêtre attend une réponse : la proposition reviendra au passage suivant.
                if (!_disposed && !Application.OpenForms.Cast<Form>().Any(f => f.Modal)) AskServerNames(plan, null, automatic: true);
            }
            finally { Interlocked.Exchange(ref _serverNameBusy, 0); }
        }, null);
    }

    /// <summary>À la demande (Réglages, menu du dossier) : cherche, vérifie, puis propose ou explique pourquoi rien n'est proposé.</summary>
    private void ReplaceServerAddresses(IWin32Window? owner)
    {
        if (Interlocked.Exchange(ref _serverNameBusy, 1) != 0) return;
        try
        {
            ServerNamePlan? plan = null;
            using (var wait = new ServerSearchForm(Survey)) if (wait.ShowDialog(owner) == DialogResult.OK) plan = wait.Plan;
            if (plan is null) return;
            if (plan.Folders.Count + plan.Pins.Count > 0) { AskServerNames(plan, owner, automatic: false); return; }
            MessageBox.Show(owner, plan.Unverified.Count == 0
                    ? T("Aucun dossier Algosafe ni dossier épinglé dans l'Accès rapide ne passe par une adresse IP : rien à remplacer.",
                        "No Algosafe folder and no folder pinned in Quick access uses an IP address: nothing to replace.")
                    : T("Algosafe n'a pas trouvé de nom de serveur qui mène, de façon vérifiée, à ces dossiers :\n\n", "Algosafe found no server name that verifiably leads to these folders:\n\n")
                      + string.Join("\n", plan.Unverified.Select(p => "• " + p))
                      + T("\n\nIls gardent leur adresse IP et fonctionnent comme avant. Certains réseaux ne donnent pas le nom des serveurs ; votre service informatique peut vous l'indiquer.",
                          "\n\nThey keep their IP address and work as before. Some networks do not give server names; your IT department can tell you."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { Interlocked.Exchange(ref _serverNameBusy, 0); }
    }

    private ServerNamePlan Survey()
    {
        IReadOnlyList<string> pins = [];
        try { pins = QuickAccess.Pinned(); }
        catch (IOException ex) { _log("[Accès rapide] Lecture impossible : " + ex.Message); }
        return ServerNames.Survey(_config, pins, _log);
    }

    private void AskServerNames(ServerNamePlan plan, IWin32Window? owner, bool automatic)
    {
        using var dlg = new ServerNameDialog(plan, automatic);
        if (dlg.ShowDialog(owner) != DialogResult.OK)
        {
            if (!automatic) return;
            _config.ServerNameDeclined = dlg.NeverAgain;
            _config.ServerNameAfter = DateTimeOffset.UtcNow.AddDays(7);
            SaveConfig();
            return;
        }
        Cursor.Current = Cursors.WaitCursor;
        var failed = new List<string>();
        int done = 0;
        if (dlg.ReplaceFolders)
        {
            ServerNames.ApplyRelated(_config, plan.Related, MachineInstall.AdminOptions());
            SaveConfig();
            foreach (var change in plan.Folders)
            {
                List<FolderAgent> agents;
                lock (_agents) agents = _agents.Where(a => a.Link.SharePath == change.From).ToList();
                foreach (var a in agents)
                {
                    _log($"[{a.Name}] Adresse IP remplacée par le nom du serveur : {change.From} → {change.To}");
                    Relocate(a, new FolderAgent.Relocation(change.To, false, a.Link.LocalName, a.Link.LastName ?? Path.GetFileName(change.To.TrimEnd('\\'))));
                    done++;
                }
            }
        }
        if (dlg.ReplacePins && plan.Pins.Count > 0)
            WorkProgressForm.Run(owner, T("Mise à jour de l'Accès rapide", "Updating Quick access"), null, f =>
            {
                for (int i = 0; i < plan.Pins.Count; i++)
                {
                    f.Display.Report(new Core.Text.WorkProgress(i, plan.Pins.Count, i, plan.Pins.Count, plan.Pins[i].From));
                    ReplacePin(plan.Pins[i]);
                }
                return true;
            }, quick: true);
        void ReplacePin(ServerChange change)
        {
            bool ok = false;
            try { ok = QuickAccess.Replace(change.From, change.To); }
            catch (IOException ex) { _log("[Accès rapide] " + ex.Message); }
            _log($"[Accès rapide] {change.From} → {change.To} : {(ok ? "remplacé" : "échec")}");
            if (ok) done++; else failed.Add(change.From);
        }
        Cursor.Current = Cursors.Default;
        PublishSoon(); // les chemins suivent la personne sur ses autres postes
        if (failed.Count > 0)
            MessageBox.Show(owner, T("Windows n'a pas remplacé entièrement ces dossiers de l'Accès rapide (l'ancien y est resté) :\n\n", "Windows did not fully replace these Quick access folders (the old one is still there):\n\n")
                + string.Join("\n", failed.Select(p => "• " + p)), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else
            Toast("Algosafe", T($"Adresse IP remplacée par le nom du serveur : {done} emplacement(s).", $"IP address replaced with the server's name: {done} location(s)."), ToolTipIcon.Info);
    }
}

/// <summary>Attente pendant la recherche : un serveur lent ou absent peut prendre plusieurs dizaines de secondes.</summary>
internal sealed class ServerSearchForm : Form
{
    public ServerNamePlan? Plan { get; private set; }

    public ServerSearchForm(Func<ServerNamePlan> survey)
    {
        Text = "Algosafe";
        Icon = AppIcons.Main;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.AddRange([
            new Label { AutoSize = true, Text = T("Recherche du nom des serveurs et vérification des dossiers…", "Looking up server names and checking the folders…") },
            new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 360, Margin = new Padding(3, 8, 3, 8) }, cancel]);
        Controls.Add(stack);
        CancelButton = cancel;
        Shown += async (_, _) =>
        {
            try { Plan = await Task.Run(survey); }
            catch (Exception ex)
            {
                Program.Log("[Nom du serveur] " + ex);
                if (!IsDisposed && Visible) MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (!IsDisposed && Visible) DialogResult = Plan is null ? DialogResult.Cancel : DialogResult.OK;
        };
    }
}

/// <summary>Explique l'intérêt du nom du serveur, montre ce qui a été vérifié et laisse choisir quoi remplacer.</summary>
internal sealed class ServerNameDialog : SimpleDialog
{
    private const int TextWidth = 600;
    private readonly CheckBox _folders = new() { AutoSize = true, MaximumSize = new Size(TextWidth, 0), Margin = new Padding(3, 10, 3, 0) };
    private readonly CheckBox _pins = new() { AutoSize = true, MaximumSize = new Size(TextWidth, 0), Margin = new Padding(3, 10, 3, 0) };
    private readonly CheckBox _never = new() { AutoSize = true, Margin = new Padding(3, 10, 3, 6), Text = T("Ne plus me le proposer (toujours possible dans les Réglages)", "Do not offer this again (still possible in Settings)") };

    public ServerNameDialog(ServerNamePlan plan, bool automatic)
        : base(T("Utiliser le nom du serveur", "Use the server's name"), T("Remplacer", "Replace"), automatic ? T("Plus tard", "Later") : null)
    {
        AddText(T("Des dossiers réseau de ce poste sont ouverts par l'adresse IP de leur serveur. Algosafe a trouvé son nom et vous conseille de l'utiliser à la place :",
                  "Some network folders on this PC are opened by their server's IP address. Algosafe found its name and recommends using it instead:")
                + "\n" + string.Join("\n", plan.Servers.Select(s => $"     {s.Key}  →  {s.Value}")));
        AddText(T("Pourquoi remplacer ?", "Why replace it?"), Theme.Bold);
        AddText(T("• Moins d'avertissements : Windows traite souvent une adresse IP comme un site Internet et demande confirmation à l'ouverture des fichiers.\n" +
                  "• Plus durable : si l'adresse du serveur change, vos dossiers s'ouvrent toujours.\n" +
                  "• Mieux protégé : sur un réseau d'entreprise, Windows peut vérifier l'identité d'un serveur désigné par son nom.",
                  "• Fewer warnings: Windows often treats an IP address like an Internet site and asks for confirmation when files are opened.\n" +
                  "• Longer lasting: if the server's address changes, your folders still open.\n" +
                  "• Better protected: on a company network, Windows can check the identity of a server reached by its name."));
        AddText(T("Déjà vérifié par Algosafe", "Already checked by Algosafe"), Theme.Bold);
        AddText(T("Ce nom mène à la même adresse, et chaque dossier ci-dessous a été ouvert par ce nom : c'est bien le même. Vos fichiers ne changent pas, ni rien pour les autres personnes.",
                  "This name leads to the same address, and each folder below was opened by this name: it is the same one. Your files do not change, nor does anything for other people."));
        _folders.Text = T($"Remplacer pour mes dossiers Algosafe ({plan.Folders.Count})", $"Replace for my Algosafe folders ({plan.Folders.Count})");
        _pins.Text = T($"Remplacer aussi dans l'Accès rapide de l'Explorateur Windows ({plan.Pins.Count})", $"Also replace in Windows Explorer's Quick access ({plan.Pins.Count})");
        if (plan.Folders.Count > 0) { _folders.Checked = true; AddFull(_folders); AddPaths(plan.Folders.Select(c => c.To)); }
        if (plan.Pins.Count > 0)
        {
            _pins.Checked = plan.Folders.Count == 0; // seul choix possible : coché d'avance
            AddFull(_pins);
            AddPaths(plan.Pins.Select(c => c.To));
            AddPaths([T("Les dossiers remplacés passent à la fin de la liste épinglée.", "Replaced folders move to the end of the pinned list.")]);
        }
        if (plan.Unverified.Count > 0)
        {
            AddText(T("Laissés tels quels, faute de vérification concluante :", "Left as they are, because the check was not conclusive:"));
            AddPaths(plan.Unverified);
        }
        if (automatic) AddFull(_never);
    }

    public bool ReplaceFolders => _folders.Checked;
    public bool ReplacePins => _pins.Checked;
    public bool NeverAgain => _never.Checked;

    private void AddText(string text, Font? font = null)
    {
        var label = new Label { AutoSize = true, MaximumSize = new Size(TextWidth, 0), Text = text, Margin = new Padding(3, font is null ? 2 : 10, 3, 2), UseMnemonic = false };
        if (font is not null) label.Font = font;
        AddFull(label);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        var shown = all.Take(6).ToList();
        if (all.Count > shown.Count) shown.Add(T($"… et {all.Count - shown.Count} autre(s)", $"… and {all.Count - shown.Count} more"));
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(TextWidth - 24, 0), Margin = new Padding(24, 0, 3, 2), ForeColor = Theme.Muted, Text = string.Join("\n", shown), UseMnemonic = false });
    }

    protected override bool Accept()
    {
        if (!ReplaceFolders && !ReplacePins) throw new InvalidOperationException(T("Cochez au moins un remplacement.", "Tick at least one replacement."));
        return true;
    }
}
