using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Dossiers reliés : ajout (y compris depuis l'Explorateur), création, retrait, icônes et redirection du partage.
internal sealed partial class TrayApp
{
    /// <summary>Relie un dossier sans redémarrer l'agent.</summary>
    private void AddLink(FolderLink link, bool open = true)
    {
        bool first = _config.Folders.Count == 0;
        _config.Folders.Add(link);
        SaveConfig();
        Program.EnableAutostart();
        try
        {
            var agent = StartAgent(link);
            _log($"[{link.LocalName}] Dossier relié.");
            Refresh();
            if (open) System.Diagnostics.Process.Start(new ProcessStartInfo(agent.ExplorerPath) { UseShellExecute = true });
            // Premier dossier d'un nouveau poste : l'annuaire est maintenant connu, les autres dossiers de la personne aussi.
            if (first && !_recovering) CheckRoaming(dialog: true);
        }
        catch (Exception ex)
        {
            _log($"[{link.LocalName}] Ouverture impossible : {ex}");
            MessageBox.Show(T($"Le dossier a été ajouté mais ne s'ouvre pas :\n\n{ex.Message}", $"The folder was added but does not open:\n\n{ex.Message}"), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Clic droit « Ajouter à Algosafe » sur un dossier : dossier Algosafe (ou rangé dans l'un d'eux) → le relier à ce poste ;
    /// dossier ordinaire → le chiffrer sur place, ou y créer un dossier sécurisé. Rien n'est fait sans confirmation.
    /// </summary>
    internal void AddFromExplorer(string raw)
    {
        if (_explorerBusy) { Toast("Algosafe", T("Une fenêtre d'ajout est déjà ouverte.", "An add window is already open."), ToolTipIcon.Info); return; }
        _explorerBusy = true;
        try { AddFromExplorerCore(raw); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or InvalidOperationException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            _log($"Clic droit de l'Explorateur ({raw}) : {ex}");
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _explorerBusy = false; }
    }

    private static bool SameOrUnder(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    private void AddFromExplorerCore(string raw)
    {
        if (raw.StartsWith(ExplorerMenu.RemovePrefix, StringComparison.Ordinal)) { RemoveFromExplorer(raw[ExplorerMenu.RemovePrefix.Length..]); return; }
        if (raw.StartsWith(ExplorerMenu.RenamePrefix, StringComparison.Ordinal)) { RenameFromExplorer(raw[ExplorerMenu.RenamePrefix.Length..]); return; }
        var path = InstallKitDialog.UncPath(raw.Trim().Trim('"'));
        _log($"Clic droit de l'Explorateur : {FolderAgent.Names.Of(path)}");
        if (SameOrUnder(path, _config.Root) || SameOrUnder(path, AgentConfig.AppData))
        {
            MessageBox.Show(T("Ce dossier fait déjà partie d'Algosafe sur ce poste.", "This folder is already part of Algosafe on this PC."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(T($"Dossier introuvable : {path}", $"Folder not found: {path}"));

        // Dossier Algosafe, ou dossier rangé dans un dossier Algosafe : on relie ce dernier.
        if (Core.Sync.FolderImport.EnclosingAlgosafeFolder(path) is { } algosafe)
        {
            var linked = _config.Folders.FirstOrDefault(f => string.Equals(Path.GetFullPath(f.SharePath).TrimEnd('\\'), algosafe, StringComparison.OrdinalIgnoreCase));
            FolderAgent? running;
            lock (_agents) running = linked is null ? null : _agents.FirstOrDefault(a => a.Link == linked);
            if (running is not null) { Process.Start(new ProcessStartInfo(running.ExplorerPath) { UseShellExecute = true }); return; }
            using var add = new AddFolderDialog(_config, algosafe);
            if (add.ShowDialog() == DialogResult.OK && add.Link is { } link) AddLink(link);
            return;
        }

        // Dossier ordinaire : le chiffrer sur place, ou créer un dossier sécurisé dedans.
        Core.Sync.FolderImport.Survey survey;
        var name = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : path;
        try
        {
            survey = WorkProgressForm.Run(null, T($"Inventaire de « {name} »", $"Listing \"{name}\""),
                T("Algosafe compte les fichiers du dossier. Rien n'est modifié.", "Algosafe is counting the folder's files. Nothing is changed."),
                f => Core.Sync.FolderImport.Inspect(path, f.Display, f.Token), canStop: true, quick: true);
        }
        catch (OperationCanceledException) { return; }
        var encrypt = new TaskDialogCommandLinkButton(T("Chiffrer ce dossier", "Encrypt this folder"),
            survey.Blockers.Count > 0 ? string.Join("\n", survey.Blockers)
            : survey.Files == 0 && survey.Unreadable.Count == 0 ? T("Le dossier est vide. Il devient un dossier Algosafe à son emplacement actuel, dont vous êtes propriétaire.", "The folder is empty. It becomes an Algosafe folder where it is, owned by you.")
            : T($"Ses {survey.Files} fichier(s) ({FormatSize(survey.Bytes)}) sont chiffrés sur place. Le dossier garde son emplacement et devient un dossier Algosafe dont vous êtes propriétaire.",
                $"Its {survey.Files} file(s) ({FormatSize(survey.Bytes)}) are encrypted in place. The folder keeps its location and becomes an Algosafe folder owned by you."))
        { Enabled = survey.Blockers.Count == 0 };
        var inside = new TaskDialogCommandLinkButton(T("Créer un dossier sécurisé à l'intérieur", "Create a secure folder inside"),
            T("Un nouveau dossier Algosafe, vide, rangé dans celui-ci. Le reste du dossier n'est pas touché.", "A new, empty Algosafe folder inside this one. The rest of the folder is not touched."));
        var page = new TaskDialogPage
        {
            Caption = "Algosafe",
            Heading = T($"« {name} » n'est pas un dossier Algosafe", $"\"{name}\" is not an Algosafe folder"),
            Text = path,
            Icon = new TaskDialogIcon(AppIcons.Main),
            AllowCancel = true,
            Buttons = { encrypt, inside, TaskDialogButton.Cancel },
        };
        var choice = TaskDialog.ShowDialog(page, TaskDialogStartupLocation.CenterScreen);
        if (choice == inside)
        {
            using var create = new CreateFolderDialog(_config, parent: path);
            if (create.ShowDialog() != DialogResult.OK || create.Link is not { } created) return;
            if (create.PersonalCode is { } c) { using var d = new PersonalCodeDialog(c); d.ShowDialog(); }
            AddLink(created);
            return;
        }
        if (choice != encrypt) return;
        if (survey.Files + survey.Unreadable.Count > 0 && MessageBox.Show(
                T("Avant de chiffrer :\n\n" +
                  "• Les personnes qui ouvrent aujourd'hui ce dossier ne pourront plus lire ses fichiers : ajoutez-les ensuite comme membres (menu « Partager »).\n" +
                  "• Algosafe vérifie d'abord les droits et les fichiers ouverts, et vous demande quoi faire s'il y a un obstacle.\n" +
                  "• Les anciennes copies en clair peuvent rester dans les « Versions précédentes » et les sauvegardes du serveur.\n\nContinuer ?",
                  "Before encrypting:\n\n" +
                  "• People who open this folder today will no longer be able to read its files: add them afterwards as members (\"Share\" menu).\n" +
                  "• Algosafe first checks the rights and the open files, and asks you what to do if something is in the way.\n" +
                  "• Old plaintext copies may remain in the server's \"Previous versions\" and backups.\n\nContinue?"),
                T("Chiffrer un dossier existant", "Encrypt an existing folder"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        // Avant toute modification : chaque fichier pourra-t-il être remplacé par sa version chiffrée ?
        var skip = CheckWriteAccess(name, (again, f) =>
        {
            if (again) survey = Core.Sync.FolderImport.Inspect(path, f.Display, f.Token); // droits changés : un sous-dossier illisible livre ses fichiers
            return Core.Sync.WriteCheck.Items(Path.GetFullPath(path).TrimEnd('\\'), survey.FilePaths, survey.Unreadable);
        });
        if (skip is null) return;
        using var secure = new CreateFolderDialog(_config, existing: path);
        if (secure.ShowDialog() != DialogResult.OK || secure.Link is not { } link2) return;
        if (secure.PersonalCode is { } code) { using var d = new PersonalCodeDialog(code); d.ShowDialog(); }
        Core.Sync.FolderImport.Result? result = null;
        Exception? error = null;
        bool stopped = false;
        if (survey.Files + survey.Unreadable.Count > 0)
        {
            using var import = new ImportForm(_config, path, skip);
            import.ShowDialog();
            (result, error, stopped) = (import.Result, import.Error, import.Stopped);
        }
        AddLink(link2);
        if (result is null && error is null) return;
        var lines = new List<string>();
        if (result is not null)
        {
            lines.Add(T($"{result.Encrypted} fichier(s) chiffré(s) ({FormatSize(result.Bytes)}).", $"{result.Encrypted} file(s) encrypted ({FormatSize(result.Bytes)})."));
            if (result.Failed.Count > 0)
            {
                lines.Add(T($"\nRestés en clair ({result.Failed.Count}) :", $"\nLeft unencrypted ({result.Failed.Count}):"));
                lines.AddRange(result.Failed.Take(10).Select(f => $"• {f.Path} : {f.Reason}"));
                if (result.Failed.Count > 10) lines.Add(T($"… et {result.Failed.Count - 10} autre(s) (détail dans le journal).", $"… and {result.Failed.Count - 10} more (details in the log)."));
                foreach (var f in result.Failed) _log($"[{link2.LocalName}] Resté en clair : {f.Path} ({f.Reason})");
            }
            if (result.Skipped > 0) lines.Add(T($"\nLaissé(s) en clair à votre demande (droits insuffisants ou fichier ouvert) : {result.Skipped}.", $"\nLeft unencrypted at your request (insufficient rights or open file): {result.Skipped}."));
            if (result.NotDone > 0) lines.Add(T($"\nArrêté : {result.NotDone} fichier(s) pas encore chiffré(s).", $"\nStopped: {result.NotDone} file(s) not yet encrypted."));
            if (result.Failed.Count > 0 || result.NotDone > 0 || result.Skipped > 0)
                lines.Add(T("\nAlgosafe les signale dans le menu de l'icône (« fichiers en clair ») : vous pourrez les chiffrer d'un clic.", "\nAlgosafe flags them in the icon menu (\"unencrypted files\"): you can encrypt them in one click."));
        }
        if (error is not null) lines.Add(T("\nChiffrement interrompu : ", "\nEncryption interrupted: ") + error.Message);
        lines.Add(T("\nPensez à ajouter les membres du dossier (menu « Partager »).", "\nRemember to add the folder's members (\"Share\" menu)."));
        _log($"[{link2.LocalName}] Dossier chiffré sur place : {result?.Encrypted ?? 0} fichier(s), {result?.Failed.Count ?? 0} resté(s) en clair, {result?.Skipped ?? 0} laissé(s) volontairement{(stopped ? ", arrêté" : "")}.");
        MessageBox.Show(string.Join("\n", lines), T("Dossier chiffré", "Folder encrypted"), MessageBoxButtons.OK,
            (result?.Failed.Count ?? 1) > 0 || error is not null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    /// <summary>Variante d'icône changée (réglages ou parc) : nouvelle icône sur les dossiers reliés.</summary>
    internal void RefreshFolderIcons()
    {
        var variant = FolderIcon.Variant;
        if (variant == _iconVariant) return;
        _iconVariant = variant;
        List<(string, string)> folders;
        lock (_agents) folders = _agents.Select(a => (a.LocalPath, a.Link.SharePath)).ToList();
        _log($"Icône des dossiers : variante {variant.ToUpperInvariant()}.");
        Task.Run(() => FolderIcon.Reapply(folders, _log));
    }

    /// <summary>Option « dossier du partage transparent » changée (réglages ou parc) : posée ou retirée sur les dossiers reliés.</summary>
    internal void RefreshShareRedirect()
    {
        var on = ShareRedirect.Enabled;
        if (on == _shareRedirect) return;
        _shareRedirect = on;
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.ToList();
        _log(on ? "Dossier du partage transparent : activé." : "Dossier du partage transparent : désactivé.");
        Task.Run(() =>
        {
            foreach (var a in agents)
            {
                if (on) ShareRedirect.ApplyTo(a.Link, a.LocalPath, _log);
                else try { if (Directory.Exists(a.Link.SharePath)) ShareRedirect.RemoveFromShare(a.Link.SharePath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Dossier transparent ({a.Name}) : {ex.Message}"); }
            }
        });
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 => T($"{Math.Max(1, bytes / 1024):N0} Ko", $"{Math.Max(1, bytes / 1024):N0} KB"),
        < 1024L * 1024 * 1024 => T($"{bytes / (1024.0 * 1024):N1} Mo", $"{bytes / (1024.0 * 1024):N1} MB"),
        _ => T($"{bytes / (1024.0 * 1024 * 1024):N1} Go", $"{bytes / (1024.0 * 1024 * 1024):N1} GB"),
    };

    private void AddExisting()
    {
        using var dlg = new AddFolderDialog(_config);
        if (dlg.ShowDialog() == DialogResult.OK && dlg.Link is { } link) AddLink(link);
    }

    private void CreateNew()
    {
        using var dlg = new CreateFolderDialog(_config);
        if (dlg.ShowDialog() != DialogResult.OK || dlg.Link is not { } link) return;
        if (dlg.PersonalCode is { } code) { using var c = new PersonalCodeDialog(code); c.ShowDialog(); }
        AddLink(link);
    }

    /// <summary>Retire le dossier de ce poste (les fichiers chiffrés du partage ne sont pas touchés).</summary>
    private void RemoveLink(FolderAgent a)
    {
        if (MessageBox.Show(T($"Retirer « {a.Name} » de cet ordinateur ?\n\nLes fichiers chiffrés du partage ne sont pas touchés ; le dossier local {a.LocalPath} " +
                            "ne sera plus synchronisé (vous pourrez le supprimer).",
                            $"Remove \"{a.Name}\" from this computer?\n\nThe encrypted files on the share are not touched; the local folder {a.LocalPath} " +
                            "will no longer be synchronised (you can delete it)."), "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Detach(a);
    }

    /// <summary>Arrête le dossier et l'oublie sur ce poste (sans question ; le dossier local reste).</summary>
    private void Detach(FolderAgent a)
    {
        lock (_agents) if (!_agents.Remove(a)) return;
        try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); }
        try { CloudFiles.SyncRoot.Unregister(a.LocalPath); } catch (IOException ex) { _log("Désinscription : " + ex.Message); }
        if (a.Link.ForgetRemovedPlaceholders(a.LocalPath) is > 0 and var forgotten)
            _log($"[{a.Name}] {forgotten} fichier(s) jamais ouvert(s) retiré(s) par Windows : à recréer depuis le partage si le dossier revient.");
        a.Link.DeleteMirror();
        try { FolderIcon.Remove(a.LocalPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Icône de dossier : " + ex.Message); }
        try { if (a.Link.FolderId is { } lid) ShareRedirect.RemoveJunction(lid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Lien du dossier transparent : " + ex.Message); }
        _config.Folders.RemoveAll(f => string.Equals(f.LocalName, a.Name, StringComparison.OrdinalIgnoreCase));
        SaveConfig();
        _log($"[{a.Name}] Dossier retiré de ce poste.");
        Refresh();
    }
}
