using System.Diagnostics;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Retirer le chiffrement d'un dossier : menu de l'icône, tableau de bord et clic droit de l'Explorateur.</summary>
internal sealed partial class TrayApp
{
    private bool _removingEncryption;

    /// <summary>
    /// Clic droit « Retirer le chiffrement d'Algosafe… » sur un dossier (du poste ou du partage, ou l'un de ses
    /// sous-dossiers) : le dossier Algosafe qui le contient doit être relié à ce poste.
    /// </summary>
    private void RemoveFromExplorer(string raw)
    {
        var path = InstallKitDialog.UncPath(raw.Trim().Trim('"'));
        _log($"Clic droit « Retirer le chiffrement » : {FolderAgent.Names.Of(path)}");
        FolderAgent? agent;
        lock (_agents)
            agent = _agents.FirstOrDefault(a => SameOrUnder(path, a.LocalPath))
                 ?? _agents.FirstOrDefault(a => SameOrUnder(path, a.Link.SharePath));
        var name = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : path;
        if (agent is null)
        {
            var enclosing = Directory.Exists(path) ? FolderImport.EnclosingAlgosafeFolder(path) : null;
            MessageBox.Show(enclosing is null
                    ? T($"« {name} » n'est pas un dossier chiffré par Algosafe.", $"\"{name}\" is not a folder encrypted by Algosafe.")
                    : T($"Le dossier Algosafe « {Path.GetFileName(enclosing)} » n'est pas relié à ce poste. Ajoutez-le d'abord (clic droit > « Ajouter à Algosafe… »), puis recommencez : seuls ses administrateurs peuvent retirer son chiffrement.",
                        $"The Algosafe folder \"{Path.GetFileName(enclosing)}\" is not linked to this PC. Add it first (right-click > \"Add to Algosafe…\"), then try again: only its administrators can remove its encryption."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        bool root = string.Equals(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(agent.LocalPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                 || string.Equals(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(agent.Link.SharePath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (!root && MessageBox.Show(
                T($"« {name} » est rangé dans le dossier Algosafe « {agent.Name} ». Le chiffrement se retire pour le dossier entier, sous-dossiers compris.\n\nContinuer ?",
                  $"\"{name}\" is inside the Algosafe folder \"{agent.Name}\". Encryption is removed for the whole folder, subfolders included.\n\nContinue?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        RemoveEncryption(agent);
    }

    /// <summary>Confirmation, progression et résultat du retrait du chiffrement (administrateurs du dossier).</summary>
    internal void RemoveEncryption(FolderAgent a)
    {
        if (_removingEncryption)
        {
            Toast("Algosafe", T("Un retrait du chiffrement est déjà en cours.", "An encryption removal is already running."), ToolTipIcon.Info);
            return;
        }
        _removingEncryption = true;
        try { RemoveEncryptionCore(a); }
        finally { _removingEncryption = false; Refresh(); }
    }

    private void RemoveEncryptionCore(FolderAgent a)
    {
        FolderDecryption.Survey survey;
        try
        {
            survey = WorkProgressForm.Run(null, T($"Inventaire de « {a.Name} »", $"Listing \"{a.Name}\""),
                T("Algosafe compte les fichiers et les versions du dossier. Rien n'est modifié.", "Algosafe is counting the folder's files and versions. Nothing is changed."), _ => a.InspectRemoval(), quick: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            _log($"[{a.Name}] Retrait du chiffrement impossible : {ex}");
            MessageBox.Show(T("Le chiffrement ne peut pas être retiré : ", "The encryption cannot be removed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (survey.Blockers.Count > 0)
        {
            MessageBox.Show(T("Le chiffrement ne peut pas être retiré :\n\n", "The encryption cannot be removed:\n\n") + string.Join("\n\n", survey.Blockers),
                $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using (var confirm = new RemoveEncryptionDialog(a.Name, a.Link.SharePath, survey, FormatSize(survey.Bytes)))
            if (confirm.ShowDialog() != DialogResult.OK) return;
        _log($"[{a.Name}] Retrait du chiffrement confirmé : {survey.Files} fichier(s), {survey.OtherMembers} autre(s) membre(s){(survey.Resuming ? ", reprise" : "")}.");

        FolderDecryption.Result? result;
        Exception? error;
        using (var run = new RemoveEncryptionForm(a))
        {
            run.ShowDialog();
            (result, error) = (run.Result, run.Error);
        }
        if (error is not null || result is null)
        {
            MessageBox.Show(T("Retrait du chiffrement interrompu : ", "Encryption removal interrupted: ") + (error?.Message ?? "?")
                + T("\n\nRien n'est perdu : relancez « Retirer le chiffrement… » pour reprendre.", "\n\nNothing is lost: run \"Remove encryption…\" again to resume."),
                $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (result.Finished)
        {
            MessageBox.Show(T($"Le chiffrement de « {a.Name} » est retiré : {result.Decrypted} fichier(s) sont maintenant en clair dans\n{a.Link.SharePath}\n\n" +
                              "Le dossier n'est plus suivi par Algosafe sur ce poste ; les postes des autres membres le détachent à leur tour.",
                              $"The encryption of \"{a.Name}\" is removed: {result.Decrypted} file(s) are now unencrypted in\n{a.Link.SharePath}\n\n" +
                              "Algosafe no longer follows the folder on this PC; the other members' PCs detach it in turn."),
                $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Information);
            try { if (Directory.Exists(a.Link.SharePath)) Process.Start(new ProcessStartInfo(a.Link.SharePath) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { _log("Ouverture du dossier : " + ex.Message); }
            return;
        }
        var lines = new List<string> { T($"{result.Decrypted} fichier(s) déchiffré(s).", $"{result.Decrypted} file(s) decrypted.") };
        if (result.Failed.Count > 0)
        {
            lines.Add(T($"\nRestés chiffrés ({result.Failed.Count}) :", $"\nStill encrypted ({result.Failed.Count}):"));
            lines.AddRange(result.Failed.Take(10).Select(f => $"• {f.Path} : {f.Reason}"));
            if (result.Failed.Count > 10) lines.Add(T($"… et {result.Failed.Count - 10} autre(s) (détail dans le journal).", $"… and {result.Failed.Count - 10} more (details in the log)."));
        }
        if (result.NotDone > 0) lines.Add(T($"\nArrêté : {result.NotDone} fichier(s) pas encore déchiffré(s).", $"\nStopped: {result.NotDone} file(s) not yet decrypted."));
        lines.Add(T("\nLe dossier reste en cours de retrait du chiffrement (les membres ne synchronisent plus). Relancez « Reprendre le retrait du chiffrement… » depuis le menu du dossier pour terminer.",
                    "\nThe folder stays in the middle of the encryption removal (members no longer synchronise). Run \"Resume removing the encryption…\" from the folder's menu to finish."));
        MessageBox.Show(string.Join("\n", lines), $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>
    /// Le chiffrement du dossier est retiré (depuis ce poste ou par un autre administrateur) : le dossier est détaché de ce
    /// poste. Le dossier local est effacé s'il ne contient plus que des copies inchangées ; sinon il reste, sans synchronisation.
    /// </summary>
    private void OnDecrypted(FolderAgent a, DecryptionMark mark)
    {
        lock (_agents) if (!_agents.Contains(a)) return;
        bool mine = mark.Sid == a.MySid;
        int kept = a.KeptLocalFiles;
        var share = a.Link.SharePath;
        var local = a.LocalPath;
        Detach(a);
        if (mine)
        {
            // Icône et raccourci du « dossier transparent » posés sur le partage : ils n'ont plus de sens.
            try
            {
                var ini = Path.Combine(share, "desktop.ini");
                var lnk = Path.Combine(share, SecureFolder.FolderShortcutFile);
                if (File.Exists(ini) && ShareRedirect.IsRedirectIni(FolderIcon.ReadIni(ini)) && File.Exists(lnk))
                {
                    File.SetAttributes(lnk, FileAttributes.Normal);
                    File.Delete(lnk);
                }
                if (Directory.Exists(share)) FolderIcon.Remove(share);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"[{a.Name}] Icône du partage : {ex.Message}"); }
        }
        if (kept == 0)
        {
            try { if (Directory.Exists(local)) Directory.Delete(local, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"[{a.Name}] Dossier local non effacé : {ex.Message}"); }
        }
        if (mine) return; // l'administrateur a déjà le compte rendu
        var who = FolderAgent.Who(mark.Sid);
        Announce(T($"« {a.Name} » n'est plus chiffré", $"\"{a.Name}\" is no longer encrypted"),
            T($"{who} a retiré le chiffrement de ce dossier. Ses fichiers sont maintenant dans {share}, sans Algosafe."
              + (kept > 0 ? $" {kept} fichier(s) modifié(s) restent dans {local} : copiez-les dans le dossier du partage." : ""),
              $"{who} removed this folder's encryption. Its files are now in {share}, without Algosafe."
              + (kept > 0 ? $" {kept} modified file(s) remain in {local}: copy them to the share folder." : "")),
            ToolTipIcon.Info, () => Process.Start(new ProcessStartInfo(share) { UseShellExecute = true }));
    }
}
