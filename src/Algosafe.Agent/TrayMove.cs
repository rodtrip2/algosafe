using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Changer l'emplacement réseau d'un dossier (0.38.0) : le dossier a été déplacé sur le partage, vers un autre partage ou
/// un autre serveur (ou on veut l'ouvrir par un autre chemin, par ex. le nom du serveur au lieu de son adresse IP). Le
/// chemin n'est qu'un réglage de ce poste : rien de signé ne change, et le dossier choisi doit porter le même identifiant
/// (puis son journal est vérifié en entier à la réouverture). Ouvert à tout membre, pas seulement aux administrateurs.
/// Les autres dossiers reliés qui étaient au même ancien emplacement sont proposés dans la foulée.
/// </summary>
internal sealed partial class TrayApp
{
    internal void ChangeShareLocation(FolderAgent a)
    {
        if (a.Link.FolderId is null)
        {
            MessageBox.Show(T("L'identifiant de ce dossier n'est pas connu sur ce poste : retirez-le de cet ordinateur puis ajoutez-le à son nouvel emplacement.",
                              "This folder's identifier is not known on this PC: remove it from this computer, then add it at its new location."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new MoveShareDialog(a);
        if (dlg.ShowDialog() != DialogResult.OK || dlg.NewPath is not { } path) return;
        var oldPath = a.Link.SharePath;
        _log($"[{a.Name}] Emplacement réseau changé à la main : {oldPath} → {path}");

        // Autres dossiers reliés au même ancien emplacement, absents de l'ancien et présents au nouveau.
        var others = new List<(FolderAgent Agent, string Path)>();
        if (ShareMove.Prefixes(oldPath, path) is { } prefixes)
        {
            List<FolderAgent> all;
            lock (_agents) all = [.. _agents];
            foreach (var b in all)
            {
                if (ReferenceEquals(b, a) || b.Link.FolderId is not { } id) continue;
                if (ShareMove.Map(b.Link.SharePath, prefixes) is not { } mapped) continue;
                try
                {
                    if (!Directory.Exists(b.Link.SharePath) && FolderJournal.FolderIdOnDisk(mapped) == id) others.Add((b, mapped));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        Relocate(a, new FolderAgent.Relocation(path, false, a.Link.LocalName, a.Link.LastName ?? Path.GetFileName(path.TrimEnd('\\', '/'))));
        if (others.Count == 0) return;
        var list = string.Join("\n", others.Select(o => $"• {o.Agent.Name} → {o.Path}"));
        if (MessageBox.Show(T($"Ces dossiers étaient au même ancien emplacement et ont été retrouvés au nouveau :\n\n{list}\n\nLes déplacer aussi ?",
                              $"These folders were at the same old location and were found at the new one:\n\n{list}\n\nMove them too?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (var (b, p) in others)
        {
            _log($"[{b.Name}] Emplacement réseau changé avec « {a.Name} » : {b.Link.SharePath} → {p}");
            Relocate(b, new FolderAgent.Relocation(p, false, b.Link.LocalName, b.Link.LastName ?? Path.GetFileName(p.TrimEnd('\\', '/'))));
        }
    }
}

/// <summary>Choix du nouvel emplacement : le dossier Algosafe lui-même, ou un dossier qui le contient (cherché par identifiant).</summary>
internal sealed class MoveShareDialog : SimpleDialog
{
    private readonly FolderAgent _agent;
    private readonly TextBox _path = new() { Width = 380 };

    public MoveShareDialog(FolderAgent agent) : base(T("Changer l'emplacement réseau", "Change network location"), T("Changer", "Change"))
    {
        _agent = agent;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T($"Emplacement actuel de « {agent.Name} » : {agent.Link.SharePath}", $"Current location of \"{agent.Name}\": {agent.Link.SharePath}"),
        });
        AddRow(T("Nouvel emplacement :", "New location:"), _path, BrowseOrCloud(_path, T("Nouvel emplacement du dossier Algosafe", "New location of the Algosafe folder")));
        var help = T("Choisissez le dossier lui-même, ou le dossier qui le contient : Algosafe le reconnaît à son identifiant. Rien ne change pour les autres membres ; " +
                     "chacun fait de même sur son poste, sauf si son Algosafe le retrouve seul (déplacement à côté des autres dossiers).",
                     "Choose the folder itself, or the folder that contains it: Algosafe recognises it by its identifier. Nothing changes for the other members; " +
                     "each does the same on their PC, unless their Algosafe finds it alone (moved next to the other folders).");
        if (agent.MovedCopies.Count > 1)
        {
            help += T("\n\nPlusieurs copies de ce dossier ont été trouvées (choisissez la plus récente ; une copie dont le journal de clés est plus ancien que celui déjà vu par ce poste sera refusée à l'ouverture) :\n",
                      "\n\nSeveral copies of this folder were found (choose the most recent; a copy whose key journal is older than the one this PC has already seen will be refused when opened):\n")
                  + string.Join("\n", agent.MovedCopies);
            _path.Text = agent.MovedCopies[0];
        }
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = help });
        Shown += (_, _) => _path.Focus();
    }

    public string? NewPath { get; private set; }

    protected override bool Accept()
    {
        var id = _agent.Link.FolderId ?? throw new InvalidOperationException(T("Identifiant du dossier inconnu.", "Folder identifier unknown."));
        var text = _path.Text.Trim().Trim('"');
        if (text.Length == 0) throw new ArgumentException(T("Choisissez un dossier.", "Choose a folder."));
        var path = Path.GetFullPath(InstallKitDialog.UncPath(text)).TrimEnd('\\', '/');
        if (!Directory.Exists(path)) throw new IOException(T("Dossier introuvable.", "Folder not found."));
        Cursor = Cursors.WaitCursor;
        try
        {
            if (!FolderJournal.Exists(path))
            {
                var found = ShareMove.FindById([path], id);
                if (found.Count == 0)
                    throw new InvalidOperationException(T($"« {_agent.Name} » n'a pas été trouvé dans ce dossier ni dans ses sous-dossiers.", $"\"{_agent.Name}\" was not found in this folder or its subfolders."));
                if (found.Count > 1)
                    throw new InvalidOperationException(T("Plusieurs copies de ce dossier sont ici ; choisissez l'une d'elles directement :\n", "Several copies of this folder are here; choose one of them directly:\n") + string.Join("\n", found));
                path = found[0].TrimEnd('\\', '/');
            }
            else if (FolderJournal.FolderIdOnDisk(path) != id)
                throw new InvalidOperationException(T($"C'est un autre dossier Algosafe, pas « {_agent.Name} ».", $"This is another Algosafe folder, not \"{_agent.Name}\"."));
        }
        finally { Cursor = Cursors.Default; }
        if (FolderRelocation.SamePath(path, _agent.Link.SharePath))
            throw new InvalidOperationException(T("C'est déjà l'emplacement de ce dossier.", "This is already the folder's location."));
        NewPath = path;
        return true;
    }
}
