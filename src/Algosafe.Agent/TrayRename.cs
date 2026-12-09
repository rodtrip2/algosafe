using System.Diagnostics;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Renommer un dossier Algosafe (0.37.0). Windows refuse de renommer la racine d'un dossier « cloud » (Cloud Files) tant
/// que l'agent y est connecté : l'Explorateur affiche alors l'erreur 0x8007018B. Le renommage passe donc par Algosafe
/// (clic droit « Renommer le dossier Algosafe… », menu de l'icône, tableau de bord), réservé aux administrateurs du
/// dossier : le nouveau nom est signé dans le journal, puis l'agent arrête le dossier, renomme le dossier du partage et la
/// copie locale, et le rouvre. Les autres postes suivent le nom signé (ou retrouvent le dossier par son identifiant).
/// </summary>
internal sealed partial class TrayApp
{
    /// <summary>Fenêtre « Renommer le dossier » : administrateurs seulement ; aux autres, un message dit pourquoi.</summary>
    internal void RenameFolder(FolderAgent a)
    {
        if (!a.IsOpen)
        {
            MessageBox.Show(T($"« {a.Name} » ne peut pas être renommé pour l'instant : le partage est injoignable.", $"\"{a.Name}\" cannot be renamed right now: the share is unreachable."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!a.IsAdmin)
        {
            MessageBox.Show(T($"Seuls les administrateurs de « {a.FolderName} » (son propriétaire et ses co-administrateurs) peuvent le renommer.\n\n" +
                              "Demandez-le à l'un d'eux (menu de l'icône > ce dossier > « Membres du dossier… » pour savoir qui).",
                              $"Only the administrators of \"{a.FolderName}\" (its owner and co-administrators) can rename it.\n\n" +
                              "Ask one of them (icon menu > this folder > \"Folder members…\" to see who)."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new RenameFolderDialog(a);
        dlg.ShowDialog();
    }

    /// <summary>Clic droit « Renommer le dossier Algosafe… » de l'Explorateur, sur la copie locale ou sur le dossier du partage.</summary>
    private void RenameFromExplorer(string raw)
    {
        var path = Path.GetFullPath(InstallKitDialog.UncPath(raw.Trim().Trim('"'))).TrimEnd('\\');
        FolderAgent? agent;
        lock (_agents) agent = _agents.FirstOrDefault(a => string.Equals(Path.GetFullPath(a.LocalPath).TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase)
                                                        || string.Equals(Path.GetFullPath(a.Link.SharePath).TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase));
        if (agent is null)
        {
            MessageBox.Show(T("Ce dossier n'est pas un dossier Algosafe relié à ce poste. Seul le dossier lui-même se renomme ainsi (ses sous-dossiers se renomment normalement, avec F2).",
                              "This folder is not an Algosafe folder linked to this PC. Only the folder itself is renamed this way (its subfolders are renamed normally, with F2)."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        RenameFolder(agent);
    }

    /// <summary>
    /// Arrête le dossier, renomme le dossier du partage (administrateur) et la copie locale, puis le rouvre. Ce qui ne peut
    /// pas être renommé (fichier ouvert, droits) reste tel quel et sera retenté par l'agent un quart d'heure plus tard.
    /// </summary>
    private void Relocate(FolderAgent a, FolderAgent.Relocation r)
    {
        lock (_agents) if (!_agents.Contains(a)) return;
        var link = a.Link;
        bool shareChanges = !SamePath(r.SharePath, link.SharePath);
        bool localChanges = !string.Equals(r.LocalName, link.LocalName, StringComparison.Ordinal);
        if (!shareChanges && !localChanges)
        {
            // Nom local choisi à part : seul le nom retenu change.
            if (link.LastName != r.FolderName) { link.LastName = r.FolderName; SaveConfig(); }
            return;
        }
        lock (_agents) _agents.Remove(a);
        try { a.Dispose(); } catch (Exception ex) { _log("Arrêt avant renommage : " + ex.Message); }
        var (moved, problems) = FolderRelocation.Apply(_config, link, r, _log);
        int i = _config.Folders.IndexOf(link);
        if (i >= 0) _config.Folders[i] = moved; else _config.Folders.Add(moved);
        SaveConfig();
        try
        {
            StartAgent(moved);
        }
        catch (Exception ex)
        {
            _log($"[{moved.LocalName}] Réouverture après renommage impossible : {ex}");
            problems.Add(T($"Le dossier ne s'est pas rouvert : {ex.Message}", $"The folder did not reopen: {ex.Message}"));
        }
        Refresh();
        if (problems.Count > 0)
            _icon.ShowBalloonTip(10000, T("Renommage incomplet", "Rename incomplete"), string.Join("\n", problems), ToolTipIcon.Warning);
        else if (localChanges)
            _icon.ShowBalloonTip(5000, "Algosafe", T($"Le dossier s'appelle maintenant « {moved.LocalName} ».", $"The folder is now called \"{moved.LocalName}\"."), ToolTipIcon.Info);
    }

    private static bool SamePath(string a, string b) => FolderRelocation.SamePath(a, b);
}

/// <summary>Déplacements d'un renommage, dossier arrêté : dossier du partage (administrateur), puis copie locale.</summary>
internal static class FolderRelocation
{
    /// <summary>
    /// Renvoie le lien à suivre désormais et les problèmes rencontrés. Ce qui n'a pas pu être renommé garde son ancien
    /// nom (l'agent réessaiera) ; le nom retenu (<see cref="FolderLink.LastName"/>) ne change que si la copie locale a suivi.
    /// </summary>
    public static (FolderLink Link, List<string> Problems) Apply(AgentConfig config, FolderLink link, FolderAgent.Relocation r, Action<string> log)
    {
        bool shareChanges = !SamePath(r.SharePath, link.SharePath);
        bool localChanges = !string.Equals(r.LocalName, link.LocalName, StringComparison.Ordinal);
        var share = link.SharePath;
        var localName = link.LocalName;
        var lastName = link.LastName;
        var problems = new List<string>();
        if (shareChanges && r.MoveShare)
        {
            try
            {
                if (!string.Equals(r.SharePath, link.SharePath, StringComparison.OrdinalIgnoreCase) && Directory.Exists(r.SharePath))
                    throw new IOException(T("un autre dossier porte déjà ce nom sur le partage", "another folder already has this name on the share"));
                Directory.Move(link.SharePath, r.SharePath);
                share = r.SharePath;
                log($"[{link.LocalName}] Dossier du partage renommé.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[{link.LocalName}] Dossier du partage non renommé : {ex.Message}");
                problems.Add(T($"Le dossier du partage n'a pas pu être renommé ({ex.Message}). Un fichier y est peut-être ouvert sur un autre poste : Algosafe réessaiera dans un quart d'heure.",
                               $"The share folder could not be renamed ({ex.Message}). A file may be open in it on another PC: Algosafe will try again in a quarter of an hour."));
            }
        }
        else if (shareChanges) share = r.SharePath; // retrouvé ailleurs : simplement suivi

        if (localChanges)
        {
            var others = new AgentConfig { Folders = config.Folders.Where(f => !ReferenceEquals(f, link)).ToList() };
            var wanted = ShareLayout.UniqueLocalName(others, r.LocalName);
            var from = Path.Combine(config.Root, link.LocalName);
            var to = Path.Combine(config.Root, wanted);
            try
            {
                if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && Directory.Exists(to))
                    throw new IOException(T($"{to} existe déjà", $"{to} already exists"));
                MoveLocalRoot(from, to, log);
                // Espaces réservés retirés par Windows avec l'ancienne déclaration : à recréer, pas à supprimer du partage.
                if (link.FolderId is { } id)
                {
                    var statePath = Path.Combine(AgentConfig.AppData, "etat", id + ".json");
                    var state = Core.Sync.SyncState.Load(statePath);
                    int forgotten = state.ForgetMissing(to);
                    if (forgotten > 0) { state.Save(statePath); log($"[{wanted}] {forgotten} élément(s) à recréer depuis le partage après le renommage."); }
                }
                localName = wanted;
                lastName = r.FolderName;
                log($"[{wanted}] Copie locale renommée (ancien nom : {link.LocalName}).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[{link.LocalName}] Copie locale non renommée : {ex.Message}");
                problems.Add(T($"La copie locale n'a pas pu être renommée ({ex.Message}). Fermez les fichiers et fenêtres ouverts dans « {link.LocalName} » : Algosafe réessaiera dans un quart d'heure.",
                               $"The local copy could not be renamed ({ex.Message}). Close the files and windows open in \"{link.LocalName}\": Algosafe will try again in a quarter of an hour."));
            }
        }
        else lastName = r.FolderName;

        var moved = link with { SharePath = share, LocalName = localName };
        moved.LastName = lastName;
        if (!SamePath(share, link.SharePath)) FollowRelatedPaths(config, moved, link.SharePath, share, log);
        return (moved, problems);
    }

    /// <summary>
    /// Dossier déplacé sur le partage (0.38.0) : les chemins retenus qui ont déménagé avec lui (liste des services,
    /// annuaire, réglages du parc, mises à jour) suivent, seulement s'ils n'existent plus à l'ancien endroit et existent
    /// au nouveau. Une liste des services ou un parc déplacé reste reconnu à sa première version (déjà épinglée ici).
    /// </summary>
    internal static void FollowRelatedPaths(AgentConfig config, FolderLink moved, string oldShare, string newShare, Action<string> log)
    {
        if (Core.Sync.ShareMove.Prefixes(oldShare, newShare) is not { } prefixes) return;
        string? Follow(string? path, string what)
        {
            if (Core.Sync.ShareMove.Moved(path, prefixes) is not { } to) return path;
            log($"[{moved.LocalName}] {what} suivi au nouvel emplacement : {to}");
            return to;
        }
        moved.Services = Follow(moved.Services, "Liste des services");
        moved.Directory = Follow(moved.Directory, "Annuaire");
        config.Services = Follow(config.Services, "Liste des services");
        config.Directory = Follow(config.Directory, "Annuaire");
        config.LastServices = Follow(config.LastServices, "Liste des services");
        config.LastDirectory = Follow(config.LastDirectory, "Annuaire");
        config.Fleet = Follow(config.Fleet, "Réglages du parc");
        config.LastFleet = Follow(config.LastFleet, "Réglages du parc");
        config.Updates = Follow(config.Updates, "Dossier des mises à jour");
    }

    /// <summary>
    /// Renomme la copie locale, agent arrêté. D'abord sans retirer la déclaration Cloud Files (les espaces réservés non
    /// déchiffrés restent) ; si Windows refuse, la déclaration est retirée puis la racine redéclarée par l'agent.
    /// </summary>
    private static void MoveLocalRoot(string from, string to, Action<string> log)
    {
        if (!Directory.Exists(from)) return;
        try
        {
            Directory.Move(from, to);
            try { CloudFiles.SyncRoot.Unregister(from); } catch (IOException) { } // ancienne déclaration, sans dossier
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("Renommage refusé tant que la racine Cloud Files est déclarée (" + ex.Message + ") : déclaration retirée.");
        }
        try { CloudFiles.SyncRoot.Unregister(from); } catch (IOException ex) { log("Désinscription avant renommage : " + ex.Message); }
        Directory.Move(from, to);
    }

    public static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.Ordinal); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}

/// <summary>Saisie du nouveau nom ; le nom est signé dans le journal à la validation.</summary>
internal sealed class RenameFolderDialog : SimpleDialog
{
    private readonly FolderAgent _agent;
    private readonly TextBox _name = new() { Width = 340 };

    public RenameFolderDialog(FolderAgent agent) : base(T("Renommer le dossier", "Rename the folder"), T("Renommer", "Rename"))
    {
        _agent = agent;
        _name.Text = agent.FolderName;
        _name.MaxLength = FolderKeys.MaxNameLength;
        AddRow(T("Nouveau nom :", "New name:"), _name);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Le nouveau nom est signé dans le journal du dossier : le dossier est renommé sur le partage et sur le poste de chaque membre " +
                     "(sauf pour qui lui a donné un autre nom sur son poste). Les membres doivent avoir Algosafe 0.37.0 ou plus récent pour continuer à l'ouvrir.",
                     "The new name is signed in the folder's journal: the folder is renamed on the share and on each member's PC " +
                     "(except for those who gave it another name on their PC). Members need Algosafe 0.37.0 or later to keep opening it."),
        });
        Shown += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    protected override bool Accept()
    {
        var name = FolderKeys.CheckName(_name.Text);
        if (string.Equals(name, _agent.FolderName, StringComparison.Ordinal)) return true;
        var parent = Path.GetDirectoryName(_agent.Link.SharePath.TrimEnd('\\', '/'));
        if (parent is not null && !string.Equals(name, _agent.FolderName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(parent, name)))
            throw new InvalidOperationException(T("Un autre dossier porte déjà ce nom sur le partage.", "Another folder already has this name on the share."));
        Cursor = Cursors.WaitCursor;
        try { _agent.Rename(name); }
        finally { Cursor = Cursors.Default; }
        Program.Log($"[{_agent.Name}] Dossier renommé (nom signé dans le journal).");
        return true;
    }
}
