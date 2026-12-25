using System.Diagnostics;
using Algosafe.Core.Diagnostics;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>« Options pour les développeurs » : batterie d'essais lancée sur ce poste, avec un fichier de résultats.</summary>
internal sealed partial class SettingsForm
{
    private readonly SelfTestLauncher _selfTest = new();
    /// <summary>Dossier d'un vrai partage choisi pour les essais ; null : partage simulé sur ce poste.</summary>
    private string? _selfTestShare;
    private Label? _selfTestStatus;
    private ListView? _selfTestList;
    private bool _selfTestWasRunning;

    private Control Developer()
    {
        bool running = _selfTest.Running;
        _selfTestWasRunning = running;
        var start = Theme.Button(T("Lancer les essais", "Run the tests"), StartSelfTest, primary: true);
        start.Enabled = !running;
        var buttons = new List<Control> { start };
        if (running)
        {
            var stop = Theme.Button(T("Arrêter", "Stop"), _selfTest.Stop);
            stop.Enabled = !_selfTest.Stopping;
            buttons.Add(stop);
        }
        if (_selfTest.ResultFile is { } file)
        {
            buttons.Add(Theme.Button(T("Ouvrir les résultats", "Open the results"), () => OpenResult(new ProcessStartInfo(file) { UseShellExecute = true })));
            buttons.Add(Theme.Button(T("Afficher dans le dossier", "Show in folder"), () => OpenResult(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))));
        }

        var share = Theme.Button(_selfTestShare is null ? T("Essayer sur un vrai partage…", "Test on a real share…") : T("Revenir au partage simulé", "Back to the simulated share"), ChooseSelfTestShare);
        share.Enabled = !running;
        _selfTestStatus = Theme.Label("", font: Theme.Bold, maxWidth: TextWidth);
        _selfTestList = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true, Width = TextWidth, Height = S(230), Margin = new Padding(0, S(8), 0, 0),
            AccessibleName = T("Résultats des essais", "Test results") };
        _selfTestList.Columns.Add(T("Résultat", "Result"), S(80));
        _selfTestList.Columns.Add(T("Essai", "Test"), S(330));
        _selfTestList.Columns.Add(T("Détail", "Detail"), Math.Max(S(120), TextWidth - S(80) - S(330) - SystemInformation.VerticalScrollBarWidth - S(6)));
        ShowSelfTest();

        return Stack(
            Theme.Card(T("Batterie d'essais", "Test battery"), CardWidth,
                Theme.Label(T("Vérifie sur ce poste les clés, le chiffrement, le partage entre deux personnes, la récupération, la sauvegarde et le dossier dans l'Explorateur.",
                              "Checks on this PC the keys, encryption, sharing between two people, recovery, backup and the folder in Explorer."), maxWidth: TextWidth),
                Note(T("Les essais utilisent des fichiers et une identité fictifs, dans un dossier temporaire effacé à la fin. Vos dossiers, vos clés et vos réglages ne sont pas touchés, et Algosafe continue de fonctionner. " +
                       "Fermer cette fenêtre arrête les essais.",
                       "The tests use fictitious files and a fictitious identity, in a temporary folder erased at the end. Your folders, keys and settings are not touched, and Algosafe keeps working. " +
                       "Closing this window stops the tests.")),
                Theme.Row([.. buttons]),
                _selfTestStatus,
                _selfTestList),
            Theme.Card(T("Partage utilisé", "Share used"), CardWidth,
                Theme.Label(_selfTestShare ?? T("Simulé sur ce poste", "Simulated on this PC"), font: Theme.Bold, maxWidth: TextWidth),
                Note(T("Sur un vrai partage, un dossier « algosafe-essais-… » est créé à l'endroit choisi, puis effacé.",
                       "On a real share, an \"algosafe-essais-…\" folder is created in the chosen place, then erased.")),
                Theme.Row(share)),
            Theme.Card(T("Fichier de résultats", "Results file"), CardWidth,
                Note(T("Un fichier texte « algosafe-essais-<date>.txt » est déposé sur le Bureau. Les noms du poste, du compte et du serveur y sont masqués.",
                       "An \"algosafe-essais-<date>.txt\" text file is left on the Desktop. The PC, account and server names are masked in it."))));
    }

    private void StartSelfTest()
    {
        try
        {
            SetStatus("");
            _selfTest.Start(_selfTestShare);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { Fail(T("Essais", "Tests"), ex); }
    }

    private void ChooseSelfTestShare()
    {
        if (_selfTestShare is not null) _selfTestShare = null;
        else
        {
            using var dlg = new FolderBrowserDialog { Description = T("Dossier du partage où créer le dossier d'essai", "Share folder in which to create the test folder"), UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            // Dans un dossier relié, l'agent prendrait les fichiers d'essai pour des fichiers à chiffrer.
            if (_actions.Folders().Any(f => Within(dlg.SelectedPath, f.Local) || Within(dlg.SelectedPath, f.Share)))
            {
                SetStatus(T("Ce dossier est géré par Algosafe : choisissez un dossier ordinaire du partage.", "This folder is managed by Algosafe: choose an ordinary folder of the share."), error: true);
                return;
            }
            _selfTestShare = dlg.SelectedPath;
        }
        Render();
    }

    internal static bool Within(string path, string parent)
    {
        string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return Full(path).StartsWith(Full(parent), StringComparison.OrdinalIgnoreCase);
    }

    private void OpenResult(ProcessStartInfo start)
    {
        try { Process.Start(start)?.Dispose(); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { Fail(T("Résultats des essais", "Test results"), ex); }
    }

    /// <summary>Appelé d'un autre fil : la batterie a avancé.</summary>
    private void SelfTestChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || Current?.Key != "developer") return;
                // Boutons différents au début et à la fin ; entre les deux, seuls le texte et la liste changent.
                if (_selfTest.Running != _selfTestWasRunning || _selfTest.Stopping) Render();
                else ShowSelfTest();
            });
        }
        catch (InvalidOperationException) { } // fenêtre fermée entre-temps
    }

    private void ShowSelfTest()
    {
        if (_selfTestStatus is not { IsDisposed: false } status || _selfTestList is not { IsDisposed: false } list) return;
        var results = _selfTest.Results;
        int failed = results.Count(r => r.Outcome == SelfTestOutcome.Failed), passed = results.Count(r => r.Outcome == SelfTestOutcome.Ok), skipped = results.Count - failed - passed;
        var counts = T($"{passed} réussi(s), {failed} échec(s), {skipped} non fait(s)", $"{passed} passed, {failed} failed, {skipped} not run");
        (status.Text, status.ForeColor) =
            _selfTest.Running ? ((_selfTest.Stopping ? T("Arrêt et nettoyage…", "Stopping and cleaning up…") : _selfTest.Current ?? "") + "\n" + counts, Theme.Text)
            : _selfTest.Error is { } error ? (T("Essais interrompus : ", "Tests interrupted: ") + error, Theme.Danger)
            : _selfTest.ResultFile is null ? (T("Une à deux minutes environ.", "About one to two minutes."), Theme.Muted)
            : (T("Terminé : ", "Finished: ") + counts + (_selfTest.Stopping ? T(" (arrêté avant la fin)", " (stopped before the end)") : ""), failed > 0 ? Theme.Danger : Theme.Ok);
        if (list.Items.Count > results.Count) list.Items.Clear();
        for (int i = list.Items.Count; i < results.Count; i++)
        {
            var r = results[i];
            list.Items.Add(new ListViewItem([SelfTestRun.Label(r.Outcome), $"{r.Group} : {r.Name}", r.Detail ?? ""])
            {
                ToolTipText = r.Detail is null ? r.Name : $"{r.Name}\n{r.Detail}",
                ForeColor = r.Outcome == SelfTestOutcome.Failed ? Theme.Danger : r.Outcome == SelfTestOutcome.Skipped ? Theme.Muted : Theme.Text,
            });
        }
        if (list.Items.Count > 0) list.EnsureVisible(list.Items.Count - 1);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _selfTest.Changed -= SelfTestChanged;
        _selfTest.Stop();
        base.OnFormClosed(e);
    }
}
